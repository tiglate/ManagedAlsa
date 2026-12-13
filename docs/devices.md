# Devices and formats guide

ALSA identifies playback targets by string names such as `"default"`, `"pipewire"`, `"plughw:CARD=PCH,DEV=0"`, or `"hw:CARD=DAC,DEV=0"`. [ManagedAlsa](../README.md) works with both sound-server virtual devices and direct kernel hardware devices.

## Enumerate and probe devices

Call `AlsaRuntime.GetPlaybackDevices()` to list playback-capable PCM entries reported by ALSA device name hints (`snd_device_name_hint`), excluding capture-only endpoints.

```csharp
using ManagedAlsa;

foreach (AlsaDevice device in AlsaRuntime.GetPlaybackDevices())
{
    bool usable = AlsaRuntime.IsAvailable(device.Name, out string? problem);
    string status = usable ? "available" : $"unavailable ({problem})";
    Console.WriteLine($"{device.Name} [{status}]");
    if (device.Description is not null)
        Console.WriteLine($"  {device.Description.Replace("\n", "\n  ")}");
}
```

> [!TIP]
> Enumerating hints does not open every sound card. Because a listed `hw:` card might currently be busy or require a channel count other than stereo, call `AlsaRuntime.IsAvailable(deviceName, out problem)` when validating a user-selected device in a settings dialog.

## Common ALSA device names

| Device pattern | Behavior | When to choose |
| --- | --- | --- |
| `"default"` | Uses the host's configured default output (PipeWire, PulseAudio, or ALSA `dmix`/`plug`). | Best default for desktop and server applications; supports software mixing across apps. |
| `"sysdefault:CARD=..."` | Card-specific system default with ALSA's standard software conversions/mixing. | Let users pick a specific sound card while keeping software mixing and resampling when configured. |
| `"plughw:CARD=...,DEV=..."` | Opens the kernel device through ALSA's `plug` layer, performing channel, format, and rate conversion in `libasound`. | Reaching a specific hardware card/subdevice without worrying about fixed hardware formats, while bypassing desktop sound servers. |
| `"hw:CARD=...,DEV=..."` | Direct kernel hardware access without `libasound` format or rate conversion. Usually exclusive to one process. | Bit-direct hardware output to a dedicated USB DAC or HDMI receiver capable of stereo playback. |
| `"null"` | Built-in ALSA plugin that discards all written samples immediately without a hardware clock. | Headless CI tests and non-timed output pipeline verification. |

## Hardware sharing and lifecycle

Direct `hw:` and `plughw:` devices often grant exclusive access to the underlying kernel PCM subdevice.

- `AlsaPlaybackEngine` opens the ALSA device lazily on the first `PlayAsync` call.
- `PauseAsync` stops the writer thread and drops pending hardware frames while keeping the device open so `PlayAsync` resumes immediately at the negotiated sample rate.
- `StopAsync`, track completion (`PlaybackStatus.Ended`), playback errors (`PlaybackStatus.Faulted`), and `Dispose` close the native `snd_pcm_t` handle so other applications can use the sound card while your player is idle.
- When using `AlsaOutput` directly, dispose the instance whenever your application enters an extended stopped state if you opened an exclusive `hw:` or `plughw:` device.

## Automatic format and buffer negotiation

When opening a device, ManagedAlsa negotiates stereo (`2` channels) interleaved PCM in descending precision order:

1. `AlsaSampleFormat.Float32LittleEndian` (`SND_PCM_FORMAT_FLOAT_LE`) — 32-bit IEEE float, passed directly without integer quantization.
2. `AlsaSampleFormat.Signed32LittleEndian` (`SND_PCM_FORMAT_S32_LE`) — 32-bit signed integer, common on modern USB DACs and HDMI controllers.
3. `AlsaSampleFormat.Signed24In32LittleEndian` (`SND_PCM_FORMAT_S24_LE`) — 24-bit signed integer in a 32-bit word.
4. `AlsaSampleFormat.Signed24PackedLittleEndian` (`SND_PCM_FORMAT_S24_3LE`) — packed 3-byte 24-bit signed integer, used by many USB Audio Class 1/2 interfaces.
5. `AlsaSampleFormat.Signed16LittleEndian` (`SND_PCM_FORMAT_S16_LE`) — 16-bit signed integer, universally supported by classic sound cards and `plug` devices.

Non-finite floating-point inputs (`NaN`, `+Infinity`, `−Infinity`) are automatically sanitized before reaching the hardware buffer, and out-of-range finite values are clamped to `[−1.0, +1.0]` during integer conversion.

After selecting the sample format, ManagedAlsa requests your preferred sample rate (defaulting to `48000` Hz) via `snd_pcm_hw_params_set_rate_near`, targets an approximately 20 ms hardware period (`max(64, actualRate / 50)` frames) and a four-period (~80 ms) hardware buffer, and exposes the final values committed by ALSA on `AlsaOutput`:

```csharp
using var output = new AlsaOutput(buffer => buffer.Clear(), device: "default", sampleRate: 48000);
Console.WriteLine($"Device: {output.DeviceName}");
Console.WriteLine($"Format: {output.SampleFormat} @ {output.SampleRate} Hz");
Console.WriteLine($"Period: {output.PeriodFrames} frames, Buffer: {output.BufferFrames} frames");
```
