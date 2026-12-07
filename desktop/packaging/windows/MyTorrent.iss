#define MyAppName "MyTorrent"
#ifndef MyAppVersion
  #define MyAppVersion "4.1.0"
#endif
#define MyAppPublisher "Hurley2017"
#define MyAppURL "https://github.com/Hurley2017/Magnet2Torrent"
#define MyAppExeName "MyTorrent.exe"
#define PublishDir "..\..\MyTorrent.Desktop\bin\Release\net10.0\win-x64\publish"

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
LicenseFile=..\..\..\LICENSE
OutputDir=..\..\..\dist
OutputBaseFilename=MyTorrent-Setup-{#MyAppVersion}-win-x64
SetupIconFile=..\..\MyTorrent.Desktop\Assets\icon.ico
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
Name: "torrentassoc"; Description: "Register .torrent files with MyTorrent"; GroupDescription: "Windows Integration:"

[InstallDelete]
; Legacy pre-rename (Magnet2Torrent) shortcuts and install folders
Type: files; Name: "{userdesktop}\Magnet2Torrent.lnk"
Type: files; Name: "{userdesktop}\Magnet2Torrent CLI.lnk"
Type: files; Name: "{userprograms}\Magnet2Torrent.lnk"
Type: files; Name: "{userprograms}\Magnet2Torrent\Magnet2Torrent.lnk"
Type: files; Name: "{userprograms}\Magnet2Torrent\Uninstall Magnet2Torrent.lnk"
Type: filesandordirs; Name: "{userprograms}\Magnet2Torrent"
Type: filesandordirs; Name: "{localappdata}\Programs\Magnet2Torrent"
Type: filesandordirs; Name: "{localappdata}\Magnet2Torrent\app"
Type: filesandordirs; Name: "{localappdata}\Magnet2Torrent\bin"
; Upgrading over the v3.x WPF / LibVLC build (same AppId): purge orphaned WPF, LibVLC and
; runtime binaries from {app}. User data lives outside {app}, so it is never touched.
Type: filesandordirs; Name: "{app}\*"; Check: IsLegacyWpfInstall

[Code]
function IsLegacyWpfInstall: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\PresentationFramework.dll')) or
            FileExists(ExpandConstant('{app}\LibVLCSharp.WPF.dll')) or
            DirExists(ExpandConstant('{app}\libvlc'));
end;

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\..\MyTorrent.Desktop\Assets\icon.ico"; DestDir: "{app}\Assets"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\icon.ico"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\icon.ico"; Tasks: desktopicon

[Registry]
; magnet: protocol handler
Root: HKCU; Subkey: "Software\Classes\magnet"; ValueType: string; ValueName: ""; ValueData: "URL:Magnet Protocol"; Flags: uninsdeletekey; Tasks: magnetassoc
Root: HKCU; Subkey: "Software\Classes\magnet"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""; Flags: uninsdeletekey; Tasks: magnetassoc
Root: HKCU; Subkey: "Software\Classes\magnet\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Flags: uninsdeletekey; Tasks: magnetassoc
Root: HKCU; Subkey: "Software\Classes\magnet\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey; Tasks: magnetassoc

; .torrent file association
Root: HKCU; Subkey: "Software\Classes\.torrent"; ValueType: string; ValueName: ""; ValueData: "MyTorrent.TorrentFile"; Flags: uninsdeletevalue; Tasks: torrentassoc
Root: HKCU; Subkey: "Software\Classes\MyTorrent.TorrentFile"; ValueType: string; ValueName: ""; ValueData: "BitTorrent File"; Flags: uninsdeletekey; Tasks: torrentassoc
Root: HKCU; Subkey: "Software\Classes\MyTorrent.TorrentFile\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Flags: uninsdeletekey; Tasks: torrentassoc
Root: HKCU; Subkey: "Software\Classes\MyTorrent.TorrentFile\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey; Tasks: torrentassoc

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
