<#
.SYNOPSIS
  Builds ChromaSwitch release artifacts.

.EXAMPLE
  ./build.ps1                    # x64, version from the csproj
  ./build.ps1 -Version 1.2.0 -Runtimes win-x64,win-arm64

Produces in ./artifacts:
  ChromaSwitch-<ver>-<rid>-portable.zip exe + "portable" marker (settings stored next to the exe)
  ChromaSwitch-<ver>-Setup.exe          installer (only if Inno Setup 6 is installed)
  SHA256SUMS.txt
#>
param(
    [string]$Version = "",
    [string[]]$Runtimes = @("win-x64"),
    [switch]$SkipTests
)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$proj = Join-Path $root "src/ChromaSwitch/ChromaSwitch.csproj"
$out = Join-Path $root "artifacts"

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue)?.Source
if (-not $dotnet) { $dotnet = Join-Path $env:LOCALAPPDATA "Microsoft/dotnet/dotnet.exe" }
if (-not (Test-Path $dotnet)) { throw "The .NET 10 SDK is required: https://dotnet.microsoft.com/download" }

if (-not $Version) { $Version = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1 }
Write-Host "ChromaSwitch $Version" -ForegroundColor Cyan

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory $out | Out-Null

if (-not $SkipTests) {
    & $dotnet test (Join-Path $root "tests/ChromaSwitch.Tests") -c Release
    if ($LASTEXITCODE) { throw "Tests failed" }
}

foreach ($rid in $Runtimes) {
    $pub = Join-Path $root "publish/$rid"
    & $dotnet publish $proj -c Release -r $rid --self-contained true `
        -p:Version=$Version -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=false -p:DebugType=embedded -p:PublishReadyToRun=false -o $pub
    if ($LASTEXITCODE) { throw "Publish failed for $rid" }

    # The exe is published uncompressed on purpose: compressed single-file apps unpack every
    # assembly into private memory (~80 MB more RAM). The zip and installer compress it instead.
    $stage = Join-Path $root "publish/portable-$rid"
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    New-Item -ItemType Directory $stage | Out-Null
    Copy-Item (Join-Path $pub "ChromaSwitch.exe") $stage
    New-Item -ItemType File (Join-Path $stage "portable") | Out-Null
    Compress-Archive -Path "$stage/*" -DestinationPath (Join-Path $out "ChromaSwitch-$Version-$rid-portable.zip")
}

# Installer (x64)
$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc -and (Test-Path (Join-Path $root "publish/win-x64/ChromaSwitch.exe"))) {
    & $iscc "/DAppVersion=$Version" "/DSourceExe=$(Join-Path $root 'publish/win-x64/ChromaSwitch.exe')" "/O$out" (Join-Path $root "installer/ChromaSwitch.iss")
    if ($LASTEXITCODE) { throw "Installer build failed" }
} else {
    Write-Warning "Inno Setup 6 not found - skipping Setup.exe (the GitHub workflow builds it)."
}

Get-ChildItem $out -File | Where-Object Name -ne "SHA256SUMS.txt" | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name
} | Set-Content (Join-Path $out "SHA256SUMS.txt")

Write-Host "`nArtifacts:" -ForegroundColor Green
Get-ChildItem $out | Format-Table Name, @{n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } }
