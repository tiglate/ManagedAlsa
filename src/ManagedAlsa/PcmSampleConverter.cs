using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace ManagedAlsa;

/// <summary>
/// Converts normalized floating-point PCM samples in the range [-1, 1] into little-endian ALSA hardware sample formats.
/// </summary>
internal static class PcmSampleConverter
{
    private const double MaxSigned24 = 8388607.0;

    public static int BytesPerSample(AlsaSampleFormat format) => format switch
    {
        AlsaSampleFormat.Float32LittleEndian => sizeof(float),
        AlsaSampleFormat.Signed32LittleEndian => sizeof(int),
        AlsaSampleFormat.Signed24In32LittleEndian => sizeof(int),
        AlsaSampleFormat.Signed24PackedLittleEndian => 3,
        AlsaSampleFormat.Signed16LittleEndian => sizeof(short),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported ALSA sample format.")
    };

    public static void Convert(ReadOnlySpan<float> source, AlsaSampleFormat format, Span<byte> destination)
    {
        int bytesPerSample = BytesPerSample(format);
        int requiredBytes = checked(source.Length * bytesPerSample);
        if (destination.Length < requiredBytes)
            throw new ArgumentException("The destination buffer is too small for the converted PCM samples.", nameof(destination));

        switch (format)
        {
            case AlsaSampleFormat.Float32LittleEndian:
                Span<float> floats = MemoryMarshal.Cast<byte, float>(destination[..requiredBytes]);
                for (int i = 0; i < source.Length; i++)
                {
                    float sample = source[i];
                    floats[i] = float.IsFinite(sample) ? sample : 0f;
                }
                break;

            case AlsaSampleFormat.Signed32LittleEndian:
                for (int i = 0; i < source.Length; i++)
                {
                    double clamped = ClampSample(source[i]);
                    int value = (int)Math.Round(clamped * int.MaxValue);
                    BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(i * sizeof(int), sizeof(int)), value);
                }
                break;

            case AlsaSampleFormat.Signed24In32LittleEndian:
                for (int i = 0; i < source.Length; i++)
                {
                    double clamped = ClampSample(source[i]);
                    int value = (int)Math.Round(clamped * MaxSigned24);
                    BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(i * sizeof(int), sizeof(int)), value);
                }
                break;

            case AlsaSampleFormat.Signed24PackedLittleEndian:
                for (int i = 0; i < source.Length; i++)
                {
                    double clamped = ClampSample(source[i]);
                    int value = (int)Math.Round(clamped * MaxSigned24);
                    int offset = i * 3;
                    destination[offset] = (byte)value;
                    destination[offset + 1] = (byte)(value >> 8);
                    destination[offset + 2] = (byte)(value >> 16);
                }
                break;

            case AlsaSampleFormat.Signed16LittleEndian:
                for (int i = 0; i < source.Length; i++)
                {
                    float clamped = (float)ClampSample(source[i]);
                    short value = (short)Math.Round(clamped * short.MaxValue);
                    BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(i * sizeof(short), sizeof(short)), value);
                }
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported ALSA sample format.");
        }
    }

    private static double ClampSample(float sample) =>
        float.IsFinite(sample) ? Math.Clamp((double)sample, -1.0, 1.0) : 0.0;
}
