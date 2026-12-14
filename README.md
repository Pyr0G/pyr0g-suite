# Pyr0G Toolkit

A Windows launcher for 31 utilities across 11 categories. Install the launcher once, choose what to download and keep using your existing programs.

[![Download for Windows x64](https://img.shields.io/badge/Download-Windows%20x64-ff0046?style=for-the-badge)](https://github.com/Pyr0G/pyr0g-toolkit/releases/latest/download/Pyr0G-Toolkit-Setup-x64.exe)

The button points to the latest published application release. Before the first release, use the [build instructions](#build-from-source).

## Get started

1. Run `Pyr0G-Toolkit-Setup-x64.exe` on Windows 10 22H2 or Windows 11 x64. The installer contains the launcher and its .NET runtime. It installs no utilities.
2. Select individual programs or whole categories in **Quick installation**. Choose **Skip** to open the library immediately. You can reopen Quick installation from the sidebar.
3. Use **Download** to install a utility or **Launch** to open it. Installers may request administrator permission, license acceptance or additional components.
4. Search with **Ctrl+F**, filter by category and installation status, reverse alphabetical order or switch between list and grid.

The library recognizes Windows installations and managed portable applications. For a program in a custom folder, use **… → Locate executable**. Use **Forget linked location** to return to automatic detection. The Sysinternals entry opens a searchable tool picker.

## Updates

The app checks for compatible releases at startup and when you select **Check for updates**. You can always launch an installed tool without updating it. **… → Skip this version** dismisses a single update. **Restore skipped updates** brings skipped releases back.

The launcher uses WinGet and a signed catalog of verified publisher and GitHub downloads. It can still open local applications offline. Some tools require [Microsoft App Installer](https://learn.microsoft.com/en-us/windows/package-manager/winget/) for automatic installation. When a compatible package is unavailable, the library offers a website link.

* Revo Uninstaller, Revo Registry Cleaner and O&O ShutUp10 use their free editions. The launcher includes no personal licenses, installers or presets.
* AMDVBFlash and NVIDIA NVFlash use clearly labeled third-party TechPowerUp pages. Download and unpack them yourself, then link the executable.
* Linked copies and programs installed in a different format stay under your control. Their update action opens the download page.
* Some portable programs need additional Windows components. FurMark may require the x64 Visual C++ runtime. Wireshark requires Npcap for live capture. Keep the suggested destination in the Wireshark Portable wizard.

Settings, signed metadata and portable tools live under `%LOCALAPPDATA%\Pyr0G\UtilityHub`. The uninstaller removes the launcher and leaves these files and separately installed utilities in place. The app has no background service or telemetry backend.

## Build from source

Use Windows x64, PowerShell 7 and the .NET 10 SDK. Open PowerShell in the repository root.

```powershell
dotnet build Hub.slnx -c Release
dotnet run --project src/Hub.Desktop -c Release
./packaging/Build.ps1
```

The packaging script verifies the pinned Inno Setup compiler and creates the self-contained installer and SHA-256 file under `artifacts`. The application installer is currently unsigned. The catalog has its own ECDSA signature.

See the [maintainer guide](docs/maintenance.md) to add a utility, run the tests, manage the signing key or publish a release.
