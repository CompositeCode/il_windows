# InterlinedList installer

The Windows Installer package (MSI) and setup bundle for InterlinedList for Windows (spec §15).
Built with the [WiX Toolset](https://wixtoolset.org) v6 MSBuild SDK, on Windows only.

| Project | Output |
|---|---|
| `InterlinedList.Installer.wixproj` | `InterlinedList-{version}-x64.msi`, `InterlinedList-{version}-arm64.msi` |
| `Bundle/InterlinedList.Bundle.wixproj` | `InterlinedList-Setup-{version}.exe`: installs the WebView2 Runtime when it's missing, then the MSI for the machine (x64 or ARM64) |

## Build

From the repository root, in PowerShell on Windows (the .NET 10 SDK is the only prerequisite;
WiX comes from NuGet):

```powershell
$version = "0.1.0"

# 1. Self-contained publish of the app, per architecture
dotnet publish src/InterlinedList.App/InterlinedList.App.csproj -c Release -p:Platform=x64   -o artifacts/app-x64
dotnet publish src/InterlinedList.App/InterlinedList.App.csproj -c Release -p:Platform=ARM64 -o artifacts/app-arm64

# 2. One MSI per architecture, harvested from the publish folder
dotnet build src/InterlinedList.Installer/InterlinedList.Installer.wixproj -c Release -p:Platform=x64   -p:AppPublishDir=$PWD/artifacts/app-x64   -p:ProductVersion=$version
dotnet build src/InterlinedList.Installer/InterlinedList.Installer.wixproj -c Release -p:Platform=ARM64 -p:AppPublishDir=$PWD/artifacts/app-arm64 -p:ProductVersion=$version
#    → src/InterlinedList.Installer/bin/x64/Release/InterlinedList-0.1.0-x64.msi
#    → src/InterlinedList.Installer/bin/ARM64/Release/InterlinedList-0.1.0-arm64.msi

# 3. The setup bundle (downloads the WebView2 bootstrapper unless -p:WebView2Bootstrapper=<exe> is given)
dotnet build src/InterlinedList.Installer/Bundle/InterlinedList.Bundle.wixproj -c Release -p:ProductVersion=$version `
  -p:MsiX64=$PWD/src/InterlinedList.Installer/bin/x64/Release/InterlinedList-$version-x64.msi `
  -p:MsiArm64=$PWD/src/InterlinedList.Installer/bin/ARM64/Release/InterlinedList-$version-arm64.msi
#    → src/InterlinedList.Installer/Bundle/bin/x86/Release/InterlinedList-Setup-0.1.0.exe
```

`ProductVersion` defaults to `<Version>` in `Directory.Build.props`. Every release must bump it:
the MSI uses a stable `UpgradeCode` with `MajorUpgrade`, so a higher version replaces the old one
and a lower version is refused.

## Install

| Command | Result |
|---|---|
| `msiexec /i InterlinedList-0.1.0-x64.msi` | Per-machine (default) to `C:\Program Files\InterlinedList\` (needs admin) |
| `msiexec /i InterlinedList-0.1.0-x64.msi ALLUSERS=2 MSIINSTALLPERUSER=1` | Per-user to `%LOCALAPPDATA%\Programs\InterlinedList\` (the package is marked per-machine, so locked-down machines may still ask for elevation) |
| `… DESKTOPSHORTCUT=1` | Also a desktop shortcut (off by default; remembered on upgrade, `DESKTOPSHORTCUT=0` removes it) |
| `… /qn /l*v install.log` | Silent, with a verbose log |
| `InterlinedList-Setup-0.1.0.exe [/quiet] [DesktopShortcut=1]` | WebView2 if needed, then the per-machine MSI |

The MSI installs:

- the self-contained app (every file in the publish folder except `.pdb`s);
- a Start menu shortcut **InterlinedList** with `System.AppUserModel.ID = CompositeCode.InterlinedList`, needed for toasts from an unpackaged app;
- the `interlinedlist:` URI scheme (`HKCR\interlinedlist`, which is `HKLM\Software\Classes` per-machine and `HKCU\Software\Classes` per-user) launching `"…\InterlinedList.exe" "%1"`;
- an Apps & Features entry: publisher CompositeCode, icon, help and about links, update link, estimated size.

The plain MSI requires the Microsoft Edge WebView2 Runtime (present on Windows 11) and stops with
a message if it's missing. Enterprise deployments that install WebView2 separately, after the MSI,
can pass `SKIPWEBVIEW2CHECK=1`.

## Uninstall

Settings → Apps, Programs and Features, `msiexec /x InterlinedList-0.1.0-x64.msi /qn`, or
`msiexec /x {ProductCode}`. This removes the program files, shortcuts, the URI scheme, and, for the
person uninstalling, the "Start with Windows" `Run` value and the app's toast registration under
`HKCU\Software\Classes\AppUserModelId\CompositeCode.InterlinedList`.

User data (`%LOCALAPPDATA%\InterlinedList`: account caches and logs) stays by default. To remove
the current user's data too:

```powershell
msiexec /x InterlinedList-0.1.0-x64.msi REMOVEUSERDATA=1
```

Signed-in accounts live in Windows Credential Manager; the app's **Settings → App → Sign out of all
accounts and remove local data** clears those before uninstalling.

## Signing

Release builds sign the app's EXE and DLLs before harvesting, then the MSIs, then the bundle engine
and bundle (`.github/workflows/release.yml`, skipped when the `SIGNING_CERT_BASE64` secret isn't
set). Unsigned builds are for development only.

## Notes

- **WiX version.** The projects use WiX v6.0.2. WiX v7 refuses to build until its Open Source
  Maintenance Fee EULA is accepted (`<AcceptEula>wix7</AcceptEula>` or `wix eula accept wix7`).
  The same OSMF EULA covers the v6 binary releases too, and revenue-generating users owe the fee
  either way, so it's a licensing decision for the project owner, not a technical one.
- **Toast activation.** The app registers its notification COM activator at run time
  (`AppNotificationManager.Register()`); the installer only provides the shortcut's AppUserModelID
  and removes the per-user registration on uninstall.
- WiX only runs on Windows. On other systems the projects restore but don't build.
