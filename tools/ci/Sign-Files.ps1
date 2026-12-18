<#
.SYNOPSIS
  Authenticode-signs files (SHA-256, RFC 3161 timestamp) with the PFX in SIGNING_CERT_BASE64 /
  SIGNING_CERT_PASSWORD (spec §15.4).

.PARAMETER Path
  A file, or a folder searched recursively with -Include.
.PARAMETER Include
  File name patterns when Path is a folder.
.PARAMETER OnlyUnsigned
  Skip files that already carry a valid signature (third-party and Windows App SDK binaries).

.EXAMPLE
  ./tools/ci/Sign-Files.ps1 -Path artifacts/app-x64 -Include InterlinedList.exe, InterlinedList*.dll -OnlyUnsigned
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Path,
    [string[]] $Include = @('*.exe', '*.dll', '*.msi'),
    [switch] $OnlyUnsigned,
    [string] $TimestampUrl = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'

if (-not $env:SIGNING_CERT_BASE64) { throw 'SIGNING_CERT_BASE64 is not set.' }

$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
    Sort-Object { [version]($_.Directory.Parent.Name) } -Descending | Select-Object -First 1
if (-not $signtool) { throw 'signtool.exe was not found (Windows SDK).' }

$files = if (Test-Path $Path -PathType Leaf) {
    @(Get-Item $Path)
} else {
    @(Get-ChildItem $Path -Recurse -File -Include $Include)
}
if ($OnlyUnsigned) {
    $files = @($files | Where-Object { (Get-AuthenticodeSignature $_.FullName).Status -eq 'NotSigned' })
}
if ($files.Count -eq 0) {
    Write-Host 'Nothing to sign.'
    return
}

$pfx = Join-Path ([IO.Path]::GetTempPath()) ("sign-" + [guid]::NewGuid().ToString('N') + '.pfx')
[IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($env:SIGNING_CERT_BASE64))
try {
    foreach ($batch in ($files | ForEach-Object -Begin { $i = 0 } -Process { [pscustomobject]@{ Group = [math]::Floor($i++ / 50); File = $_ } } | Group-Object Group)) {
        $paths = $batch.Group | ForEach-Object { $_.File.FullName }
        $arguments = @('sign', '/fd', 'SHA256', '/tr', $TimestampUrl, '/td', 'SHA256', '/f', $pfx)
        if ($env:SIGNING_CERT_PASSWORD) { $arguments += @('/p', $env:SIGNING_CERT_PASSWORD) }
        & $signtool.FullName @arguments @paths
        if ($LASTEXITCODE -ne 0) { throw "signtool failed with $LASTEXITCODE" }
    }
    foreach ($f in $files) {
        $status = (Get-AuthenticodeSignature $f.FullName).Status
        # Valid for a trusted OV/EV certificate; UnknownError only when the chain isn't trusted on this machine.
        if ($status -in 'NotSigned', 'HashMismatch', 'Incompatible') { throw "$($f.Name) signature status is $status" }
        Write-Host "Signed $($f.FullName)"
    }
} finally {
    Remove-Item $pfx -Force -ErrorAction SilentlyContinue
}
