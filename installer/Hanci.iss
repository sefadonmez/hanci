; Hancı kurulum programı (Inno Setup 6). Elle değil, Hanci-Paketle.ps1 ile derlenir:
;   ISCC /DAppVersion=1.0.0 /DSrc=<hazırlık klasörü> /O<çıktı klasörü> Hanci.iss
;
; İki kurulum türü:
;   ana    → Ana PC: sunucu + PostgreSQL + program. Windows servisleri ve güvenlik duvarı ayarlanır.
;   garson → Garson/kasa PC: sadece program; Ana PC'ye ağdan bağlanır.
;
; /GUNCELLEME parametresiyle (Güncelleyici çalıştırır): sadece sunucu dosyaları yenilenir.
; Program klasörüne ve PostgreSQL'e dokunulmaz; program kendini Ana PC'den günceller.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef Src
  #define Src "..\artifacts\hazirlik"
#endif

[Setup]
AppId={{6A3C2E4B-0F1D-4C8E-9B7A-3D5E8F1A2C47}
AppName=Hancı
AppVersion={#AppVersion}
AppVerName=Hancı {#AppVersion}
AppPublisher=Hancı (ücretsiz, açık kaynak)
AppComments=Ücretsiz ve açık kaynak restoran adisyon sistemi
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\Hanci
DefaultGroupName=Hancı
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
UsePreviousSetupType=yes
LicenseFile=..\LICENSE
OutputBaseFilename=Hanci-Kurulum-{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
PrivilegesRequired=admin
WizardStyle=modern
SetupIconFile=..\assets\logo\hanci.ico
UninstallDisplayName=Hancı
UninstallDisplayIcon={app}\Program\Hanci.Desktop.exe
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"

[Messages]
tr.SelectComponentsLabel2=Bu bilgisayar restoranda ne iş görecek?
tr.FinishedLabel=Hancı kuruldu.%n%nAna PC'de ilk giriş PIN'i 1234'tür: Yönetim > Personel ekranından hemen değiştirin.%n%nGarson bilgisayarlarına aynı kurulum dosyasını "Garson / kasa PC" seçeneğiyle kurun; Ana PC'yi kendileri bulurlar.

[Types]
Name: "ana"; Description: "Ana PC — sunucu, veritabanı ve program (restoranda bir tane)"
Name: "garson"; Description: "Garson / kasa PC — sadece program (Ana PC'ye bağlanır)"

[Components]
Name: "sunucu"; Description: "Hancı Sunucu ve veritabanı (PostgreSQL)"; Types: ana; Flags: fixed
Name: "program"; Description: "Hancı programı"; Types: ana garson; Flags: fixed

[Dirs]
; Program kendini Ana PC'den güncelleyebilsin diye (yönetici izni istemeden) kullanıcılar bu klasöre yazabilir.
Name: "{app}\Program"; Permissions: users-modify; Components: program

[InstallDelete]
; Önceki sürümden kalan, yeni sürümde olmayan dosyalar sorun çıkarmasın: klasör temizlenip baştan kopyalanır.
; (Ayarlar, şifreler ve veriler %ProgramData%\Hanci'dedir; etkilenmez.)
Type: filesandordirs; Name: "{app}\Sunucu"; Components: sunucu
Type: filesandordirs; Name: "{app}\Program"; Components: program; Check: not IsUpdate

[Files]
Source: "{#Src}\Program\*"; DestDir: "{app}\Program"; Components: program; Check: not IsUpdate; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#Src}\Sunucu\*"; DestDir: "{app}\Sunucu"; Components: sunucu; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#Src}\pgsql\*"; DestDir: "{app}\pgsql"; Components: sunucu; Check: not IsUpdate; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autodesktop}\Hancı"; Filename: "{app}\Program\Hanci.Desktop.exe"; Components: program; Check: not IsUpdate
Name: "{group}\Hancı"; Filename: "{app}\Program\Hanci.Desktop.exe"; Components: program; Check: not IsUpdate
Name: "{group}\Hancı'yı Kaldır"; Filename: "{uninstallexe}"; Check: not IsUpdate

[Run]
Filename: "{app}\Program\Hanci.Desktop.exe"; Description: "Hancı'yı şimdi aç"; Components: program; Flags: postinstall nowait skipifsilent

[UninstallRun]
Filename: "{app}\Sunucu\Hanci.Server.exe"; Parameters: "kaldir"; Components: sunucu; Flags: runhidden waituntilterminated; RunOnceId: "HanciKaldir"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\Sunucu"
Type: filesandordirs; Name: "{app}\Program"

[Code]
function IsUpdate: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/GUNCELLEME') = 0 then
      Result := True;
end;

procedure StopService(const Name: String);
var
  Code: Integer;
begin
  { "net stop" servis durana kadar bekler; servis yoksa veya zaten duruksa hata kodu döner, sorun değil }
  Exec(ExpandConstant('{sys}\net.exe'), 'stop ' + Name, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if WizardIsComponentSelected('sunucu') then
  begin
    StopService('HanciServer');
    { PostgreSQL dosyaları sadece normal kurulumda değişir; güncellemede veritabanı çalışmaya devam eder }
    if not IsUpdate then
      StopService('HanciPostgres');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  Copies: String;
begin
  if (CurStep = ssPostInstall) and WizardIsComponentSelected('sunucu') then
  begin
    WizardForm.StatusLabel.Caption := 'Veritabanı ve sunucu hazırlanıyor (1-2 dakika sürebilir)...';
    if not Exec(ExpandConstant('{app}\Sunucu\Hanci.Server.exe'), 'kur', ExpandConstant('{app}\Sunucu'), SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      SuppressibleMsgBox('Sunucu kurulumu tamamlanamadı (kod ' + IntToStr(Code) + ').' + #13#10 +
        'Ayrıntılar: ' + ExpandConstant('{commonappdata}\Hanci\kurulum.log'), mbError, MB_OK, IDOK);

    { Bu kurulum dosyasını sakla: sonraki güncelleme başarısız olursa bu sürüme geri dönülür }
    Copies := ExpandConstant('{commonappdata}\Hanci\Guncelleme\kurulum');
    ForceDirectories(Copies);
    FileCopy(ExpandConstant('{srcexe}'), Copies + '\Hanci-Kurulum-{#AppVersion}.exe', False);
  end;
end;
