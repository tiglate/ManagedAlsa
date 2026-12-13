namespace ManagedAlsa;

/// <summary>The native PCM sample encoding negotiated with an ALSA playback device.</summary>
public enum AlsaSampleFormat
{
    /// <summary>32-bit IEEE floating-point little-endian samples (<c>SND_PCM_FORMAT_FLOAT_LE</c>).</summary>
    Float32LittleEndian,

    /// <summary>Signed 32-bit integer little-endian samples (<c>SND_PCM_FORMAT_S32_LE</c>).</summary>
    Signed32LittleEndian,

    /// <summary>Signed 24-bit integer little-endian samples stored in the low three bytes of a 32-bit word (<c>SND_PCM_FORMAT_S24_LE</c>).</summary>
    Signed24In32LittleEndian,

    /// <summary>Packed 3-byte signed 24-bit integer little-endian samples (<c>SND_PCM_FORMAT_S24_3LE</c>).</summary>
    Signed24PackedLittleEndian,

    /// <summary>Signed 16-bit integer little-endian samples (<c>SND_PCM_FORMAT_S16_LE</c>).</summary>
    Signed16LittleEndian
}

/// <summary>Describes an ALSA PCM playback device discovered through device name hints.</summary>
public sealed record AlsaDevice
{
    /// <summary>Creates an ALSA playback device entry.</summary>
    /// <param name="name">The ALSA PCM device identifier, such as <c>default</c> or <c>plughw:CARD=PCH,DEV=0</c>.</param>
    /// <param name="description">The human-readable description reported by ALSA, or <see langword="null"/> when unavailable.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or whitespace.</exception>
    public AlsaDevice(string name, string? description = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
    }

    /// <summary>Gets the ALSA PCM device identifier accepted by <see cref="AlsaOutput"/> and <see cref="AlsaPlaybackEngine"/>.</summary>
    public string Name { get; }

    /// <summary>Gets the human-readable description reported by ALSA, or <see langword="null"/> when none was supplied.</summary>
    public string? Description { get; }
}
