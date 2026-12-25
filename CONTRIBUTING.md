# Contributing to MEP CAD Tool

## Development Setup

### Prerequisites
- **Visual Studio 2022** or **Rider** with:
  - .NET Desktop Development workload
  - AutoCAD .NET API references (accoremgd, acdbmgd, acmgd, AdWindows)
- **AutoCAD 2020–2027** installed on Windows
- **Git** for version control

### Branch Strategy
```
main       → Production-ready code (protected)
develop    → Integration branch (feature branches merge here)
feature/*  → New features (e.g., feature/sd-clash-checker)
fix/*      → Bug fixes (e.g., fix/pipe-offset-crash)
```

### Commit Convention
```
feat:     New feature
fix:      Bug fix
docs:     Documentation only
refactor: Code refactoring (no functional changes)
test:     Adding/updating tests
chore:    Build, CI, dependencies
```

### Workspace Mode Rules
- **DES_*** commands: Design Consultant Mode only
- **SD_*** commands: Contractor Shop Drawing Mode only
- **MEPFLOW_*** commands: Shared (both modes)
- **AUTO_*** commands: Design Consultant Mode only (forbidden in Shop Drawing)

### Code Quality Checklist
Before submitting a PR:
- [ ] Code compiles with 0 errors on all 3 `.csproj` files
- [ ] All new commands have `[CommandMethod]` attribute
- [ ] All `SD_*` commands check `WorkspaceModeManager.IsShopDrawingMode()`
- [ ] All `DES_*` commands check `WorkspaceModeManager.IsDesignMode()`
- [ ] All commands check `LicenseGuard.EnsureAuthorized()`
- [ ] No C# 8+ features in AutoCAD 2020-2024 project
- [ ] WPF only (no `System.Windows.Forms` or `System.Drawing`)
- [ ] Transactions wrapped in `TxHelper`
- [ ] `PromptStatus.Cancel` handled gracefully
