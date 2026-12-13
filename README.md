# ManagedAlsa

**Play stereo PCM through ALSA from .NET.**

![.NET 10](https://img.shields.io/badge/.NET-10-512bd4?logo=dotnet) ![Linux playback](https://img.shields.io/badge/playback-Linux-FCC624?logo=linux&logoColor=black) [![MIT license](https://img.shields.io/badge/license-MIT-0891b2)](https://github.com/tiglate/ManagedAlsa/blob/main/LICENSE)

[Quick start](https://github.com/tiglate/ManagedAlsa#quick-start) · [Playback guide](https://github.com/tiglate/ManagedAlsa/blob/main/docs/playback.md) · [Devices and formats](https://github.com/tiglate/ManagedAlsa/blob/main/docs/devices.md) · [Build and test](https://github.com/tiglate/ManagedAlsa#build-and-test)

ManagedAlsa connects a .NET application to any Advanced Linux Sound Architecture (ALSA) playback device through the system `libasound.so.2` library. It was extracted from the Aibell music player and has no managed runtime package dependencies. Pair it with [libaibell](https://github.com/tiglate/libaibell) to decode audio files, use it alongside [ManagedPipeWire](https://github.com/tiglate/ManagedPipeWire) as a universal Linux audio backend, or feed it samples from your own decoder, generator, or mixer.

| Choose | When you need |
| --- | --- |
| `AlsaOutput` | A direct period callback that writes stereo audio straight to an ALSA PCM device |
| `AlsaPlaybackEngine` | Background PCM buffering, play/pause/seek, pitch-preserving speed control, volume, mute, stereo balance, a ten-band equalizer, and spectrum analysis |
| `AlsaRuntime` | Availability checks for `"default"` or a specific PCM identifier, plus enumeration of configured ALSA playback devices |

Both playback APIs take interleaved stereo `float` samples in left/right order and automatically convert them into the best little-endian format supported by the target device (`FLOAT_LE`, `S32_LE`, `S24_LE`, `S24_3LE`, or `S16_LE`). A frame is one left sample plus one right sample. Sample values normally range from −1 to +1.

## Quick start

Build with the [.NET 10 SDK](https://dotnet.microsoft.com/download). Playback requires little-endian Linux, `libasound.so.2` (`libasound2` / `alsa-lib`), and a usable ALSA playback device (either a sound server plugin such as PipeWire/PulseAudio or a kernel ALSA card).

Install the package in a .NET 10 application.

```bash
dotnet package add ManagedAlsa
```

To build against a local checkout, add a project reference and adjust the path.

```xml
<ItemGroup>
  <ProjectReference Include="../ManagedAlsa/src/ManagedAlsa/ManagedAlsa.csproj" />
</ItemGroup>
```

This console app plays a quiet 440 Hz tone for two seconds through the default ALSA device.

```csharp
using ManagedAlsa;

if (!AlsaRuntime.IsAvailable(out string? problem))
{
    Console.Error.WriteLine(problem);
    return;
}

double phase = 0;
double step = 0;
using var output = new AlsaOutput(buffer =>
{
    for (int i = 0; i < buffer.Length; i += AlsaOutput.Channels)
    {
        float sample = 0.05f * (float)Math.Sin(phase);
        buffer[i] = buffer[i + 1] = sample;
        phase = (phase + step) % (2 * Math.PI);
    }
});

step = 2 * Math.PI * 440 / output.SampleRate;
output.Start();
await Task.Delay(TimeSpan.FromSeconds(2));
output.Stop();

if (output.Failure is { } failure)
    Console.Error.WriteLine(failure.Message);
```

The callback runs on ManagedAlsa's dedicated writer thread once per hardware period (`output.PeriodFrames` stereo frames, typically around 20 ms). Fill the entire span, use zeros for silence, and keep blocking I/O, contended locks, and heavy allocations out of the callback.

## Play decoded audio

Implement [`IPcmSource`](https://github.com/tiglate/ManagedAlsa/blob/main/src/ManagedAlsa/IPcmSource.cs) around a decoder or generator. Give the engine a [`PlaybackTrack`](https://github.com/tiglate/ManagedAlsa/blob/main/src/ManagedAlsa/PlaybackTrack.cs) whose factory opens a fresh source at the negotiated sample rate. The engine takes ownership of that source.

```csharp
using var engine = new AlsaPlaybackEngine(device: "default");

await engine.LoadAsync(new PlaybackTrack(openSource, duration));
await engine.SetVolumeAsync(0.5);
await engine.PlayAsync();

// Later, in response to transport controls:
await engine.PauseAsync();
await engine.SeekAsync(TimeSpan.FromSeconds(10));
await engine.PlayAsync();
```

See the [playback guide](https://github.com/tiglate/ManagedAlsa/blob/main/docs/playback.md) for a complete engine example, the source contract, transport behavior, and troubleshooting.

## Discover playback devices

Use `AlsaRuntime.GetPlaybackDevices()` to inspect PCM playback devices configured on the host (equivalent to `aplay -L`), and pass a chosen `Name` to `AlsaOutput` or `AlsaPlaybackEngine`.

```csharp
foreach (AlsaDevice device in AlsaRuntime.GetPlaybackDevices())
{
    Console.WriteLine($"{device.Name}: {device.Description ?? "(no description)"}");
}
```

See the [devices and formats guide](https://github.com/tiglate/ManagedAlsa/blob/main/docs/devices.md) for advice on choosing between `"default"`, `plughw:`, and direct `hw:` devices, sample format negotiation, and hardware device sharing.

## Build and test

```bash
./make.sh build
./make.sh test
./make.sh test --filter 'TestCategory!=Hardware'
./make.sh format --verify-no-changes
make pack CONFIGURATION=Release
```

The same build, test, format, and pack actions are available in `make.ps1` and `Makefile`. Builds default to Debug. Tests outside the `Hardware` category run without physical audio hardware (using pure managed unit tests and ALSA's built-in `"null"` discard device when `libasound.so.2` is installed, and skipping Linux-only native checks on Windows). The `Hardware` category verifies live playback, draining, seeking, time stretching, equalization, and spectrum analysis against the active Linux ALSA session.

Collect line and branch coverage for the library with the test project's Coverlet collector.

```bash
./make.sh test --collect 'XPlat Code Coverage' --results-directory TestResults/coverage
```

Open the generated `coverage.cobertura.xml` under `TestResults/coverage/`. Run on a Linux machine with a working audio output to include the live hardware playback paths.

## License

ManagedAlsa is [MIT licensed](https://github.com/tiglate/ManagedAlsa/blob/main/LICENSE).
