#define MyAppName "MyTorrent"
#define MyAppVersion "2.0.0"
#define MyAppPublisher "Hurley2017"
#define MyAppURL "https://github.com/Hurley2017/Magnet2Torrent"
#define MyAppExeName "MyTorrent.exe"
#define PublishDir "..\MyTorrent\bin\Release\net8.0-windows\win-x64\publish"

[Setup]
AppId={{8D6B4F1C-24E9-4F03-9C87-12E5B74C4E20}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
UsePreviousAppDir=no
UsePreviousGroup=no
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
LicenseFile=..\..\LICENSE
OutputDir=..\..\dist
OutputBaseFilename=MyTorrent-Setup-{#MyAppVersion}
SetupIconFile=..\MyTorrent\Assets\icon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "magnetassoc"; Description: "Register magnet: links with MyTorrent"; GroupDescription: "Windows Integration:"

[InstallDelete]
Type: files; Name: "{userdesktop}\Magnet2Torrent.lnk"
Type: files; Name: "{userdesktop}\Magnet2Torrent CLI.lnk"
Type: files; Name: "{userprograms}\Magnet2Torrent.lnk"
Type: files; Name: "{userprograms}\Magnet2Torrent\Magnet2Torrent.lnk"
Type: files; Name: "{userprograms}\Magnet2Torrent\Uninstall Magnet2Torrent.lnk"
Type: filesandordirs; Name: "{userprograms}\Magnet2Torrent"
Type: filesandordirs; Name: "{localappdata}\Programs\Magnet2Torrent"
Type: filesandordirs; Name: "{localappdata}\Magnet2Torrent\app"
Type: filesandordirs; Name: "{localappdata}\Magnet2Torrent\bin"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\MyTorrent\Assets\icon.ico"; DestDir: "{app}\Assets"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\icon.ico"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\icon.ico"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Classes\magnet"; ValueType: string; ValueName: ""; ValueData: "URL:Magnet Protocol"; Flags: uninsdeletekey; Tasks: magnetassoc
Root: HKCU; Subkey: "Software\Classes\magnet"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""; Flags: uninsdeletekey; Tasks: magnetassoc
Root: HKCU; Subkey: "Software\Classes\magnet\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Flags: uninsdeletekey; Tasks: magnetassoc
Root: HKCU; Subkey: "Software\Classes\magnet\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey; Tasks: magnetassoc

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
