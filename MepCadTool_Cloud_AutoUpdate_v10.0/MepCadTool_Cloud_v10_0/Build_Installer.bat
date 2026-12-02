@echo off
cd /d "%~dp0"
title MEP Tool v10.0 - Universal Builder (AutoCAD 2020 - 2027)
echo ============================================================
echo   MEP Tool v10.0 - Universal Builder (AutoCAD 2020 - 2027)
echo   Prepared by Eng. Ahmed Reda
echo ============================================================
echo.

where dotnet >nul 2>nul
if errorlevel 1 goto :NO_DOTNET

set "BUILT_2020=0"
set "BUILT_2025=0"
set "BUILT_2027=0"

:: ============================================================
:: 1) AutoCAD 2020 - 2024 (.NET Framework 4.7 - Local OR NuGet 23.1.*)
:: ============================================================
set "PATH_2020="
if exist "Libs\2020\accoremgd.dll" set "PATH_2020=%CD%\Libs\2020"
if "%PATH_2020%"=="" if exist "C:\Program Files\Autodesk\AutoCAD 2020\accoremgd.dll" set "PATH_2020=C:\Program Files\Autodesk\AutoCAD 2020"
if "%PATH_2020%"=="" if exist "C:\Program Files\Autodesk\AutoCAD 2021\accoremgd.dll" set "PATH_2020=C:\Program Files\Autodesk\AutoCAD 2021"
if "%PATH_2020%"=="" if exist "C:\Program Files\Autodesk\AutoCAD 2022\accoremgd.dll" set "PATH_2020=C:\Program Files\Autodesk\AutoCAD 2022"
if "%PATH_2020%"=="" if exist "C:\Program Files\Autodesk\AutoCAD 2023\accoremgd.dll" set "PATH_2020=C:\Program Files\Autodesk\AutoCAD 2023"
if "%PATH_2020%"=="" if exist "C:\Program Files\Autodesk\AutoCAD 2024\accoremgd.dll" set "PATH_2020=C:\Program Files\Autodesk\AutoCAD 2024"

if exist "obj" rmdir /s /q "obj"

if "%PATH_2020%"=="" goto :BUILD_2020_NUGET

echo [1/3] Building for AutoCAD 2020-2024 (.NET 4.7) using local DLLs: %PATH_2020%
dotnet build "MepCadPlugin_AutoCAD2020_2024.csproj" -c Release -p:AutoCADPath="%PATH_2020%"
if errorlevel 1 goto :ERR_2020
goto :COPY_2020

:BUILD_2020_NUGET
echo [1/3] Building for AutoCAD 2020-2024 (.NET 4.7) via official Autodesk NuGet (AutoCAD.NET 23.1)...
dotnet build "MepCadPlugin_AutoCAD2020_2024.csproj" -c Release
if errorlevel 1 goto :ERR_2020

:COPY_2020
if not exist "Installer\HvacDuctTool.bundle\Contents\2020_2024" mkdir "Installer\HvacDuctTool.bundle\Contents\2020_2024"
copy /Y "bin\Release\2020_2024\HvacDuctPlugin.dll" "Installer\HvacDuctTool.bundle\Contents\2020_2024\HvacDuctPlugin.dll" >nul
set "BUILT_2020=1"
echo [OK] AutoCAD 2020-2024 DLL ready!
echo.
goto :CHECK_2025

:ERR_2020
echo [WARNING] Failed to build AutoCAD 2020-2024 DLL. Check internet connection for NuGet restore.
echo.

:: ============================================================
:: 2) AutoCAD 2025 - 2026 (.NET 8.0 - Local OR NuGet 25.0.1)
:: ============================================================
:CHECK_2025
set "PATH_2025="
if exist "Libs\2025\accoremgd.dll" set "PATH_2025=%CD%\Libs\2025"
if "%PATH_2025%"=="" if exist "C:\Program Files\Autodesk\AutoCAD 2025\accoremgd.dll" set "PATH_2025=C:\Program Files\Autodesk\AutoCAD 2025"
if "%PATH_2025%"=="" if exist "C:\Program Files\Autodesk\AutoCAD 2026\accoremgd.dll" set "PATH_2025=C:\Program Files\Autodesk\AutoCAD 2026"

if exist "obj" rmdir /s /q "obj"

if "%PATH_2025%"=="" goto :BUILD_2025_NUGET

echo [2/3] Building for AutoCAD 2025-2026 (.NET 8.0) using local DLLs: %PATH_2025%
dotnet build "MepCadPlugin_AutoCAD2025_2026.csproj" -c Release -p:AutoCADPath="%PATH_2025%"
if errorlevel 1 goto :ERR_2025
goto :COPY_2025

:BUILD_2025_NUGET
echo [2/3] Building for AutoCAD 2025-2026 (.NET 8.0) via official Autodesk NuGet (AutoCAD.NET 25.0.1)...
dotnet build "MepCadPlugin_AutoCAD2025_2026.csproj" -c Release
if errorlevel 1 goto :ERR_2025

:COPY_2025
if not exist "Installer\HvacDuctTool.bundle\Contents\2025_2026" mkdir "Installer\HvacDuctTool.bundle\Contents\2025_2026"
copy /Y "bin\Release\2025_2026\HvacDuctPlugin.dll" "Installer\HvacDuctTool.bundle\Contents\2025_2026\HvacDuctPlugin.dll" >nul
set "BUILT_2025=1"
echo [OK] AutoCAD 2025-2026 DLL ready!
echo.
goto :CHECK_2027

:ERR_2025
echo [WARNING] Failed to build AutoCAD 2025-2026 DLL.
echo.

:: ============================================================
:: 3) AutoCAD 2027 (.NET 10.0)
:: ============================================================
:CHECK_2027
set "PATH_2027="
if exist "C:\Program Files\Autodesk\AutoCAD 2027\accoremgd.dll" set "PATH_2027=C:\Program Files\Autodesk\AutoCAD 2027"

if exist "obj" rmdir /s /q "obj"

if "%PATH_2027%"=="" goto :BUILD_2027_NUGET

echo [3/3] Building for AutoCAD 2027 (.NET 10.0) using local DLLs: %PATH_2027%
dotnet build "MepCadPlugin_AutoCAD2027.csproj" -c Release -p:AutoCADPath="%PATH_2027%"
if errorlevel 1 goto :SUMMARY_CHECK
goto :COPY_2027

:BUILD_2027_NUGET
echo [3/3] Building for AutoCAD 2027 (.NET 10.0) via NuGet (AutoCAD.NET 26.0)...
dotnet build "MepCadPlugin_AutoCAD2027.csproj" -c Release
if errorlevel 1 goto :SUMMARY_CHECK

:COPY_2027
if not exist "Installer\HvacDuctTool.bundle\Contents\2027" mkdir "Installer\HvacDuctTool.bundle\Contents\2027"
copy /Y "bin\Release\2027\HvacDuctPlugin.dll" "Installer\HvacDuctTool.bundle\Contents\2027\HvacDuctPlugin.dll" >nul
set "BUILT_2027=1"
echo [OK] AutoCAD 2027 DLL ready!
echo.

:SUMMARY_CHECK
if "%BUILT_2020%"=="0" if "%BUILT_2025%"=="0" if "%BUILT_2027%"=="0" goto :NONE_BUILT

echo ============================================================
echo   Build Summary (1 = Included in EXE, 0 = Skipped):
echo     AutoCAD 2020 - 2024 : %BUILT_2020%
echo     AutoCAD 2025 - 2026 : %BUILT_2025%
echo     AutoCAD 2027        : %BUILT_2027%
echo ============================================================
echo.
echo Searching for Inno Setup 6 Compiler...
set "ISCC="
if exist "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" set "ISCC=C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
if exist "C:\Program Files\Inno Setup 6\ISCC.exe" set "ISCC=C:\Program Files\Inno Setup 6\ISCC.exe"

if "%ISCC%"=="" goto :NO_INNO

"%ISCC%" "Installer\MepCadInstaller.iss"
if errorlevel 1 goto :INNO_FAILED

echo.
echo ============================================================
echo   SUCCESS! Universal Installer EXE created at:
echo   Installer\Output\MepCadTool_Setup_AutoCAD_2020_2027_v10.0.0.exe
echo ============================================================
goto :END

:NO_DOTNET
echo [ERROR] .NET SDK is not installed on this PC.
goto :END

:NONE_BUILT
echo [ERROR] Build failed for all targets. Check the errors above.
goto :END

:NO_INNO
echo [INFO] Inno Setup 6 is not installed, so EXE was skipped.
echo The bundle is ready inside Installer\HvacDuctTool.bundle
goto :END

:INNO_FAILED
echo [ERROR] Inno Setup failed. Check the message above.
goto :END

:END
echo.
pause
