# Builds Springboard as one portable exe.
# Usage:  .\publish.ps1        -> Springboard.exe (+ Versions\Archive\Springboard-<version>.exe)
#         .\publish.ps1 -Run   -> same, then starts it
# Refuses a version that's already archived: raise <Version> in src\Springboard\Springboard.csproj first.
# The csproj builds the Explorer hook DLL (src\SpringboardHook\build.ps1, needs the MSVC x64 Build Tools) and embeds it.
param([switch]$Run)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root "src\Springboard\Springboard.csproj"
$out  = Join-Path $root "dist"
# The x64 SDK; the dotnet on PATH can be the x86 one, which has no SDK on some PCs.
$dotnet = if (Test-Path "$env:ProgramFiles\dotnet\dotnet.exe") { "$env:ProgramFiles\dotnet\dotnet.exe" } else { "dotnet" }

$version = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$archive = Join-Path $root "Versions\Archive\Springboard-$version.exe"
if (Test-Path $archive) { throw "Version $version is already archived. Raise <Version> in the csproj, then publish again." }

# Not compressed and no ReadyToRun: Springboard stays running, and an uncompressed single file maps its parts from disk instead of unpacking them all into RAM.
& $dotnet publish $proj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false -p:PublishReadyToRun=false -o $out
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }
Get-ChildItem $out -File | Where-Object { $_.Name -ne "Springboard.exe" } | Remove-Item -Force

$exe = Join-Path $out "Springboard.exe"
$check = Start-Process $exe -ArgumentList "--selftest" -Wait -PassThru
if ($check.ExitCode -ne 0) {
    Get-Content "$env:LOCALAPPDATA\Springboard\selftest.log" | Where-Object { $_ -like "FAIL*" } | Write-Host -ForegroundColor Red
    throw "Springboard's self-check failed; nothing was archived."
}

New-Item -ItemType Directory -Force (Split-Path $archive) | Out-Null
Copy-Item $exe $archive
Write-Host ("Built Springboard {0} ({1} MB), copy kept in Versions\Archive" -f $version, [math]::Round((Get-Item $exe).Length / 1MB, 1)) -ForegroundColor Green

$top = Join-Path $root "Springboard.exe"
try { Copy-Item $exe $top -Force }
catch { throw "Springboard.exe is open, so it wasn't replaced. Close Springboard and copy dist\Springboard.exe over it." }
Write-Host "Springboard.exe is now $version." -ForegroundColor Green
if ($Run) {
    # Started through Windows (not as this script's child) so it keeps running after the build.
    Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = "`"$top`""; CurrentDirectory = $root } | Out-Null
}
