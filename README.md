<div align="center">
<img src="src/PhotoDesk.App/Assets/AppIcon.png" width="84" alt="PhotoDesk">

# PhotoDesk Public

**English** · [Русский](README.ru.md)

Browse your Immich library on Windows and send photos from Android. Review a shoot with keyboard shortcuts, find people and places, and revisit cached photos offline.

**[↓ Windows EXE](https://github.com/dmylnikov797/PhotoDesk-Public/releases/download/preview-1/PhotoDesk-Setup-1.3.30.exe)** &nbsp; · &nbsp; **[↓ Android APK](https://github.com/dmylnikov797/PhotoDesk-Public/releases/download/preview-1/PhotoDesk-Android-1.2.0.apk)** &nbsp; · &nbsp; [SHA-256](https://github.com/dmylnikov797/PhotoDesk-Public/releases/download/preview-1/SHA256SUMS.txt) &nbsp; · &nbsp; [Release notes](https://github.com/dmylnikov797/PhotoDesk-Public/releases/tag/preview-1)

</div>

> **Public preview** · Independent client. Requires an existing Immich server and account. Use a test library first. The Windows installer is unsigned. The Android APK is signed but has not been tested on a device.

## Inside PhotoDesk

| Upload queue | Search filters |
| :---: | :---: |
| [![Upload](docs/screenshots/upload.png)](docs/screenshots/upload.png) | [![Search](docs/screenshots/search.png)](docs/screenshots/search.png) |
| First sign-in | Settings in Russian |
| [![Sign in](docs/screenshots/login.png)](docs/screenshots/login.png) | [![Settings](docs/screenshots/settings-ru.png)](docs/screenshots/settings-ru.png) |

_Windows screenshots from a clean profile and demo mode. Select an image to open it at full size._

## What you can do

| Windows and Android | Windows | Android |
| --- | --- | --- |
| Browse the timeline, albums, people and favorites | Review photos side by side and rate them with keys 1–5 | Share selected files to PhotoDesk from another app |
| Search by date and location, explore an offline map | Drag in folders, check for duplicates in Immich and confirm the upload | Optionally upload camera photos and videos in the background |
| Switch between English and Russian, browse cached previews offline | Crop, rotate and save an enhanced JPEG copy | Restrict camera uploads to Wi-Fi or charging |

## Install

### Windows 10 version 1809 or later · x64

1. Download the EXE above and verify its SHA-256 against the checksums in this release. In PowerShell, run `Get-FileHash .\PhotoDesk-Setup-1.3.30.exe` from the download folder.
2. Run the installer for your Windows account. No administrator access is required. Windows may show an unknown publisher warning. Only proceed if you trust the source.
3. Open PhotoDesk from Start. The map requires Microsoft Edge WebView2 Runtime.

### Android 8 or later · ARM64 or x86-64

1. Download the APK above on the phone and verify the checksum. On a computer you can use `Get-FileHash .\PhotoDesk-Android-1.2.0.apk`.
2. Open it from Downloads. If Android asks, allow installation from that file manager for this installation only. Revoke the permission afterwards.
3. Open PhotoDesk Public. Grant media access only for features you use. A previous debug build uses a different signing key. Back up unsent files before removing a conflicting test installation.

## Connect to Immich

1. Enter the base address you use to open Immich, for example `https://photos.example.com`. Replace the example with your own address. One address is enough. If you enter both, the app tries the home network first.
2. Use HTTPS for remote access. Plain HTTP on a local network exposes credentials and media in transit. Use your Immich email and password to sign in.
3. Let the initial sync finish before using offline filters. Check one small upload in the Immich web app before adding a folder or enabling camera uploads.
4. On Android, open **Settings → Upload the phone's pictures** to enable camera uploads. Choose Wi-Fi only or charging only as needed. On Windows, open **Upload** and drop in a folder to review the duplicate check.
5. Under **Settings → Language**, choose English or Русский and restart PhotoDesk. English is the default. Android can also follow the device language.

### Troubleshooting and privacy

- **Cannot connect?** Open the same address in the device browser. Check the certificate, network and port. On a phone, localhost refers to the phone.
- **No map detail?** Country outlines work offline. Enabling OpenStreetMap tiles shares your IP and visible map area with the tile provider.
- **Signing out** leaves cached media on disk. Install updates manually from Releases, using the same signing identity on Android. See [Privacy](PRIVACY.md).

## Build from source

On Windows, install the .NET 8 SDK for desktop and .NET 10 with MAUI Android, Android SDK 36 and JDK 17 for mobile. Run from the repository root in PowerShell.

```powershell
dotnet run --project tests/CoreSmoke -c Release
.\tools\build-installer.ps1
.\tools\build-apk.ps1 -Configuration Debug
python tools/i18n.py check
python tools/audit-public.py
```

For a signed Android build, supply your own external keystore through `-KeyStore`, `-KeyAlias` and the `PHOTODESK_PUBLIC_KEY_PASS` environment variable. Keep keys outside Git.

[GPL v3](LICENSE) · [Third-party notices](docs/CREDITS.md) · [Issues](https://github.com/dmylnikov797/PhotoDesk-Public/issues)

When reporting a problem, include the app version, OS and steps to reproduce. Remove server addresses, personal photos and credentials.
