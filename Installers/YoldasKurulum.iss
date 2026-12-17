; Yoldas Companion - Windows installer script (Inno Setup 6+)
; Build after CompanionBuild.BuildWindows:
;   "C:\Users\<you>\AppData\Local\Programs\Inno Setup 6\ISCC.exe" /Qp Installers\YoldasKurulum.iss
; Output: Build\Installer\YoldasKurulum.exe
; Installs per-user into %LOCALAPPDATA%\Programs\Yoldas Companion (no admin prompt needed) and can upgrade
; an existing installation in place when a newer YoldasKurulum.exe is run.

#define MyAppName "Yoldaş Companion"
#define MyAppVersion "1.5.0"
#define MyAppPublisher "caneraktandmr-dot"
#define MyAppURL "https://github.com/caneraktandmr-dot/Mate-Engine"
#define MyAppExeName "MateEngineX.exe"

[Setup]
AppId={{7D9B6F2E-4B3E-4C8E-9A5D-5B5A0A0D1500}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}/releases
VersionInfoVersion=1.5.0.0
VersionInfoDescription=Yoldas Companion kurulumu
DefaultDirName={localappdata}\Programs\Yoldas Companion
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\Build\Installer
OutputBaseFilename=YoldasKurulum
Compression=zip/1
SolidCompression=no
WizardStyle=modern
SetupLogging=yes
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
CloseApplications=no
RestartApplications=no
InfoBeforeFile=KURULUM_NOTU.txt

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[Tasks]
Name: "desktopicon"; Description: "Masaüstü kısayolu oluştur"; GroupDescription: "Kısayollar:"
Name: "startup"; Description: "Windows açılınca Yoldaş'ı başlat"; GroupDescription: "Başlangıç:"; Flags: unchecked

[Files]
Source: "..\Build\Windows\*"; DestDir: "{app}"; Excludes: "MateEngineX_BurstDebugInformation_DoNotShip\*"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\{#MyAppName} kaldır"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "YoldasCompanion"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Description: "Yoldaş'ı şimdi aç"; Flags: nowait postinstall skipifsilent

[Code]
// Unticking "Windows açılınca başlat" on a reinstall removes the old Run entry as well.
procedure CurStepChanged(CurStep: TSetupStep);
var
  OldEntry: String;
begin
  if CurStep = ssPostInstall then
  begin
    if not WizardIsTaskSelected('startup') then
    begin
      RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'YoldasCompanion', OldEntry);
      if OldEntry <> '' then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'YoldasCompanion');
    end;
  end;
end;
