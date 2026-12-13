using NUnit.Framework;

namespace ManagedAlsa.Tests;

/// <summary>
/// Checks that <see cref="AlsaOutput"/> and <see cref="AlsaPlaybackEngine"/> play audio frames
/// through the live ALSA audio session and handle transport lifecycle transitions accurately.
/// </summary>
[TestFixture]
[Category("Hardware")]
[NonParallelizable]
public sealed class AlsaPlaybackTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static PlaybackTrack ATrack(TimeSpan duration) =>
        new((rate, _) => ValueTask.FromResult<IPcmSource>(new TestTone(rate, duration)), duration);

    // Generates finite, seekable stereo PCM at the negotiated output rate so integration tests need no external audio files.
    private sealed class TestTone(uint sampleRate, TimeSpan duration, Action? beforeFirstRead = null) : IPcmSource
    {
        private readonly long length = (long)(duration.TotalSeconds * sampleRate);
        private long position;
        private Action? firstRead = beforeFirstRead;

        public TaskCompletionSource<long> FirstSeek { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Read(Span<float> destination, int frames)
        {
            Action? beforeRead = firstRead;
            firstRead = null;
            beforeRead?.Invoke();

            int count = (int)Math.Min(frames, length - position);
            for (int i = 0; i < count; i++)
            {
                float sample = 0.05f * (float)Math.Sin(2 * Math.PI * 440 * (position + i) / sampleRate);
                destination[2 * i] = sample;
                destination[(2 * i) + 1] = sample;
            }
            position += count;
            return count;
        }

        public bool Seek(long frame)
        {
            if (frame < 0 || frame > length) return false;
            position = frame;
            FirstSeek.TrySetResult(frame);
            return true;
        }

        public void Dispose() => Disposed.TrySetResult();
    }

    private static void RequireAlsa()
    {
        if (!AlsaRuntime.IsAvailable(out string? problem))
            Assert.Ignore(problem ?? "ALSA is not available on this machine.");
    }

    private static async Task<PlaybackSnapshot> WaitForPlaybackAsync(
        AlsaPlaybackEngine engine, TimeSpan? minimumPosition, TimeSpan timeout)
    {
        var completion = new TaskCompletionSource<PlaybackSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);

        void Observe(object? sender, PlaybackSnapshot snapshot)
        {
            if (snapshot.Status != PlaybackStatus.Playing || snapshot.Position >= minimumPosition)
                completion.TrySetResult(snapshot);
        }

        engine.StateChanged += Observe;
        try
        {
            Observe(engine, engine.Snapshot);
            return await completion.Task.WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            string expected = minimumPosition is { } position ? $"playback to reach {position}" : "playback to end";
            Assert.Fail($"Timed out waiting for {expected}. Last state: {engine.Snapshot}");
            throw;
        }
        finally
        {
            engine.StateChanged -= Observe;
        }
    }

    private static async Task AssertPlaybackAdvancesAsync(AlsaPlaybackEngine engine, TimeSpan from)
    {
        // A positive margin distinguishes real progress from the position published by SeekAsync.
        TimeSpan minimumPosition = from + TimeSpan.FromMilliseconds(50);
        PlaybackSnapshot snapshot = await WaitForPlaybackAsync(engine, minimumPosition, Timeout);
        Assert.That(snapshot.Status, Is.EqualTo(PlaybackStatus.Playing), snapshot.Error);
        Assert.That(snapshot.Position, Is.GreaterThanOrEqualTo(minimumPosition));
    }

    [Test]
    public void The_Output_Connects_And_Sends_Frames_To_The_Default_Device()
    {
        RequireAlsa();

        using var output = new AlsaOutput(buffer =>
        {
            for (int i = 0; i < buffer.Length; i++)
                buffer[i] = 0.02f * MathF.Sin(i * 0.05f);
        });

        Assert.That(output.Ready, Is.True);
        Assert.That(output.SampleRate, Is.GreaterThan(0u));
        Assert.That(output.PeriodFrames, Is.GreaterThan(0u));

        output.Start();
        bool submitted = SpinWait.SpinUntil(
            () => output.FramesWritten > 0 || output.Failure is not null, Timeout);
        output.Stop();

        Assert.That(submitted && output.FramesWritten > 0, Is.True, "the ALSA device took no frames");
        Assert.That(output.Failure, Is.Null);
    }

    [Test]
    public async Task A_Track_ReachesEndedAfterTheOutputDrains()
    {
        RequireAlsa();
        using var engine = new AlsaPlaybackEngine();
        await engine.SetMutedAsync(true);
        await engine.LoadAsync(ATrack(TimeSpan.FromMilliseconds(250)));
        await engine.PlayAsync();

        PlaybackSnapshot snapshot = await WaitForPlaybackAsync(engine, minimumPosition: null, TimeSpan.FromSeconds(15));
        Assert.That(snapshot.Status, Is.EqualTo(PlaybackStatus.Ended), snapshot.Error);
        Assert.That(snapshot.Position, Is.EqualTo(TimeSpan.FromMilliseconds(250)));
    }

    [Test]
    public async Task SeekWhilePlaying_RepeatedlyContinuesFromEachTarget()
    {
        RequireAlsa();
        using var engine = new AlsaPlaybackEngine();
        await engine.SetMutedAsync(true);
        await engine.LoadAsync(ATrack(TimeSpan.FromSeconds(12)));
        await engine.PlayAsync();
        await AssertPlaybackAdvancesAsync(engine, TimeSpan.Zero);

        foreach (int second in new[] { 2, 6, 3, 7, 4 })
        {
            TimeSpan target = TimeSpan.FromSeconds(second);
            await engine.SeekAsync(target);
            await AssertPlaybackAdvancesAsync(engine, target);
        }
    }

    [Test]
    public async Task ForwardSeek_ContinuesPlayingOnFirstAttempt()
    {
        RequireAlsa();
        using var engine = new AlsaPlaybackEngine();
        await engine.SetMutedAsync(true);
        await engine.LoadAsync(ATrack(TimeSpan.FromMinutes(10)));
        await engine.PlayAsync();
        await AssertPlaybackAdvancesAsync(engine, TimeSpan.Zero);

        foreach (int seconds in new[] { 101, 210, 180, 230, 140 })
        {
            TimeSpan target = TimeSpan.FromSeconds(seconds);
            await engine.SeekAsync(target);
            await AssertPlaybackAdvancesAsync(engine, target);
        }
    }

    [Test]
    public async Task SeekWhileOpeningIsAppliedToTheSourceThatArrives()
    {
        RequireAlsa();
        using var engine = new AlsaPlaybackEngine();
        await engine.SetMutedAsync(true);
        var opening = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var supply = new TaskCompletionSource<IPcmSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        await engine.LoadAsync(new PlaybackTrack((rate, _) =>
        {
            opening.SetResult(rate);
            return new ValueTask<IPcmSource>(supply.Task);
        }));

        Task start = engine.PlayAsync();
        uint sampleRate = await opening.Task.WaitAsync(Timeout);
        TimeSpan target = TimeSpan.FromSeconds(10);
        await engine.SeekAsync(target);
        var source = new TestTone(sampleRate, TimeSpan.FromSeconds(20));
        supply.SetResult(source);

        await start.WaitAsync(Timeout);
        Assert.That(await source.FirstSeek.Task.WaitAsync(Timeout), Is.EqualTo(10L * sampleRate));
        await AssertPlaybackAdvancesAsync(engine, target);
    }

    [Test]
    public async Task PauseWhileOpeningDisposesTheSupersededSourceAndPreservesTheSeek()
    {
        RequireAlsa();
        using var engine = new AlsaPlaybackEngine();
        await engine.SetMutedAsync(true);
        var opening = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var supply = new TaskCompletionSource<IPcmSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reopened = new TaskCompletionSource<TestTone>(TaskCreationOptions.RunContinuationsAsynchronously);
        TimeSpan duration = TimeSpan.FromSeconds(20);
        await engine.LoadAsync(new PlaybackTrack((rate, _) =>
        {
            if (opening.TrySetResult(rate)) return new ValueTask<IPcmSource>(supply.Task);
            var replacement = new TestTone(rate, duration);
            reopened.SetResult(replacement);
            return ValueTask.FromResult<IPcmSource>(replacement);
        }, duration));

        Task start = engine.PlayAsync();
        uint sampleRate = await opening.Task.WaitAsync(Timeout);
        TimeSpan target = TimeSpan.FromSeconds(10);
        await engine.SeekAsync(target);
        await engine.PauseAsync();

        var superseded = new TestTone(sampleRate, duration);
        supply.SetResult(superseded);
        await start.WaitAsync(Timeout);
        await superseded.Disposed.Task.WaitAsync(Timeout);
        Assert.That(engine.Snapshot.Status, Is.EqualTo(PlaybackStatus.Paused));
        Assert.That(engine.Snapshot.Position, Is.EqualTo(target));

        await engine.PlayAsync().WaitAsync(Timeout);
        TestTone source = await reopened.Task.WaitAsync(Timeout);
        Assert.That(await source.FirstSeek.Task.WaitAsync(Timeout), Is.EqualTo(10L * sampleRate));
        await AssertPlaybackAdvancesAsync(engine, target);
    }

    [Test]
    public async Task SeekAndSpeedChangeDuringPrebufferingApplyBeforeTheTrackPlays()
    {
        RequireAlsa();
        using var engine = new AlsaPlaybackEngine();
        await engine.SetMutedAsync(true);
        using var releaseRead = new ManualResetEventSlim();
        var reading = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        TestTone? source = null;
        await engine.LoadAsync(new PlaybackTrack((rate, _) => ValueTask.FromResult<IPcmSource>(
            source = new TestTone(rate, TimeSpan.FromSeconds(20), () =>
            {
                reading.SetResult(rate);
                if (!releaseRead.Wait(Timeout)) throw new TimeoutException("The test did not release the PCM producer.");
            }))));

        Task start = engine.PlayAsync();
        uint sampleRate = await reading.Task.WaitAsync(Timeout);
        TimeSpan target = TimeSpan.FromSeconds(5.39);
        await engine.SeekAsync(target);
        await engine.SetRateAsync(2);
        releaseRead.Set();

        await start.WaitAsync(Timeout);
        Assert.That(await source!.FirstSeek.Task.WaitAsync(Timeout), Is.EqualTo(DecodePipeline.FrameAt(target, sampleRate)));
        Assert.That(engine.Rate, Is.EqualTo(2));
        await AssertPlaybackAdvancesAsync(engine, target);
    }

    [Test]
    public async Task CanceledOpeningDisposesTheSourceAndPreservesTheNextStartPosition()
    {
        RequireAlsa();
        using var engine = new AlsaPlaybackEngine();
        await engine.SetMutedAsync(true);
        using var cancellation = new CancellationTokenSource();
        var opening = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var supply = new TaskCompletionSource<IPcmSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reopened = new TaskCompletionSource<TestTone>(TaskCreationOptions.RunContinuationsAsynchronously);
        TimeSpan duration = TimeSpan.FromSeconds(20);
        await engine.LoadAsync(new PlaybackTrack((rate, _) =>
        {
            if (opening.TrySetResult(rate)) return new ValueTask<IPcmSource>(supply.Task);
            var replacement = new TestTone(rate, duration);
            reopened.SetResult(replacement);
            return ValueTask.FromResult<IPcmSource>(replacement);
        }, duration));

        TimeSpan target = TimeSpan.FromSeconds(10);
        await engine.SeekAsync(target);
        Task start = engine.PlayAsync(cancellation.Token);
        uint sampleRate = await opening.Task.WaitAsync(Timeout);
        cancellation.Cancel();
        var canceledSource = new TestTone(sampleRate, duration);
        supply.SetResult(canceledSource);

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await start.WaitAsync(Timeout));
        await canceledSource.Disposed.Task.WaitAsync(Timeout);
        Assert.That(engine.Snapshot.Status, Is.EqualTo(PlaybackStatus.Stopped));
        Assert.That(engine.Snapshot.Position, Is.EqualTo(target));

        await engine.PlayAsync().WaitAsync(Timeout);
        TestTone source = await reopened.Task.WaitAsync(Timeout);
        Assert.That(await source.FirstSeek.Task.WaitAsync(Timeout), Is.EqualTo(10L * sampleRate));
        await AssertPlaybackAdvancesAsync(engine, target);
    }

    [Test]
    public async Task ATrackCanDrainAgainAfterSeekingNearItsEnd()
    {
        RequireAlsa();
        using var engine = new AlsaPlaybackEngine();
        TimeSpan duration = TimeSpan.FromSeconds(2);
        await engine.SetMutedAsync(true);
        await engine.LoadAsync(ATrack(duration));
        await engine.PlayAsync();

        await engine.SeekAsync(TimeSpan.FromSeconds(1.85));
        await engine.SeekAsync(TimeSpan.FromSeconds(1));
        await engine.SetRateAsync(1.5);
        PlaybackSnapshot final = await WaitForPlaybackAsync(engine, null, Timeout);
        Assert.That(final.Status, Is.EqualTo(PlaybackStatus.Ended), final.Error);
        Assert.That(final.Position, Is.EqualTo(duration));
    }

    [Test]
    public async Task A_Pcm_Track_Plays_Pauses_Seeks_And_Resumes_Through_Alsa()
    {
        RequireAlsa();
        using var engine = new AlsaPlaybackEngine();
        PlaybackTrack track = ATrack(TimeSpan.FromSeconds(4));
        engine.SetSpectrumEnabled(true);

        await engine.LoadAsync(track);
        await engine.SetVolumeAsync(0.5);
        await engine.SetBalanceAsync(0.25);
        await engine.SetEqualizerAsync(EqualizerSettings.Flat with { IsEnabled = true, Preamp = 1 });
        await engine.PlayAsync();

        await AssertPlaybackAdvancesAsync(engine, TimeSpan.Zero);
        Assert.That(engine.Snapshot.Error, Is.Null);

        float[] spectrum = new float[16];
        Assert.That(SpinWait.SpinUntil(() => engine.TryReadSpectrum(spectrum), Timeout), Is.True);
        Assert.That(spectrum.Max(), Is.GreaterThan(0f));

        await engine.PauseAsync();
        Assert.That(engine.Snapshot.Status, Is.EqualTo(PlaybackStatus.Paused));

        await engine.SeekAsync(TimeSpan.FromMilliseconds(50));
        Assert.That(engine.Snapshot.Position, Is.EqualTo(TimeSpan.FromMilliseconds(50)));

        await engine.PlayAsync();
        Assert.That(engine.Snapshot.Status, Is.EqualTo(PlaybackStatus.Playing));

        await engine.SetMutedAsync(true);
        await engine.SetMutedAsync(false);
        await engine.SetRateAsync(1.25);

        await engine.StopAsync();
        Assert.That(engine.Snapshot.Status, Is.EqualTo(PlaybackStatus.Stopped));
    }

    [Test]
    public async Task SourceFailureTransitionsEngineToFaultedAndAllowsRecovery()
    {
        RequireAlsa();
        using var engine = new AlsaPlaybackEngine();
        await engine.SetMutedAsync(true);
        int attempt = 0;
        await engine.LoadAsync(new PlaybackTrack((rate, _) =>
        {
            if (Interlocked.Increment(ref attempt) == 1)
                throw new InvalidDataException("corrupt header");
            return ValueTask.FromResult<IPcmSource>(new TestTone(rate, TimeSpan.FromSeconds(3)));
        }, TimeSpan.FromSeconds(3)));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await engine.PlayAsync());
        Assert.That(engine.Snapshot.Status, Is.EqualTo(PlaybackStatus.Faulted));
        Assert.That(engine.Snapshot.Error, Does.Contain("corrupt header"));

        await engine.PlayAsync();
        await AssertPlaybackAdvancesAsync(engine, TimeSpan.Zero);
        await engine.StopAsync();
    }
}
