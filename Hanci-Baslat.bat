@echo off
chcp 65001 >nul
title Hanci - Derle ve Baslat
cd /d "%~dp0"

echo.
echo  === HANCI: derle ve baslat ===
echo  (Acik Hanci pencereleri kapatilir, yeni surum derlenip acilir.)
echo.

taskkill /im Hanci.Desktop.exe /f >nul 2>&1
taskkill /im Hanci.Server.exe /f >nul 2>&1

echo  [1/3] Derleniyor...
dotnet build Hanci.slnx -v q -nologo
if errorlevel 1 (
    echo.
    echo  !!! DERLEME HATASI - yukaridaki hatayi Claude'a gonderin.
    pause
    exit /b 1
)

echo  [2/3] Sunucu baslatiliyor (ayri pencerede)...
start "Hanci Sunucu" /min cmd /k "set ASPNETCORE_ENVIRONMENT=Development&& dotnet run --no-build --no-launch-profile --project src\Hanci.Server"

powershell -NoProfile -Command "for($i=0;$i -lt 60;$i++){try{Invoke-RestMethod http://localhost:5080/api/info -TimeoutSec 2|Out-Null;exit 0}catch{Start-Sleep -Milliseconds 500}};exit 1"
if errorlevel 1 (
    echo  !!! Sunucu 30 saniyede acilmadi. "Hanci Sunucu" penceresindeki hatayi Claude'a gonderin.
    pause
    exit /b 1
)

echo  [3/3] Program aciliyor...
start "" "src\Hanci.Desktop\bin\Debug\net10.0-windows\Hanci.Desktop.exe"
exit /b 0
