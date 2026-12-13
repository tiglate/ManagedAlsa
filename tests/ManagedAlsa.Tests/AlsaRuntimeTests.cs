using NUnit.Framework;

namespace ManagedAlsa.Tests;

[TestFixture]
public sealed class AlsaRuntimeTests
{
    [Test]
    public void AlsaDeviceValidatesNameAndNormalizesDescription()
    {
        Assert.Throws<ArgumentNullException>(() => _ = new AlsaDevice(null!));
        Assert.Throws<ArgumentException>(() => _ = new AlsaDevice(""));
        Assert.Throws<ArgumentException>(() => _ = new AlsaDevice("   "));

        AlsaDevice withoutDescription = new("default", "   ");
        Assert.That(withoutDescription.Name, Is.EqualTo("default"));
        Assert.That(withoutDescription.Description, Is.Null);

        AlsaDevice withDescription = new("plughw:CARD=PCH,DEV=0", "  HD Audio Output  ");
        Assert.That(withDescription.Name, Is.EqualTo("plughw:CARD=PCH,DEV=0"));
        Assert.That(withDescription.Description, Is.EqualTo("HD Audio Output"));
    }

    [Test]
    public void PlaybackTrackValidatesFactoryAndDuration()
    {
        Assert.Throws<ArgumentNullException>(() => _ = new PlaybackTrack(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = new PlaybackTrack((_, _) => throw new InvalidOperationException(), TimeSpan.FromSeconds(-1)));

        PlaybackTrack track = new((_, _) => throw new InvalidOperationException(), TimeSpan.FromSeconds(42));
        Assert.That(track.Duration, Is.EqualTo(TimeSpan.FromSeconds(42)));
        Assert.That(track.OpenSource, Is.Not.Null);
    }

    [Test]
    public void IsAvailableValidatesDeviceArgument()
    {
        Assert.Throws<ArgumentNullException>(() => AlsaRuntime.IsAvailable(null!, out _));
        Assert.Throws<ArgumentException>(() => AlsaRuntime.IsAvailable("", out _));
        Assert.Throws<ArgumentException>(() => AlsaRuntime.IsAvailable("   ", out _));
    }

    [Test]
    public void IsAvailableRejectsPlatformsWithoutAlsaSupport()
    {
        if (OperatingSystem.IsLinux()) Assert.Ignore("This check requires a non-Linux platform.");
        Assert.That(AlsaRuntime.IsAvailable(out string? problem), Is.False);
        Assert.That(problem, Is.Not.Null.And.Not.Empty);
        Assert.That(AlsaRuntime.GetPlaybackDevices(), Is.Empty);
    }

    [Test]
    public void IsAvailableReportsUnknownDeviceOnLinux()
    {
        if (!OperatingSystem.IsLinux()) Assert.Ignore("ALSA only runs on Linux.");
        Assert.That(AlsaRuntime.IsAvailable("managedalsa-no-such-device", out string? problem), Is.False);
        Assert.That(problem, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public void ErrorMessagesComeFromLibasound()
    {
        if (!OperatingSystem.IsLinux() || AlsaRuntime.GetLibraryProblem() is not null)
            Assert.Ignore("This check requires libasound.so.2 on Linux.");

        Assert.That(AlsaNative.Error(0), Is.EqualTo("no error"));
        Assert.That(AlsaNative.Error(-2), Is.Not.EqualTo("no error").And.Not.Empty);
    }

    [Test]
    public void GetPlaybackDevicesReturnsValidEntriesWhenLibasoundIsPresent()
    {
        if (!OperatingSystem.IsLinux() || AlsaRuntime.GetLibraryProblem() is not null)
            Assert.Ignore("This check requires libasound.so.2 on Linux.");

        IReadOnlyList<AlsaDevice> devices = AlsaRuntime.GetPlaybackDevices();
        foreach (AlsaDevice device in devices)
        {
            Assert.That(device.Name, Is.Not.Null.And.Not.Empty);
        }
    }
}
