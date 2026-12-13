# Playback guide

[ManagedAlsa](../README.md) plays stereo floating-point PCM through an ALSA device. The [quick start](../README.md#quick-start) uses a direct period callback on `AlsaOutput`. Use `AlsaPlaybackEngine` when a decoder, file reader, or network stream needs to prepare samples on a background thread with full transport controls and audio effects.

## Play a finite PCM source

Put this example in a .NET 10 console app that references ManagedAlsa. It generates a quiet, seekable 440 Hz tone and waits for the engine to report that ALSA finished draining the hardware buffer.

```csharp
using ManagedAlsa;

if (!AlsaRuntime.IsAvailable(out string? problem))
{
    Console.Error.WriteLine(problem);
    return;
}

TimeSpan duration = TimeSpan.FromSeconds(2);
using var engine = new AlsaPlaybackEngine("default");
var finished = new TaskCompletionSource<PlaybackSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
engine.StateChanged += (_, state) =>
{
    if (state.Status is PlaybackStatus.Ended or PlaybackStatus.Faulted)
        finished.TrySetResult(state);
};

await engine.LoadAsync(new PlaybackTrack(
    (rate, _) => ValueTask.FromResult<IPcmSource>(new Tone(rate, duration)), duration));
await engine.SetVolumeAsync(0.5);
await engine.PlayAsync();

PlaybackSnapshot result = await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
if (result.Error is { } error)
    Console.Error.WriteLine(error);

sealed class Tone(uint sampleRate, TimeSpan duration) : IPcmSource
{
    private readonly long length = (long)(sampleRate * duration.TotalSeconds);
    private long position;

    public int Read(Span<float> destination, int frames)
    {
        int count = (int)Math.Min(frames, length - position);
        for (int i = 0; i < count; i++)
        {
            float sample = 0.05f * (float)Math.Sin(2 * Math.PI * 440 * (position + i) / sampleRate);
            destination[2 * i] = destination[(2 * i) + 1] = sample;
        }
        position += count;
        return count;
    }

    public bool Seek(long frame)
    {
        if (frame < 0 || frame > length) return false;
        position = frame;
        return true;
    }

    public void Dispose() { }
}
```

## Adapt a decoder

| Member | Contract |
| --- | --- |
| [`PcmSourceFactory`](../src/ManagedAlsa/PlaybackTrack.cs) | Open a fresh source at the beginning. Produce audio at the negotiated `sampleRate` and honor the cancellation token when opening takes time. |
| [`IPcmSource.Read`](../src/ManagedAlsa/IPcmSource.cs) | Fill up to the requested number of stereo frames. Return the frame count, reserving `0` for end of input. |
| [`IPcmSource.Seek`](../src/ManagedAlsa/IPcmSource.cs) | Move to an absolute zero-based frame at the negotiated output rate. Return `false` and leave the position unchanged if the source cannot seek. |
| `IPcmSource.Dispose` | Release the source and its underlying streams. The engine disposes the source after its producer thread exits, or immediately if opening completed after being superseded. |

Each frame consists of two interleaved `float` samples in left/right order. Mix to stereo and resample in the source when your decoder produces a different channel layout or rate. Supply a duration when you know it; for live streams, leave `duration` unset (`null`).

The engine calls `Read` and `Seek` on a dedicated producer thread. Keep those methods responsive so seeks and source disposal complete promptly.

## Transport and processing

- `LoadAsync` selects a track without opening the ALSA device. `PlayAsync` opens the configured device, negotiates its actual sample rate, prebuffers roughly 250 ms of PCM, and starts playback (or resumes a paused track). While opening, `SeekAsync` sets the initial start position and `SetRateAsync` sets the initial speed. Calling `PauseAsync` while opening supersedes the pending start and retains the requested position.
- `SeekAsync` clamps the requested position to zero and to any known track duration. When actively playing, queued frames in ALSA's hardware buffer are dropped immediately so playback resumes from the new position without audible lag.
- `StopAsync` stops playback, closes the ALSA device handle (releasing exclusive devices back to the system), disposes the active source, and resets the position to zero. `Ended` is published only after the source reaches end of input and `snd_pcm_drain` finishes playing all queued hardware frames.
- Read `Snapshot` for an immutable point-in-time view of transport status, position, volume, mute state, and any error. `StateChanged` can fire on either a caller thread or a background timer thread; marshal UI updates to your UI dispatcher and return quickly.
- Playback speed ranges from `0.5`× to `4.0`× using pitch-preserving WSOLA time stretching. Volume is linear gain from `0` to `1` with per-period smoothing to prevent clicks. Stereo balance ranges from `−1` (left) to `+1` (right). Equalizer band gains (`−12` to `+12` dB) and preamp (`−12` to `+8` dB) use ten octave-spaced peaking biquads. Spectrum analysis (`SetSpectrumEnabled` / `TryReadSpectrum`) taps up to 512 logarithmically spaced bands after equalization and before balance, volume, and mute.

## Output lifecycle and troubleshooting

When using `AlsaOutput` directly, `SampleRate`, `PeriodFrames`, `BufferFrames`, and `SampleFormat` are negotiated synchronously in the constructor and can be read immediately before calling `Start()`. Use `Stop()` to halt immediately and discard buffered frames, or `Drain()` to play out the current period and remaining hardware buffer before stopping. Serialize control calls on the application side and always `Dispose()` the output when finished.

| Symptom | What to check |
| --- | --- |
| `AlsaRuntime.IsAvailable` returns `false` | Inspect the `problem` string. Verify you are on little-endian Linux, `libasound.so.2` (`libasound2` or `alsa-lib`) is installed, and the target device is not held exclusively by another process. |
| `"Device or resource busy"` when opening | Direct `hw:` devices allow only one open handle unless hardware mixing exists. Use `"default"` (which routes through PipeWire, PulseAudio, or `dmix`), or close other applications holding the card. |
| Device opens at a different rate than requested | Hardware devices may only run at fixed rates such as `44100` or `48000` Hz. Always generate or resample audio using `output.SampleRate` (or the `sampleRate` passed to `PcmSourceFactory`). |
| Direct callback throws or USB device unplugs | Read `AlsaOutput.Failure`. Once an `AlsaOutput` faults, `Ready` becomes `false` and `Start()` rejects reuse; dispose it and open a fresh `AlsaOutput` once the device is available. |
| `AlsaPlaybackEngine` reports `Faulted` | Inspect `Snapshot.Error` and `Snapshot.ErrorDetails`. The engine automatically closes the failed ALSA handle so calling `PlayAsync` again opens a fresh connection once the device or source recovers. |

## How audio reaches the device

```mermaid
flowchart LR
    S["PCM source"] --> P["Producer thread (WSOLA speed)"]
    P --> B["Lock-free stereo ring buffer"]
    B --> E["Engine render (EQ, spectrum, balance, gain)"]
    A["Application render callback"] --> W["ALSA writer thread (format conversion)"]
    E --> W
    W --> D["libasound.so.2 / ALSA PCM device"]
```

`AlsaOutput` converts normalized stereo `float` samples into the negotiated hardware format and writes one period at a time with `snd_pcm_writei`, recovering automatically from transient `EINTR`, underrun (`EPIPE`), and suspend (`ESTRPIPE`) states via `snd_pcm_recover`.
