# WindowsProfile 1.1

**Windows 11 · Windows PowerShell 5.1 (64-bit) · Offline**

Use `Set-WindowsProfile.ps1` to apply the same preferences on multiple PCs. **Run it without `-Apply` first** to see what would change. The script displays messages in Polish.

[Quick start](#quick-start) · [User profile](#user-profile) · [Computer settings](#computer-settings) · [Tray icons](#tray-icons) · [Results](#results) · [Verification](#verification)

| What you want to configure | Scope | Where to run it | When to run it |
| --- | --- | --- | --- |
| Appearance, File Explorer, input and gaming | `User` (default) | The account you want to configure | Once per user |
| Power, long paths and optional policies | `Machine` | An administrator PowerShell window | Once per PC |
| Notification area icons only | `Tray` | The account that runs the apps | After new apps have started |

## Quick start

1. Open the folder containing `Set-WindowsProfile.ps1`. If you have `WindowsProfile.iso`, double-click it to mount it and open the virtual drive.
2. In File Explorer, type `powershell` in the address bar and press **Enter**.
3. Preview the changes for the signed-in user.

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\Set-WindowsProfile.ps1 -Scope User
```

Check the computer and account names in the first line. Review the [result codes](#results). Save your work and back up any preferences you may want to restore. The script does not create a backup or restore point.

**Apply the standard settings to the current account** if the preview matches what you want. To keep your wallpaper or customize pinned folders, choose a command from [User profile](#user-profile) instead.

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\Set-WindowsProfile.ps1 -Scope User -Apply
```

Sign out and back in, then run the preview again.

> **Account selection** — Running `User` or `Tray` with another administrator’s credentials changes that administrator’s profile. Run these scopes in the intended account’s own session. The optional `-ExpectedUser` parameter stops the script if the account name does not match. It accepts a username, never a password.

The commands use `RemoteSigned` for one PowerShell process. If your organization requires a signed script, use an approved signed copy. For a preview, omit `-Apply` or add `-WhatIf`. Omit `-Watch` during previews.

## User profile

The default profile uses dark mode, the dark Windows wallpaper (`img19.jpg`) and accent color `#FF0046`. It keeps existing Quick Access pins. It also configures Start, the taskbar, File Explorer, mouse and keyboard preferences, gaming options and existing tray icons.

### Choose a Quick Access layout

| Option | Effect |
| --- | --- |
| `-QuickAccess Skip` | Keep all current pins and the Screenshots folder icon. This is the default. |
| `-QuickAccess Add` | Add Downloads, Screenshots, Users and Recycle Bin. Keep other pins. |
| `-QuickAccess Exact` | Add the four folders, then try to unpin other local folders once all four are visible. |

**For an existing account**, keep the current wallpaper and add the four folders. Other user preferences still apply.

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\Set-WindowsProfile.ps1 -Scope User -KeepWallpaper -QuickAccess Add -Apply
```

**For a fresh account**, use the four-folder layout. `Exact` can remove existing pins. It leaves files and folders intact.

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\Set-WindowsProfile.ps1 -Scope User -QuickAccess Exact -Apply
```

Both `Add` and `Exact` set the Screenshots icon to `shell32.dll,127`. After signing back in, check the order **Downloads → Screenshots → Users → Recycle Bin** (*Pobrane → Zrzuty ekranu → Użytkownicy → Kosz*). You may need to pin redirected folders or the Recycle Bin manually and drag them into place.

### Customize appearance

| Option | Effect |
| --- | --- |
| `-KeepWallpaper` | Preserve your current desktop wallpaper. |
| `-Accent Requested` | Use `#FF0046` by default. Windows may adjust the displayed shade. |
| `-Accent Reference` | Use the saved Windows palette with the recorded shade `#F3003E`. |
| `-SetLockPicture` | Try to set `img100.jpg` as the lock screen image. This depends on WinRT support and device policies. |

## Computer settings

Open **Windows PowerShell** using **Run as administrator** (*Uruchom jako administrator*). Change to the folder or mounted drive containing the script. Skip this section if you only want user preferences.

> **Laptop users** — This scope selects **Best performance** (*Najlepsza wydajność*) and sets the display timeout to **Never** (*Nigdy*) on both AC and battery power. These settings can shorten battery life. The sleep timeout stays unchanged.

### Preview and apply

Preview the computer-wide changes.

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\Set-WindowsProfile.ps1 -Scope Machine
```

Apply them after reviewing the plan.

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\Set-WindowsProfile.ps1 -Scope Machine -Apply
```

This scope also enables long paths and sets the Users folder icon to `shell32.dll,170`. It leaves hibernation, the base power plan and processor limits unchanged. Restart Windows after applying machine settings.

### Optional machine switches

These switches run **alongside the standard machine settings**. Omitting a switch on a later run does not undo a previous change.

| Switch | When to use it |
| --- | --- |
| `-MachinePolicies` | Open web links in the browser and hide the lock screen image on the sign-in screen for all accounts. Sets `EnableAppUriHandlers=0` and `DisableLogonBackgroundImage=1`. |
| `-UserPolicyFor NAME` | If the user could not enable **Run as different user** in Start, keep that session signed in. Run the machine scope as administrator with `NAME` replaced by the short local username. |
| `-DisableSystemProtection` | Disable System Protection on the Windows drive. The default leaves it unchanged. |

> **Risk of losing restore points** — Applying `-DisableSystemProtection` may remove existing restore points. Check the current state with **Win + R** → `SystemPropertiesProtection.exe` before using it.

## Tray icons

After starting newly installed apps, show their registered icons without reapplying the full profile.

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\Set-WindowsProfile.ps1 -Scope Tray -Apply
```

To check for new icons every 30 seconds during the current session, run the following command and leave the window open.

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\Set-WindowsProfile.ps1 -Scope Tray -Apply -Watch
```

Press **Ctrl + C** or close the window to stop. Monitoring does not restart automatically at the next sign-in.

## Results

| Code | Meaning | What to do |
| --- | --- | --- |
| `OK` | The stored value matches. | Add `-Verbose` to see individual matches. |
| `PLAN` | The script would write a value. | Check the proposed change. Windows may already show the desired default without storing an explicit value. |
| `SET` | The script wrote a value or issued a system command. | Verify the result after signing back in or restarting. |
| `CHECK` | The setting needs a manual check. | Follow the displayed guidance. This is separate from the failure count. |
| `FAIL` | An operation failed. | Review the error. Other changes may already have been applied. |

If Windows blocks a write, check the setting in Windows Settings or the applicable management policy. Leave registry permissions intact.

## Verification

After a new sign-in for `User` or a restart for `Machine`, repeat the same command without `-Apply` or `-Watch`. Check only the sections you applied. The preview cannot confirm every visual result.

### Desktop and navigation

- [ ] **Appearance** — Windows and apps use dark mode. Transparency is off. Accent color is off on Start, the taskbar, title bars and window borders. The desktop Recycle Bin is hidden.
- [ ] **Wallpaper and sounds** — Check the desktop image and the Windows default sound scheme under **Win + R** → `mmsys.cpl`. The script leaves the full `.theme` file in place.
- [ ] **Start** — Recently added and frequently used apps, recent files, tips and account notifications are off. Only Settings appears beside the power button.
- [ ] **Taskbar** — Icons are centered. Search, Task View, Widgets and Resume are hidden. **End task** (*Zakończ zadanie*) is available. Check tray icons after launching your apps.
- [ ] **File Explorer** — File extensions, hidden files, empty drives and the full title-bar path are visible. Protected system file visibility is unchanged. Recent files and frequent folders are hidden. Review the selected Quick Access layout.

### System, input and gaming

- [ ] **Power** — Verify both power sources where available. Check the battery percentage on supported devices and confirm the sleep timeout separately.
- [ ] **System** — Storage Sense, Nearby sharing, clipboard history, mobile device access and Resume are off. **Alt + Tab** shows windows without app tabs.
- [ ] **Input** — Enhance pointer precision and the five-Shift Sticky Keys shortcut are off. Other Sticky Keys options are preserved.
- [ ] **Gaming** — Game Mode and optimizations for windowed games are on. Background recording, the controller shortcut for Game Bar and the View + Menu guide shortcut are off.
- [ ] **Lighting** — Both Dynamic Lighting options are off. Test the connected peripherals.

### Settings to review manually

Press **Win + R** and enter each command.

| Command | What to check |
| --- | --- |
| `ms-settings:appactions` | Under **Apps → Actions** (*Aplikacje → Akcje*), turn off each available provider manually. The list depends on installed apps and the Windows build. |
| `ms-settings:lockscreen` | Select **Picture** (*Obraz*), the default Windows image and status **None** (*Brak*). Turn off tips. If you applied `-MachinePolicies`, also check that the sign-in background is hidden. Test with **Win + L**. |
| `ms-settings:appsforwebsites` | If you applied `-MachinePolicies`, verify that web links open in the browser. The script leaves protected `UserChoice` records intact. |

---

**Compatibility** — WindowsProfile 1.1 was checked with Windows PowerShell 5.1 using settings from Windows 11 build `26300.9457`. Available controls and visual results can vary across builds and hardware.

