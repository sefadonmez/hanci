@echo off
chcp 65001 >nul
title Hanci - Derle ve Test Et
cd /d "%~dp0"
taskkill /im Hanci.Desktop.exe /f >nul 2>&1
taskkill /im Hanci.Server.exe /f >nul 2>&1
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
