using NUnit.Framework;

namespace ManagedAlsa.Tests;

/// <summary>
/// Checks the ALSA player's transport and DSP control behaviour. The ALSA device is only opened when
/// playback starts, so these checks run on any machine without sound hardware.
/// </summary>
[TestFixture]
public sealed class AlsaPlaybackEngineTests
{
    private static PlaybackTrack ATrack() =>
        new((_, _) => throw new InvalidOperationException("This test should not open a PCM source."), TimeSpan.FromMinutes(3));

    [Test]
    public void ConstructorValidatesDeviceAndSampleRate()
    {
        Assert.Throws<ArgumentNullException>(() => _ = new AlsaPlaybackEngine(null!));
        Assert.Throws<ArgumentException>(() => _ = new AlsaPlaybackEngine(""));
        Assert.Throws<ArgumentException>(() => _ = new AlsaPlaybackEngine("   "));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new AlsaPlaybackEngine("default", 0));

        using var engine = new AlsaPlaybackEngine("null", 44100);
        Assert.That(engine.DeviceName, Is.EqualTo("null"));
    }

    [Test]
    public void A_New_Engine_Is_Stopped()
    {
        using var engine = new AlsaPlaybackEngine();

        Assert.That(engine.Snapshot.Status, Is.EqualTo(PlaybackStatus.Stopped));
        Assert.That(engine.Snapshot.Track, Is.Null);
        Assert.That(engine.IsSpectrumAvailable, Is.True);
        Assert.That(engine.Balance, Is.Zero);
    }

    [Test]
    public async Task Loading_A_Track_Keeps_It_Stopped()
    {
        using var engine = new AlsaPlaybackEngine();
        PlaybackTrack track = ATrack();

        await engine.LoadAsync(track);

        Assert.That(engine.Snapshot.Track, Is.EqualTo(track));
        Assert.That(engine.Snapshot.Status, Is.EqualTo(PlaybackStatus.Stopped));
    }

    [Test]
    public async Task Playing_Without_A_Track_Is_An_Error()
    {
        using var engine = new AlsaPlaybackEngine();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await engine.PlayAsync());
    }

    [Test]
    public async Task The_Volume_Is_Kept()
    {
        using var engine = new AlsaPlaybackEngine();

        await engine.SetVolumeAsync(0.25);

        Assert.That(engine.Snapshot.Volume, Is.EqualTo(0.25));
    }

    [Test]
    public async Task A_Volume_Outside_The_Range_Is_Brought_Back_Into_It()
    {
        using var engine = new AlsaPlaybackEngine();

        await engine.SetVolumeAsync(2);
        Assert.That(engine.Snapshot.Volume, Is.EqualTo(1));

        await engine.SetVolumeAsync(-1);
        Assert.That(engine.Snapshot.Volume, Is.Zero);
    }

    [Test]
    public async Task A_Volume_That_Is_Not_A_Number_Is_An_Error()
    {
        using var engine = new AlsaPlaybackEngine();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await engine.SetVolumeAsync(double.NaN));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await engine.SetVolumeAsync(double.PositiveInfinity));
    }

    [Test]
    public async Task The_Mute_And_Balance_Are_Kept()
    {
        using var engine = new AlsaPlaybackEngine();

        await engine.SetMutedAsync(true);
        await engine.SetBalanceAsync(-0.5);

        Assert.That(engine.Snapshot.IsMuted, Is.True);
        Assert.That(engine.Balance, Is.EqualTo(-0.5).Within(0.0001));
    }

    [Test]
    public async Task The_Playback_Rate_Is_Kept()
    {
        using var engine = new AlsaPlaybackEngine();

        await engine.SetRateAsync(1.5);

        Assert.That(engine.Rate, Is.EqualTo(1.5));
    }

    [Test]
    public async Task A_Playback_Rate_Outside_The_Range_Is_An_Error()
    {
        using var engine = new AlsaPlaybackEngine();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await engine.SetRateAsync(0.1));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await engine.SetRateAsync(10));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await engine.SetRateAsync(double.NaN));
    }

    [Test]
    public async Task The_Equalizer_Is_Normalized_And_Kept()
    {
        using var engine = new AlsaPlaybackEngine();
        EqualizerSettings settings = EqualizerSettings.Flat with { IsEnabled = true, Preamp = 3 };

        await engine.SetEqualizerAsync(settings);

        Assert.That(engine.Equalizer.IsEnabled, Is.True);
        Assert.That(engine.Equalizer.Preamp, Is.EqualTo(3));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await engine.SetEqualizerAsync(null!));
    }

    [Test]
    public void TryReadSpectrumClearsDestinationWhenDisabledAndValidatesBandLimit()
    {
        using var engine = new AlsaPlaybackEngine();
        float[] bands = [1f, 1f, 1f, 1f];
        Assert.That(engine.TryReadSpectrum(bands), Is.False);
        Assert.That(bands, Is.All.Zero);

        Assert.Throws<ArgumentOutOfRangeException>(() => engine.TryReadSpectrum(new float[513]));
    }

    [Test]
    public async Task Stopping_And_Pausing_Without_Playing_Are_Harmless()
    {
        using var engine = new AlsaPlaybackEngine();

        await Assert.DoesNotThrowAsync(async () => await engine.StopAsync());
        await Assert.DoesNotThrowAsync(async () => await engine.PauseAsync());
        Assert.That(engine.Snapshot.Status, Is.EqualTo(PlaybackStatus.Stopped));
    }

    [Test]
    public async Task Seeking_Without_A_Track_Is_Harmless()
    {
        using var engine = new AlsaPlaybackEngine();

        await Assert.DoesNotThrowAsync(async () => await engine.SeekAsync(TimeSpan.FromSeconds(10)));
    }

    [Test]
    public async Task Seeking_With_A_Loaded_Track_Clamps_And_Updates_The_Position()
    {
        using var engine = new AlsaPlaybackEngine();
        await engine.LoadAsync(ATrack());

        await engine.SeekAsync(TimeSpan.FromSeconds(15));
        Assert.That(engine.Snapshot.Position, Is.EqualTo(TimeSpan.FromSeconds(15)));

        await engine.SeekAsync(TimeSpan.FromSeconds(-5));
        Assert.That(engine.Snapshot.Position, Is.EqualTo(TimeSpan.Zero));

        await engine.SeekAsync(TimeSpan.FromMinutes(10));
        Assert.That(engine.Snapshot.Position, Is.EqualTo(TimeSpan.FromMinutes(3)));
    }

    [Test]
    public async Task The_State_Change_Reaches_The_Listener()
    {
        using var engine = new AlsaPlaybackEngine();
        List<PlaybackSnapshot> seen = [];
        engine.StateChanged += (_, snapshot) => seen.Add(snapshot);

        await engine.LoadAsync(ATrack());

        Assert.That(seen, Is.Not.Empty);
        Assert.That(seen[^1].Status, Is.EqualTo(PlaybackStatus.Stopped));
    }

    [Test]
    public async Task Disposed_Engine_Rejects_Operations_And_Disposing_Twice_Is_Harmless()
    {
        var engine = new AlsaPlaybackEngine();
        engine.Dispose();
        Assert.DoesNotThrow(engine.Dispose);

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await engine.LoadAsync(ATrack()));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await engine.PlayAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await engine.PauseAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await engine.StopAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await engine.SeekAsync(TimeSpan.Zero));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await engine.SetVolumeAsync(0.5));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await engine.SetMutedAsync(true));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await engine.SetRateAsync(1.2));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await engine.SetBalanceAsync(0.2));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await engine.SetEqualizerAsync(EqualizerSettings.Flat));
    }
}
