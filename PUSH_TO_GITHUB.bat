@echo off
chcp 65001 >nul
echo ============================================================
echo   MEP CAD Tool — GitHub Upload Script
echo   Prepared by Eng. Ahmed Reda
echo ============================================================
echo.

:: ============================================================
:: Step 1: Verify git is installed
:: ============================================================
where git >nul 2>&1
if errorlevel 1 (
    echo [ERROR] Git is not installed. Please install Git from https://git-scm.com/
    pause
    exit /b 1
)
echo [OK] Git is installed: 
git --version
echo.

:: ============================================================
:: Step 2: Ask for GitHub repository URL
:: ============================================================
set /p REPO_URL="Enter your GitHub repository URL (e.g., https://github.com/ahmedreda/MEP_CAD_TOOL.git): "
if "%REPO_URL%"=="" (
    echo [ERROR] Repository URL is required.
    pause
    exit /b 1
)
echo.

:: ============================================================
:: Step 3: Configure git user
:: ============================================================
echo [INFO] Configuring git user...
git config user.email "ahmed.reda@mep-cad-tool.com"
git config user.name "Ahmed Reda"
echo [OK] Git user configured.
echo.

:: ============================================================
:: Step 4: Initialize repository (if needed)
:: ============================================================
if not exist ".git" (
    echo [INFO] Initializing git repository...
    git init
    git checkout -b main
    echo [OK] Repository initialized on branch 'main'.
) else (
    echo [OK] Git repository already exists.
    git branch -M main 2>nul
)
echo.

:: ============================================================
:: Step 5: Add all files
:: ============================================================
echo [INFO] Adding all files to git...
git add .
echo [OK] Files added.
echo.

:: ============================================================
:: Step 6: Show status
:: ============================================================
echo [INFO] Git status:
git status --short
echo.

:: ============================================================
:: Step 7: Commit
:: ============================================================
echo [INFO] Committing files...
git commit -m "feat: Initial commit — Production-Grade MEP CAD Tool (Phases 0-6)

- Workspace Mode Manager (Design Consultant + Contractor Shop Drawing)
- 116 .cs files, 4 .xaml UI files
- 45 Command Classes, 465 registered commands
- 18 DES_* design commands, 11 SD_* shop drawing commands
- WPF Ribbons, Status Bar Indicator, Engineering Checklist
- GitHub CI/CD workflow (3 Windows + 1 Ubuntu jobs)
- Compatible with AutoCAD 2020-2027
- NFPA 13/14/20/72/90A/92/101 + SBC 201/501/801 + ASHRAE

Prepared by Eng. Ahmed Reda"
echo [OK] Committed.
echo.

:: ============================================================
:: Step 8: Add remote and push
:: ============================================================
echo [INFO] Adding remote origin...
git remote remove origin 2>nul
git remote add origin %REPO_URL%
echo [OK] Remote added: %REPO_URL%
echo.

echo [INFO] Pushing to GitHub...
echo [WARNING] This will push to the remote repository. Make sure it's empty or you have permission.
set /p CONFIRM="Continue? (Y/N): "
if /I not "%CONFIRM%"=="Y" (
    echo [CANCELLED] Push cancelled by user.
    pause
    exit /b 0
)

git push -u origin main
if errorlevel 1 (
    echo.
    echo [ERROR] Push failed. Please check:
    echo   1. Repository URL is correct
    echo   2. You have push permissions to the repository
    echo   3. The repository exists on GitHub
    echo.
    echo [INFO] Try running manually:
    echo   git push -u origin main
    pause
    exit /b 1
)

echo.
echo ============================================================
echo   [SUCCESS] Repository pushed to GitHub!
echo ============================================================
echo.
echo Next steps:
echo   1. Go to your repository on GitHub
echo   2. Enable GitHub Actions in Settings ^> Actions ^> General
echo   3. Create a tag for release: git tag v1.0.0 ^& git push origin v1.0.0
echo   4. Monitor the build in the Actions tab
echo.
pause
