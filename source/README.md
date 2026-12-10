# Solventius Harness: source

Source of v0.21.4-dev.3, copied from the private development repo (commit `17f26f9`).
This folder is replaced with each release (branch `main`) and each nightly build (branch `nightly`).
Pull requests are off. Report problems as issues.

## Build

1. Install the .NET 10 SDK.
2. Build: `dotnet build`
3. Tests: `dotnet test --project tests/SolventiusHarness.Tests`
4. Build, test and publish for this system: `./scripts/build.ps1` (PowerShell 7). See `docs/DEVELOPMENT.md`.

## Licence

Apache License 2.0, see [LICENSE](LICENSE) and [NOTICE](NOTICE). Third-party licences: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
