# Build MemoryOrb with the C# 5 compiler that ships with .NET Framework 4.x.
# No SDK, NuGet packages, or external dependencies are required.
param([switch]$NoIconScan)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$cscCandidates = @(
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
)
$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) { throw 'csc.exe from .NET Framework 4.x was not found.' }

if (-not (Test-Path (Join-Path $root 'app.ico'))) {
    & (Join-Path $root 'tools\make-icon.ps1')
}

$outDir = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$out = Join-Path $outDir 'MemoryOrb.exe'
$sources = @(Get-ChildItem -Path $root -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName })
if ($sources.Count -eq 0) { throw 'No source files found.' }

$cscArgs = @(
    '/nologo', '/target:winexe', '/optimize+', '/platform:anycpu', '/codepage:65001',
    "/out:$out",
    "/win32icon:$(Join-Path $root 'app.ico')",
    "/win32manifest:$(Join-Path $root 'app.manifest')",
    '/reference:System.dll',
    '/reference:System.Core.dll',
    '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll'
) + $sources

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE." }

$item = Get-Item $out
Write-Host ("Built {0} ({1:N0} bytes, {2} source files)" -f $item.FullName, $item.Length, $sources.Count)
