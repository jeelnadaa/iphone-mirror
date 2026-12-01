# Building iPhoneMirror

Users don't need anything on this page. They download the installer from
[Releases](https://github.com/jeelnadaa/iphone-mirror/releases). This page is
for developers who want to build from source.

## Requirements (Windows 10/11 x64)

| Tool | Version used | Notes |
|---|---|---|
| Visual Studio Build Tools | 2026 (18.x) | **Desktop development with C++** workload, which includes MSVC, CMake and the Windows SDK |
| .NET SDK | 10.0.x | See `global.json` |
| Python | 3.13 x64 | Must be first on `PATH` (builds the USB bridge) |
| PowerShell | 7.x (`pwsh`) | Windows PowerShell 5.1 aborts on native stderr output |
| MSYS2 | UCRT64 | Builds the CoreDevice decoder and UxPlay. Package list: `.github/workflows/continuous-release.yml` |

Install everything with winget:

```powershell
winget install Microsoft.VisualStudio.BuildTools --override "--passive --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"
```

```powershell
winget install Microsoft.DotNet.SDK.10 Python.Python.3.13 Microsoft.PowerShell MSYS2.MSYS2
```

Then install the MSYS2 packages listed in the workflow, from a UCRT64 shell
(`pacman -S --needed ...`).

## Build

Run from the repository root in `pwsh`:

```powershell
$env:IPHONE_MIRROR_MSYS2_ROOT = 'C:\msys64'
./scripts/build_coredevice_decoder.ps1 -MsysRoot C:\msys64
./build.ps1 -Configuration Release -Version 1.9.0
```

`build.ps1` builds the native core (CMake), the Python USB bridge, the WPF app
and the driver manager. It runs the native, Python, logic and runtime UI tests,
then stages the app in `outputs/iPhoneMirror`.

- `-SkipTests` skips the test stage.
- `-SkipFont` builds without Satoshi, so the app uses Segoe UI.

## Package

```powershell
./scripts/package_release.ps1 -Version 1.9.0 -AllowVersionOverride -OmitUxPlayRuntime -SkipBuild -RequireCoreDeviceDecoder
```

Output goes to `outputs/releases`:

- `iPhoneMirror-Setup-v<version>-x64.exe`: the Inno Setup installer.
- `iPhoneMirror-v<version>-win-x64.zip`: the portable build. It still needs
  the USB drivers installed through the app's driver manager.
- `SHA256SUMS.txt`
- An SPDX SBOM, when `-GenerateSbom` is passed and the Microsoft SBOM tool is
  installed.

## Releases

Every push to `main` runs `.github/workflows/continuous-release.yml`. That
workflow builds, tests and packages the app, then publishes the release
`v<major.minor>.<run number>`. The major and minor numbers come from
`release-version.txt`.

The interactive WPF runtime tests are skipped on hosted runners because they
have no desktop. Run them locally. The local and CI build commands are the same.

Installed apps check this repository for updates (`UpdateSource`, set at build
time from `IPHONE_MIRROR_UPDATE_REPOSITORY` or `-p:UpdateRepository=owner/repo`).

## Satoshi font licence

Satoshi uses the ITF Free Font License. That licence allows embedding the font
in the application, but forbids putting the font files in a public repository.
`scripts/fetch_satoshi_font.ps1` downloads it into the git-ignored
`dist/fonts/Satoshi`, and the build compiles it, unmodified, into the
assemblies. See `THIRD_PARTY_NOTICES.md`.

## Known local-test caveat

Some runtime UI tests are timing-sensitive and can fail when the machine is
busy, for example while the build compiles in parallel. Re-run the suite on
its own before treating a failure as a regression:

```powershell
dotnet src/App.Runtime.Tests/bin/Release/net10.0-windows10.0.19041.0/win-x64/IPhoneMirror.App.Runtime.Tests.dll
```

More detail: [docs/en/DEVELOPMENT.md](docs/en/DEVELOPMENT.md).
