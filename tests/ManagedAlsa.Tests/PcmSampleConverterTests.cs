using System.Buffers.Binary;
using System.Runtime.InteropServices;
using NUnit.Framework;

namespace ManagedAlsa.Tests;

[TestFixture]
public sealed class PcmSampleConverterTests
{
    [Test]
    public void BytesPerSampleReturnsExpectedWidths()
    {
        Assert.That(PcmSampleConverter.BytesPerSample(AlsaSampleFormat.Float32LittleEndian), Is.EqualTo(4));
        Assert.That(PcmSampleConverter.BytesPerSample(AlsaSampleFormat.Signed32LittleEndian), Is.EqualTo(4));
        Assert.That(PcmSampleConverter.BytesPerSample(AlsaSampleFormat.Signed24In32LittleEndian), Is.EqualTo(4));
        Assert.That(PcmSampleConverter.BytesPerSample(AlsaSampleFormat.Signed24PackedLittleEndian), Is.EqualTo(3));
        Assert.That(PcmSampleConverter.BytesPerSample(AlsaSampleFormat.Signed16LittleEndian), Is.EqualTo(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => PcmSampleConverter.BytesPerSample((AlsaSampleFormat)999));
    }

    [Test]
    public void Float32ConversionPreservesFiniteValuesAndZerosNonFiniteValues()
    {
        float[] input = [-1f, 0.25f, float.NaN, float.PositiveInfinity, float.NegativeInfinity];
        byte[] output = new byte[input.Length * sizeof(float)];
        PcmSampleConverter.Convert(input, AlsaSampleFormat.Float32LittleEndian, output);

        ReadOnlySpan<float> converted = MemoryMarshal.Cast<byte, float>(output);
        Assert.That(converted.ToArray(), Is.EqualTo(new float[] { -1f, 0.25f, 0f, 0f, 0f }));
    }

    [Test]
    public void Signed32ConversionMapsFullScaleWithoutOverflow()
    {
        float[] input = [-1.5f, -1f, 0f, 1f, 1.5f, float.NaN];
        byte[] output = new byte[input.Length * sizeof(int)];
        PcmSampleConverter.Convert(input, AlsaSampleFormat.Signed32LittleEndian, output);

        int[] actual = new int[input.Length];
        for (int i = 0; i < actual.Length; i++)
            actual[i] = BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(i * sizeof(int), sizeof(int)));

        Assert.That(actual, Is.EqualTo(new[] { -int.MaxValue, -int.MaxValue, 0, int.MaxValue, int.MaxValue, 0 }));
    }

    [Test]
    public void Signed24In32ConversionStoresSignExtended24BitRange()
    {
        float[] input = [-1f, 0f, 0.5f, 1f];
        byte[] output = new byte[input.Length * sizeof(int)];
        PcmSampleConverter.Convert(input, AlsaSampleFormat.Signed24In32LittleEndian, output);

        int[] actual = new int[input.Length];
        for (int i = 0; i < actual.Length; i++)
            actual[i] = BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(i * sizeof(int), sizeof(int)));

        Assert.That(actual[0], Is.EqualTo(-8388607));
        Assert.That(actual[1], Is.EqualTo(0));
        Assert.That(actual[2], Is.EqualTo(4194304).Within(1));
        Assert.That(actual[3], Is.EqualTo(8388607));
    }

    [Test]
    public void Signed24PackedConversionWritesThreeLittleEndianBytesPerSample()
    {
        float[] input = [-1f, 0f, 1f];
        byte[] output = new byte[input.Length * 3];
        PcmSampleConverter.Convert(input, AlsaSampleFormat.Signed24PackedLittleEndian, output);

        static int ReadSigned24(ReadOnlySpan<byte> bytes)
        {
            int raw = bytes[0] | (bytes[1] << 8) | (bytes[2] << 16);
            return (raw & 0x800000) != 0 ? raw | unchecked((int)0xFF000000) : raw;
        }

        Assert.That(ReadSigned24(output.AsSpan(0, 3)), Is.EqualTo(-8388607));
        Assert.That(ReadSigned24(output.AsSpan(3, 3)), Is.EqualTo(0));
        Assert.That(ReadSigned24(output.AsSpan(6, 3)), Is.EqualTo(8388607));
    }

    [Test]
    public void Signed16ConversionClampsAndRoundsAccurately()
    {
        float[] input = [-2f, -1f, 0f, 1f, 2f, float.NaN];
        byte[] output = new byte[input.Length * sizeof(short)];
        PcmSampleConverter.Convert(input, AlsaSampleFormat.Signed16LittleEndian, output);

        short[] actual = new short[input.Length];
        for (int i = 0; i < actual.Length; i++)
            actual[i] = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(i * sizeof(short), sizeof(short)));

        Assert.That(actual, Is.EqualTo(new short[] { -32767, -32767, 0, 32767, 32767, 0 }));
    }

    [Test]
    public void ConvertRejectsTooSmallDestinationBufferAndInvalidFormat()
    {
        Assert.Throws<ArgumentException>(() =>
            PcmSampleConverter.Convert([0.1f, 0.2f], AlsaSampleFormat.Signed16LittleEndian, new byte[3]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PcmSampleConverter.Convert([0.1f], (AlsaSampleFormat)999, new byte[8]));
    }
}
