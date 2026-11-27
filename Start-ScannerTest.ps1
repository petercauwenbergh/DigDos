#Requires -RunAsAdministrator
[CmdletBinding(DefaultParameterSetName = 'WindowsStore')]
param(
    [Parameter(Mandatory)] [string] $PcIp,
    [Parameter(Mandatory, ParameterSetName = 'WindowsStore')]
    [Parameter(ParameterSetName = 'Pfx')]
    [string] $DnsName,
    [Parameter(Mandatory, ParameterSetName = 'Pfx')] [string] $CertificatePath,
    [ValidateRange(1024, 65535)] [int] $Port = 7166
)

$ErrorActionPreference = 'Stop'

if ($DnsName -and ([Uri]::CheckHostName($DnsName) -ne [UriHostNameType]::Dns -or
    !$DnsName.Contains('.') -or $DnsName.EndsWith('.'))) {
    throw "Vul de volledige DNS-naam uit het certificaat in ($DnsName)."
}

$parsed = $null
if (-not [Net.IPAddress]::TryParse($PcIp, [ref] $parsed) -or
    $parsed.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork -or
    $parsed.ToString() -ne $PcIp -or [Net.IPAddress]::IsLoopback($parsed) -or
    $PcIp -in @('0.0.0.0', '255.255.255.255')) {
    throw "Vul het IPv4-adres van de netwerkkaart in ($PcIp)."
}

$interface = Get-NetIPAddress -AddressFamily IPv4 -IPAddress $PcIp | Select-Object -First 1
$prefix = [int] $interface.PrefixLength
if ($prefix -lt 1 -or $prefix -gt 32) { throw "Geen geldig lokaal subnet gevonden voor $PcIp." }
$bytes = $parsed.GetAddressBytes()
for ($i = 0; $i -lt $bytes.Length; $i++) {
    $bits = [Math]::Min(8, [Math]::Max(0, $prefix - 8 * $i))
    $bytes[$i] = $bytes[$i] -band (256 - (1 -shl (8 - $bits)))
}
$subnet = "$([Net.IPAddress]::new($bytes))/$prefix"

$hostName = if ($DnsName) { $DnsName } else { $PcIp }
$certificateArguments = if ($PSCmdlet.ParameterSetName -eq 'Pfx') {
    '--Kestrel:Endpoints:Scanner:Certificate:Path'
    (Get-Item -LiteralPath $CertificatePath).FullName
} else {
    '--Kestrel:Endpoints:Scanner:Certificate:Subject'; $DnsName
    '--Kestrel:Endpoints:Scanner:Certificate:Store'; 'My'
    '--Kestrel:Endpoints:Scanner:Certificate:Location'; 'LocalMachine'
}
$sdkPath = Join-Path $PSScriptRoot '.build'
$localDotnet = Join-Path $sdkPath 'dotnet.exe'
$dotnet = if (Test-Path -LiteralPath $localDotnet -PathType Leaf) { $localDotnet } else {
    (Get-Command dotnet.exe -CommandType Application).Source
}
$passwordKey = 'Kestrel__Endpoints__Scanner__Certificate__Password'
$previousPassword = [Environment]::GetEnvironmentVariable($passwordKey)
$password = if ($PSCmdlet.ParameterSetName -eq 'Pfx') { Read-Host 'Wachtwoord van het PFX-certificaat' -AsSecureString }
$previousEnvironment = $env:ASPNETCORE_ENVIRONMENT
$previousDotnetEnvironment = $env:DOTNET_ENVIRONMENT
$previousPackages = $env:NUGET_PACKAGES
$previousCliHome = $env:DOTNET_CLI_HOME
$ruleName = 'DigDoss-ScannerTest-' + [guid]::NewGuid().ToString('N')
$rule = $null

Push-Location -LiteralPath $PSScriptRoot
try {
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:DOTNET_ENVIRONMENT = 'Development'
    $localPackages = Join-Path $sdkPath 'packages'
    $localCliHome = Join-Path $sdkPath 'cli'
    if ($dotnet -eq $localDotnet -and !$env:NUGET_PACKAGES -and (Test-Path -LiteralPath $localPackages -PathType Container)) {
        $env:NUGET_PACKAGES = $localPackages
    }
    if ($dotnet -eq $localDotnet -and !$env:DOTNET_CLI_HOME -and (Test-Path -LiteralPath $localCliHome -PathType Container)) {
        $env:DOTNET_CLI_HOME = $localCliHome
    }
    if ($null -ne $password) {
        [Environment]::SetEnvironmentVariable($passwordKey, [Net.NetworkCredential]::new('', $password).Password)
    }

    $url = "https://${PcIp}:$Port"
    $localUrl = 'https://localhost:7164'
    $allowedHosts = "$hostName;localhost;127.0.0.1;[::1]"
    $project = Join-Path $PSScriptRoot 'src/DigDoss/DigDoss.csproj'
    $rule = New-NetFirewallRule -Name $ruleName -DisplayName 'Digitaal Dossier tijdelijke netwerktest' `
        -Direction Inbound -Action Allow -Protocol TCP -LocalPort $Port -LocalAddress $PcIp `
        -RemoteAddress $subnet -InterfaceAlias $interface.InterfaceAlias -Program $dotnet
    Write-Host "Open op de scanner https://${hostName}:$Port. De app accepteert verbindingen uit $subnet."
    & $dotnet run --project $project --no-launch-profile -p:UseAppHost=false -- `
        --DevelopmentScannerSubnet $subnet --AllowedHosts $allowedHosts `
        --Kestrel:Endpoints:Local:Url $localUrl --Kestrel:Endpoints:Scanner:Url $url @certificateArguments
    if ($LASTEXITCODE -ne 0) { throw "Digitaal Dossier is gestopt met foutcode $LASTEXITCODE." }
}
finally {
    if ($rule) { Remove-NetFirewallRule -Name $ruleName -ErrorAction Continue }
    [Environment]::SetEnvironmentVariable($passwordKey, $previousPassword)
    $env:ASPNETCORE_ENVIRONMENT = $previousEnvironment
    $env:DOTNET_ENVIRONMENT = $previousDotnetEnvironment
    $env:NUGET_PACKAGES = $previousPackages
    $env:DOTNET_CLI_HOME = $previousCliHome
    if ($null -ne $password) { $password.Dispose() }
    Pop-Location
}
