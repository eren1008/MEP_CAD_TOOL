---
name: Pull Request
about: Submit a pull request for review
title: '[DES_*/SD_*/MEPFLOW_*] '
labels: review
---

## Description
Brief description of changes in this PR.

## Type of Change
- [ ] 🐛 Bug fix (non-breaking change that fixes an issue)
- [ ] ✨ New feature (non-breaking change that adds functionality)
- [ ] 💥 Breaking change (fix or feature that would cause existing functionality to not work as expected)
- [ ] 📝 Documentation update
- [ ] 🔧 Refactoring (no functional changes)
- [ ] ⚡ Performance improvement

## Workspace Mode
- [ ] Design Consultant Mode (DES_*)
- [ ] Contractor Shop Drawing Mode (SD_*)
- [ ] Shared (MEPFLOW_*)

## Files Changed
List the main files changed in this PR:
- `src/DesignMode/...`
- `src/ShopDrawingMode/...`
- `src/UI/...`

## New Commands
If this PR adds new commands, list them:
- `DES_*` or `SD_*` or `MEPFLOW_*`: [command name]
- Description: [brief description]
- Workspace mode: [Design/Shop/Shared]

## Testing
- [ ] Tested on AutoCAD 2020 (.NET Framework 4.7.2)
- [ ] Tested on AutoCAD 2025-2026 (.NET 8.0)
- [ ] Tested on AutoCAD 2027 (.NET 10.0)
- [ ] Workspace mode guards verified
- [ ] License guard verified
- [ ] No C# 8+ features in AutoCAD 2020-2024 project
- [ ] WPF only (no System.Windows.Forms)

## Engineering Review Checklist
- [ ] Code follows C# 7.3 standards for AutoCAD 2020-2024
- [ ] All transactions use `TxHelper`
- [ ] All user inputs validated
- [ ] Error handling covers `PromptStatus.Cancel`
- [ ] No hardcoded credentials or secrets
- [ ] Layer standards followed (ARCH-*, SD-*, etc.)
- [ ] Units handled correctly (mm/cm/m)

## Screenshots
If applicable, add screenshots showing the feature.

## Related Issues
Closes #(issue number)
