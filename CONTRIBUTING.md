# Contributing to MEP CAD Tool

Thank you for your interest in contributing to this project!

## Code Standards

### C# Version Compatibility
- **AutoCAD 2020-2024**: C# 7.3 only (no `^1`, `switch expressions`, `using var`)
- **AutoCAD 2025-2026**: C# 8.0
- **AutoCAD 2027**: C# 10.0

### WPF Only
- No `System.Windows.Forms` or `System.Drawing`
- All dialogs must use WPF (`Window`, `Button`, etc.)

### Transaction Safety
- Always use `TxHelper` for database operations
- Always handle `PromptStatus.Cancel`
- Never leave transactions open

### Workspace Mode
- All Design commands: `DES_*` prefix
- All Shop Drawing commands: `SD_*` prefix
- All shared commands: `MEPFLOW_*` prefix
- Never show Auto-Design commands in Shop Drawing mode

## Commit Message Convention
```
feat: Add SD_CLASH_CHECK command for pipe/duct clash detection
fix: Fix pipe offset crash when selecting non-pipe objects
docs: Update README with GitHub setup instructions
refactor: Extract TxHelper into separate file
test: Add unit tests for WorkspaceModeManager
chore: Update .gitignore for AutoCAD 2027
```

## Testing Checklist
Before submitting a PR:
- [ ] Tested on AutoCAD 2020 (.NET Framework 4.7.2)
- [ ] Tested on AutoCAD 2025-2026 (.NET 8.0)
- [ ] Tested on AutoCAD 2027 (.NET 10.0)
- [ ] Workspace mode guards verified
- [ ] No C# 8+ features in AutoCAD 2020-2024 project
- [ ] WPF only (no System.Windows.Forms)

## Questions?
Contact: eng.ahmed.reda@gmail.com
