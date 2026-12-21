@echo off
setlocal
chcp 65001 >nul
if "%~1"=="" (
    echo Usage: Start-Nova.cmd "C:\path\class.lesson.host.json" [local IPv4] [--discover]
    echo        Start-Nova.cmd --list-network
    echo        Start-Nova.cmd --pilot-seat local-ipv4 player-port room-code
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
if /I "%~1"=="--pilot-seat" (
    if not "%~5"=="" exit /b 64
    dotnet "%~dp0Nova.Host.dll" --pilot-seat "%~2" "%~3" "%~4"
    goto done
)
if /I "%~1"=="--list-network" (
    if not "%~2"=="" exit /b 64
    dotnet "%~dp0Nova.Host.dll" --list-network
    goto done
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
:done
exit /b %ERRORLEVEL%
