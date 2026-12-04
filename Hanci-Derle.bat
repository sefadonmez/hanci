@echo off
chcp 65001 >nul
title Hanci - Derle ve Test Et
cd /d "%~dp0"
rem Sadece bu klasorden calisan Hanci'yi kapat (kurulu Hanci'ya dokunma)
powershell -NoProfile -Command "Get-Process Hanci.Desktop,Hanci.Server -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '%~dp0*' } | Stop-Process -Force"
echo  Derleniyor...
dotnet build Hanci.slnx -v q -nologo || goto hata
echo  Testler calisiyor...
dotnet test Hanci.slnx --no-build -v q -nologo || goto hata
echo.
echo  Tamam: derleme ve testler basarili.
pause
exit /b 0
:hata
echo.
echo  !!! HATA - yukaridaki ciktiyi Claude'a gonderin.
pause
exit /b 1
