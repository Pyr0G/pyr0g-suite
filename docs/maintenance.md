# Maintainer guide

The repository builds on Windows x64 with PowerShell 7 and the .NET 10 SDK. Open the root of the checkout in a terminal. The Windows application uses WPF and an out-of-process WinGet connection. Use a standard user account. Neither the app nor the catalog publisher needs a copy of the original utility collection.

## Layout and branding

* `src/Hub.Desktop` contains WPF views, commands, the sequential job queue and per-user settings.
* `src/Hub.Core` defines the catalog and release policy. `Hub.Windows` queries Windows and WinGet. `Hub.Install` verifies downloads, stages portable releases and runs setup programs.
* `catalog` contains one public JSON file per utility. `tools/Hub.Catalog` resolves publisher feeds and produces signed snapshots. `packaging` contains the Windows packaging and verification scripts.

Change the product, publisher and GitHub URL in `config/Brand.props`. Change `config/Mark.xaml` and run `pwsh -STA -File packaging/New-Icon.ps1` to update the application icon. Colors live in `src/Hub.Desktop/Theme.xaml`. After renaming, check the README download URL. Keep the Inno AppId and the per-user data folder stable so users retain their settings.

The private reference folder is ignored. Never add utility archives, installers, credentials or private keys to Git. Packaging uses a fresh publish directory with an allowlist.

## Add a utility

Copy a similar definition to `catalog/<id>.json`. Keep the ID unique and stable across renames. For example, a Windows installer managed by WinGet can use the following shape.

```json
{
  "id": "example",
  "name": "Example",
  "category": "Monitor",
  "description": "View system statistics.",
  "website": "https://example.org/download/",
  "format": "Installer",
  "executables": ["Example.exe"],
  "registryNames": ["Example"],
  "paths": ["%ProgramFiles%\\Example\\Example.exe"],
  "winGetId": "Publisher.Example"
}
```

Replace the example fields with actual values. Check the exact package ID, x64 installer, edition and channel. Use the actual installed executable name, not the setup filename. Keep the preferred launcher first. Registry names accept common trailing version and architecture labels.

| Format | Handling |
| --- | --- |
| `Installer` | Standard Windows installation, including EXE or MSI |
| `InstallerZip` | Extract the named setup file from the verified ZIP |
| `PortableExe`, `PortableZip` | Stage a versioned copy under the user's Apps folder |
| `PortableApps` | Prefill a staging folder and verify the resulting launcher after the wizard |
| `Manual` | Open the specified site after confirmation and allow local association |

A WinGet ID can be detection-only with `useWinGet: false`. Use `stableVersion` to constrain WinGet for mixed stable and beta channels. When release numbers match, WinGet wins. An unknown installed version suppresses automatic update suggestions. The UI shows initials for absent programs and extracts icons from installed executables when available.

For a direct source, list every approved HTTPS host, the initial release URL, byte length and SHA-256, plus the Authenticode signer when available. Choose a trusted resolver in `Feeds.cs`. A GitHub resolver requires a designated repository, tag prefix, asset name and upstream SHA-256 digest. Publisher-specific resolvers must reject ambiguous assets and changes of domain or format. Keep executable selection and URL construction in reviewed definitions and code. Do not put shell commands into the catalog.

Run the checks below. Test the new program in a disposable Windows VM, including installation, launch, upgrade, cancellation and offline detection. Merge the reviewed definitions before running the catalog workflow. Definitions supported by the existing client can ship through the signed catalog alone. Changes to desktop code, package formats or the verification key require an application release.

## Validation

```powershell
dotnet build Hub.slnx -c Release -warnaserror
dotnet run -c Release --project tests/Hub.Tests
dotnet run -c Release --project src/Hub.Windows/tests
dotnet run -c Release --project src/Hub.Install.Tests
dotnet run -c Release --project tools/Hub.Catalog -- self-test catalog
```

The following optional checks contact upstream services. The installer harness downloads large packages to temporary storage and intercepts setup launches. The WPF harness renders the current computer's library in an isolated profile. Its screenshots can reveal which programs are installed.

```powershell
dotnet run -c Release --project tests/Hub.Tests -- --online --screenshots
dotnet run -c Release --project src/Hub.Windows/tests -- --online
dotnet run -c Release --project src/Hub.Install.Tests -- --online
dotnet run -c Release --project tools/Hub.Catalog -- check catalog
dotnet run -c Release --project tools/Hub.Catalog -- refresh catalog artifacts/candidate.json
```

On fresh Windows 10 22H2 and Windows 11 x64 VMs, run `./packaging/Test-Setup.ps1 -Setup artifacts/Pyr0G-Toolkit-Setup-x64.exe` to install, start and uninstall the packaged application. Then test a normal interactive installation, skip setup, reopen setup, install one portable and one conventional program, verify their launch paths and check the offline state. Confirm that installing the launcher never installs a utility. The CI smoke test runs on a disposable Windows Server runner. The desktop OS checks are separate.

## Catalog signing

The app starts with bundled metadata and accepts only newer ECDSA-signed snapshots verified by `config/catalog.pub`. A failed refresh leaves the previous snapshot in place. WinGet queries run independently on each PC.

The original signing key is protected with Windows DPAPI for the creating account in `%LOCALAPPDATA%\Pyr0G-Toolkit-Publishing\catalog.dpapi`. If your key is in a different folder, pass that folder to `Sign-Catalog.ps1` with `-KeyFolder`. Keep an appropriate private backup. A new publisher or fork needs a new key pair and a new build. In a separate fork, remove the old public key deliberately, then run `./packaging/New-CatalogKey.ps1` on a Windows machine with an empty key folder. Commit only the new public key.

For local verification after a refresh, run `./packaging/Sign-Catalog.ps1 -Candidate artifacts/candidate.json`. This writes a verified `artifacts/catalog.json` without printing the private key.

To enable unattended publishing, create a GitHub Actions environment named `catalog-signing` restricted to the protected `main` branch. Use an authenticated GitHub CLI under the account holding the signing key. Verify the destination in `config/Brand.props` and run `./packaging/Sign-Catalog.ps1 -ConfigureGitHub` once. The helper supplies the key to `gh secret set` over standard input as the environment secret `CATALOG_PRIVATE_KEY`. Limit repository write access and review changes to signing code and workflows.

The **Refresh signed catalog** workflow runs daily at 04:27 UTC or on manual dispatch. The first job resolves and validates releases. The protected signing job revalidates the candidate against the repository and publishes `catalog.json` on the separate `catalog` prerelease. Review workflow warnings when a version changes unexpectedly, a hash or signer fails, or a provider changes its site. Update the resolver and its fixtures before retrying. Never disable verification to work around an upstream failure.

## Application releases

Run `./packaging/Build.ps1` for a local setup and checksum. The **Windows application** workflow tests changes on pull requests and pushes to main. Pushing a reviewed `vMAJOR.MINOR.PATCH` tag runs those checks and publishes the installer and checksum to GitHub Releases. The catalog release is separate and never becomes the latest application release. The ECDSA catalog key does not sign Windows binaries. Use a separate Windows code-signing certificate if distributing Authenticode-signed installers.

On a Windows release machine with a trusted code-signing certificate in the current user's personal store and [SignTool](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool) on PATH, pass `-SigningThumbprint` to `Build.ps1`. The script signs and verifies the launcher and its project DLLs and uses [Inno Setup signing](https://jrsoftware.org/ishelp/topic_setup_signtool.htm) for setup and uninstall. The default CI build has no certificate. Some Windows policies may block unsigned applications.
