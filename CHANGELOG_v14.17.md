# CHANGELOG v14.17.0 — Full Rebuild & Strict Workspace Mode Separation

## Architectural & Build Fixes (0 Errors across AutoCAD 2020–2027)
- Removed 38 duplicate subfolder `.cs` files while preserving the full original 65 KB `src/RevitRoomCommands.cs` and all 39 core engines.
- Rebuilt all three `.csproj` files (`2020_2024` net47/C# 7.3, `2025_2026` net8.0, `2027` net10.0) with explicit WPF `<Page>` entries and fixed missing `AutoCAD.NET` NuGet reference on AutoCAD 2027.
- Merged `LicenseGuard` as a clean `partial` static class (`LicenseSystemEngine.cs` + `Core/LicenseGuard.cs`).
- Fixed all AutoCAD .NET API incompatibilities: `ColorMethod.ByAci` (14 files), `AcadApp.Version`, `TransactionHelper.AddNew`, `EntityJig` / `JigPromptPointOptions`, `PromptSelectionOptions.MessageForAdding`, `Keywords.Default`, `Tolerance(1e-9, 0.1)`, `Autodesk.AutoCAD.Windows.Pane`, and C# 7.3 compliance.
- Fixed WPF XAML & Code-Behind (`EngineeringChecklistWindow.xaml`, `WorkspaceSwitcherWindow.xaml`, `RoomReviewDialog.cs`).

## Strict Workspace Mode Separation
- **Design Consultant Mode (`DES_*`, `AUTO_*`, `AI_*`)**: Wired all 17 `DES_*` commands to real engines + real `DES_CODE_CHECK` audit.
- **Contractor Shop Drawing Mode (`SD_*`)**: Implemented all 10 missing `SD_*` commands (`SD_PIPE_OFFSET`, `SD_JUMP_ROLL`, `SD_DROPS_RISERS`, `SD_SPRINKLER_ARM`, `SD_FITTING_TEE`, `SD_FITTING_ELBOW`, `SD_DUCT_FITTING`, `SD_INSULATION`, `SD_HANGER_TYPES`, `SD_CLASH_FIX`).
- Enforced live strict separation across **Ribbon**, **Side Panel (`MepFlowPaletteUI`)**, **Top Bar (`MepFlowTopDuctBar`)**, and **Status Bar (`StatusBarModeIndicator`)** so auto-design buttons are hidden and blocked in Shop Drawing Mode.
