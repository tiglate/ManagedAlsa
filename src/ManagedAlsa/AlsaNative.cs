using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ManagedAlsa;

/// <summary>
/// Bindings to the system ALSA library (<c>libasound.so.2</c>) used for device discovery and PCM playback.
/// </summary>
internal static partial class AlsaNative
{
    public const string Library = "libasound.so.2";

    /// <summary>Playback stream direction (<c>SND_PCM_STREAM_PLAYBACK</c>).</summary>
    public const int StreamPlayback = 0;

    /// <summary>Interleaved read/write access (<c>SND_PCM_ACCESS_RW_INTERLEAVED</c>).</summary>
    public const int AccessInterleaved = 3;

    /// <summary>Signed 16-bit little-endian samples (<c>SND_PCM_FORMAT_S16_LE</c>).</summary>
    public const int FormatS16Le = 2;

    /// <summary>Signed 24-bit little-endian samples in the low three bytes of a 32-bit word (<c>SND_PCM_FORMAT_S24_LE</c>).</summary>
    public const int FormatS24Le = 6;

    /// <summary>Signed 32-bit little-endian samples (<c>SND_PCM_FORMAT_S32_LE</c>).</summary>
    public const int FormatS32Le = 10;

    /// <summary>32-bit IEEE floating-point little-endian samples (<c>SND_PCM_FORMAT_FLOAT_LE</c>).</summary>
    public const int FormatFloatLe = 14;

    /// <summary>Packed 3-byte signed 24-bit little-endian samples (<c>SND_PCM_FORMAT_S24_3LE</c>).</summary>
    public const int FormatS24_3Le = 32;

    /// <summary>POSIX <c>EAGAIN</c> error code on Linux.</summary>
    public const int ErrorAgain = 11;

    private static readonly (int NativeFormat, AlsaSampleFormat SampleFormat)[] PreferredFormats =
    [
        (FormatFloatLe, AlsaSampleFormat.Float32LittleEndian),
        (FormatS32Le, AlsaSampleFormat.Signed32LittleEndian),
        (FormatS24Le, AlsaSampleFormat.Signed24In32LittleEndian),
        (FormatS24_3Le, AlsaSampleFormat.Signed24PackedLittleEndian),
        (FormatS16Le, AlsaSampleFormat.Signed16LittleEndian)
    ];

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int snd_pcm_open(out nint handle, string name, int stream, int flags);

    [LibraryImport(Library)]
    public static partial int snd_pcm_close(nint handle);

    [LibraryImport(Library)]
    public static partial int snd_pcm_prepare(nint handle);

    [LibraryImport(Library)]
    public static partial int snd_pcm_drop(nint handle);

    [LibraryImport(Library)]
    public static partial int snd_pcm_drain(nint handle);

    [LibraryImport(Library)]
    public static partial nint snd_pcm_writei(nint handle, nint buffer, nuint size);

    [LibraryImport(Library)]
    public static partial int snd_pcm_wait(nint handle, int timeout);

    [LibraryImport(Library)]
    public static partial int snd_pcm_recover(nint handle, int error, int silent);

    [LibraryImport(Library)]
    public static partial int snd_pcm_hw_params_malloc(out nint parameters);

    [LibraryImport(Library)]
    public static partial void snd_pcm_hw_params_free(nint parameters);

    [LibraryImport(Library)]
    public static partial int snd_pcm_hw_params_any(nint handle, nint parameters);

    [LibraryImport(Library)]
    public static partial int snd_pcm_hw_params_set_access(nint handle, nint parameters, int access);

    [LibraryImport(Library)]
    public static partial int snd_pcm_hw_params_set_format(nint handle, nint parameters, int format);

    [LibraryImport(Library)]
    public static partial int snd_pcm_hw_params_test_format(nint handle, nint parameters, int format);

    [LibraryImport(Library)]
    public static partial int snd_pcm_hw_params_set_channels(nint handle, nint parameters, uint channels);

    [LibraryImport(Library)]
    public static partial int snd_pcm_hw_params_set_rate_near(nint handle, nint parameters, ref uint rate, ref int direction);

    [LibraryImport(Library)]
    public static partial int snd_pcm_hw_params_set_period_size_near(nint handle, nint parameters, ref nuint period, ref int direction);

    [LibraryImport(Library)]
    public static partial int snd_pcm_hw_params_set_buffer_size_near(nint handle, nint parameters, ref nuint bufferSize);

    [LibraryImport(Library)]
    public static partial int snd_pcm_hw_params_get_period_size(nint parameters, out nuint period, out int direction);

    [LibraryImport(Library)]
    public static partial int snd_pcm_hw_params_get_buffer_size(nint parameters, out nuint bufferSize);

    [LibraryImport(Library)]
    public static partial int snd_pcm_hw_params(nint handle, nint parameters);

    [LibraryImport(Library)]
    public static partial int snd_pcm_sw_params_malloc(out nint parameters);

    [LibraryImport(Library)]
    public static partial void snd_pcm_sw_params_free(nint parameters);

    [LibraryImport(Library)]
    public static partial int snd_pcm_sw_params_current(nint handle, nint parameters);

    [LibraryImport(Library)]
    public static partial int snd_pcm_sw_params_set_avail_min(nint handle, nint parameters, nuint frames);

    [LibraryImport(Library)]
    public static partial int snd_pcm_sw_params_set_start_threshold(nint handle, nint parameters, nuint frames);

    [LibraryImport(Library)]
    public static partial int snd_pcm_sw_params(nint handle, nint parameters);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int snd_device_name_hint(int card, string iface, out nint hints);

    [LibraryImport(Library)]
    public static partial int snd_device_name_free_hint(nint hints);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint snd_device_name_get_hint(nint hint, string id);

    [LibraryImport(Library)]
    private static partial int snd_lib_error_set_handler(nint handler);

    [LibraryImport(Library)]
    private static partial nint snd_strerror(int code);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void QuietHandler(nint file, int line, nint function, int error, nint format)
    {
    }

    private static int errorsSilenced;

    /// <summary>Suppresses libasound's default stderr error printer once per process.</summary>
    public static void SilenceErrors()
    {
        if (Interlocked.Exchange(ref errorsSilenced, 1) != 0) return;
        unsafe
        {
            _ = snd_lib_error_set_handler((nint)(delegate* unmanaged[Cdecl]<nint, int, nint, int, nint, void>)&QuietHandler);
        }
    }

    /// <summary>Formats a libasound status or negative errno value as human-readable text.</summary>
    public static string Error(int code) =>
        code >= 0 ? "no error" : Marshal.PtrToStringUTF8(snd_strerror(code)) ?? $"error {code}";

    /// <summary>Enumerates playback-capable PCM device hints configured on the current Linux host.</summary>
    public static unsafe IReadOnlyList<AlsaDevice> GetPlaybackDevices()
    {
        SilenceErrors();
        if (snd_device_name_hint(-1, "pcm", out nint hintsPtr) < 0 || hintsPtr == 0)
            return [];

        try
        {
            List<AlsaDevice> devices = [];
            nint* cursor = (nint*)hintsPtr;
            while (*cursor != 0)
            {
                nint hint = *cursor++;
                string? ioDirection = ReadHintString(hint, "IOID");
                if (string.Equals(ioDirection, "Input", StringComparison.OrdinalIgnoreCase))
                    continue;

                string? name = ReadHintString(hint, "NAME");
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                string? description = ReadHintString(hint, "DESC");
                devices.Add(new AlsaDevice(name, description));
            }
            return devices.AsReadOnly();
        }
        finally
        {
            _ = snd_device_name_free_hint(hintsPtr);
        }
    }

    private static unsafe string? ReadHintString(nint hint, string id)
    {
        nint value = snd_device_name_get_hint(hint, id);
        if (value == 0) return null;
        try
        {
            return Marshal.PtrToStringUTF8(value);
        }
        finally
        {
            NativeMemory.Free((void*)value);
        }
    }

    /// <summary>Opens an ALSA PCM playback device and negotiates stereo format, rate, period, and buffer parameters.</summary>
    public static nint Open(
        string device,
        uint requestedRate,
        uint channels,
        out string? problem,
        out AlsaSampleFormat sampleFormat,
        out uint actualRate,
        out uint actualPeriodFrames,
        out uint actualBufferFrames)
    {
        problem = null;
        actualRate = requestedRate;
        actualPeriodFrames = 0;
        actualBufferFrames = 0;
        sampleFormat = AlsaSampleFormat.Float32LittleEndian;
        SilenceErrors();

        int openResult = snd_pcm_open(out nint handle, device, StreamPlayback, 0);
        if (openResult < 0 || handle == 0)
        {
            problem = $"The ALSA device '{device}' could not be opened ({Error(openResult)}).";
            return 0;
        }

        bool succeeded = false;
        try
        {
            int allocResult = snd_pcm_hw_params_malloc(out nint hwParams);
            if (allocResult < 0 || hwParams == 0)
            {
                problem = $"The ALSA hardware parameter block could not be allocated ({Error(allocResult)}).";
                return 0;
            }

            nuint period;
            nuint bufferSize;
            try
            {
                int anyResult = snd_pcm_hw_params_any(handle, hwParams);
                if (anyResult < 0)
                {
                    problem = $"The ALSA device '{device}' could not report hardware capabilities ({Error(anyResult)}).";
                    return 0;
                }

                int accessResult = snd_pcm_hw_params_set_access(handle, hwParams, AccessInterleaved);
                if (accessResult < 0)
                {
                    problem = $"The ALSA device '{device}' does not support interleaved PCM access ({Error(accessResult)}).";
                    return 0;
                }

                int channelResult = snd_pcm_hw_params_set_channels(handle, hwParams, channels);
                if (channelResult < 0)
                {
                    problem = $"The ALSA device '{device}' does not accept {channels} channels ({Error(channelResult)}).";
                    return 0;
                }

                int chosenNativeFormat = -1;
                foreach ((int nativeCandidate, AlsaSampleFormat managedCandidate) in PreferredFormats)
                {
                    if (snd_pcm_hw_params_test_format(handle, hwParams, nativeCandidate) == 0)
                    {
                        chosenNativeFormat = nativeCandidate;
                        sampleFormat = managedCandidate;
                        break;
                    }
                }

                if (chosenNativeFormat < 0)
                {
                    problem = $"The ALSA device '{device}' does not support floating-point, 32-bit, 24-bit, or 16-bit little-endian PCM.";
                    return 0;
                }

                int formatResult = snd_pcm_hw_params_set_format(handle, hwParams, chosenNativeFormat);
                if (formatResult < 0)
                {
                    problem = $"The ALSA device '{device}' rejected sample format {sampleFormat} ({Error(formatResult)}).";
                    return 0;
                }

                uint wantedRate = requestedRate;
                int direction = 0;
                int rateResult = snd_pcm_hw_params_set_rate_near(handle, hwParams, ref wantedRate, ref direction);
                if (rateResult < 0 || wantedRate == 0)
                {
                    problem = $"The ALSA device '{device}' rejected sample rate {requestedRate} Hz ({Error(rateResult)}).";
                    return 0;
                }
                actualRate = wantedRate;

                // Target roughly a 20 ms period for responsive transport control without excessive wakeups.
                period = Math.Max(64u, actualRate / 50u);
                direction = 0;
                int periodResult = snd_pcm_hw_params_set_period_size_near(handle, hwParams, ref period, ref direction);
                if (periodResult < 0 || period == 0)
                {
                    problem = $"The ALSA device '{device}' rejected the period size ({Error(periodResult)}).";
                    return 0;
                }

                bufferSize = period * 4;
                _ = snd_pcm_hw_params_set_buffer_size_near(handle, hwParams, ref bufferSize);

                int commitResult = snd_pcm_hw_params(handle, hwParams);
                if (commitResult < 0)
                {
                    problem = $"The ALSA device '{device}' rejected the hardware configuration ({Error(commitResult)}).";
                    return 0;
                }

                if (snd_pcm_hw_params_get_period_size(hwParams, out nuint committedPeriod, out _) >= 0 && committedPeriod > 0)
                {
                    period = committedPeriod;
                }
                if (snd_pcm_hw_params_get_buffer_size(hwParams, out nuint committedBuffer) >= 0 && committedBuffer > 0)
                {
                    bufferSize = committedBuffer;
                }

                if (period > (nuint)(int.MaxValue / (int)Math.Max(1u, channels)))
                {
                    problem = $"The ALSA device '{device}' negotiated an unsupported period size ({period} frames).";
                    return 0;
                }

                actualPeriodFrames = (uint)period;
                actualBufferFrames = (uint)Math.Min(Math.Max(bufferSize, period), uint.MaxValue);
            }
            finally
            {
                snd_pcm_hw_params_free(hwParams);
            }

            if (snd_pcm_sw_params_malloc(out nint swParams) >= 0 && swParams != 0)
            {
                try
                {
                    if (snd_pcm_sw_params_current(handle, swParams) >= 0)
                    {
                        nuint startThreshold = Math.Max((nuint)1, Math.Min(period, bufferSize));
                        _ = snd_pcm_sw_params_set_avail_min(handle, swParams, period);
                        _ = snd_pcm_sw_params_set_start_threshold(handle, swParams, startThreshold);
                        _ = snd_pcm_sw_params(handle, swParams);
                    }
                }
                finally
                {
                    snd_pcm_sw_params_free(swParams);
                }
            }

            succeeded = true;
            return handle;
        }
        finally
        {
            if (!succeeded)
            {
                _ = snd_pcm_close(handle);
            }
        }
    }
}
