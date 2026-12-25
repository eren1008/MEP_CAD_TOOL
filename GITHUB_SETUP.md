# 🚀 MEP CAD Tool — GitHub Upload Guide

## Quick Start (3 Steps)

### 1️⃣ Prepare Your GitHub Repository

1. Go to https://github.com/new
2. Repository name: `MEP_CAD_TOOL`
3. Description: `Production-Grade AutoCAD MEP Plugin — Fire Fighting, HVAC, Life Safety, Fire Alarm (AutoCAD 2020-2027)`
4. Set to **Private** or **Public** (your choice)
5. **Do NOT** initialize with README, .gitignore, or license
6. Click **Create repository**

### 2️⃣ Upload to GitHub

**Option A: Use the automated script (Windows)**
```bash
# On Windows, double-click:
PUSH_TO_GITHUB.bat

# Enter your repository URL when prompted:
# https://github.com/<your-username>/MEP_CAD_TOOL.git
```

**Option B: Manual commands**
```bash
# Navigate to project folder
cd MEP_CAD_TOOL-main

# Initialize git (if not done)
git init
git add .
git commit -m "feat: Initial commit — Production-Grade MEP CAD Tool (Phases 0-6)"

# Add remote and push
git remote add origin https://github.com/<your-username>/MEP_CAD_TOOL.git
git branch -M main
git push -u origin main
```

### 3️⃣ Enable GitHub Actions

1. Go to your repository → **Settings** → **Actions** → **General**
2. Scroll to **Workflow permissions**
3. Select: **Read and write permissions**
4. Check: **Allow GitHub Actions to create and approve pull requests**
5. Click **Save**

---

## 📦 GitHub Actions Workflows

### Workflow 1: `build.yml` — CI Build
**Trigger:** Push to `main`/`develop`, Pull Requests, Manual dispatch

**Jobs:**
1. **Build AutoCAD 2020–2024** (Windows, .NET Framework 4.7.2)
   - Restore NuGet packages
   - Build solution
   - Run unit tests
   - Upload artifacts

2. **Build AutoCAD 2025–2026** (Windows, .NET 8.0)
   - Restore dependencies
   - Build solution
   - Upload artifacts

3. **Build AutoCAD 2027** (Windows, .NET 10.0)
   - Restore dependencies
   - Build solution
   - Upload artifacts

4. **Code Quality Checks** (Ubuntu)
   - Count source files and commands
   - Scan for hardcoded secrets
   - Verify workspace mode guards
   - Check C# 7.3 compatibility

### Workflow 2: `build-and-release.yml` — Release
**Trigger:** Tag push (`v*`)

**Jobs:**
1. Build all 3 AutoCAD versions
2. Create GitHub Release with artifacts
3. Generate release notes automatically

---

## 🏷️ Creating a Release

```bash
# Create and push a version tag
git tag v1.0.0
git push origin v1.0.0
```

This will:
1. Trigger the release workflow
2. Build all 3 AutoCAD versions
3. Create a GitHub Release with artifacts
4. Generate release notes

---

## 📊 Repository Structure

```
MEP_CAD_TOOL/
├── .github/
│   ├── workflows/
│   │   ├── build.yml                    ← CI build (4 jobs)
│   │   └── build-and-release.yml        ← Release on tag
│   ├── ISSUE_TEMPLATE/
│   │   ├── bug_report.md
│   │   └── feature_request.md
│   └── PULL_REQUEST_TEMPLATE.md
├── .gitignore
├── CONTRIBUTING.md
├── PUSH_TO_GITHUB.bat                   ← Automated upload script
├── README.md
├── MepCadPlugin_AutoCAD2020_2024.csproj
├── MepCadPlugin_AutoCAD2025_2026.csproj
├── MepCadPlugin_AutoCAD2027.csproj
├── Installer/
│   └── HvacDuctTool.bundle/
│       └── PackageContents.xml
└── src/
    ├── Core/
    ├── Shared/
    ├── UI/
    ├── DesignMode/
    └── ShopDrawingMode/
```

---

## 🔒 Security Notes

- **Never** commit credentials, API keys, or license files
- Use GitHub **Secrets** for sensitive data
- The `.gitignore` excludes:
  - `*.lic`, `license.key` (license files)
  - `bin/`, `obj/` (build outputs)
  - `*.user`, `*.suo` (IDE files)

---

## 📝 Commit Message Convention

```
feat: Add SD_CLASH_CHECK command for pipe/duct clash detection
fix: Fix pipe offset crash when selecting non-pipe objects
docs: Update README with GitHub setup instructions
refactor: Extract TxHelper into separate file
test: Add unit tests for WorkspaceModeManager
chore: Update .gitignore for AutoCAD 2027
```

---

## 🧪 Testing Workflow Locally

Before pushing to GitHub, test the workflow locally:

```bash
# Install act (GitHub Actions local runner)
# https://github.com/nektos/act

# Run the build workflow locally
act -j build-2020-2024
```

---

## 📞 Support

- **Issues:** https://github.com/<your-username>/MEP_CAD_TOOL/issues
- **Discussions:** https://github.com/<your-username>/MEP_CAD_TOOL/discussions
- **Email:** ahmed.reda@mep-cad-tool.com

---

## ✅ Post-Upload Checklist

After pushing to GitHub:

- [ ] Repository is visible on GitHub
- [ ] All files are uploaded (116 .cs files, 4 .xaml files)
- [ ] GitHub Actions are enabled in Settings
- [ ] First workflow run is triggered (check Actions tab)
- [ ] Build passes for all 3 AutoCAD versions
- [ ] Code quality checks pass
- [ ] Create first release tag: `git tag v1.0.0 && git push origin v1.0.0`
- [ ] GitHub Release is created automatically
- [ ] Add repository description and topics (AutoCAD, MEP, C#, WPF, NFPA, SBC)
- [ ] Enable Discussions (optional)
- [ ] Add collaborators (if team project)

---

## 🎯 Next Steps After Upload

1. **Monitor the first build** in the Actions tab
2. **Download artifacts** to verify the build
3. **Test on real AutoCAD** with the built DLL
4. **Create v1.0.0 release** for production use
5. **Share with team** for feedback
6. **Iterate** based on feedback

---

**Ready to upload? Run `PUSH_TO_GITHUB.bat` or follow the manual commands above!**
