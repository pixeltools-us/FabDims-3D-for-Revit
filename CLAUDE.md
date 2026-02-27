# FabDims 3D — Claude Context Document

*Inherits rules from `C:\Code\VS\CLAUDE.md`*

## Overview

Free, open-source Revit add-in for fast 3D work-plane dimensioning on MEP fabrication spools.

**Developer:** Pixeltools
**Repo:** https://github.com/pixeltools-us/FabDims-3D-for-Revit
**PRD:** `C:\Code\VS\_workspace\prds\SpoolAutoDimensioner\PRD-MASTER.md`
**Status:** Pre-release — Phase 0 MVP in development

## Git Push

This repo is under `pixeltools-us`. Windows Credential Manager has `ix-ath` cached for github.com, so plain `git push` will fail with a 403.

**Always use the push script:**
```powershell
powershell -ExecutionPolicy Bypass -File push.ps1           # normal push
powershell -ExecutionPolicy Bypass -File push.ps1 --tags    # push with tags
```

The script fetches the `pixeltools-us` token from gh's keyring at runtime, uses it for the push, then immediately wipes it. No credentials are stored anywhere.

## Build Commands

```bash
# Debug build (most common — use R26 if Revit 2026 is installed)
dotnet build FabDims3D/FabDims3D.csproj -c "Debug.R24" -p:Platform=x64
dotnet build FabDims3D/FabDims3D.csproj -c "Debug.R25" -p:Platform=x64
dotnet build FabDims3D/FabDims3D.csproj -c "Debug.R26" -p:Platform=x64

# Release build (for bundle)
dotnet build FabDims3D/FabDims3D.csproj -c "Release.R24" -p:Platform=x64
```

Output: `FabDims3D/bin/x64/Debug.R26/FabDims3D.dll`

## Project Structure

```
FabDims3D/
├── FabDims3D.sln
├── CLAUDE.md                  # This file
├── README.md                  # Public-facing (GitHub)
├── DEVLOG.md                  # Public milestone log (required for public repos)
├── PLAN.md                    # Development plan
├── .gitignore
├── FabDims3D/
│   ├── FabDims3D.csproj       # Targets: R24 (net48), R25/R26 (net8.0-windows)
│   ├── FabDims3D.addin        # Per-Revit-version deployment manifest
│   ├── App.cs                 # IExternalApplication — registers ribbon button
│   ├── Properties/
│   │   └── AssemblyInfo.cs
│   ├── Commands/
│   │   └── DimensionModeCommand.cs   # Phase 0 MVP: work-plane mode + Aligned Dim
│   └── Resources/
│       ├── icon16.png         # TODO: create actual icons
│       └── icon32.png
└── AppStore/
    ├── PackageContents.xml    # App Store bundle manifest
    └── FabDims3D.addin        # Bundle version (no subfolder prefix in Assembly path)
```

## Key Design Decisions

| Decision | Choice | Reasoning |
|----------|--------|-----------|
| Revit versions | R2024, R2025, R2026 | Skip R2023 — simplifies config matrix (PRD open decision #2) |
| Phase 0 UI | No dialog | Tool is a pure command mode; no settings in MVP |
| Ribbon | Add-Ins tab, "FabDims 3D" panel | Matches other Pixeltools apps |
| Dimension approach | Native Aligned Dimension via PostCommand | NewDimension() fails on FabParts — zero working examples |
| Work plane source | Connector.CoordinateSystem.BasisZ | CONFIRMED API — core of Phase 0 |
| Distribution | Free, open source on GitHub | PRD decision #1 (resolved) |
| App Store | Not yet — submit after Phase 0 prototype validates | Connector CS prototype must pass first |
| License | TBD | Decide before first release |

## Phase 0 MVP — What to Build

See PRD-MASTER.md for full detail. Summary:

1. **ConnectorCS Prototype** (build first — validates core technical assumption)
   - Single C# file, no UI, console output via TaskDialog
   - Hardcode known test spool element IDs
   - 7 test cases: 90° elbow, 45° elbow, tee run/branch ID, sloped pipe, welded fitting, iteration order determinism, dim graphics visual quality
   - Pass = proceed to full build. Consistent offsets = add correction factor + proceed.

2. **DimensionModeCommand implementation**
   - Click FabPart in 3D view → read nearest connector CS → set View3D.SketchPlane
   - Plane preview symbol (TemporaryGraphicsManager overlay with text tag)
   - Toggle/cycle between Model / Connector / Dimension plane orientations
   - Escape → accept plane → PostableCommand.AlignedDimension
   - Command repeats until second Escape
   - 2D view passthrough: skip plane selection, launch Aligned Dimension directly

3. **About dialog** (WPF, using AboutDialogBase from Pixeltools.Shared)

## GUIDs

| Use | GUID |
|-----|------|
| Assembly + ClientId | F2FDC6C0-A80A-49D2-8167-832CF2196422 |
| Solution project | D264FA40-4586-4AD5-8D92-D71659AAE149 |
| PackageContents ProductCode | 4B2A8EC4-16AA-4E06-926B-610144D8E8D4 |
| PackageContents UpgradeCode | 7732E5ED-63CE-4D8A-839F-E9D01E217C2C |

## Technical Notes

- **Connector.CoordinateSystem** — `.Origin` = connector position, `.BasisZ` = flow direction. This is the key API for work plane alignment.
- **View3D.SketchPlane assignment** — throws if plane is invalid. Validate before setting.
- **PostableCommand.AlignedDimension** — use `UIApplication.PostCommand()` to hand off to native dimension workflow.
- **TemporaryGraphicsManager** — available since Revit 2018+. Use for plane preview symbol.
- **Perspective views** — cannot host annotations. Detect with `View3D.IsPerspective` and reject with message.
- **Viewport lock preservation** — save/restore `Viewport.Locked` during tool use.
- **Phase 0 uses NO NewDimension()** — user places dims interactively. NewDimension() fails on FabParts. Phase 2+ uses dimension graphics (detail curves + text notes) for auto-placement.
- **WPF** — UseWPF=true set in csproj. Icons embedded as `<Resource>` items. Create actual icons before first Revit test.

## Open Decisions from PRD

| # | Decision | Status |
|---|----------|--------|
| 2 | Revit 2023 support? | **Resolved here: Drop R2023** |
| 3 | Flange anchor: connector origin vs. face-based | Pending — needs shop standard verification |
| 4 | Main run ID on equal diameters | Pending — Phase 1 concern |
| 5 | Connector iteration order determinism | Resolve via prototype Test 6 |
| 6 | Dimension line lane assignment | Phase 2+ concern |
| 7 | Spot elevations in elevation views | v1.1 consideration |
| 8 | Dimension graphics cleanup (Remove command vs Ctrl+Z) | Phase 2+ concern |
| 9 | Performance threshold for progress bar | Phase 2+ concern |

---

*Created: 2026-02-27*
