<#
  Hancı sır taraması: yayından (ve isterseniz commit'ten) önce gizli bilgi sızıyor mu bakar.
  Bulursa SADECE dosya adını ve kural adını yazar; sırrın kendisini asla ekrana basmaz.

  Kullanım:
    powershell -ExecutionPolicy Bypass -File Hanci-SirTarama.ps1             (depoya girecek dosyalar)
    powershell -ExecutionPolicy Bypass -File Hanci-SirTarama.ps1 -Klasor X   (bir klasörün tamamı, örn. paket)
  Bir şey bulunursa çıkış kodu 1'dir; Hanci-Paketle.ps1 bu durumda paketlemeyi durdurur.

  Neler aranır:
    - Yasak dosyalar: özel anahtarlar (*.pem; *.pub.pem açık anahtar olduğu için serbest), *.pfx, *.p12, *.key,
      secrets.json, .env, id_rsa, appsettings.Development.json
    - Özel anahtar başlığı (BEGIN ... PRIVATE KEY), GitHub / Telegram / Cloudflare anahtar biçimleri
    - Bu bilgisayardaki gerçek sırlar (değerleri burada yazmaz, çalışırken okur):
        güncelleme imza anahtarının içeriği, geliştirme veritabanı şifresi (user-secrets),
        git e-posta adresi (GitHub'ın noreply adresi değilse)
    - Ek gizli kelimeler: %USERPROFILE%\.hanci\gizli-kelimeler.txt (her satıra bir kelime; isteğe bağlı)
#>
param(
    [string]$Klasor = ""
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

# --- Taranacak dosyalar ---
if ($Klasor) {
    $base = (Resolve-Path $Klasor).Path
    $files = Get-ChildItem $base -Recurse -File | ForEach-Object { $_.FullName }
} else {
    $base = $root
    Push-Location $root
    try { $files = git ls-files -co --exclude-standard | ForEach-Object { Join-Path $root $_ } }
    finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw "git ls-files çalışmadı" }
}
$files = @($files | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })

# --- Bu bilgisayardaki gerçek sırlar (yalnızca bellekte tutulur) ---
$literals = New-Object System.Collections.Generic.List[object]
function Add-Secret([string]$rule, [string]$value) {
    if ($value -and $value.Trim().Length -ge 6) { $literals.Add([pscustomobject]@{ Rule = $rule; Value = $value.Trim() }) }
}
$keyPath = if ($env:HANCI_IMZA_ANAHTARI) { $env:HANCI_IMZA_ANAHTARI } else { "$env:USERPROFILE\.hanci\guncelleme-imza.pem" }
if (Test-Path $keyPath) {
    # Anahtar gövdesinden iki parça: dosya kopyalanmışsa da, base64 metni bir yere yapıştırılmışsa da yakalanır
    $body = (Get-Content $keyPath | Where-Object { $_ -notmatch '-----' }) -join ''
    if ($body.Length -ge 120) {
        Add-Secret 'imza anahtarı içeriği' $body.Substring(40, 40)
        Add-Secret 'imza anahtarı içeriği' $body.Substring($body.Length - 60, 40)
    }
}
Get-ChildItem "$env:APPDATA\Microsoft\UserSecrets\*\secrets.json" -ErrorAction SilentlyContinue | ForEach-Object {
    $raw = Get-Content $_.FullName -Raw
    foreach ($m in [regex]::Matches($raw, '(?i)(?:password|pwd)=([^;"]+)')) { Add-Secret 'geliştirme veritabanı şifresi' $m.Groups[1].Value }
}
foreach ($scope in '--global', '--local') {
    $mail = git -C $root config $scope user.email 2>$null
    if ($mail -and $mail -notmatch 'noreply') { Add-Secret 'kişisel e-posta adresi' $mail }
}
$extra = "$env:USERPROFILE\.hanci\gizli-kelimeler.txt"
if (Test-Path $extra) { Get-Content $extra -Encoding UTF8 | Where-Object { $_ -and -not $_.StartsWith('#') } | ForEach-Object { Add-Secret 'gizli kelime listesi' $_ } }

# --- Biçim kuralları ---
$patterns = @(
    @{ Rule = 'özel anahtar bloğu'; Rx = '-----BEGIN (?:RSA |EC |DSA |OPENSSH |ENCRYPTED )?PRIVATE KEY-----' },
    @{ Rule = 'GitHub anahtarı'; Rx = '\b(?:gh[pousr]_[A-Za-z0-9]{36}|github_pat_[A-Za-z0-9_]{60,})\b' },
    @{ Rule = 'Telegram bot anahtarı'; Rx = '\b\d{8,10}:AA[A-Za-z0-9_-]{33}\b' },
    @{ Rule = 'Cloudflare anahtarı'; Rx = '(?i)\b(?:cf|cloudflare)[_-]?(?:api[_-]?)?token\s*[:=]\s*["'']?[A-Za-z0-9_-]{40}\b' }
) | ForEach-Object { [pscustomobject]@{ Rule = $_.Rule; Rx = [regex]::new($_.Rx, 'Compiled') } }

$forbiddenNames = @(
    @{ Rule = 'özel anahtar dosyası'; Test = { param($n) $n -like '*.pem' -and $n -notlike '*.pub.pem' } },
    @{ Rule = 'sertifika/anahtar dosyası'; Test = { param($n) $n -like '*.pfx' -or $n -like '*.p12' -or $n -like '*.key' -or $n -like 'id_rsa*' -or $n -like 'id_ed25519*' } },
    @{ Rule = 'kullanıcı sırları dosyası'; Test = { param($n) $n -eq 'secrets.json' -or $n -eq '.env' -or $n -like '.env.*' } },
    @{ Rule = 'geliştirme ayarları'; Test = { param($n) $n -eq 'appsettings.Development.json' } }
)

# --- Tarama ---
$hits = New-Object System.Collections.Generic.List[string]
$latin1 = [Text.Encoding]::GetEncoding(28591)
$maxBytes = 300MB
foreach ($f in $files) {
    $rel = $f.Substring($base.Length).TrimStart('\', '/')
    $name = [IO.Path]::GetFileName($f)
    foreach ($fn in $forbiddenNames) { if (& $fn.Test $name) { $hits.Add("$rel  →  $($fn.Rule)") } }
    $len = (Get-Item -LiteralPath $f).Length
    if ($len -eq 0 -or $len -gt $maxBytes) { continue }
    $bytes = [IO.File]::ReadAllBytes($f)
    # Latin-1: her bayt bir karakter (UTF-8 metin ve ikili dosyadaki ASCII parçalar için);
    # UTF-16: derlenmiş .NET dosyalarındaki metinler bu biçimde durur
    $texts = @($latin1.GetString($bytes))
    if ($bytes -contains 0) { $texts += [Text.Encoding]::Unicode.GetString($bytes) }
    $found = @{}
    foreach ($t in $texts) {
        foreach ($p in $patterns) { if (-not $found[$p.Rule] -and $p.Rx.IsMatch($t)) { $found[$p.Rule] = $true } }
        foreach ($s in $literals) {
            if ($found[$s.Rule]) { continue }
            $utf8AsLatin1 = $latin1.GetString([Text.Encoding]::UTF8.GetBytes($s.Value))
            if ($t.IndexOf($utf8AsLatin1, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
                $t.IndexOf($s.Value, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $found[$s.Rule] = $true }
        }
    }
    foreach ($r in $found.Keys) { $hits.Add("$rel  →  $r") }
}

$where = if ($Klasor) { $base } else { 'depoya girecek dosyalar' }
if ($hits.Count -gt 0) {
    Write-Host "`nSIR TARAMASI: $($hits.Count) sorun bulundu ($where)" -ForegroundColor Red
    $hits | Sort-Object -Unique | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    Write-Host "Bu dosyalar yayınlanmamalı. Sırrı dosyadan çıkarın (ya da dosyayı .gitignore'a ekleyin) ve tekrar deneyin." -ForegroundColor Yellow
    exit 1
}
Write-Host "Sır taraması temiz: $($files.Count) dosya, $($literals.Count) yerel sır ve $($patterns.Count) biçim kuralıyla bakıldı ($where)." -ForegroundColor Green
exit 0
