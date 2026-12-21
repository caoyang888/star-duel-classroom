@echo off
setlocal
chcp 65001 >nul
if "%~1"=="" (
    echo Usage: Start-Nova.cmd "C:\path\class.lesson.host.json" [local IPv4] [--discover]
    exit /b 64
)
where dotnet >nul 2>nul
if errorlevel 1 (
    echo Install the Microsoft ASP.NET Core Runtime 10 for Windows first.
    exit /b 69
)
dotnet --list-runtimes | findstr /B /C:"Microsoft.AspNetCore.App 10." >nul
if errorlevel 1 (
    echo Missing the Microsoft ASP.NET Core Runtime 10 for this CPU architecture.
    exit /b 69
)
if "%~2"=="" (
    dotnet "%~dp0Nova.Host.dll" --teacher "%~f1"
) else (
    if "%~3"=="" (
        dotnet "%~dp0Nova.Host.dll" --teacher "%~f1" "%~2"
    ) else (
        dotnet "%~dp0Nova.Host.dll" --teacher "%~f1" "%~2" "%~3"
    )
)
exit /b %ERRORLEVEL%
