param(
    [string]$Version = "2.0.0",
    [string]$Out = (Join-Path $PSScriptRoot "Glance.exe")
)

$ErrorActionPreference = "Stop"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) { throw "csc.exe not found: $csc" }

$src = Join-Path $PSScriptRoot "src"
$sources = @(Get-ChildItem -LiteralPath $src -Filter "*.cs" |
    Where-Object { $_.Name -ne "Glance.cs" } |
    ForEach-Object { $_.FullName })

$assemblyInfo = Join-Path $src "AssemblyInfo.cs"
$genPath = $null
if ($Version -ne "2.0.0") {
    if ($Version -notmatch '^\d{1,3}\.\d{1,3}\.\d{1,5}$') { throw "Bad version: $Version" }
    $v4 = "$Version.0"
    $genPath = Join-Path $env:TEMP ("Glance.AssemblyInfo.gen.{0}.cs" -f ([guid]::NewGuid().ToString("N")))
    @"
using System.Reflection;
[assembly: AssemblyVersion("$v4")]
[assembly: AssemblyFileVersion("$v4")]
"@ | Set-Content -LiteralPath $genPath -Encoding UTF8
    $sources = @($sources | Where-Object { $_ -ne $assemblyInfo }) + $genPath
}

$icon = Join-Path $src "app.ico"
$manifest = Join-Path $src "app.manifest"
$refs = @(
    "/r:System.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Net.Http.dll",
    "/r:System.Web.Extensions.dll",
    "/r:System.Core.dll"
)

$argList = @(
    "/nologo", "/t:winexe", "/platform:x64", "/optimize+", "/codepage:65001",
    "/win32manifest:$manifest", "/win32icon:$icon", "/out:$Out"
) + $refs + $sources

& $csc @argList
if ($LASTEXITCODE -ne 0) { throw "csc.exe failed (exit $LASTEXITCODE)." }
if ($genPath -and (Test-Path -LiteralPath $genPath)) { Remove-Item -LiteralPath $genPath -Force -ErrorAction SilentlyContinue }