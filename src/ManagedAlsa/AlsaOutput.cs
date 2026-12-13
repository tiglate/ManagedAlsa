namespace ManagedAlsa;

/// <summary>
/// A direct playback stream to an ALSA PCM device: a dedicated background writer thread invokes a render callback for each
/// hardware period, converts samples into the format accepted by the device, and writes them with automatic underrun recovery.
/// </summary>
/// <remarks>Call the output's control methods from one application thread or serialize them externally.
/// The render callback runs on the dedicated ALSA writer thread and must never call <see cref="Start"/>, <see cref="Stop"/>,
/// <see cref="Drain"/>, or <see cref="Dispose"/>.</remarks>
public sealed class AlsaOutput : IDisposable
{
    /// <summary>Fills an output period buffer with interleaved left and right floating-point samples.</summary>
    /// <param name="output">The period buffer to fill. Fill all samples, using zero for silence, and use the span only during the callback.</param>
    /// <remarks>This runs on the ALSA writer thread. Avoid blocking I/O, heavy allocations, and contended locks so the hardware buffer
    /// does not underrun. A thrown exception stops playback and is exposed through <see cref="Failure"/>.</remarks>
    public delegate void RenderCallback(Span<float> output);

    private sealed class PlaybackRun
    {
        public volatile bool Running = true;
        public volatile bool DrainRequested;
    }

    private readonly Func<Span<float>, object?> render;
    private readonly object lifetimeGate = new();
    private byte[]? conversionBuffer;
    private nint handle;
    private Thread? worker;
    private PlaybackRun? currentRun;
    private volatile bool disposed;
    private volatile Exception? failure;
    private long framesWritten;
    private volatile object? queuedEnd;
    private volatile bool drained;

    /// <summary>Opens and configures an ALSA PCM playback device for stereo output.</summary>
    /// <param name="render">The callback supplying interleaved stereo floating-point PCM.</param>
    /// <param name="device">The ALSA PCM device identifier, such as <c>default</c> or <c>plughw:CARD=PCH,DEV=0</c>.</param>
    /// <param name="sampleRate">The preferred sample rate in frames per second. Read <see cref="SampleRate"/> for the negotiated rate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="render"/> or <paramref name="device"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="device"/> is empty or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sampleRate"/> is zero.</exception>
    /// <exception cref="PlatformNotSupportedException">The current platform is not little-endian Linux.</exception>
    /// <exception cref="DllNotFoundException">The native ALSA library (<c>libasound.so.2</c>) is missing.</exception>
    /// <exception cref="IOException">The ALSA device could not be opened or configured.</exception>
    public AlsaOutput(RenderCallback render, string device = "default", uint sampleRate = 48000)
        : this(Adapt(render), device, sampleRate)
    {
    }

    private static Func<Span<float>, object?> Adapt(RenderCallback render)
    {
        ArgumentNullException.ThrowIfNull(render);
        return output =>
        {
            render(output);
            return null;
        };
    }

    internal static AlsaOutput OpenPlayback(Func<Span<float>, object?> render, string device, uint sampleRate = 48000) =>
        new(render, device, sampleRate);

    private AlsaOutput(Func<Span<float>, object?> render, string device, uint sampleRate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(device);
        ArgumentOutOfRangeException.ThrowIfZero(sampleRate);
        if (!OperatingSystem.IsLinux() || !BitConverter.IsLittleEndian)
            throw new PlatformNotSupportedException("ManagedAlsa requires little-endian Linux.");
        if (AlsaRuntime.GetLibraryProblem() is { } libraryProblem)
            throw libraryProblem;

        this.render = render;
        DeviceName = device;

        handle = AlsaNative.Open(
            device,
            sampleRate,
            (uint)Channels,
            out string? problem,
            out AlsaSampleFormat negotiatedFormat,
            out uint actualRate,
            out uint actualPeriodFrames,
            out uint actualBufferFrames);

        if (handle == 0)
            throw new IOException(problem ?? $"The ALSA device '{device}' could not be opened.");

        SampleFormat = negotiatedFormat;
        SampleRate = actualRate;
        PeriodFrames = actualPeriodFrames;
        BufferFrames = actualBufferFrames;
    }

    /// <summary>Gets the number of interleaved audio channels written to ALSA (stereo: 2).</summary>
    public static int Channels => AudioChannels.Channels;

    /// <summary>Gets the ALSA PCM device identifier opened by this instance.</summary>
    public string DeviceName { get; }

    /// <summary>Gets the negotiated sample rate in frames per second.</summary>
    public uint SampleRate { get; }

    /// <summary>Gets the negotiated hardware period size in frames.</summary>
    public uint PeriodFrames { get; }

    /// <summary>Gets the negotiated hardware ring buffer size in frames.</summary>
    public uint BufferFrames { get; }

    /// <summary>Gets the native PCM sample encoding negotiated with the ALSA device.</summary>
    public AlsaSampleFormat SampleFormat { get; }

    /// <summary>Gets the failure that stopped the writer thread, if any.</summary>
    public Exception? Failure => failure;

    /// <summary>Gets a value indicating whether the ALSA device handle is open and has not faulted.</summary>
    public bool Ready => !disposed && Volatile.Read(ref handle) != 0 && failure is null;

    /// <summary>Gets a value indicating whether the background ALSA writer thread is currently active.</summary>
    public bool IsRunning => currentRun is { Running: true } && Ready;

    /// <summary>Gets the total number of stereo frames written to the ALSA device.</summary>
    public long FramesWritten => Interlocked.Read(ref framesWritten);

    internal object? QueuedEnd => queuedEnd;
    internal bool Drained => drained;

    /// <summary>Prepares the ALSA device and starts the background writer thread.</summary>
    /// <exception cref="ObjectDisposedException">The output has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The output has previously faulted or the ALSA device could not be prepared.</exception>
    public void Start()
    {
        lock (lifetimeGate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (Failure is { } error)
                throw new InvalidOperationException("The ALSA output has failed.", error);
            if (currentRun is { Running: true })
                return;
            if (worker is { IsAlive: true })
                throw new InvalidOperationException("The previous ALSA writer thread has not stopped.");

            drained = false;
            queuedEnd = null;

            int prepareResult = AlsaNative.snd_pcm_prepare(handle);
            if (prepareResult < 0)
            {
                var prepareError = new IOException($"The ALSA device '{DeviceName}' could not be prepared ({AlsaNative.Error(prepareResult)}).");
                SetFailure(prepareError);
                throw new InvalidOperationException("The ALSA output could not start.", prepareError);
            }

            PlaybackRun run = new();
            currentRun = run;
            worker = new Thread(() => Play(run))
            {
                IsBackground = true,
                Name = $"ManagedAlsa ({DeviceName})"
            };
            worker.Start();
        }
    }

    /// <summary>Stops the writer thread immediately and drops any frames still queued in the ALSA buffer.</summary>
    /// <exception cref="TimeoutException">The writer thread did not exit within the stop timeout.</exception>
    public void Stop()
    {
        lock (lifetimeGate)
        {
            if (disposed) return;
            StopCore();
        }
    }

    /// <summary>Finishes writing the current period, waits for ALSA to play all buffered frames, and stops the writer thread.</summary>
    /// <exception cref="ObjectDisposedException">The output has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The output has failed before or during draining.</exception>
    public void Drain()
    {
        Thread? thread;
        lock (lifetimeGate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (Failure is { } error)
                throw new InvalidOperationException("The ALSA output has failed.", error);
            if (currentRun is not { Running: true } run || worker is not { IsAlive: true } activeWorker)
                return;

            run.DrainRequested = true;
            thread = activeWorker;
        }

        thread.Join();
        if (Failure is { } drainError)
            throw new InvalidOperationException("The ALSA output failed while draining.", drainError);
    }

    /// <summary>Stops playback, drops queued audio, and closes the native ALSA device handle.</summary>
    /// <exception cref="TimeoutException">The writer thread did not exit within the stop timeout; the native handle is kept open to avoid use-after-free.</exception>
    public void Dispose()
    {
        lock (lifetimeGate)
        {
            if (disposed && Volatile.Read(ref handle) == 0) return;
            disposed = true;
            StopCore();
            nint native = Interlocked.Exchange(ref handle, 0);
            if (native != 0)
            {
                _ = AlsaNative.snd_pcm_close(native);
            }
        }
    }

    private void StopCore()
    {
        PlaybackRun? run = currentRun;
        Thread? thread = worker;
        if (run is not null)
        {
            run.Running = false;
        }

        nint current = Volatile.Read(ref handle);
        if (thread is { IsAlive: true })
        {
            if (!thread.Join(TimeSpan.FromMilliseconds(50)))
            {
                if (current != 0) _ = AlsaNative.snd_pcm_drop(current);
                if (!thread.Join(TimeSpan.FromSeconds(2)))
                    throw new TimeoutException("The ALSA writer did not stop; the device remains open.");
            }
        }

        if (current != 0 && (run is not null || drained))
        {
            _ = AlsaNative.snd_pcm_drop(current);
        }

        currentRun = null;
        worker = null;
        drained = false;
        queuedEnd = null;
    }

    private void SetFailure(Exception error) => Interlocked.CompareExchange(ref failure, error, null);

    private void Play(PlaybackRun run)
    {
        float[] block = new float[(int)PeriodFrames * Channels];
        try
        {
            while (run.Running && failure is null)
            {
                object? end;
                try
                {
                    end = render(block);
                }
                catch (Exception exception)
                {
                    SetFailure(exception);
                    return;
                }

                if (!run.Running) return;
                WritePeriod(block, run);
                if (!run.Running || failure is not null) return;

                if (end is not null || run.DrainRequested)
                {
                    nint current = Volatile.Read(ref handle);
                    if (current == 0 || !run.Running) return;
                    int drainResult = AlsaNative.snd_pcm_drain(current);
                    if (!run.Running) return;
                    if (drainResult < 0)
                    {
                        SetFailure(new IOException($"The ALSA device '{DeviceName}' could not drain ({AlsaNative.Error(drainResult)})."));
                        return;
                    }
                    if (end is not null) queuedEnd = end;
                    drained = true;
                    return;
                }
            }
        }
        catch (Exception exception)
        {
            if (run.Running)
            {
                SetFailure(exception);
            }
        }
        finally
        {
            run.Running = false;
        }
    }

    private unsafe void WritePeriod(ReadOnlySpan<float> samples, PlaybackRun run)
    {
        int frames = samples.Length / Channels;
        if (frames <= 0) return;

        if (SampleFormat == AlsaSampleFormat.Float32LittleEndian && AllFinite(samples))
        {
            fixed (float* ptr = samples)
            {
                WriteFrames((nint)ptr, frames, sizeof(float) * Channels, run);
            }
            return;
        }

        int bytesPerSample = PcmSampleConverter.BytesPerSample(SampleFormat);
        int totalBytes = frames * Channels * bytesPerSample;
        if (conversionBuffer is null || conversionBuffer.Length < totalBytes)
        {
            conversionBuffer = new byte[totalBytes];
        }

        PcmSampleConverter.Convert(samples[..(frames * Channels)], SampleFormat, conversionBuffer);
        fixed (byte* ptr = conversionBuffer)
        {
            WriteFrames((nint)ptr, frames, bytesPerSample * Channels, run);
        }
    }

    private static bool AllFinite(ReadOnlySpan<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            if (!float.IsFinite(samples[i])) return false;
        }
        return true;
    }

    private void WriteFrames(nint buffer, int frames, int frameBytes, PlaybackRun run)
    {
        int written = 0;
        while (written < frames && run.Running)
        {
            nint current = Volatile.Read(ref handle);
            if (current == 0) return;

            nint result = AlsaNative.snd_pcm_writei(current, buffer + (written * frameBytes), (nuint)(frames - written));
            if (result < 0)
            {
                if (!run.Running) return;
                if (result == -AlsaNative.ErrorAgain)
                {
                    _ = AlsaNative.snd_pcm_wait(current, 100);
                    continue;
                }

                int recovered = AlsaNative.snd_pcm_recover(current, (int)result, 1);
                if (recovered < 0)
                {
                    if (!run.Running) return;
                    throw new IOException($"The ALSA device '{DeviceName}' failed while writing audio ({AlsaNative.Error((int)result)}).");
                }
                continue;
            }

            if (result == 0)
            {
                _ = AlsaNative.snd_pcm_wait(current, 100);
                continue;
            }

            written += (int)result;
            Interlocked.Add(ref framesWritten, result);
        }
    }
}
