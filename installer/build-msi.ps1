# Builds installer\dist\Glance-<version>-x64.msi
#   .\installer\build-msi.ps1 -Version 2.0.0
param(
    [ValidatePattern('^\d{1,3}\.\d{1,3}\.\d{1,5}$')][string]$Version = '2.0.0',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$payload = Join-Path $PSScriptRoot 'obj\payload'
$fontsOut = Join-Path $payload 'fonts'
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (-not $env:DOTNET_ROLL_FORWARD) { $env:DOTNET_ROLL_FORWARD = 'Major' }

function Invoke-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed (exit $LASTEXITCODE)." }
}

if (Test-Path $payload) { Remove-Item -LiteralPath $payload -Recurse -Force }
New-Item -ItemType Directory -Force $payload, $fontsOut, $output | Out-Null

& (Join-Path $root 'build.ps1') -Version $Version -Out (Join-Path $payload 'Glance.exe')
if ($LASTEXITCODE -ne 0) { throw 'build.ps1 failed.' }

$mit = [IO.File]::ReadAllText((Join-Path $root 'LICENSE'))
$rtf = $mit.Replace('\', '\\').Replace('{', '\{').Replace('}', '\}') -replace '\r?\n', '\par '
[IO.File]::WriteAllText((Join-Path $payload 'License.rtf'), ('{\rtf1\ansi ' + $rtf + '}'), [Text.Encoding]::ASCII)

Copy-Item (Join-Path $root 'LICENSE') $payload
Copy-Item (Join-Path $root 'Glance.exe.config') $payload
Copy-Item (Join-Path $root 'register-task.ps1') $payload
Copy-Item (Join-Path $root 'open.vbs') $payload
Copy-Item (Join-Path $root 'fonts\Roboto-Regular.ttf') $fontsOut
Copy-Item (Join-Path $root 'fonts\Roboto-Bold.ttf') $fontsOut
Copy-Item (Join-Path $root 'src\app.ico') $payload

$msi = Join-Path $output "Glance-$Version-x64.msi"
Push-Location $PSScriptRoot
try {
    Push-Location $root
    try { Invoke-Dotnet @('tool', 'restore') } finally { Pop-Location }
    Invoke-Dotnet @('tool', 'run', 'wix', 'extension', 'add', 'WixToolset.UI.wixext/4.0.6', 'WixToolset.Util.wixext/4.0.6')
    Invoke-Dotnet @('tool', 'run', 'wix', 'build', 'Package.wxs', '-arch', 'x64', '-culture', 'ru-RU',
        '-ext', 'WixToolset.UI.wixext', '-ext', 'WixToolset.Util.wixext',
        '-d', "Payload=$payload", '-d', "Version=$Version", '-out', $msi)
} finally { Pop-Location }
Get-Item -LiteralPath $msi