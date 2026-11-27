[CmdletBinding()]
param(
    [ValidatePattern('^\d{1,3}\.\d{1,3}\.\d{1,5}$')]
    [string] $Version = '1.1.0',
    [string] $DotNet = 'dotnet'
)

$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
$parts = $Version -split '\.'
if ([int]$parts[0] -gt 255 -or [int]$parts[1] -gt 255 -or [int]$parts[2] -gt 65535) {
    throw 'MSI-versie valt buiten het toegestane bereik.'
}

$Version = ($parts | ForEach-Object { [int]$_ }) -join '.'
$hasher = [Security.Cryptography.SHA256]::Create()
try {
    $digest = $hasher.ComputeHash([Text.Encoding]::UTF8.GetBytes("BA26A682-7F52-4B05-A36B-AE74FAF07176/${Version}/win-x64"))
    $productCode = [Guid]::new([byte[]]$digest[0..15])
}
finally { $hasher.Dispose() }

function Invoke-BuildTool {
    param([string[]] $Arguments)
    & $DotNet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Buildstap mislukt met exitcode $LASTEXITCODE." }
}

Push-Location -LiteralPath $workspace
try {
    $output = Join-Path $workspace 'artifacts'
    $staging = Join-Path (Join-Path $workspace '.build') ('msi-' + [Guid]::NewGuid().ToString('N'))
    $publish = Join-Path $staging 'publish'
    New-Item -ItemType Directory -Path $output, $staging -Force | Out-Null
    $project = 'src/DigDoss/DigDoss.csproj'
    Invoke-BuildTool @('tool', 'restore')
    Invoke-BuildTool @('restore', $project, '--locked-mode', '-r', 'win-x64', '-p:SelfContained=true')
    Invoke-BuildTool @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', '--no-restore',
        '-p:RuntimeFrameworkVersion=10.0.15', "-p:Version=$Version", '-o', $publish)
    $packageRoot = (& $DotNet msbuild $project '-getProperty:NuGetPackageRoot').Trim()
    if ($LASTEXITCODE -ne 0) { throw 'NuGet-cachepad is niet beschikbaar.' }
    $licenses = Join-Path $publish 'licenses'
    New-Item -ItemType Directory -Path $licenses | Out-Null
    $notices = @{
        'dotnet-LICENSE.txt' = 'microsoft.netcore.app.runtime.win-x64/10.0.15/LICENSE.TXT'
        'dotnet-THIRD-PARTY-NOTICES.txt' = 'microsoft.netcore.app.runtime.win-x64/10.0.15/THIRD-PARTY-NOTICES.TXT'
        'aspnetcore-LICENSE.txt' = 'microsoft.aspnetcore.app.runtime.win-x64/10.0.15/LICENSE.txt'
        'aspnetcore-THIRD-PARTY-NOTICES.txt' = 'microsoft.aspnetcore.app.runtime.win-x64/10.0.15/THIRD-PARTY-NOTICES.TXT'
        'SkiaSharp-LICENSE.txt' = 'skiasharp/4.157.0/LICENSE.txt'
        'SkiaSharp-Native-LICENSE.txt' = 'skiasharp.nativeassets.win32/4.157.0/LICENSE.txt'
        'SkiaSharp-Native-THIRD-PARTY-NOTICES.txt' = 'skiasharp.nativeassets.win32/4.157.0/THIRD-PARTY-NOTICES.txt'
    }
    foreach ($name in $notices.Keys) {
        Copy-Item -LiteralPath (Join-Path $packageRoot $notices[$name]) -Destination (Join-Path $licenses $name)
    }
    Copy-Item -LiteralPath (Join-Path $publish 'wwwroot/pdfjs/LICENSE') -Destination (Join-Path $licenses 'SQLitePCLRaw-Apache-2.0.txt')
    $msi = Join-Path $output "DigDoss-$Version-win-x64.msi"
    Invoke-BuildTool @('tool', 'run', 'wix', '--', 'build', 'installer/DigDoss.wxs',
        '-arch', 'x64', '-d', "Version=$Version", '-d', "ProductCode=$productCode", '-d', "Publish=$publish",
        '-intermediateFolder', $staging, '-pdb', (Join-Path $staging 'DigDoss.wixpdb'), '-out', $msi)
    Get-FileHash -LiteralPath $msi -Algorithm SHA256
}
finally { Pop-Location }
