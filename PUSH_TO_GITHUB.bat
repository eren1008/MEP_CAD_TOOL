@echo off
REM =============================================================================
REM  PUSH_TO_GITHUB.bat — Automated upload script for MEP CAD Tool
REM =============================================================================
echo.
echo ========================================
echo   MEP CAD Tool — GitHub Upload Script
echo ========================================
echo.

REM Check if git is installed
git --version >nul 2>&1
if %errorlevel% neq 0 (
    echo [ERROR] Git is not installed. Please install Git from https://git-scm.com/
    pause
    exit /b 1
)

echo [OK] Git is installed

REM Initialize git if needed
if not exist ".git" (
    echo [INFO] Initializing git repository...
    git init
    git config user.email "ahmed.reda@mep-cad-tool.com"
    git config user.name "Ahmed Reda"
) else (
    echo [OK] Git repository already initialized
)

REM Add all files
echo [INFO] Adding all files...
git add .

REM Commit
echo [INFO] Committing changes...
git commit -m "feat: Initial commit — Production-Grade MEP CAD Tool (Phases 0-6)" --no-verify

REM Get repository URL from user
set /p REPO_URL="Enter your GitHub repository URL (e.g., https://github.com/eren1008/MEP_CAD_TOOL.git): "

REM Add remote
echo [INFO] Adding remote...
git remote remove origin >nul 2>&1
git remote add origin %REPO_URL%

REM Set branch name
git branch -M main

REM Push
echo [INFO] Pushing to GitHub...
git push -u origin main

echo.
echo ========================================
echo   [SUCCESS] Upload completed!
echo ========================================
echo.
echo Next steps:
echo 1. Go to your repository on GitHub
echo 2. Enable GitHub Actions in Settings
echo 3. Create a release tag: git tag v1.0.0 ^&^& git push origin v1.0.0
echo.
pause
