@echo off
chcp 65001 >nul
title Hanci - Derle ve Baslat (deneme)
cd /d "%~dp0"

rem Deneme surumu kurulu Hanci'dan tamamen ayridir:
rem   sunucu 5090 portunda, gelistirme veritabaninda calisir; program ayarlari %LOCALAPPDATA%\HanciDev\client.json
rem   Kurulu Hanci (5080, Windows servisi) kapatilmaz, ayarlari degismez.
set DEV_PORT=5090
set HANCI_CONFIG=%LOCALAPPDATA%\HanciDev\client.json

echo.
echo  === HANCI: derle ve baslat (deneme, port %DEV_PORT%) ===
echo.

call :kapat

echo  [1/3] Derleniyor...
dotnet build Hanci.slnx -v q -nologo
if errorlevel 1 (
    echo.
    echo  !!! DERLEME HATASI - yukaridaki hatayi Claude'a gonderin.
    pause
    exit /b 1
)

echo  [2/3] Sunucu baslatiliyor (ayri pencerede)...
start "Hanci Sunucu (deneme)" /min cmd /k "set ASPNETCORE_ENVIRONMENT=Development&& set Hanci__Port=%DEV_PORT%&& dotnet run --no-build --no-launch-profile --project src\Hanci.Server"

powershell -NoProfile -Command "for($i=0;$i -lt 60;$i++){try{Invoke-RestMethod http://localhost:%DEV_PORT%/api/info -TimeoutSec 2|Out-Null;exit 0}catch{Start-Sleep -Milliseconds 500}};exit 1"
if errorlevel 1 (
    echo  !!! Sunucu 30 saniyede acilmadi. "Hanci Sunucu (deneme)" penceresindeki hatayi Claude'a gonderin.
    pause
    exit /b 1
)

rem Ilk calistirmada program dogrudan deneme sunucusuna baglansin
if not exist "%HANCI_CONFIG%" powershell -NoProfile -Command "New-Item -ItemType Directory -Force (Split-Path $env:HANCI_CONFIG) | Out-Null; '{\"ServerUrl\":\"http://localhost:%DEV_PORT%\",\"TerminalName\":\"Deneme Kasa\",\"TerminalType\":0}' | Set-Content -Encoding utf8 $env:HANCI_CONFIG"

echo  [3/3] Program aciliyor...
start "" "src\Hanci.Desktop\bin\Debug\net10.0-windows\Hanci.Desktop.exe"
exit /b 0

:kapat
rem Sadece bu klasorden calisan Hanci'yi kapat (kurulu Hanci'ya dokunma)
powershell -NoProfile -Command "Get-Process Hanci.Desktop,Hanci.Server -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '%~dp0*' } | Stop-Process -Force"
exit /b 0
