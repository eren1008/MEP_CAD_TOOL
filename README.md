# MEP CAD Tool

**Production-Grade AutoCAD MEP Plugin** — Fire Fighting, HVAC, Life Safety, Fire Alarm

[AutoCAD 2020-2024](https://www.autodesk.com/products/autocad/overview) • [AutoCAD 2025-2026](https://www.autodesk.com/products/autocad/overview) • [AutoCAD 2027](https://www.autodesk.com/products/autocad/overview)

## Features

### 🔥 Fire Fighting (NFPA 13 / 14 / 20 & SBC 801)
- Automatic sprinkler layout with exact spacing
- Hydraulic network: Riser → Pre-ZCV FHC DN65 → ZCV → Cross-Main → Sub-Main → Branch
- Cold Soldering check
- Fire pump head calculation
- FM-200 / Novec clean agent for electrical rooms

### ❄️ HVAC & Smoke Control (SBC 501 / ASHRAE / NFPA 90A / 92)
- CFM load calculation per room
- Equal friction duct sizing
- VCD on branches, FSD at wall penetrations
- Smoke control pressure differential (PRD)

### 🛡️ Life Safety (SBC 201 / NFPA 101)
- Occupant load calculation
- Egress path calculation with Travel Distance
- Fire rated walls (FD30/60/90) classification
- Exit signs, panic hardware

### 🚨 Fire Alarm (NFPA 72 & SBC 801 Sec. 907)
- Detector placement (SD/HD/MD)
- MCP placement at exits
- Loop addressing with 20% spare
- Cable routing room-by-room

### 🔧 Shop Drawing Mode (Contractor)
- Interactive double-line pipe/duct drawing
- True-OD pipe with fittings (Tee, Elbow, Reducer, Cross)
- Smart hanger placement
- 3D clash detection
- Smart tagging with leaders
- BOQ export (CSV/Excel)
- Automatic legend generation
- Pump room details

## Workspace Modes

| Mode | Prefix | Description |
|------|--------|-------------|
| **Design Consultant** | `DES_*` | Auto-design, code checks, calculations |
| **Contractor Shop Drawing** | `SD_*` | Interactive drawing, clash check, BOQ |
| **Shared** | `MEPFLOW_*` | Workspace switcher, top bar, palette |

## Installation

1. Build the project in Visual Studio or Rider
2. Copy the generated `.dll` and `.bundle` files to AutoCAD support folder
3. Load with `NETLOAD` command in AutoCAD

## Building

### AutoCAD 2020-2024 (.NET Framework 4.7.2)
```
msbuild MepCadPlugin_AutoCAD2020_2024.csproj /p:Configuration=Release
```

### AutoCAD 2025-2026 (.NET 8.0)
```
dotnet build MepCadPlugin_AutoCAD2025_2026.csproj -c Release
```

### AutoCAD 2027 (.NET 10.0)
```
dotnet build MepCadPlugin_AutoCAD2027.csproj -c Release
```

## Support

- **Email**: eng.ahmed.reda@gmail.com
- **Phone**: +966567161956
- **Issues**: https://github.com/eren1008/MEP_CAD_TOOL/issues

## License

© 2024 Eng. Ahmed Reda. All rights reserved.

## Version

Current version: **v14.16.0**
