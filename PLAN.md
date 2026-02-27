# FabDims 3D — Plan

*For completed items, see PLAN_ARCHIVE.md (when created)*

**PRD:** `C:\Code\VS\_workspace\prds\SpoolAutoDimensioner\PRD-MASTER.md`

---

## Status

**Phase 0 — Pre-Prototype.** Scaffold created, not yet buildable (icons missing, command is stub).

---

## Immediate: Get to Buildable

- [ ] Create placeholder icon files (`Resources/icon16.png`, `Resources/icon32.png`) — 16x16 and 32x32 grey squares are fine for development
- [ ] Verify `dotnet build -c "Debug.R24"` succeeds
- [ ] Deploy to Revit 2024/2026 and confirm button appears on Add-Ins tab

---

## Phase 0 — ConnectorCS Prototype (Build First)

The prototype validates the core technical assumption before full build. See PRD §"Connector CS Reliability — Prototype Required".

**7 test cases on a known test spool:**

| Test | Validates |
|------|-----------|
| 1 | 90° elbow axis alignment — computed C-E matches spec sheet within 1/8" |
| 2 | 45° elbow intersection matches expected geometry |
| 3 | Tee run/branch ID via dot product — most collinear pair = run |
| 4 | Sloped pipe: BasisZ reflects actual slope |
| 5 | Welded vs. threaded fitting: no unexpected CS offsets |
| 6 | Connector iteration order determinism across sessions/reopens |
| 7 | Dimension graphics visual quality (detail line + text note vs. manual dim) |

**Decision gate:**
- Tests 1-3 pass → **proceed to full Phase 0 build**
- Consistent offsets → **add correction factor, proceed**
- Tests 4-5 fail → **scope MVP to horizontal runs, flag sloped in dry-run**
- Test 6 fails → **add sorting logic (by origin coords or connector ID)**

**Prototype approach:** Add a temporary `ConnectorCSPrototype.cs` command, hardcode known element IDs, output results via `TaskDialog`. Remove after tests pass.

---

## Phase 0 — Full Build (after prototype passes)

### DimensionModeCommand

- [ ] Pick FabPart in 3D view (`Selection.PickObject`)
- [ ] Read nearest connector CS (`ConnectorManager.Connectors`, `Connector.CoordinateSystem`)
- [ ] Set work plane (`View3D.SketchPlane`)
- [ ] Plane preview symbol (TemporaryGraphicsManager — place at connector with text tag showing "Model" / "Connector" / "Dimension")
- [ ] Plane toggle on click — cycle between available orientations
- [ ] Click existing dimension to inherit its work plane
- [ ] Escape → accept plane → `UIApplication.PostCommand(PostableCommand.AlignedDimension)`
- [ ] Command repetition loop (re-activates after each dimension)
- [ ] Second Escape → fully exit tool
- [ ] 2D view passthrough (ViewType detection → skip plane selection → launch Aligned Dimension)
- [ ] Perspective view rejection (IsPerspective check + user message)
- [ ] Viewport lock preservation (save/restore Viewport.Locked)
- [ ] Worksharing-safe helper geometry (per-axis family types for plane preview)

### Supporting work

- [ ] Design and create ribbon icons (16x16 + 32x32)
- [ ] About dialog (WPF, using AboutDialogBase from Pixeltools.Shared)
- [ ] Settings stub (SettingsManager("FabDims3D") — even if no settings in Phase 0, wire it up)
- [ ] Unit tests: axis-intersection math (pure geometry, no Revit dependency)
  - 90° intersection, 45° intersection, parallel lines (error case), skew lines (tolerance), tee run/branch ID
  - Use test project targeting net8.0 (no Revit dependency)

---

## Open Decisions to Resolve Before/During Build

| # | Decision | Status |
|---|----------|--------|
| 3 | Flange anchor: connector origin vs. face-based | Ask a fabricator — verify against shop standards |
| 5 | Connector iteration order determinism | Prototype Test 6 |
| 2 | R2023 support | **Resolved: Drop R2023** |

---

## Future (Phase 1+)

Not built until Phase 0 ships and gets user feedback. See PRD for technical details.

- Phase 1: Connectivity reading — learn the spool's connection graph while user dimensions
- Phase 2+: Recipe automation — mine motifs, define dimension rules, auto-place

---
