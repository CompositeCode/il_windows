<#
.SYNOPSIS
  Install/uninstall smoke test for the InterlinedList MSI (spec §16.2): installs silently,
  checks files, shortcut, URI scheme and Apps & Features entry, launches the app against a fake
  API, optionally runs the FlaUI UI tests against the installed app, uninstalls and checks that
  everything was removed.

.EXAMPLE
  ./tools/ci/Test-Installer.ps1 -Msi artifacts/msi/InterlinedList-0.1.0-x64.msi -ApiBaseUrl http://127.0.0.1:5199/ -RunUiTests
  ./tools/ci/Test-Installer.ps1 -Msi artifacts/msi/InterlinedList-0.1.0-x64.msi -PerUser
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Msi,
    [string] $ApiBaseUrl = 'http://127.0.0.1:5199/',
    [switch] $PerUser,
    [switch] $RunUiTests,
    [string] $LogDir = 'artifacts/installer-logs'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Msi = (Resolve-Path $Msi).Path
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
$LogDir = (Resolve-Path $LogDir).Path
$scope = if ($PerUser) { 'user' } else { 'machine' }

if ($PerUser) {
    $installDir = Join-Path $env:LOCALAPPDATA 'Programs\InterlinedList'
    $shortcut = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\InterlinedList.lnk'
    $classesKey = 'Registry::HKEY_CURRENT_USER\Software\Classes\interlinedlist'
    $uninstallRoot = 'Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall'
    $scopeArgs = @('ALLUSERS=2', 'MSIINSTALLPERUSER=1')
} else {
    $installDir = Join-Path $env:ProgramFiles 'InterlinedList'
    $shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\InterlinedList.lnk'
    $classesKey = 'Registry::HKEY_LOCAL_MACHINE\Software\Classes\interlinedlist'
    $uninstallRoot = 'Registry::HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Uninstall'
    $scopeArgs = @()
}
$exe = Join-Path $installDir 'InterlinedList.exe'
$userData = Join-Path $env:LOCALAPPDATA 'InterlinedList'
$runKey = 'Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run'

function Step([string] $text) { Write-Host "::group::[$scope] $text" }
function EndStep { Write-Host '::endgroup::' }
function Fail([string] $text) {
    $logDir = Join-Path $env:LOCALAPPDATA 'InterlinedList\logs'
    if (Test-Path $logDir) { Get-ChildItem $logDir -Filter *.log | ForEach-Object { Write-Host "── $($_.Name)"; Get-Content $_.FullName -Tail 60 } }
    throw "[$scope] $text"
}
function Assert-True([bool] $condition, [string] $text) {
    if (-not $condition) { Fail $text }
    Write-Host "  ok: $text"
}

function Invoke-Msiexec([string[]] $arguments, [string] $log) {
    $all = $arguments + @('/qn', '/norestart', '/l*v', "`"$log`"")
    Write-Host "msiexec $($all -join ' ')"
    $p = Start-Process -FilePath msiexec.exe -ArgumentList $all -Wait -PassThru
    if ($p.ExitCode -notin 0, 3010) {
        Get-Content $log -Tail 80 -ErrorAction SilentlyContinue | Write-Host
        Fail "msiexec exited with $($p.ExitCode); see $log"
    }
}

function Get-ArpEntry {
    # Per-machine MSIs register under the Uninstall key; per-user MSIs register under
    # Installer\UserData\<SID>\Products\<packed code>\InstallProperties, which Apps & Features reads.
    $sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $roots = @($uninstallRoot)
    $userData = "Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData\$sid\Products"
    if (Test-Path $userData) { $roots += Get-ChildItem $userData | ForEach-Object { Join-Path $_.PSPath 'InstallProperties' } | Where-Object { Test-Path $_ } }
    foreach ($root in $roots) {
        $items = if ($root -like '*InstallProperties') { Get-Item $root } else { Get-ChildItem $root -ErrorAction SilentlyContinue }
        $match = $items | ForEach-Object { Get-ItemProperty $_.PSPath } |
            Where-Object { ($_.PSObject.Properties.Name -contains 'DisplayName') -and $_.DisplayName -eq 'InterlinedList' } |
            Select-Object -First 1
        if ($match) { return $match }
    }
    return $null
}

function Get-ShortcutAppId([string] $path) {
    $shell = New-Object -ComObject Shell.Application
    $item = $shell.Namespace((Split-Path $path)).ParseName((Split-Path $path -Leaf))
    return $item.ExtendedProperty('System.AppUserModel.ID')
}

# ── Install ──
Step 'Install'
Invoke-Msiexec (@('/i', "`"$Msi`"") + $scopeArgs) (Join-Path $LogDir "install-$scope.log")
Assert-True (Test-Path $exe) "$exe exists"
Assert-True ((Get-ChildItem $installDir -Recurse -File | Measure-Object).Count -gt 20) 'the self-contained app was installed'
Assert-True (-not (Get-ChildItem $installDir -Recurse -Filter *.pdb)) 'no .pdb files were installed'
Assert-True (Test-Path $shortcut) "Start menu shortcut $shortcut exists"
Assert-True ((Get-ShortcutAppId $shortcut) -eq 'CompositeCode.InterlinedList') 'the shortcut carries AppUserModelID CompositeCode.InterlinedList'
Assert-True (Test-Path 'Registry::HKEY_CLASSES_ROOT\interlinedlist') 'HKCR\interlinedlist exists'
Assert-True (Test-Path $classesKey) "$classesKey exists"
$command = (Get-ItemProperty "$classesKey\shell\open\command").'(default)'
Assert-True ($command -eq "`"$exe`" `"%1`"") "the URI scheme launches the app ($command)"
Assert-True ((Get-ItemProperty $classesKey).PSObject.Properties.Name -contains 'URL Protocol') 'the URI scheme is marked as a URL protocol'
$arp = Get-ArpEntry
Assert-True ($null -ne $arp) 'an Apps & Features entry exists'
Assert-True ($arp.Publisher -eq 'CompositeCode') 'the publisher is CompositeCode'
# Windows Installer keeps ARPPRODUCTICON as ProductIcon in its product registration, and only
# some versions mirror it to DisplayIcon in the Uninstall key, so accept either.
$productIcon = Get-ChildItem 'HKLM:\Software\Classes\Installer\Products', 'HKCU:\Software\Microsoft\Installer\Products' -ErrorAction SilentlyContinue |
    ForEach-Object { Get-ItemProperty $_.PSPath } |
    Where-Object { $_.ProductName -eq 'InterlinedList' -and $_.ProductIcon } | Select-Object -First 1
Assert-True (($arp.PSObject.Properties.Name -contains 'DisplayIcon') -or ($null -ne $productIcon)) 'the entry has an icon'
Assert-True ($arp.HelpLink -eq 'https://interlinedlist.com/help') 'the entry has a help link'
EndStep

# ── Launch ──
Step 'Launch the installed app in test mode'
$env:IL_TEST_MODE = '1'
$env:IL_API_BASE_URL = $ApiBaseUrl
try {
    $app = Start-Process -FilePath $exe -PassThru
    $deadline = (Get-Date).AddSeconds(90)
    while ($true) {
        if ($app.HasExited) {
            # Show why: the app's own log, then .NET Runtime / Application Error events.
            $logDir = Join-Path $env:LOCALAPPDATA 'InterlinedList\logs'
            if (Test-Path $logDir) { Get-ChildItem $logDir -Filter *.log | ForEach-Object { Write-Host "── $($_.Name)"; Get-Content $_.FullName -Tail 80 } }
            Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-5) } -ErrorAction SilentlyContinue |
                Where-Object { $_.ProviderName -in '.NET Runtime', 'Application Error', 'Windows Error Reporting' } |
                Select-Object -First 6 | ForEach-Object { Write-Host "── $($_.ProviderName) $($_.TimeCreated)"; Write-Host $_.Message }
            Fail "InterlinedList exited early with code $($app.ExitCode)"
        }
        $app.Refresh()
        if ($app.MainWindowTitle -eq 'InterlinedList') { break }
        if ((Get-Date) -gt $deadline) { Fail 'The InterlinedList window did not appear within 90 seconds' }
        Start-Sleep -Milliseconds 500
    }
    Write-Host "  ok: the main window '$($app.MainWindowTitle)' appeared (pid $($app.Id))"
    [void] $app.CloseMainWindow()
    if (-not $app.WaitForExit(20000)) {
        $app.Kill()
        Fail 'InterlinedList did not exit after its window was closed'
    }
    Write-Host '  ok: the app closed'
} finally {
    Remove-Item Env:IL_TEST_MODE, Env:IL_API_BASE_URL -ErrorAction SilentlyContinue
}
Assert-True (Test-Path $userData) "the app created $userData"
EndStep

if ($RunUiTests) {
    Step 'UI tests against the installed app'
    $env:IL_APP_EXE = $exe
    $env:IL_API_BASE_URL = $ApiBaseUrl
    try {
        dotnet test --project tests/InterlinedList.UiTests -c Release --results-directory (Join-Path $LogDir 'ui-tests') --report-trx
        if ($LASTEXITCODE -ne 0) { Fail "UI tests failed ($LASTEXITCODE)" }
    } finally {
        Remove-Item Env:IL_APP_EXE, Env:IL_API_BASE_URL -ErrorAction SilentlyContinue
    }
    EndStep
}

# ── Uninstall ──
Step 'Uninstall'
Get-Process InterlinedList -ErrorAction SilentlyContinue | Stop-Process -Force
# "Start with Windows" as the app would set it; the uninstall must remove it. (The Run key can be
# missing on a fresh profile, as it is on CI runners.)
if (-not (Test-Path $runKey)) { New-Item -Path $runKey -Force | Out-Null }
New-ItemProperty -Path $runKey -Name InterlinedList -Value "`"$exe`" --background" -PropertyType String -Force | Out-Null
Invoke-Msiexec @('/x', "`"$Msi`"", 'REMOVEUSERDATA=1') (Join-Path $LogDir "uninstall-$scope.log")
Assert-True (-not (Test-Path $exe)) "$exe was removed"
Assert-True (-not (Test-Path $installDir)) "$installDir was removed"
Assert-True (-not (Test-Path $shortcut)) 'the Start menu shortcut was removed'
Assert-True (-not (Test-Path $classesKey)) "$classesKey was removed"
Assert-True ($null -eq (Get-ArpEntry)) 'the Apps & Features entry was removed'
Assert-True ($null -eq (Get-ItemProperty -Path $runKey -Name InterlinedList -ErrorAction SilentlyContinue)) 'the Run value was removed'
Assert-True (-not (Test-Path $userData)) "REMOVEUSERDATA=1 removed $userData"
EndStep

Write-Host "[$scope] Installer smoke test passed."
