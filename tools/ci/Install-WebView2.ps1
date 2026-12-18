<#
.SYNOPSIS
  Installs the Microsoft Edge WebView2 Runtime (Evergreen) when it isn't already present.
  The InterlinedList MSI refuses to install without it.
#>
$ErrorActionPreference = 'Stop'

$clientKey = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
function Get-WebView2Version {
    foreach ($key in "Registry::HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\$clientKey",
                     "Registry::HKEY_LOCAL_MACHINE\SOFTWARE\$clientKey",
                     "Registry::HKEY_CURRENT_USER\Software\$clientKey") {
        $pv = (Get-ItemProperty -Path $key -Name pv -ErrorAction SilentlyContinue).pv
        if ($pv -and $pv -ne '0.0.0.0') { return $pv }
    }
    return $null
}

$version = Get-WebView2Version
if ($version) {
    Write-Host "WebView2 Runtime $version is installed."
    return
}

$setup = Join-Path $env:RUNNER_TEMP 'MicrosoftEdgeWebview2Setup.exe'
if (-not $env:RUNNER_TEMP) { $setup = Join-Path ([IO.Path]::GetTempPath()) 'MicrosoftEdgeWebview2Setup.exe' }
Write-Host 'Installing the WebView2 Runtime…'
Invoke-WebRequest -Uri 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $setup
$p = Start-Process -FilePath $setup -ArgumentList '/silent', '/install' -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "The WebView2 bootstrapper exited with $($p.ExitCode)" }

$version = Get-WebView2Version
if (-not $version) { throw 'The WebView2 Runtime still is not registered after installing it.' }
Write-Host "WebView2 Runtime $version installed."
