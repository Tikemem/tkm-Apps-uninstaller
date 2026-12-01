@echo off
echo ========================================================
echo   Compilando TKMAppsUninstaller (.NET 8 WPF)
echo ========================================================
set APPDATA=%CD%\.config
dotnet build TKMAppsUninstaller.sln -c Release
echo.
echo Executavel gerado em: src\TKMAppsUninstaller.UI\bin\Release\net8.0-windows\TKMAppsUninstaller.exe
pause
