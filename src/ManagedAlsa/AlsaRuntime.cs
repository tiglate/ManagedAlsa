using System.Runtime.InteropServices;

namespace ManagedAlsa;

/// <summary>
/// Inspects ALSA availability and enumerates configured PCM playback devices on the current machine.
/// </summary>
public static class AlsaRuntime
{
    private const string DefaultDevice = "default";
    private const uint ProbeSampleRate = 48000;

    /// <summary>Checks whether the platform, native ALSA library, and default playback device can be opened.</summary>
    /// <param name="problem">A description of the first failed check, or <see langword="null"/> on success.</param>
    /// <returns><see langword="true"/> when the default ALSA playback device can be opened and configured.</returns>
    public static bool IsAvailable(out string? problem) => IsAvailable(DefaultDevice, out problem);

    /// <summary>Checks whether the platform, native ALSA library, and specified playback device can be opened.</summary>
    /// <param name="device">The ALSA PCM device identifier to probe, such as <c>default</c> or <c>plughw:CARD=PCH,DEV=0</c>.</param>
    /// <param name="problem">A description of the first failed check, or <see langword="null"/> on success.</param>
    /// <returns><see langword="true"/> when <paramref name="device"/> can be opened and configured for stereo playback.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="device"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="device"/> is empty or whitespace.</exception>
    public static bool IsAvailable(string device, out string? problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(device);

        if (!OperatingSystem.IsLinux())
        {
            problem = "ALSA is only used on Linux.";
            return false;
        }

        if (!BitConverter.IsLittleEndian)
        {
            problem = "ManagedAlsa requires a little-endian platform.";
            return false;
        }

        if (GetLibraryProblem() is { } libraryProblem)
        {
            problem = libraryProblem.Message;
            return false;
        }

        try
        {
            nint handle = AlsaNative.Open(
                device,
                ProbeSampleRate,
                (uint)AudioChannels.Channels,
                out problem,
                out _,
                out _,
                out _,
                out _);
            if (handle == 0)
            {
                problem ??= $"The ALSA device '{device}' could not be opened.";
                return false;
            }

            _ = AlsaNative.snd_pcm_close(handle);
            problem = null;
            return true;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or IOException or InvalidOperationException)
        {
            problem = $"The ALSA sound library could not be used: {exception.Message}";
            return false;
        }
    }

    /// <summary>Lists the PCM playback devices reported by ALSA device name hints.</summary>
    /// <returns>The discovered playback devices, or an empty list when running outside little-endian Linux or without <c>libasound.so.2</c>.</returns>
    public static IReadOnlyList<AlsaDevice> GetPlaybackDevices()
    {
        if (!OperatingSystem.IsLinux() || !BitConverter.IsLittleEndian || GetLibraryProblem() is not null)
            return [];

        try
        {
            return AlsaNative.GetPlaybackDevices();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }
    }

    internal static Exception? GetLibraryProblem()
    {
        if (!NativeLibrary.TryLoad(AlsaNative.Library, out nint library))
            return new DllNotFoundException($"The ALSA library ({AlsaNative.Library}) could not be loaded.");
        try
        {
            return NativeLibrary.TryGetExport(library, "snd_pcm_open", out _)
                ? null
                : new EntryPointNotFoundException($"The ALSA library ({AlsaNative.Library}) is missing snd_pcm_open.");
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }
}
