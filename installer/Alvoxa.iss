#define ProductName "Alvoxa"
#define ProductVersion "0.0.5"
#define ProductVersionNumeric "0.0.5.0"
#define PublisherName "Alvoxa"

#ifdef Offline
  #define BuildName "Offline"
  #define StageDirectory "stage-offline"
#else
  #define BuildName "Online"
  #define StageDirectory "stage-online"
#endif

#if Ver < EncodeVer(6, 4, 0)
  #error Inno Setup 6.4 or later is required for the built-in dark installer style.
#endif

[Setup]
AppId={{A13822DB-8F29-4EF5-91C6-D50EF2F3A301}
AppName={#ProductName}
AppVersion={#ProductVersion}
AppVerName={#ProductName} {#ProductVersion}
AppPublisher={#PublisherName}
AppPublisherURL=https://github.com/Bxat01/Alvoxa
AppSupportURL=https://github.com/Bxat01/Alvoxa/issues
DefaultDirName={localappdata}\Programs\Alvoxa
MinVersion=10.0.18362
DefaultGroupName=Alvoxa
DisableProgramGroupPage=yes
UninstallDisplayName=Alvoxa
UninstallDisplayIcon={app}\Alvoxa.exe
PrivilegesRequired=lowest
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
SetupIconFile=..\desktop\Assets\alvoxa.ico
WizardSmallImageFile=..\desktop\Assets\mark-gold.png
WizardStyle=modern dark slate includetitlebar
LicenseFile=..\LICENSE
InfoBeforeFile=build\SECURITY.txt
OutputDir=dist
OutputBaseFilename=Alvoxa-Setup-{#BuildName}-v0.0.5
Compression=lzma2/normal
SolidCompression=yes
SetupLogging=yes
Uninstallable=yes
VersionInfoVersion={#ProductVersionNumeric}
VersionInfoProductVersion={#ProductVersionNumeric}
VersionInfoTextVersion={#ProductVersion}
VersionInfoProductTextVersion={#ProductVersion}
VersionInfoCompany={#PublisherName}
VersionInfoProductName={#ProductName}
VersionInfoDescription={#ProductName} Setup
VersionInfoCopyright=Copyright (C) 2026 Alvoxa

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "startmenuicon"; Description: "Create a Start menu shortcut"; GroupDescription: "Additional shortcuts:"
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "build\{#StageDirectory}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
#ifdef Offline
#else
Source: "build\prerequisites\MicrosoftEdgeWebview2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
#endif

[Icons]
Name: "{autoprograms}\Alvoxa"; Filename: "{app}\Alvoxa.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Assets\alvoxa.ico"; Tasks: startmenuicon
Name: "{autodesktop}\Alvoxa"; Filename: "{app}\Alvoxa.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Assets\alvoxa.ico"; Tasks: desktopicon

[Run]
#ifdef Offline
#else
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Installing the Microsoft Edge WebView2 Runtime..."; Flags: waituntilterminated; Check: not IsWebView2RuntimeInstalled
#endif
Filename: "{app}\Alvoxa.exe"; Description: "Launch Alvoxa"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[Code]
function HasWebView2Runtime(RootKey: Integer): Boolean;
var
  Version: String;
begin
  Result := RegQueryStringValue(
    RootKey,
    'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}',
    'pv',
    Version) and (Version <> '') and (Version <> '0.0.0.0');
end;

function IsWebView2RuntimeInstalled: Boolean;
begin
  Result := HasWebView2Runtime(HKLM32) or HasWebView2Runtime(HKLM64) or
    HasWebView2Runtime(HKCU32) or HasWebView2Runtime(HKCU64);
end;
