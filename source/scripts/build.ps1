#Requires -Version 5.1
param(
    [string[]]$Runtimes,
    [string]$OutputRoot = 'publish',
    [switch]$SkipTests,
    [switch]$IncludeSettings,
    [string]$Version,
    [switch]$Aot,
    [switch]$NoWeb,
    [switch]$Help
)

if ($Help) {
    Write-Host @'
Usage: ./scripts/build.ps1 [-Runtimes all|<system,...>] [-OutputRoot <folder>] [-SkipTests] [-IncludeSettings] [-Version <x.y.z>] [-NoWeb] [-Help]

Builds, runs the unit tests, then publishes one binary per system into <OutputRoot>/<system>/,
with TESTERS.md copied next to it as README.md, and settings.example.jsonc.
Without -Runtimes: one NativeAOT binary for this system (detected, also under WSL), then its --selftest.
With -Runtimes: single-file binaries; on Windows, windows-x64 is NativeAOT (with --selftest).
NativeAOT needs a native toolchain:
  Windows  Visual Studio or Build Tools with "Desktop development with C++"
  Linux    sudo apt install clang zlib1g-dev    Alpine  apk add clang build-base zlib-dev
  macOS    xcode-select --install

  -Runtimes all|<system,...> Systems to publish; all = windows-x64,linux-x64,linux-x64-musl,macos-arm64,macos-x64.
                         Default: this system only, NativeAOT
  -OutputRoot <folder>   Folder that gets one subfolder per system. Default: publish
  -SkipTests             Publish without running the tests. Default: tests run, a failure stops before publishing
  -IncludeSettings       Keep .solv/settings.json next to the binary. Default: removed (the harness writes a default one on first start)
  -Version <x.y.z>       Exact version to stamp (release.ps1 uses it). Default: from the last v* git tag, e.g. 0.2.1-dev.12
  -Aot                   Same as the default (kept for old commands); not allowed with -Runtimes
  -NoWeb                 Leave the web UI (Web/ folder, --web, /web) out of the build. Default: included
  -Help                  Show this help

Example: ./scripts/build.ps1
         ./scripts/build.ps1 -Runtimes all
         ./scripts/build.ps1 -Runtimes windows-x64,linux-x64 -OutputRoot D:\out -SkipTests
'@
    exit 0
}

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

$rids = @{
    'windows-x64'    = 'win-x64'
    'linux-x64'      = 'linux-x64'
    'linux-x64-musl' = 'linux-musl-x64'
    'macos-arm64'    = 'osx-arm64'
    'macos-x64'      = 'osx-x64'
}
$onWindows = $PSVersionTable.PSEdition -eq 'Desktop' -or $IsWindows
if ($Aot -and $PSBoundParameters.ContainsKey('Runtimes')) {
    Write-Error '-Aot builds only for this system; leave out -Runtimes.'
    exit 1
}
$aotSystems = @()
if (-not $Runtimes) {
    $arch = switch ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()) {
        'X64' { 'x64' }
        'Arm64' { 'arm64' }
        default { Write-Error "Unsupported architecture: $_"; exit 1 }
    }
    if ($onWindows) {
        $system = "windows-$arch"; $rids[$system] = "win-$arch"
    } elseif ($IsMacOS) {
        $system = "macos-$arch"; $rids[$system] = "osx-$arch"
    } elseif ((Test-Path /etc/alpine-release) -or ((ldd --version 2>&1) -match 'musl')) {
        $system = "linux-$arch-musl"; $rids[$system] = "linux-musl-$arch"
    } else {
        $system = "linux-$arch"; $rids[$system] = "linux-$arch"
    }
    $Runtimes = @($system)
    $aotSystems = @($system)
    Write-Host "== AOT for this system: $system ($($rids[$system])) ==" -ForegroundColor Cyan
}
$Runtimes = @($Runtimes -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
if ($Runtimes -contains 'all') {
    $Runtimes = @('windows-x64', 'linux-x64', 'linux-x64-musl', 'macos-arm64', 'macos-x64')
}
foreach ($system in $Runtimes) {
    if (-not $rids.ContainsKey($system)) {
        Write-Error "Unknown system: $system. Known: all, windows-x64, linux-x64, linux-x64-musl, macos-arm64, macos-x64"
        exit 1
    }
}
if ($onWindows -and $Runtimes -contains 'windows-x64' -and $aotSystems -notcontains 'windows-x64') {
    $aotSystems += 'windows-x64'
}
if ($onWindows -and $aotSystems) {
    $installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
    if ((Test-Path (Join-Path $installer 'vswhere.exe')) -and -not (Get-Command vswhere.exe -ErrorAction SilentlyContinue)) {
        $env:PATH = "$installer;$env:PATH"
    }
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error 'dotnet SDK not found on PATH.'
    exit 1
}

$prefix = ([xml](Get-Content 'SolventiusHarness.csproj')).Project.PropertyGroup.VersionPrefix | Where-Object { $_ } | Select-Object -First 1
$fullVersion = "$prefix-dev"
$commit = ''
if (Get-Command git -ErrorAction SilentlyContinue) {
    $commit = git rev-parse --short HEAD 2>$null
    if ($LASTEXITCODE -eq 0) {
        $describe = $null
        if (git tag --list 'v[0-9]*') {
            $describe = git describe --tags --match 'v[0-9]*' --long
        }
        if ($describe -match '^v(\d+)\.(\d+)\.(\d+)-(\d+)-g[0-9a-f]+$') {
            if ([int]$Matches[4] -eq 0) {
                $fullVersion = "$($Matches[1]).$($Matches[2]).$($Matches[3])"
            } else {
                $fullVersion = "$($Matches[1]).$($Matches[2]).$([int]$Matches[3] + 1)-dev.$($Matches[4])"
            }
        } else {
            $fullVersion = "$prefix-dev.$(git rev-list --count HEAD)"
        }
        if (git status --porcelain) {
            $fullVersion += $(if ($fullVersion.Contains('-')) { '.dirty' } else { '-dirty' })
        }
    } else {
        $commit = ''
    }
}
if ($Version) { $fullVersion = $Version }
$versionPrefix, $versionSuffix = $fullVersion -split '-', 2
$informational = $(if ($commit) { "$fullVersion+$commit" } else { $fullVersion })
Write-Host "== version: $informational ==" -ForegroundColor Cyan

$webSwitch = @(if ($NoWeb) { '-p:IncludeWeb=false' })

Write-Host '== build ==' -ForegroundColor Cyan
dotnet build $webSwitch
if ($LASTEXITCODE -ne 0) {
    Write-Warning 'Build failed. If a running harness locks bin/, close it or pass --artifacts-path <temp folder>.'
    exit 1
}

if (-not $SkipTests) {
    Write-Host '== test ==' -ForegroundColor Cyan
    if ($NoWeb) {
        Write-Host '    (tests run with the web UI included; the published binaries leave it out)'
    }
    dotnet test --project tests/SolventiusHarness.Tests
    if ($LASTEXITCODE -ne 0) {
        Write-Error 'Tests failed. Nothing published.'
        exit 1
    }
}

$failed = @()
foreach ($system in $Runtimes) {
    $out = Join-Path $OutputRoot $system
    Write-Host "== publish $system ==" -ForegroundColor Cyan
    $isAot = $aotSystems -contains $system
    $mode = @(if ($isAot) { '-p:PublishAot=true' } else { '--self-contained'; '-p:PublishSingleFile=true' })
    dotnet publish 'SolventiusHarness.csproj' -c Release -r $rids[$system] $mode "-p:VersionPrefix=$versionPrefix" "-p:VersionSuffix=$versionSuffix" "-p:InformationalVersion=$informational" $webSwitch -o $out
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "Publish for $system failed."
        $failed += $system
    } else {
        $configDir = Join-Path $out '.solv'
        if (-not $IncludeSettings -and (Test-Path $configDir)) {
            Remove-Item (Join-Path $configDir 'settings.json') -ErrorAction SilentlyContinue
            if (-not (Get-ChildItem $configDir -Force)) {
                Remove-Item $configDir
            }
        }
        Copy-Item 'docs/TESTERS.md' (Join-Path $out 'README.md')
        Copy-Item 'docs/settings.example.jsonc' $out
        Write-Host "    $out" -ForegroundColor Green
        if ($isAot) {
            $binary = Get-ChildItem $out -File | Where-Object { $_.Name -in 'solv', 'solv.exe' } | Select-Object -First 1
            Write-Host ("    {0}: {1:N1} MB" -f $binary.Name, ($binary.Length / 1MB))
            & $binary.FullName --selftest
            if ($LASTEXITCODE -ne 0) {
                Write-Warning "--selftest of the AOT binary failed for $system."
                $failed += $system
            }
        } elseif ($system -eq 'linux-x64' -and $onWindows -and (Get-Command wsl.exe -ErrorAction SilentlyContinue)) {
            $wslBinary = (wsl.exe -- wslpath -a ((Join-Path (Resolve-Path $out) 'solv') -replace '\\', '/')).Trim()
            wsl.exe -- $wslBinary --selftest
            if ($LASTEXITCODE -ne 0) {
                Write-Warning "--selftest of $system in WSL failed."
                $failed += $system
            }
        }
    }
}

if ($failed.Count -gt 0) {
    Write-Error ("Publish failed for: " + ($failed -join ', '))
    exit 1
}

Write-Host 'All runtimes published.' -ForegroundColor Green
