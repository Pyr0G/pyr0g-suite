#requires -Version 5.1
<#
.SYNOPSIS
  Windows 11 | Ustawienia systemu i profilu użytkownika, wersja 1.1.
.DESCRIPTION
  Uruchom w 64-bitowym Windows PowerShell 5.1. Domyślnie skrypt pokazuje
  plan zmian dla bieżącego konta. Dodaj -Apply, aby wykonać zapis.
  Machine wymaga przy zapisie uprawnień administratora. User i Tray dotyczą
  aktualnie zalogowanej osoby. Przed zapisem sprawdź nazwę komputera i konta.
  Skrypt nie wymusza restartu ani wylogowania i nie zmienia zasad wykonywania.
.PARAMETER Scope
  User modyfikuje bieżący profil. Machine konfiguruje komputer.
  Tray pokazuje zarejestrowane ikony w obszarze powiadomień.
.PARAMETER ExpectedUser
  Opcjonalna nazwa konta. Skrypt zatrzyma się, jeśli bieżące konto jest inne.
.PARAMETER Apply
  Zapisuje zmiany. Bez tego parametru działa tylko podgląd.
.PARAMETER MachinePolicies
  Na całym komputerze otwiera łącza WWW w przeglądarce i ukrywa obraz przy logowaniu.
.PARAMETER UserPolicyFor
  Dotyczy zalogowanego lokalnego użytkownika. Dodaje opcję uruchamiania
  jako inny użytkownik w Start wraz z pozostałymi operacjami zakresu Machine.
.PARAMETER DisableSystemProtection
  Wyłącza ochronę dysku systemowego. Może usunąć istniejące punkty przywracania.
.PARAMETER QuickAccess
  Skip pozostawia przypięcia, Add dodaje foldery, Exact może odpiąć pozostałe.
.PARAMETER Accent
  Requested ustawia #FF0046. Reference przywraca zapisaną paletę z odcieniem #F3003E.
.PARAMETER KeepWallpaper
  Zachowuje bieżącą tapetę pulpitu.
.PARAMETER SetLockPicture
  Próbuje wybrać systemowy obraz img100.jpg dla ekranu blokady.
.PARAMETER Watch
  W trybie Tray z -Apply ponawia sprawdzenie ikon co 30 sekund do zamknięcia okna.
.EXAMPLE
  .\Set-WindowsProfile.ps1 -Scope User
.EXAMPLE
  .\Set-WindowsProfile.ps1 -Scope User -KeepWallpaper -QuickAccess Add -Apply
.EXAMPLE
  .\Set-WindowsProfile.ps1 -Scope Machine -MachinePolicies -Apply
.EXAMPLE
  .\Set-WindowsProfile.ps1 -Scope Tray -Watch -Apply
#>
[CmdletBinding(SupportsShouldProcess=$true,ConfirmImpact='Medium')]
param(
    [ValidateSet('Machine','User','Tray')][string]$Scope = 'User',
    [string]$ExpectedUser,
    [switch]$Apply,
    [switch]$MachinePolicies,
    [string]$UserPolicyFor,
    [switch]$DisableSystemProtection,
    [ValidateSet('Skip','Add','Exact')][string]$QuickAccess = 'Skip',
    [ValidateSet('Requested','Reference')][string]$Accent = 'Requested',
    [switch]$KeepWallpaper,
    [switch]$SetLockPicture,
    [switch]$Watch
)
Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitProcess) { throw 'Wymagany 64-bitowy PowerShell w Windows.' }
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$isAdmin = ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$current = ($identity.Name -split '\\')[-1]
$build = [int][Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion','CurrentBuild','0')
if ($build -lt 22000) { throw 'Ten profil jest przeznaczony dla Windows 11.' }
if ($ExpectedUser -and ($ExpectedUser -ne $current) -and ($ExpectedUser -ne $identity.Name)) { throw "Inne konto niż oczekiwane. Aktywne konto to $($identity.Name)." }
if ($Scope -ne 'Machine' -and ($MachinePolicies -or $DisableSystemProtection -or $UserPolicyFor)) { throw 'Opcje ustawień komputera wymagają -Scope Machine.' }
if ($Scope -ne 'User' -and ($QuickAccess -ne 'Skip' -or $KeepWallpaper -or $SetLockPicture -or $PSBoundParameters.ContainsKey('Accent'))) { throw 'Opcje profilu wymagają -Scope User.' }
if ($Watch -and ($Scope -ne 'Tray' -or !$Apply -or $WhatIfPreference)) { throw 'Monitor ikon wymaga -Scope Tray -Apply -Watch.' }
if ($Scope -ne 'Machine' -and ($identity.IsSystem -or [Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0)) { throw 'Zaloguj się interaktywnie na docelowe konto.' }
$machine = $env:COMPUTERNAME
$write = $false
if ($Apply) { $write = $PSCmdlet.ShouldProcess("$machine / $($identity.Name) / $Scope", 'Zastosuj ustawienia systemu Windows i profilu') }
if ($write -and $Scope -eq 'Machine' -and !$isAdmin) { throw 'Uruchom Windows PowerShell jako administrator w systemie docelowym.' }
if ($write -and $DisableSystemProtection -and $PSVersionTable.PSEdition -ne 'Desktop') { throw 'Do obsługi ochrony systemu użyj Windows PowerShell 5.1.' }
$stats = @{ OK=0; PLAN=0; SET=0; CHECK=0; FAIL=0 }
function Report([string]$State,[string]$Label,[string]$Detail='') {
    $stats[$State]++
    if ($State -eq 'OK') { Write-Verbose "OK | $Label"; return }
    $msg = "[$State] $Label"
    if ($Detail) { $msg += " | $Detail" }
    Write-Host $msg
}
function Run-Step([string]$Label,[scriptblock]$Action) {
    try { & $Action } catch { Report FAIL $Label $_.Exception.Message }
}
function Read-Reg([string]$Path,[string]$Name) {
    $key = $null
    try {
        $parts = $Path.Split('\',2)
        $root = switch ($parts[0]) {
            'HKCU' { [Microsoft.Win32.Registry]::CurrentUser }
            'HKLM' { [Microsoft.Win32.Registry]::LocalMachine }
            'HKU'  { [Microsoft.Win32.Registry]::Users }
            default { throw 'Nieznana gałąź rejestru.' }
        }
        $key = $root.OpenSubKey($parts[1],$false)
        if ($null -eq $key) { return $null }
        $val = $key.GetValue($Name,$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ($null -eq $val) { return $null }
        [pscustomobject]@{ Type=$key.GetValueKind($Name).ToString(); Value=$val }
    } finally { if ($null -ne $key) { $key.Dispose() } }
}
function Write-Reg([string]$Path,[string]$Name,$Value,[string]$Kind) {
    $parts = $Path.Split('\',2)
    if ($Scope -eq 'Machine' -and $parts[0] -eq 'HKLM') { $root=[Microsoft.Win32.Registry]::LocalMachine }
    elseif ($Scope -eq 'Machine' -and $script:userSid -and $parts[0] -eq 'HKU' -and $parts[1].StartsWith("$script:userSid\")) {
        $root=[Microsoft.Win32.Registry]::Users
        if (!($root.GetSubKeyNames() -contains $script:userSid)) { throw 'Profil użytkownika nie jest załadowany.' }
    } elseif ($Scope -ne 'Machine' -and $parts[0] -eq 'HKCU') { $root=[Microsoft.Win32.Registry]::CurrentUser }
    else { throw "Niezgodny zakres zapisu $Path" }
    $key = $root.CreateSubKey($parts[1])
    try { $key.SetValue($Name,$Value,[Microsoft.Win32.RegistryValueKind]$Kind) } finally { $key.Dispose() }
}
function Matches-Reg($Item,$Value,[string]$Kind) {
    if ($null -eq $Item -or $Item.Type -ne $Kind) { return $false }
    if ($Kind -eq 'Binary') { return [Convert]::ToBase64String($Item.Value) -ceq [Convert]::ToBase64String($Value) }
    return $Item.Value -eq $Value
}
function Pref([string]$Path,[string]$Name,$Value,[string]$Kind='DWord') {
    $label = "$Path\$Name"
    try {
        $old = Read-Reg $Path $Name
        if (Matches-Reg $old $Value $Kind) { Report OK $label; return }
        if (!$write) {
            $goal = if ($Kind -eq 'Binary') { [BitConverter]::ToString($Value) }
                    elseif ($Kind -eq 'DWord' -and [int]$Value -lt 0) { '0x{0:X8}' -f [int]$Value }
                    else { [string]$Value }
            Report PLAN $label "cel = $goal"; return
        }
        Write-Reg $Path $Name $Value $Kind
        if (!(Matches-Reg (Read-Reg $Path $Name) $Value $Kind)) { throw 'Odczyt po zapisie różni się od wartości docelowej.' }
        Report SET $label
    } catch {
        if ($write -and $Name -eq 'ShowRunAsDifferentUserInStart' -and $Scope -eq 'User') {
            Report CHECK $label "Zostaw otwartą sesję. Administrator może użyć -Scope Machine -UserPolicyFor $current -Apply. $($_.Exception.Message)"
        } elseif ($write -and $Name -eq 'TaskbarDa') {
            Report CHECK $label 'Wyłącz Widżety w Ustawieniach paska zadań. Nie zmieniaj uprawnień klucza.'
        } else { Report FAIL $label $_.Exception.Message }
    }
}
function DWords([string]$Path,[System.Collections.IDictionary]$Values) {
    foreach ($pair in $Values.GetEnumerator()) { Pref $Path $pair.Key ([int]$pair.Value) }
}
function Update-Graphics([string]$Settings) {
    # Nie nadpisuj ustawień VRR, HDR ani preferencji poszczególnych gier.
    $rx = [regex]'(?i)(^|;)\s*SwapEffectUpgradeEnable\s*=[^;]*'
    if ($rx.IsMatch($Settings)) { return $rx.Replace($Settings,'$1SwapEffectUpgradeEnable=1') }
    if ($Settings -and !$Settings.EndsWith(';')) { $Settings += ';' }
    return $Settings + 'SwapEffectUpgradeEnable=1;'
}
function Set-UserPolicy([string]$Root) {
    Pref "$Root\Software\Policies\Microsoft\Windows\Explorer" 'ShowRunAsDifferentUserInStart' 1
}
function Set-UserPreferences {
    $ms = 'HKCU\Software\Microsoft'
    $cv = "$ms\Windows\CurrentVersion"
    $ex = "$cv\Explorer"
    DWords "$ex\Advanced" ([ordered]@{
        Hidden=1; HideFileExt=0; HideDrivesWithNoMedia=0; MultiTaskingAltTabFilter=3
        IsBatteryPercentageEnabled=1; Start_TrackDocs=0; Start_IrisRecommendations=0
        Start_AccountNotifications=0; TaskbarAl=1; ShowTaskViewButton=0; TaskbarDa=0
        IsEnabled=0 # Wznów na pasku zadań, osobno od Wznów w systemie
    })
    # Hidden=1 pokazuje pliki ukryte. Nie zmieniaj widoczności chronionych plików systemowych.
    Pref "$ex\Advanced\TaskbarDeveloperSettings" TaskbarEndTask 1
    Pref "$ex\CabinetState" FullPath 1
    DWords $ex @{ShowRecent=0; ShowFrequent=0}
    foreach ($panel in 'NewStartPanel','ClassicStartMenu') {
        Pref "$ex\HideDesktopIcons\$panel" '{645FF040-5081-101B-9F08-00AA002F954E}' 1
    }
    Set-UserPolicy HKCU
    DWords "$cv\Start" @{ShowFrequentList=0; ShowRecentList=0}
    Pref "$cv\Start" VisiblePlaces (([guid]'52730886-51aa-4243-9f7b-2776584659d4').ToByteArray()) Binary
    Pref "$cv\Search" SearchboxTaskbarMode 0
    Pref "$cv\StorageSense\Parameters\StoragePolicy" '01' 0
    Pref "$cv\CDP" NearShareChannelUserAuthzPolicy 0
    Pref "$ms\Clipboard" EnableClipboardHistory 0
    Pref "$cv\Mobility" CrossDeviceEnabled 0
    Pref "$cv\CrossDeviceResume\Configuration" IsResumeAllowed 0
    DWords "$ms\Lighting" @{AmbientLightingEnabled=0; ControlledByForegroundApp=0}
    foreach ($name in 'MouseSpeed','MouseThreshold1','MouseThreshold2') { Pref 'HKCU\Control Panel\Mouse' $name '0' String }
    Run-Step 'Klawisze trwałe' {
        $path = 'HKCU\Control Panel\Accessibility\StickyKeys'
        $item = Read-Reg $path Flags
        if ($null -eq $item -or $item.Type -ne 'String' -or $item.Value -notmatch '^\d+$') { throw 'Brak poprawnej maski. Sprawdź skrót pięciu naciśnięć Shift.' }
        Pref $path Flags ([string]([int]$item.Value -band (-bnot 4))) String
    }
    DWords "$ms\GameBar" @{AutoGameModeEnabled=1; UseNexusForGameBarEnabled=0; GamepadNexusChordEnabled=0}
    Pref "$cv\GameDVR" HistoricalCaptureEnabled 0
    Run-Step 'Optymalizacje gier w oknie' {
        $path = "$ms\DirectX\UserGpuPreferences"
        $item = Read-Reg $path DirectXUserGlobalSettings
        if ($null -ne $item -and $item.Type -ne 'String') { throw 'Nierozpoznany format ustawień DirectX.' }
        $str = if ($null -ne $item) { $item.Value } else { '' }
        Pref $path DirectXUserGlobalSettings (Update-Graphics $str) String
    }
    DWords "$cv\Themes\Personalize" @{AppsUseLightTheme=0; SystemUsesLightTheme=0; EnableTransparency=0; ColorPrevalence=0}
    DWords "$cv\ContentDeliveryManager" @{RotatingLockScreenEnabled=0; RotatingLockScreenOverlayEnabled=0; 'SubscribedContent-338387Enabled'=0}
    Pref "$cv\Lock Screen" LockScreenWidgetsEnabled 0
    $dwm = "$ms\Windows\DWM"
    # Paleta Windows. Kolor RGB FF0046 lub zapisany F3003E. DWORD w formatach ABGR i ARGB.
    [byte[]]$palette = 0xff,0x93,0xa0,0, 0xff,0x63,0x80,0, 0xff,0x10,0x48,0, 0xef,0,0x3b,0,
                       0xcd,0,0x2e,0, 0xa3,0,0x1e,0, 0x72,0,0x0b,0, 0x88,0x17,0x98,0
    if ($Accent -eq 'Reference') { $abgr=0xff3e00f3; $argb=0xc4f3003e }
    else { $abgr=0xff4600ff; $argb=0xc4ff0046; $palette[12]=255; $palette[14]=70 }
    DWords $dwm @{ColorPrevalence=0; EnableWindowColorization=1; AccentColor=$abgr; ColorizationColor=$argb; ColorizationAfterglow=$argb}
    DWords "$ex\Accent" @{AccentColorMenu=$abgr; StartColorMenu=0xff2e00cd}
    Pref "$ex\Accent" AccentPalette $palette Binary
}
function Set-Tray {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Control Panel\NotifyIconSettings')
    if ($null -eq $key) { Report CHECK 'Zasobnik' 'Brak wpisów. Uruchom aplikacje i ponów tryb Tray.'; return }
    try { $ids = @($key.GetSubKeyNames() | Where-Object { $_ -match '^\d+$' }) } finally { $key.Dispose() }
    if (!$ids.Count) { Report CHECK 'Zasobnik' 'Brak zarejestrowanych ikon.'; return }
    foreach ($id in $ids) { Pref "HKCU\Control Panel\NotifyIconSettings\$id" IsPromoted 1 }
}
function Load-Api {
    if ('WindowsProfile.NativeV1' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
namespace WindowsProfile {
 public static class NativeV1 {
    [DllImport("powrprof.dll")] static extern uint PowerGetUserConfiguredACPowerMode(out Guid mode);
    [DllImport("powrprof.dll")] static extern uint PowerGetUserConfiguredDCPowerMode(out Guid mode);
    [DllImport("powrprof.dll")] static extern uint PowerSetUserConfiguredACPowerMode(ref Guid mode);
    [DllImport("powrprof.dll")] static extern uint PowerSetUserConfiguredDCPowerMode(ref Guid mode);
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr ptr);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr hMem);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid plan, ref Guid subgroup, ref Guid setting, out uint data);
    [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid plan, ref Guid subgroup, ref Guid setting, out uint data);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool SystemParametersInfo(uint action, uint param, string file, uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool WritePrivateProfileString(string section,string name,string value,string ini);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern uint GetPrivateProfileString(string section,string name,string def,StringBuilder data,uint size,string ini);
    [DllImport("shell32.dll")] static extern void SHChangeNotify(int id, uint flags, IntPtr a, IntPtr b);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, IntPtr token, out IntPtr path);
    static void Check(uint status) { if(status!=0) throw new Win32Exception((int)status); }
    public static Guid Mode(bool ac) {
        Guid mode;
        if(ac) Check(PowerGetUserConfiguredACPowerMode(out mode));
        else Check(PowerGetUserConfiguredDCPowerMode(out mode));
        return mode;
    }
    public static void SetMode(bool ac,Guid mode) {
        Check(ac ? PowerSetUserConfiguredACPowerMode(ref mode) : PowerSetUserConfiguredDCPowerMode(ref mode));
    }
    public static uint DisplaySeconds(bool ac) {
        IntPtr planPtr;
        Check(PowerGetActiveScheme(IntPtr.Zero,out planPtr));
        try {
            Guid plan = (Guid)Marshal.PtrToStructure(planPtr,typeof(Guid));
            Guid sub=new Guid("7516b95f-f776-4464-8c53-06167f40cc99");
            Guid id=new Guid("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
            uint seconds;
            if(ac) Check(PowerReadACValueIndex(IntPtr.Zero,ref plan,ref sub,ref id,out seconds));
            else Check(PowerReadDCValueIndex(IntPtr.Zero,ref plan,ref sub,ref id,out seconds));
            return seconds;
        } finally { LocalFree(planPtr); }
    }
    public static void Wallpaper(string file) {
        if(!SystemParametersInfo(0x14,0,file,3)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public static string Known(Guid id) {
        IntPtr path;
        Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(ref id,0x4000,IntPtr.Zero,out path));
        try { return Marshal.PtrToStringUni(path); } finally { Marshal.FreeCoTaskMem(path); }
    }
    public static string ReadIcon(string ini) {
        var sb=new StringBuilder(2048);
        GetPrivateProfileString(".ShellClassInfo","IconResource","",sb,2048,ini);
        return sb.ToString();
    }
    public static void Icon(string dir, string ini,string value) {
        if(!WritePrivateProfileString(".ShellClassInfo","IconResource",value,ini))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        IntPtr str=Marshal.StringToCoTaskMemUni(dir);
        try { SHChangeNotify(0x2000,5,str,IntPtr.Zero); } finally { Marshal.FreeCoTaskMem(str); }
    }
 }
}
'@
}
function Set-PowerOptions {
    foreach ($supply in 'AC','DC') {
        $ac = $supply -eq 'AC'
        $title = "Ekran $supply | Nigdy"
        Run-Step $title {
            if ([WindowsProfile.NativeV1]::DisplaySeconds($ac) -eq 0) { Report OK $title; return }
            if (!$write) { Report PLAN $title; return }
            $output = & "$env:SystemRoot\System32\powercfg.exe" /change "monitor-timeout-$supply" 0 2>&1
            if ($LASTEXITCODE -ne 0 -or [WindowsProfile.NativeV1]::DisplaySeconds($ac) -ne 0) { throw "powercfg $output" }
            Report SET $title
        }
        $title = "Tryb zasilania $supply | Najlepsza wydajność"
        Run-Step $title {
            $goal = [guid]'ded574b5-45a0-4f42-8737-46345c09c238'
            if ([WindowsProfile.NativeV1]::Mode($ac) -eq $goal) { Report OK $title; return }
            if (!$write) { Report PLAN $title; return }
            [WindowsProfile.NativeV1]::SetMode($ac,$goal)
            if ([WindowsProfile.NativeV1]::Mode($ac) -ne $goal) { throw 'Tryb nie został przyjęty. Sprawdź bieżący plan i obsługę sprzętu.' }
            Report SET $title
        }
    }
}
function Set-FolderIcon([string]$Folder,[int]$Index) {
    $label = "Ikona $Folder | shell32.dll,$Index"
    if (!(Test-Path -LiteralPath $Folder -PathType Container)) { Report CHECK $label 'Brak folderu.'; return }
    $ini = Join-Path $Folder 'desktop.ini'
    $icon = "$env:SystemRoot\System32\SHELL32.dll,$Index"
    $dirInfo = Get-Item -LiteralPath $Folder -Force
    if (($dirInfo.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $Folder.StartsWith('\\')) { Report CHECK $label 'Pominięto przekierowanie.'; return }
    if (Test-Path -LiteralPath $ini) {
        if (((Get-Item -LiteralPath $ini -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Pominięto dowiązanie desktop.ini.' }
        if ([Environment]::ExpandEnvironmentVariables([WindowsProfile.NativeV1]::ReadIcon($ini)) -eq $icon -and ($dirInfo.Attributes -band 5)) { Report OK $label; return }
    }
    if (!$write) { Report PLAN $label; return }
    # Zmieniamy wyłącznie IconResource, pozostawiając m.in. LocalizedResourceName.
    if (!(Test-Path -LiteralPath $ini)) {
        $f = [IO.File]::Open($ini,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
        try { $f.WriteByte(255); $f.WriteByte(254) } finally { $f.Dispose() }
    }
    [WindowsProfile.NativeV1]::Icon($Folder,$ini,$icon)
    [IO.File]::SetAttributes($ini,([IO.File]::GetAttributes($ini) -bor [IO.FileAttributes]::Hidden -bor [IO.FileAttributes]::System))
    if (!($dirInfo.Attributes -band 5)) { $dirInfo.Attributes = $dirInfo.Attributes -bor [IO.FileAttributes]::ReadOnly }
    if ([WindowsProfile.NativeV1]::ReadIcon($ini) -ne $icon) { throw 'Windows nie potwierdził ikony.' }
    Report SET $label
}
function Set-Computer {
    Pref 'HKLM\SYSTEM\CurrentControlSet\Control\FileSystem' LongPathsEnabled 1
    Run-Step 'Zasilanie' { Load-Api; Set-PowerOptions }
    Run-Step 'Ikona Użytkownicy' {
        Load-Api
        $usersDir = [WindowsProfile.NativeV1]::Known([guid]'0762d272-c50a-4bb0-a382-697dcd729b80')
        if ($usersDir.TrimEnd('\') -ne "$env:SystemDrive\Users") { throw 'Niestandardowa ścieżka profili. Ustaw ikonę ręcznie.' }
        Set-FolderIcon $usersDir 170
    }
    if ($MachinePolicies) {
        # Zasady całego komputera. System utrzymuje chronione skojarzenia witryn.
        DWords 'HKLM\SOFTWARE\Policies\Microsoft\Windows\System' @{EnableAppUriHandlers=0; DisableLogonBackgroundImage=1}
    } else { Report CHECK 'Witryny i obraz przy logowaniu' 'Opcja -MachinePolicies włącza zasady dla wszystkich kont.' }
    if ($UserPolicyFor) {
        Run-Step 'Zasady załadowanego konta' {
            if ($UserPolicyFor -match '[\\/@]') { throw 'Użyj krótkiej nazwy konta lokalnego.' }
            $nt = New-Object System.Security.Principal.NTAccount($env:COMPUTERNAME,$UserPolicyFor)
            $script:userSid = $nt.Translate([Security.Principal.SecurityIdentifier]).Value
            if (!([Microsoft.Win32.Registry]::Users.GetSubKeyNames() -contains $script:userSid)) { throw 'Zaloguj najpierw użytkownika i pozostaw jego sesję otwartą.' }
            Set-UserPolicy "HKU\$script:userSid"
        }
    }
    if ($DisableSystemProtection) {
        Run-Step 'Ochrona systemu' {
            if (!$write) { Report PLAN "Wyłączenie ochrony dysku $env:SystemDrive i ryzyko utraty punktów przywracania"; return }
            Write-Warning 'Wyłączenie ochrony może usunąć istniejące punkty przywracania na dysku systemowym.'
            Microsoft.PowerShell.Management\Disable-ComputerRestore -Drive "$env:SystemDrive\" -ErrorAction Stop
            Report SET 'Wywołano Disable-ComputerRestore. Sprawdź wynik w SystemPropertiesProtection.exe.'
        }
    } else { Report CHECK 'Ochrona systemu' 'Sprawdź w SystemPropertiesProtection.exe. Cel to Wyłączona. Bez zmian.' }
}
function Set-DesktopBackground {
    Load-Api
    $path = "$env:SystemRoot\Web\Wallpaper\Windows\img19.jpg"
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw 'Brak pliku img19.jpg. Wybierz motyw Windows (ciemny).' }
    $item = Read-Reg 'HKCU\Control Panel\Desktop' WallPaper
    if ($null -ne $item -and $item.Value -eq $path) { Report OK 'Tapeta Windows (ciemny)'; return }
    if (!$write) { Report PLAN "Tapeta $path"; return }
    [WindowsProfile.NativeV1]::Wallpaper($path)
    Report SET 'Tapeta Windows (ciemny)'
}
function Wait-WinRT($Operation,[type]$ResultType) {
    $method = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and $_.GetParameters().Length -eq 1 -and
        $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation' + [char]96 + '1'
    } | Select-Object -First 1
    if (!$method) { throw 'Brak obsługi WinRT w tej wersji PowerShell.' }
    $task = $method.MakeGenericMethod($ResultType).Invoke($null,@($Operation))
    try { $done = $task.Wait(15000) } catch { throw $_.Exception.GetBaseException().Message }
    if (!$done) { throw 'Upłynął czas oczekiwania na WinRT.' }
    return $task.Result
}
function Set-LockPicture {
    $path = "$env:SystemRoot\Web\Screen\img100.jpg"
    if (!$write) { Report PLAN "Obraz ekranu blokady $path"; return }
    if ($PSVersionTable.PSEdition -ne 'Desktop') { throw 'Użyj Windows PowerShell 5.1.' }
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw 'Brak obrazu img100.jpg.' }
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    $provider = [Windows.System.UserProfile.UserProfilePersonalizationSettings,Windows.System.UserProfile,ContentType=WindowsRuntime]
    if (!$provider::IsSupported()) { throw 'System nie obsługuje zmiany obrazu przez WinRT.' }
    $storage = [Windows.Storage.StorageFile,Windows.Storage,ContentType=WindowsRuntime]
    $file = Wait-WinRT ($storage::GetFileFromPathAsync($path)) $storage
    if (!(Wait-WinRT ($provider::Current.TrySetLockScreenImageAsync($file)) ([bool]))) { throw 'Windows odrzucił zmianę obrazu. Ustaw go ręcznie.' }
    Report SET "Obraz ekranu blokady $path"
}
function Get-QaItems($Shell) {
    $qaRoot = $Shell.NameSpace('shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}')
    if ($null -eq $qaRoot) { throw 'Brak widoku Szybki dostęp. Sprawdź sesję Eksploratora.' }
    $items = $qaRoot.Items()
    if ($null -eq $items) { throw 'Nie udało się odczytać przypięć.' }
    foreach ($item in $items) {
        if (!$item.IsFolder) { continue }
        $target = [string]$item.Path
        if (!$target) { continue }
        if ($target -match '(?i)645ff040-5081-101b-9f08-00aa002f954e|^shell:RecycleBinFolder$') { $target = $script:binId }
        [pscustomobject]@{ Path=$target.TrimEnd('\'); Item=$item }
    }
}
function Set-QuickAccess {
    if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Uruchom powershell.exe -STA w sesji użytkownika.' }
    Load-Api
    $shell = New-Object -ComObject Shell.Application
    $downloads = [WindowsProfile.NativeV1]::Known([guid]'374de290-123f-4565-9164-39c4925e467b')
    $pictures = [WindowsProfile.NativeV1]::Known([guid]'b7bede81-df94-4682-a7d8-57a52620b86f')
    $users = [WindowsProfile.NativeV1]::Known([guid]'0762d272-c50a-4bb0-a382-697dcd729b80')
    $script:binId = '::{645FF040-5081-101B-9F08-00AA002F954E}'
    if ($pictures -notlike "$env:USERPROFILE\*" -or $pictures.StartsWith('\\')) { throw 'Przekierowany folder zrzutów. Ustaw przypięcia ręcznie.' }
    if (!(Test-Path -LiteralPath $pictures -PathType Container)) {
        if ($write) { [void][IO.Directory]::CreateDirectory($pictures); Report SET "Folder $pictures" }
        else { Report PLAN "Utwórz $pictures z ikoną shell32.dll,127" }
    }
    if (Test-Path -LiteralPath $pictures -PathType Container) { Run-Step 'Ikona Zrzuty ekranu' { Set-FolderIcon $pictures 127 } }
    $wanted = @($downloads.TrimEnd('\'),$pictures.TrimEnd('\'),$users.TrimEnd('\'),$script:binId)
    $known = @(Get-QaItems $shell)
    if ($known.Count -eq 0 -and $write) {
        Start-Sleep -Milliseconds 400
        $known = @(Get-QaItems $shell)
    }
    foreach ($target in $wanted) {
        if (@($known | ForEach-Object { $_.Path }) -contains $target) { Report OK "Przypięcie $target"; continue }
        if (!$write) { Report PLAN "Przypnij $target"; continue }
        $folder = if ($target -eq $script:binId) { $shell.NameSpace(10) } else { $shell.NameSpace($target) }
        if ($null -eq $folder) { Report CHECK "Przypnij ręcznie $target"; continue }
        # pintohome potrafi działać jak przełącznik. Nigdy nie ponawiaj bez ponownego odczytu.
        $folder.Self.InvokeVerb('pintohome')
        Start-Sleep -Milliseconds 400
        $known = @(Get-QaItems $shell)
    }
    $known = @(Get-QaItems $shell)
    $paths = @($known | ForEach-Object { $_.Path })
    $missing = @($wanted | Where-Object { $paths -notcontains $_ })
    if ($write -and $missing.Count -gt 0) { Report CHECK 'Nie ruszono innych przypięć. Sprawdź ręcznie' ($missing -join ', '); return }
    if ($QuickAccess -eq 'Exact') {
        foreach ($pin in $known) {
            if ($wanted -contains $pin.Path) { continue }
            if (!$write) { Report PLAN "Odepnij $($pin.Path)"; continue }
            # Odepnij foldery, bez usuwania plików, historii ani baz szybkiego dostępu.
            if ($pin.Path -notmatch '^[A-Za-z]:\\') { Report CHECK "Sprawdź przypięcie $($pin.Path)"; continue }
            $canUnpin = @($pin.Item.Verbs() | Where-Object { ($_.Name -replace '&','') -match '(?i)^(odepnij.*szybk|unpin.*quick access)' })
            if (!$canUnpin.Count) { Report CHECK "Brak potwierdzenia przypięcia $($pin.Path)"; continue }
            $pin.Item.InvokeVerb('unpinfromhome')
            Start-Sleep -Milliseconds 250
        }
    }
    if ($write) {
        $after = @(Get-QaItems $shell | ForEach-Object { $_.Path })
        if (@($wanted | Where-Object { $after -notcontains $_ }).Count -or ($QuickAccess -eq 'Exact' -and $after.Count -ne 4)) {
            Report CHECK 'Szybki dostęp' 'Zweryfikuj cztery foldery po ponownym logowaniu.'
        } else { Report OK 'Cztery foldery widoczne w Szybkim dostępie' }
    }
    Report CHECK 'Po ponownym logowaniu sprawdź przypięcia' 'Pobrane, Zrzuty ekranu, Użytkownicy, Kosz. W razie potrzeby przeciągnij je ręcznie.'
}
# Główny przebieg. Nie przełączaj aktywnego konta i nie modyfikuj profilu Default.
$script:userSid = ''
$mode = if ($write) { 'ZAPIS' } else { 'PODGLĄD' }
Write-Host "WindowsProfile 1.1 | $machine | $($identity.Name) | Windows $build | $Scope | $mode"
if ($build -ne 26300) { Write-Warning 'Inna kompilacja niż referencyjna 26300. Sprawdź rezultat w Ustawieniach.' }
switch ($Scope) {
    'Machine' { Set-Computer }
    'User' {
        Set-UserPreferences
        Run-Step 'Zasobnik' { Set-Tray }
        if (!$KeepWallpaper) { Run-Step 'Tapeta' { Set-DesktopBackground } }
        if ($SetLockPicture) { Run-Step 'Ekran blokady' { Set-LockPicture } }
        if ($QuickAccess -ne 'Skip') { Run-Step 'Szybki dostęp' { Set-QuickAccess } }
        else { Report CHECK 'Szybki dostęp' 'Użyj -QuickAccess Add lub -QuickAccess Exact w bieżącym profilu.' }
        Report CHECK 'Akcje aplikacji' 'Win+R > ms-settings:appactions > wyłącz wszystkich dostawców.'
        Report CHECK 'Ekran blokady' 'Win+R > ms-settings:lockscreen > Obraz Windows, stan Brak. Sprawdź też ekran logowania.'
        Report CHECK 'Wygląd i dźwięki' 'Po ponownym zalogowaniu zweryfikuj kolor, widżety, Start i domyślne dźwięki Windows.'
    }
    'Tray' { Run-Step 'Zasobnik' { Set-Tray } }
}
Write-Host ("OK={0} PLAN={1} SET={2} CHECK={3} FAIL={4}" -f $stats.OK,$stats.PLAN,$stats.SET,$stats.CHECK,$stats.FAIL)
if ($write -and $Scope -eq 'User') { Write-Host 'Zapisz pracę i zaloguj się ponownie.' }
if ($write -and $Scope -eq 'Machine') { Write-Host 'Uruchom ponownie system po zakończeniu konfiguracji.' }
if ($stats.FAIL) {
    if (!$write) { throw "Nie udało się wykonać $($stats.FAIL) kontroli. Niczego nie zapisano. Sprawdź wiersze FAIL." }
    throw "Nie udało się wykonać $($stats.FAIL) operacji. Sprawdź wiersze FAIL. Część zmian mogła zostać zapisana."
}
if ($Watch -and $write) {
    Write-Host 'Kontrola ikon w tej sesji co 30 sekund. Zatrzymaj przez Ctrl+C lub zamknij to okno.'
    while ($true) {
        Start-Sleep -Seconds 30
        Set-Tray
        if ($stats.FAIL) { throw 'Kontrola ikon zatrzymana. Sprawdź wiersze FAIL.' }
    }
}
