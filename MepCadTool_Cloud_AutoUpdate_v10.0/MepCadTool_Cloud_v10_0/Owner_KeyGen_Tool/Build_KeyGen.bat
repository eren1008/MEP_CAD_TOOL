@echo off
cd /d "%~dp0"
title MEP License KeyGen Builder (PRIVATE - Eng. Ahmed Reda)
echo ============================================================
echo   Building Owner KeyGen Tool (MepLicenseKeyGen.exe)
echo   WARNING: KEEP THIS EXE PRIVATE ON YOUR OWN PC ONLY!
echo ============================================================
echo.
if exist "obj" rmdir /s /q "obj"
dotnet build "MepLicenseKeyGen.csproj" -c Release
if errorlevel 1 goto :ERR
echo.
echo ============================================================
echo   SUCCESS! Run your private KeyGen at:
echo   Owner_KeyGen_Tool\bin\Release\MepLicenseKeyGen.exe
echo ============================================================
goto :END
:ERR
echo [ERROR] KeyGen build failed. Check .NET 10 SDK installation.
:END
echo.
pause
