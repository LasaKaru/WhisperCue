; Inno Setup script for WhisperCue by HelaO2.
; Built in CI:  iscc /DAppVersion=1.1.0 /DFlavor=Cpu /DSourceDir=..\publish installer\WhisperCue.iss

#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif
#ifndef Flavor
  #define Flavor "Cpu"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif

[Setup]
AppId={{8E3F2B1A-6C4D-4E5F-9A1B-2C3D4E5F6A7B}
AppName=WhisperCue by HelaO2
AppVersion={#AppVersion}
AppVerName=WhisperCue {#AppVersion} ({#Flavor})
AppPublisher=HelaO2
AppPublisherURL=https://helao2.com/
AppSupportURL=https://helao2.com/
AppContact=support@helao2.com
AppCopyright=© HelaO2. All rights reserved.
; Per-user install: no admin rights needed, and the Models folder next to the exe stays writable.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\HelaO2 WhisperCue
DefaultGroupName=HelaO2 WhisperCue
DisableProgramGroupPage=yes
SetupIconFile=..\HelaO2WhisperCue\Assets\app.ico
UninstallDisplayIcon={app}\HelaO2WhisperCue.exe
UninstallDisplayName=WhisperCue by HelaO2
OutputDir=..\dist
OutputBaseFilename=WhisperCue-Setup-{#Flavor}-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
VersionInfoCompany=HelaO2
VersionInfoProductName=WhisperCue
VersionInfoVersion={#AppVersion}

[Messages]
WelcomeLabel2=This will install [name/ver] on your computer.%n%nWhisperCue is an offline interview and meeting copilot: it runs entirely on this PC.%n%nA product by HelaO2 · helao2.com · support@helao2.com

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"
Name: "downloadmodels"; Description: "Download the AI models now (Fast profile, about 2.2 GB)"; GroupDescription: "Models:"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion createallsubdirs

[Dirs]
Name: "{app}\Models"

[Icons]
Name: "{group}\WhisperCue"; Filename: "{app}\HelaO2WhisperCue.exe"
Name: "{group}\Download or change AI models"; Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\download-models.ps1"""; WorkingDir: "{app}"; IconFilename: "{app}\HelaO2WhisperCue.exe"
Name: "{group}\HelaO2 website"; Filename: "https://helao2.com/"
Name: "{group}\Uninstall WhisperCue"; Filename: "{uninstallexe}"
Name: "{autodesktop}\WhisperCue"; Filename: "{app}\HelaO2WhisperCue.exe"; Tasks: desktopicon

[Run]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\download-models.ps1"" -Profile Fast"; WorkingDir: "{app}"; StatusMsg: "Downloading AI models (about 2.2 GB)…"; Tasks: downloadmodels; Flags: waituntilterminated
Filename: "{app}\HelaO2WhisperCue.exe"; Description: "Launch WhisperCue"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Downloaded models are large: remove them with the app. Settings in %LocalAppData%\HelaO2WhisperCue are kept.
Type: filesandordirs; Name: "{app}\Models"
