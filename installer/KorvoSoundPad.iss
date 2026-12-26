#define MyAppName "Korvo SoundPad"
#define MyAppVersion "1.1.0"
#define MyAppExeName "KorvoSoundPad.exe"

[Setup]
AppId={{B8D2A7E1-06F4-4B4E-9D27-4C4F1D782D6D}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=KorvoSoundPad
DefaultDirName={localappdata}\Programs\KorvoSoundPad
DefaultGroupName={#MyAppName}
DisableDirPage=no
PrivilegesRequired=lowest
SetupIconFile=..\windows\KorvoSoundPad\Assets\Images\KorvoSoundPad.ico
OutputDir=output
OutputBaseFilename=KorvoSoundPad-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务"

[Files]
Source: "output\publish\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "output\publish\*"; Excludes: "*.dll"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\README.md"; DestDir: "{app}"; DestName: "使用说明.md"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"
Name: "{userdesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "启动 {#MyAppName}"; Flags: nowait postinstall skipifsilent runasoriginaluser
