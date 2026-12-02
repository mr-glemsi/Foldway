#ifndef AppVersion
  #define AppVersion "1.0.1"
#endif

#ifndef PublishDir
  #define PublishDir "..\publish\win-x64"
#endif

#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{8F64B4A3-2B7D-4C2B-9D83-7B2C51A4B7E1}
AppName=Foldway
AppVersion={#AppVersion}
AppVerName=Foldway {#AppVersion}
AppPublisher=Foldway
AppPublisherURL=https://github.com/mr-glemsi/Foldway
AppSupportURL=https://github.com/mr-glemsi/Foldway
AppUpdatesURL=https://github.com/mr-glemsi/Foldway/releases
DefaultDirName={autopf}\Foldway
DefaultGroupName=Foldway
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\assets\foldway.ico
UninstallDisplayIcon={app}\assets\foldway.ico
OutputDir={#OutputDir}
OutputBaseFilename=Foldway-Setup-x64

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
#if FileExists(AddBackslash(CompilerPath) + "Languages\ChineseSimplified.isl")
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
#endif
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "portuguese"; MessagesFile: "compiler:Languages\Portuguese.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "classicmenu"; Description: "Classic Windows Explorer context menu"; GroupDescription: "Shell Integration:"
Name: "win11menu"; Description: "Windows 11 modern Explorer context menu (Sparse Package)"; GroupDescription: "Shell Integration:"; MinVersion: 10.0.22000
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\Foldway.App.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\av_libglesv2.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\libHarfBuzzSharp.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\libSkiaSharp.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\Foldway.ShellExtension.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\locales\*.json"; DestDir: "{app}\locales"; Flags: ignoreversion
Source: "{#PublishDir}\manifests\engines.json"; DestDir: "{app}\manifests"; Flags: ignoreversion
Source: "{#PublishDir}\assets\foldway.ico"; DestDir: "{app}\assets"; Flags: ignoreversion
Source: "{#PublishDir}\engines\7zip\*"; DestDir: "{app}\engines\7zip"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist
Source: "sparse\Foldway.Sparse.msix"; DestDir: "{app}"; Flags: ignoreversion
Source: "sparse\Foldway.Sparse.cer"; DestDir: "{app}\sparse"; Flags: ignoreversion skipifsourcedoesntexist
Source: "sparse\register-sparse.ps1"; DestDir: "{app}\sparse"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Foldway"; Filename: "{app}\Foldway.App.exe"; IconFilename: "{app}\assets\foldway.ico"
Name: "{autodesktop}\Foldway"; Filename: "{app}\Foldway.App.exe"; IconFilename: "{app}\assets\foldway.ico"; Tasks: desktopicon

[Registry]
Root: HKLM; Subkey: "Software\Classes\CLSID\{{D84F6B2A-9C31-4E57-A1B4-7F2E8C4D9A10}}"; ValueType: string; ValueData: "Foldway Shell Extension"; Tasks: classicmenu; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\CLSID\{{D84F6B2A-9C31-4E57-A1B4-7F2E8C4D9A10}}\InprocServer32"; ValueType: string; ValueData: "{app}\Foldway.ShellExtension.dll"; Tasks: classicmenu; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\CLSID\{{D84F6B2A-9C31-4E57-A1B4-7F2E8C4D9A10}}\InprocServer32"; ValueType: string; ValueName: "ThreadingModel"; ValueData: "Apartment"; Tasks: classicmenu; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\*\shell\Foldway"; ValueType: string; ValueName: "ExplorerCommandHandler"; ValueData: "{{D84F6B2A-9C31-4E57-A1B4-7F2E8C4D9A10}}"; Tasks: classicmenu; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\*\shell\Foldway"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: classicmenu; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\*\shell\Foldway"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\assets\foldway.ico,0"; Tasks: classicmenu; Flags: uninsdeletekey

[Run]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\sparse\register-sparse.ps1"" -Install -AppDir ""{app}"""; Tasks: win11menu; Flags: runhidden waituntilterminated
Filename: "{app}\Foldway.App.exe"; Description: "{cm:LaunchProgram,Foldway}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\sparse\register-sparse.ps1"" -Uninstall"; RunOnceId: "FoldwayUnregisterShell"; Flags: runhidden waituntilterminated
