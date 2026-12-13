using NUnit.Framework;

namespace ManagedAlsa.Tests;

/// <summary>
/// Checks <see cref="AlsaOutput"/> argument validation, error handling, and lifecycle using ALSA's
/// software <c>null</c> PCM device so no physical audio hardware is required.
/// </summary>
[TestFixture]
public sealed class AlsaOutputTests
{
    private static void RequireAlsaNullDevice()
    {
        if (!OperatingSystem.IsLinux() || !BitConverter.IsLittleEndian)
            Assert.Ignore("ALSA only runs on little-endian Linux.");
        if (!AlsaRuntime.IsAvailable("null", out string? problem))
            Assert.Ignore(problem ?? "The ALSA null device is not available.");
    }

    [Test]
    public void ConstructorValidatesArguments()
    {
        Assert.Throws<ArgumentNullException>(() => _ = new AlsaOutput(null!));
        Assert.Throws<ArgumentNullException>(() => _ = new AlsaOutput(_ => { }, null!));
        Assert.Throws<ArgumentException>(() => _ = new AlsaOutput(_ => { }, ""));
        Assert.Throws<ArgumentException>(() => _ = new AlsaOutput(_ => { }, "   "));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new AlsaOutput(_ => { }, "default", 0));
    }

    [Test]
    public void A_Device_That_Does_Not_Exist_Cannot_Be_Opened()
    {
        if (!OperatingSystem.IsLinux() || AlsaRuntime.GetLibraryProblem() is not null)
            Assert.Ignore("This check requires libasound.so.2 on Linux.");

        IOException? failure = Assert.Throws<IOException>(() =>
        {
            using var output = new AlsaOutput(_ => { }, "managedalsa-no-such-device");
        });
        Assert.That(failure!.Message, Does.Contain("managedalsa-no-such-device"));
    }

    [Test]
    public void Drain_CompletesAfterRenderedFramesAreWrittenAndAllowsRestart()
    {
        RequireAlsaNullDevice();

        using var output = new AlsaOutput(samples => samples.Fill(0.25f), "null");
        Assert.That(output.DeviceName, Is.EqualTo("null"));
        Assert.That(output.SampleRate, Is.GreaterThan(0u));
        Assert.That(output.PeriodFrames, Is.GreaterThan(0u));
        Assert.That(output.BufferFrames, Is.GreaterThanOrEqualTo(output.PeriodFrames));
        Assert.That(AlsaOutput.Channels, Is.EqualTo(2));
        Assert.That(output.Ready, Is.True);

        output.Start();
        output.Drain();
        long firstPassFrames = output.FramesWritten;
        Assert.That(firstPassFrames, Is.GreaterThan(0));
        Assert.That(output.IsRunning, Is.False);
        Assert.That(output.Failure, Is.Null);

        output.Start();
        output.Drain();
        Assert.That(output.FramesWritten, Is.GreaterThan(firstPassFrames));
        Assert.That(output.Failure, Is.Null);
    }

    [Test]
    public void RenderFailure_IsCapturedWithoutEscapingTheWriterThread()
    {
        RequireAlsaNullDevice();

        int callbacks = 0;
        using var output = new AlsaOutput(_ =>
        {
            Interlocked.Increment(ref callbacks);
            throw new InvalidOperationException("render failed");
        }, "null");

        output.Start();
        Assert.That(SpinWait.SpinUntil(() => output.Failure is not null, TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(output.Failure!.Message, Is.EqualTo("render failed"));
        Assert.That(output.Ready, Is.False);
        Assert.That(output.IsRunning, Is.False);
        Assert.That(() => output.Start(), Throws.InvalidOperationException.With.InnerException.SameAs(output.Failure));
        Assert.That(() => output.Drain(), Throws.InvalidOperationException.With.InnerException.SameAs(output.Failure));
        output.Stop();
        Assert.That(callbacks, Is.EqualTo(1));
        Assert.That(output.FramesWritten, Is.Zero);
    }

    [Test]
    public void NonFiniteSamplesAreSanitizedAndWrittenWithoutFaulting()
    {
        RequireAlsaNullDevice();

        using var output = new AlsaOutput(samples =>
        {
            samples.Fill(float.NaN);
            if (samples.Length > 1)
            {
                samples[0] = float.PositiveInfinity;
                samples[1] = float.NegativeInfinity;
            }
        }, "null");

        output.Start();
        output.Drain();
        Assert.That(output.FramesWritten, Is.GreaterThan(0));
        Assert.That(output.Failure, Is.Null);
    }

    [Test]
    public void Disposed_Output_Rejects_Start_And_Drain_And_Double_Dispose_Is_Harmless()
    {
        RequireAlsaNullDevice();

        var output = new AlsaOutput(_ => { }, "null");
        output.Dispose();
        Assert.That(output.Ready, Is.False);
        Assert.DoesNotThrow(output.Dispose);
        Assert.DoesNotThrow(output.Stop);
        Assert.Throws<ObjectDisposedException>(output.Start);
        Assert.Throws<ObjectDisposedException>(output.Drain);
    }
}
