<#
  Hancı yayın paketi hazırlar:  artifacts\yayin\<sürüm>\
    Hanci-Kurulum-<sürüm>.exe   (Ana PC ve Garson PC için tek kurulum dosyası)
    surum.json + surum.json.sig (güncelleme bilgisi, imzalı)
  Bu üç dosya GitHub Releases'a (veya USB belleğe) konur.

  Kullanım:  powershell -ExecutionPolicy Bypass -File Hanci-Paketle.ps1 [-Notlar "Neler değişti"]
  Sürüm numarası Directory.Build.props içindeki <Version>'dan okunur.
  Sürüm notları: -Notlar verilmezse surum-notlari\<sürüm>.txt okunur.
  Sır taraması (Hanci-SirTarama.ps1) derlemeden önce depoda, kurulum dosyasından önce pakette çalışır;
  gizli bilgi bulursa paketleme durur.

  Gerekenler:
    - .NET SDK, Inno Setup 6 (winget install JRSoftware.InnoSetup)
    - PostgreSQL ikili dosyaları: $env:HANCI_PGSQL (varsayılan %LOCALAPPDATA%\HanciDev\pgsql)
    - İmza anahtarı: $env:HANCI_IMZA_ANAHTARI (varsayılan %USERPROFILE%\.hanci\guncelleme-imza.pem)
      GİZLİDİR, depoya konmaz. Kaybolursa kurulu sistemler yeni güncellemeleri kabul etmez.
#>
param(
    [string]$Notlar = ""
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location $root

[xml]$props = Get-Content "$root\Directory.Build.props"
$version = "$($props.Project.PropertyGroup.Version)".Trim()
$key = if ($env:HANCI_IMZA_ANAHTARI) { $env:HANCI_IMZA_ANAHTARI } else { "$env:USERPROFILE\.hanci\guncelleme-imza.pem" }
$pgsql = if ($env:HANCI_PGSQL) { $env:HANCI_PGSQL } else { "$env:LOCALAPPDATA\HanciDev\pgsql" }
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not (Test-Path $key)) { throw "İmza anahtarı bulunamadı: $key" }
if (-not (Test-Path "$pgsql\bin\postgres.exe")) { throw "PostgreSQL bulunamadı: $pgsql (HANCI_PGSQL ile belirtin)" }
if (-not $iscc) { throw "Inno Setup bulunamadı. Kurmak için: winget install JRSoftware.InnoSetup" }

$stage = "$root\artifacts\hazirlik"
$out = "$root\artifacts\yayin\$version"
function Step($m) { Write-Host "`n=== $m ===" -ForegroundColor Cyan }
function Check($what) { if ($LASTEXITCODE -ne 0) { throw "$what başarısız (kod $LASTEXITCODE)" } }
function Scan([string]$folder) {
    if ($folder) { & "$root\Hanci-SirTarama.ps1" -Klasor $folder } else { & "$root\Hanci-SirTarama.ps1" }
    if ($LASTEXITCODE -ne 0) { throw "Sır taraması gizli bilgi buldu; paketleme durduruldu. Yukarıdaki dosyalara bakın." }
}

Step "Hancı $version paketleniyor"
Step "Sır taraması (depo)"
Scan ""
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage, $out | Out-Null

Step "Güncelleyici"
dotnet publish src\Hanci.Guncelleyici -c Release -r win-x64 -o "$stage\guncelleyici" -nologo -v q; Check "Güncelleyici derlemesi"
$updater = "$stage\guncelleyici\Hanci.Guncelleyici.exe"

Step "Sunucu"
dotnet publish src\Hanci.Server -c Release -r win-x64 --self-contained -p:DebugType=none -o "$stage\Sunucu" -nologo -v q; Check "Sunucu derlemesi"
Remove-Item "$stage\Sunucu\appsettings.Development.json" -ErrorAction SilentlyContinue

Step "Program"
dotnet publish src\Hanci.Desktop -c Release -r win-x64 --self-contained -p:DebugType=none -o "$stage\Program" -nologo -v q; Check "Program derlemesi"

Copy-Item $updater "$stage\Sunucu\"
Copy-Item $updater "$stage\Program\"

Step "Garson PC paketi (Ana PC'den dağıtılır)"
& $updater istemci-paketi "$stage\Program" "$stage\Sunucu\istemci" $version $key; Check "Garson paketi"

Step "PostgreSQL (sadece çalışması için gerekenler: bin, lib, share)"
foreach ($d in 'bin', 'lib', 'share') {
    robocopy "$pgsql\$d" "$stage\pgsql\$d" /E /NFL /NDL /NJH /NJS /NP /XF *.lib *.pdb | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "PostgreSQL kopyalanamadı ($d)" }
}
Copy-Item "$pgsql\server_license.txt" "$stage\pgsql\" -ErrorAction SilentlyContinue
$global:LASTEXITCODE = 0

Step "Sır taraması (pakete girecek dosyalar)"
Scan $stage

Step "Kurulum dosyası (Inno Setup)"
& $iscc /Q "/DAppVersion=$version" "/DSrc=$stage" "/O$out" "$root\installer\Hanci.iss"; Check "Inno Setup"
$setup = "$out\Hanci-Kurulum-$version.exe"

Step "Güncelleme bilgisi ve imza"
$notesFile = "$stage\notlar.txt"
if ($Notlar) { [IO.File]::WriteAllText($notesFile, $Notlar, [Text.UTF8Encoding]::new($false)) }
elseif (Test-Path "$root\surum-notlari\$version.txt") { Copy-Item "$root\surum-notlari\$version.txt" $notesFile }
& $updater surum $setup $version $notesFile $key; Check "İmzalama"

$size = [math]::Round((Get-Item $setup).Length / 1MB)
Write-Host "`nHazır: $out" -ForegroundColor Green
Write-Host "  Hanci-Kurulum-$version.exe ($size MB), surum.json, surum.json.sig"
Write-Host "  Bu üç dosyayı GitHub Releases'a (veya USB belleğe) koyun."
