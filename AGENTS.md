# Repository Guidelines

## Project Structure

`ManagedAlsa.slnx` opens the library in `src/ManagedAlsa/` and its NUnit suite in `tests/ManagedAlsa.Tests/`. `AlsaOutput.cs`, `AlsaRuntime.cs`, `AlsaNative.cs`, and `PcmSampleConverter.cs` handle native ALSA device discovery, format negotiation, sample conversion, and period playback. `AlsaPlaybackEngine.cs` manages transport and uses caller-provided PCM sources. Buffering, WSOLA time stretching, equalization, stereo balance, and spectrum analysis live in the library project. The playback tests generate their own audio.

## Build and Development

Use the .NET 10 SDK from the repository root.

- `make build` builds the library and test projects.
- `make test` runs the full suite. To run only the hardware-independent tests, use `./make.sh test --filter 'TestCategory!=Hardware'`.
- `./make.sh format --verify-no-changes` checks C# whitespace without editing files.
- `make pack CONFIGURATION=Release` creates a local NuGet package. `make clean` clears build outputs.

The same actions are available through `./make.ps1` in PowerShell. For a runnable playback example, see the tone example in [README.md](README.md).

## Coding Style

Use four spaces for indentation, file-scoped namespaces, PascalCase for public types and members, and camelCase for locals and private fields. Add XML documentation comments to all public APIs. The library build treats missing or malformed public XML documentation as an error. Keep blocking I/O, heavy allocations, and contended locks out of `AlsaOutput`'s render callback.

## Testing

Name fixtures after the component they cover, such as `PcmSampleConverterTests`, and name test methods for the behavior they verify. Keep unit tests independent of physical sound hardware. Put tests that require a live sound device in the NUnit `Hardware` category. Those tests require little-endian Linux, `libasound.so.2`, and an accessible default ALSA playback device. Wait for observable playback progress with a timeout when testing asynchronous behavior.

## Commits and Pull Requests

Use short, descriptive commit subjects in the imperative mood, such as “Extract standalone ManagedAlsa library from Aibell”. Run pre-commit secret scanning before committing. In pull requests, explain the behavior change, link the relevant issue when available, and report which tests ran, including whether the live ALSA hardware tests ran.
