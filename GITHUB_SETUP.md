# GitHub Setup Guide

## Upload to GitHub

1. Go to https://github.com/new
2. Repository name: `MEP_CAD_TOOL`
3. Create repository (do NOT initialize with README)
4. Run `PUSH_TO_GITHUB.bat` or use git commands:

```bash
git init
git add .
git commit -m "feat: Initial commit — Production-Grade MEP CAD Tool"
git remote add origin https://github.com/<your-username>/MEP_CAD_TOOL.git
git branch -M main
git push -u origin main
```

## Enable GitHub Actions

1. Go to Settings → Actions → General
2. Select: "Read and write permissions"
3. Check: "Allow GitHub Actions to create and approve pull requests"
4. Save

## Create Release

```bash
git tag v1.0.0
git push origin v1.0.0
```

This will trigger the release workflow automatically.

## Project Structure

```
MEP_CAD_TOOL/
├── src/
│   ├── Core/                    # Core infrastructure
│   ├── Shared/                  # Shared utilities
│   ├── UI/                      # WPF interfaces
│   ├── DesignMode/              # Design Consultant Mode (DES_*)
│   └── ShopDrawingMode/         # Contractor Shop Drawing Mode (SD_*)
├── Installer/
├── .github/workflows/
├── MepCadPlugin_AutoCAD2020_2024.csproj
├── MepCadPlugin_AutoCAD2025_2026.csproj
└── MepCadPlugin_AutoCAD2027.csproj
```

## Commands

- **Design Mode**: `DES_*` — Auto-design, code checks, calculations
- **Shop Drawing Mode**: `SD_*` — Interactive drawing, clash check, BOQ
- **Shared**: `MEPFLOW_*` — Workspace switcher, top bar, palette

## Support

- Issues: https://github.com/eren1008/MEP_CAD_TOOL/issues
- Email: ahmed.reda@mep-cad-tool.com
