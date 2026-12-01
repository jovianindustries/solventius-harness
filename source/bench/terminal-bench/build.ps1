param([switch]$Help)

if ($Help) {
    "Builds the Linux binaries that the Terminal-Bench adapter copies into each task container."
    "Output: publish/bench/linux-x64/solv and publish/bench/linux-x64-musl/solv"
    exit 0
}

$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '../..')
$artifacts = Join-Path ([System.IO.Path]::GetTempPath()) 'solv-bench-build'
$targets = @{ 'linux-x64' = 'linux-x64'; 'linux-musl-x64' = 'linux-x64-musl' }

foreach ($rid in $targets.Keys) {
    $out = Join-Path $repo "publish/bench/$($targets[$rid])"
    dotnet publish (Join-Path $repo 'SolventiusHarness.csproj') -c Release -r $rid --self-contained `
        -p:PublishSingleFile=true -p:DebugType=none -o $out --artifacts-path (Join-Path $artifacts $rid)
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $rid" }
}
"Built: $(Join-Path $repo 'publish/bench')"
