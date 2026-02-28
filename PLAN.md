# FabDims 3D for Revit — Implementation Plan

**Goal:** Build a Revit add-in that eliminates work plane friction when dimensioning fabrication spools in 3D orthographic views. The MVP (Phase 0) auto-sets the active work plane aligned to fabrication part connectors, then launches Revit's native Aligned Dimension command so the user places dimensions normally — without manual plane setup. A prototype validation gate (Phase 0-A) must pass before the full build begins.

**PRD & TechBrief:** `_workspace/prds/FabDims3D/PRD-MASTER.md` and `TechBrief.md`
**FabAPI Research:** `_workspace/prds/FabDims3D/FabAPI-Research.md`

**Shared Library Integration:** Uses Pixeltools.Shared components (ExternalApplication, ExternalCommand, RibbonExtensions, BamlHelper, ErrorLogger, SettingsManager, AboutDialogBase, DiagnosticReport). Same integration pattern as ClipSelect/PBR/POC/SelectionHistory.

---

## Context Management Policy (Phase 0-B+)

**Goal: finish the phase without context degradation causing bugs. Target ~60-70% max.**

### What burns context unnecessarily
- Reading whole files when Grep/Glob would answer the question
- Running builds and loading all the output inline
- Research tasks (web fetches, API lookups) done in-line instead of via agent
- Analyzing large test output files inline

### Rules of thumb
- **Main agent writes all code** — it has the full architectural context
- **Spawn agents for**: build runs, web research, grepping/reading large files for a specific answer, analyzing large output. Give them a tight brief and just use the result.
- Read files with `offset`/`limit` when you only need a section
- Never load a file "just to check" — use Grep first

### At ~70% context
1. Finish the current function/file cleanly — never stop mid-implementation
2. Mark completed PLAN.md items ✓
3. Update the Resume Prompt below with what's done and what's next
4. Try `/compact` — if context drops enough, continue using the resume prompt
5. If not, tell the user to `/clear` with the resume prompt

---

## Key Technical Decisions

| Decision | Choice | Rationale |
|----------|--------|-----------|
| Target Revit | 2024, 2025, 2026 | R2023 dropped — shrinking install base, build complexity not worth it |
| Framework | net48 (R24), net8.0-windows (R25/R26) | Standard Pixeltools multi-target pattern |
| Prototype gate | Phase 0-A must pass before Phase 0-B begins | ConnectorCS BasisZ reliability on FabParts is the single biggest technical risk; building UI on unvalidated math is waste |
| Plane preview mechanism | TGM bitmap (`InCanvasControlData`) with baked-in text labels | TGM is simpler than temporary family instances; text baked into bitmap (3 images: model.png, connector.png, dimension.png). Fallback to `NewFamilyInstance` if bitmap quality fails prototype Test 7 |
| Work plane setting | `View3D.SketchPlane` assignment inside committed transaction | Transaction must commit before PickObject/PickPoint — workflow-ordering constraint per Autodesk docs |
| Native dimension launch | `PostableCommand.AlignedDimension` via `UIApplication.PostCommand()` | Must be the last API call in Execute; one post at a time; cannot pass parameters |
| Flange anchor | Connector origin (inline treatment) | Simpler, matches most shop standards. Flagged for shop verification — add face offset in v1.1 if needed |
| Main run ID (equal diameter) | Longest-path rule; fallback to user pick | Deterministic for most spools; user pick handles ambiguous equal-diameter tees (Phase 1) |
| Connector iteration non-determinism | Sort by origin coordinates as fallback | Prototype Test 6 verifies determinism. If non-deterministic: sort by `(Origin.X, Origin.Y, Origin.Z)` |
| Geometry math library | Revit's `XYZ` struct only | No external math libs; `AxisIntersection.cs` uses pure double arithmetic, unit-testable without Revit |
| 2D view behavior | Skip plane selection, launch AlignedDimension directly | 2D views have implicit work planes; no setup needed |
| Perspective views | Reject with TaskDialog message | Perspective 3D views cannot host annotations |
| Fitting type detection | Infer from connector count + BasisZ angle; use `IsAStraight()`, `IsAHanger()`, `IsATap()` for known cases | No `IsAnElbow()` / `IsATee()` predicates exist in the API |
| Size data access | `Connector.Radius` (round) or `Connector.Width`/`Height` (rect) | `FabricationPart.Size` is a string — not usable for math |
| Settings dialog | None in Phase 0 | Plane toggle is the only "configuration", done in-canvas. SettingsManager wired but no UI |
| Performance threshold | No progress bar in Phase 0 | Single-element workflow. Phase 2+ may need one for large spools |
| Open source | Yes — public GitHub repo | Free tool, DEVLOG published, algorithm docs public |

---

## Pixeltools.Shared Components to Use

| Component | Location | Use Case in FabDims 3D |
|-----------|----------|------------------------|
| **ExternalApplication** | `Revit/` | Base class for `App.cs`; register ribbon in OnStartup() |
| **ExternalCommand** | `Revit/` | Base class for `DimensionModeCommand` and `ConnectorCSPrototype` |
| **RibbonExtensions** | `Revit/` | Single "Dimension Mode" button on Pixeltools tab |
| **BamlHelper** | `Revit/` | `InitializeComponentSafe()` on About dialog for AddInManager testing |
| **WindowExtensions** | `Revit/` | `ShowAsOwnedDialog()` for About dialog |
| **ErrorLogger** | (shared) | Catch-all exception logging |
| **SettingsManager** | (shared) | `%AppData%\Pixeltools\FabDims3D\settings.json` — wired in Phase 0, no UI until Phase 1 |
| **AboutDialogBase** | `UI/Dialogs/` | Standard About dialog |
| **DiagnosticReport** | (shared) | Connector CS dump + axis-intersection results from About dialog |

### Components NOT Used (and why)

| Component | Reason |
|-----------|--------|
| ActionEventHandler | Phase 0 is a synchronous IExternalCommand, no modeless window |
| DebounceTimer | No live text input in Phase 0 |
| LocalizationHelper | English-only MVP — fabrication market primarily domestic |
| NaturalSortComparer | No sorted list display |
| FilterCompiler | No text filtering |
| EntitlementService | Free plugin |

---

## Project Structure

```
FabDims3D/
├── FabDims3D.sln
├── CLAUDE.md
├── PLAN.md                                # This file
├── README.md
├── DEVLOG.md
├── .gitignore
├── FabDims3D/
│   ├── FabDims3D.csproj                   # Multi-target: net48 (R24), net8.0-windows (R25/R26)
│   ├── FabDims3D.addin                    # Revit add-in manifest
│   ├── Properties/
│   │   └── AssemblyInfo.cs
│   ├── App.cs                             # ExternalApplication: register ribbon
│   ├── Commands/
│   │   ├── DimensionModeCommand.cs        # IExternalCommand: plane set → PostCommand → repeat
│   │   └── ConnectorCSPrototype.cs        # Permanent diagnostic/data collection utility
│   ├── Core/
│   │   ├── AxisIntersection.cs            # Skew-line math — unit-testable, no Revit dependency
│   │   ├── AnchorComputer.cs              # Fitting-type anchor rules (elbow, tee, flange, etc.)
│   │   ├── FittingTypeResolver.cs         # Infer fitting type from connector count + BasisZ angle
│   │   ├── PlaneSelector.cs               # Work plane computation from connector CS
│   │   └── ConnectorSorter.cs             # Sort connectors by origin (determinism fallback if Test 6 fails)
│   ├── Resources/
│   │   ├── icon16.png
│   │   ├── icon32.png
│   │   └── PlanePreview/                  # TGM bitmaps: model.png, connector.png, dimension.png
│   └── UI/
│       └── AboutDialog.xaml(.cs)
├── FabDims3D.Tests/
│   └── AxisIntersectionTests.cs           # net8.0, xUnit, no Revit dependency
└── AppStore/
    ├── PackageContents.xml
    └── FabDims3D.addin
```

---

## Phases

### Immediate: Get to Buildable

- [x] Create placeholder icon files (`Resources/icon16.png`, `Resources/icon32.png`) — grey squares fine for dev
- [x] Verify `dotnet build -c "Debug.R24" -p:Platform=x64` succeeds ✓ 2026-02-27
- [ ] Deploy to Revit 2024/2026 and confirm button appears on Add-Ins tab

---

### Phase 0-A: ConnectorCS Prototype (VALIDATION GATE)
**Estimated: 1 session (2–3 days of Revit testing)**

**Objective:** Validate that `Connector.CoordinateSystem.BasisZ` is reliable on FabricationParts across fitting types. **Phase 0-B does not start until this gate passes.**

**Diagnostic Command (permanent):**
- [x] Create `Commands/ConnectorCSPrototype.cs` (IExternalCommand) ✓ 2026-02-27
  - Uses PickObject mode — no hardcoded element IDs needed
  - Shows BasisZ, origin, IsConnected; runs AxisIntersection; reports C-E + tolerance
  - Infers fitting type; handles 2-conn (elbow/flange) and 3-conn (tee) paths
  - Slope detection on straight pipes: reports in/ft + snaps to nearest standard slope ✓ 2026-02-28
  - Kept permanently as a handy troubleshooting and data collection utility
- [x] Implement `Core/AxisIntersection.cs` — skew-line closest-point algorithm ✓ 2026-02-27
  - [x] `FindClosestPoint(Vec3 p1, Vec3 d1, Vec3 p2, Vec3 d2)` → Result with Midpoint, Distance, flags
  - [x] Tolerance check: ExceedsDistanceTolerance if distance > 0.01 ft
  - [x] Parallel-line guard: if `denom < 1e-6`, fallback to average of origins, IsParallel=true
  - [x] Zero-direction guard: HasZeroDirection=true, fallback midpoint
  - [x] Vec3.cs: Revit-free vector struct for unit testing
- [x] Output test results via `TaskDialog` ✓ — per-connector CS data + axis-intersection results

**Prototype Test Matrix:**

| Test | Validates | Pass Criteria | Result |
|------|-----------|---------------|--------|
| 1. 90° elbow axis alignment | Computed C-E matches spec sheet within 1/8" | Known 6" radius elbow: C-E = 6" | ✓ PASS — 0.0000" across 663 parts, 0 elbow failures (2026-02-28) |
| 2. 45° elbow intersection | Intersection matches expected geometry | C-E = Tan(22.5°) × radius | ✓ PASS — exact −0.707107 in duct, −0.7049–0.7071 in plumbing (2026-02-28) |
| 3. Tee run/branch ID | Dot product identifies correct run pair | Most collinear pair = run, remaining = branch | ✓ PASS for pipe — fails on duct wyes (dot=[0]·[2]=+1.0); known edge case, documented, fallback planned |
| 4. Sloped pipe connector CS | BasisZ reflects actual slope | 1/8"/ft slope: BasisZ not purely horizontal | ✓ PASS — range 0.1250–12.25 in/ft detected correctly; horiz<0.01 threshold (2026-02-28) |
| 5. Welded fitting connector CS | No unexpected offsets on welded elbows/tees | Compare to threaded fitting CS | [ ] DEFERRED — no explicit weld-vs-thread comparison run |
| 6. Connector iteration order | Enumeration stable across sessions/reopens | Same C1, C2, C3 each time | ✓ PASS — test1.txt and test2.txt byte-identical across 164 parts (2026-02-28) |
| 7. TGM bitmap visual quality | Bitmap indicator readable at working zoom | Subjective: clear, professional appearance | [ ] DEFERRED — Phase 0-B build |

**Gate Decision Matrix:**

| Outcome | Action |
|---------|--------|
| Tests 1–3 pass cleanly | Proceed to Phase 0-B |
| Consistent offsets found (gasket, thread length) | Add correction factor table, proceed to Phase 0-B |
| Tests 4–5 fail (sloped/welded unreliable) | Scope MVP to horizontal runs only; flag sloped parts with warning; slope correction → v1.1 |
| Test 6 fails (non-deterministic) | Implement `ConnectorSorter.cs` — sort by `(Origin.X, Origin.Y, Origin.Z)`; re-test; proceed |
| Test 7 fails (bitmap too small/ugly) | Switch plane preview to `NewFamilyInstance()` with indicator family |
| Tests 1–3 fundamentally fail (BasisZ wrong) | **STOP.** Re-evaluate entire approach before writing any UI code |

**Build Verification:**
- [ ] Debug.R24 (net48) — 0 errors, 0 warnings
- [ ] Debug.R26 (net8.0-windows) — 0 errors

**Notes:**
- `ConnectorCSPrototype.cs` is permanent — promoted to a standing diagnostic/data collection utility
- `AxisIntersection.cs` continues into Phase 0-B as planned
- DEVLOG entry after gate decision (pass or fail)

---

### Phase 0-B: DimensionModeCommand Full Build
**Estimated: 2–3 sessions**

**Prerequisites:** Phase 0-A gate passed. AxisIntersection.cs validated. Research agents (DC3D, Idling, transaction safety, viewport lock) to be run at session start.

**Session start tasks:**
- [x] Process any new pipe test data (threaded) through analyze_phase0a.ps1, append to ConnectorCS-Field-Observations.md ✓ 2026-02-28 — 70-part threaded mech dataset analyzed; blind flange crash fixed; dot=+1.000 degenerate case documented. All 9 test files archived to `testdata-archive/phase0-testdata.zip`
- [x] Launch 4 parallel research agents (DC3D examples, Idling pattern code, transaction safety, viewport lock API) ✓ 2026-02-28 — all 4 complete, findings in PLAN.md
- [x] Fix code review bugs in ConnectorCSPrototype.cs and App.cs ✓ 2026-02-28 — all 4 bugs fixed

**Core Command Flow:**
- [x] Create `Commands/DimensionModeCommand.cs` (IExternalCommand) ✓ 2026-02-28
- [x] View validation: ✓ 2026-02-28
  - [x] Reject perspective views (`View3D.IsPerspective`) with TaskDialog
  - [x] Reject sheet views, family editor, non-view contexts
  - [x] Detect `View.ViewType`: 3D orthographic → full workflow; 2D → skip to PostCommand
- [x] Element selection: `Selection.PickObject` for FabricationPart ✓ 2026-02-28
  - [x] Validate selected element is `FabricationPart`; if not, warn and re-prompt

**Fitting Type Detection:**
- [x] Create `Core/FittingTypeResolver.cs` ✓ 2026-02-28:
  - [x] `IsAStraight()`, `IsAHanger()`, `IsATap()` — use built-in API predicates
  - [x] Filter connectors by CS validity (try/catch on CoordinateSystem access — blind flanges throw)
  - [x] Use tighter dot-band classification from field data:
    - dot ∈ [−1.0, −0.95] → Straight/Flange
    - dot ∈ [+0.95, +1.0] → Same-direction degenerate (union/coupling) — use midpoint of origins as anchor, low-confidence flag
    - dot ∈ [−0.73, −0.68] → 45° Elbow (cos 135° = −0.707)
    - dot ∈ [−0.05, 0.05] → 90° Elbow (cos 90° = 0)
    - dot < −0.5 but outside 45° band → Other angle elbow
  - [x] Tee: 3 connectors where best pair dot < −0.5; else degenerate (duct wye fallback)
  - [x] Unknown: fallback to connector centroid anchor

**Anchor Computer:**
- [x] Create `Core/AnchorComputer.cs` ✓ 2026-02-28 — dispatches by fitting type:
  - [x] 90°/45° elbow: axis intersection of 2 connector rays (`AxisIntersection.FindClosestPoint`)
  - [x] Tee: run-pair intersection; if best pair dot > −0.5 → centroid fallback (degenerate duct wye)
  - [x] Flange: connector origin (inline treatment); C-E distances NOT assumed symmetric
  - [x] Straight pipe: connector endpoints
  - [x] Unknown/degenerate: centroid of all connector origins (graceful fallback, low-confidence flag)

**Plane Selection & Toggle:**
- [x] Create `Core/PlaneSelector.cs` ✓ 2026-02-28:
  - [x] **Model** plane — aligned with project X/Y/Z axes (quantize to nearest orthogonal)
  - [x] **Connector** plane — aligned with connector BasisX/BasisY/BasisZ
  - [x] **Dimension** plane — inherited from existing dimension's work plane (click-to-inherit)
  - [x] Filter: only planes producing legible dims for current view angle
- [x] Click-to-cycle behavior (PickPoint); Escape → accept plane ✓ 2026-02-28

**Work Plane Setting:**
- [x] Transaction pattern: explicit try/catch inside `using (Transaction txn = ...)`, always Commit or RollBack ✓ 2026-02-28
- [x] Open transaction → `SketchPlane.Create(doc, plane)` → set `View3D.SketchPlane` → **commit** ✓ 2026-02-28
- [x] Transaction named `"FabDims: Set work plane"` ✓ 2026-02-28
- [x] Accept that committed transaction marks document modified — unavoidable per Revit API ✓

**DirectContext3D Plane Preview (replaces TGM bitmap — confirmed architecture 2026-02-28):**
- [x] Register DC3D server in `ApplicationInitialized` handler ✓ 2026-02-28
  - `ExternalServiceRegistry.GetService(BuiltInExternalServices.DirectContext3DService)` as `MultiServerService`
  - Must call BOTH `service.AddServer(server)` AND `service.SetActiveServers(updatedList)` — AddServer alone does not activate
- [x] Server implements `IDirectContext3DServer` — pull-based ✓ 2026-02-28
- [x] Geometry update pattern: command sets plane + dirty flag → `UpdateAllOpenViews()` ✓ 2026-02-28
- [x] Wireframe plane quad + crosshairs: `VertexPositionColored` + `IndexLine` + `PrimitiveType.LineList` ✓ 2026-02-28
  - **CRITICAL**: with `PositionColored` vertices, NEVER call `effect.SetColor()` / `effect.SetDiffuseColor()` — leaves EffectInstance at defaults
- [x] `CanExecute()`: return `false` for `DisplayStyle.Realistic` ✓ 2026-02-28
- [x] `CanExecute()`: return `false` for non-3D/perspective views ✓ 2026-02-28
- [x] Hide + `UpdateAllOpenViews()` in finally on all exit paths ✓ 2026-02-28
- [ ] Delete Resources/PlanePreview/ folder — TGM bitmap approach abandoned (if folder exists)

**PostCommand Launch:**
- [x] `UIApplication.PostCommand(...)` with `CanPostCommand()` guard ✓ 2026-02-28
- [x] Return `Result.Succeeded` immediately after PostCommand ✓ 2026-02-28

**Command Repetition (Idling + ExternalEvent + DocumentChanged — confirmed architecture 2026-02-28):**
- [x] ExternalEvent.Raise() for re-activation (NOT PostCommand from Idling) ✓ 2026-02-28
- [x] `ExternalEvent _reactivateEvent` in App.cs via `ExternalEvent.Create(new ReactivateHandler())` ✓ 2026-02-28
- [x] Subscribe `DocumentChanged` BEFORE PostCommand — detects dimension placement ✓ 2026-02-28
- [x] Subscribe `Idling` BEFORE PostCommand; `SetRaiseWithoutDelay()` for active polling ✓ 2026-02-28
- [x] Double-Escape detection: idle-cycle count heuristic (threshold=3) ✓ 2026-02-28
- [x] On dimension placed + idle → DeactivateCycle + ExternalEvent.Raise() ✓ 2026-02-28
- [x] On user fully exited → DeactivateCycle, no reactivate event ✓ 2026-02-28
- [x] Always unsubscribe in DeactivateCycle (try/catch each) ✓ 2026-02-28

**3D View Orientation Lock (confirmed public API — 2026-02-28):**
- [x] `view3D.IsLocked` check before any lock call ✓ 2026-02-28
- [x] `view3D.SaveOrientationAndLock()` for restore ✓ 2026-02-28
- [x] `view3D.Unlock()` for restore ✓ 2026-02-28
- [x] `view3D.GetSavedOrientation()` captured before touching lock ✓ 2026-02-28
- [x] Perspective views rejected with TaskDialog (upstream) ✓ 2026-02-28
- [x] Save/restore pattern in finally block ✓ 2026-02-28

**Error Handling:**
- [x] All paths wrapped in try/catch; TaskDialog on error ✓ 2026-02-28
- [ ] ErrorLogger for unexpected exceptions (wire in Phase 0-C)
- [x] DC3D hide + Idling unsubscribe + DocumentChanged unsubscribe in finally ✓ 2026-02-28
- [x] Exception between Commit and PostCommand → return `Result.Succeeded` ✓ 2026-02-28
- [x] Transaction named `"FabDims: Set work plane"` for undo history ✓ 2026-02-28
- [x] Two undo entries accepted as unavoidable ✓ 2026-02-28

**Build Verification:**
- [x] Debug.R24, Debug.R25, Debug.R26 — 0 errors ✓ 2026-02-28
- [x] Release.R24, Release.R25, Release.R26 — 0 errors ✓ 2026-02-28

---

### Phase 0-C: Polish, Unit Tests, First Release
**Estimated: 1–2 sessions**

**Ribbon & Icons:**
- [ ] Design proper 16x16 and 32x32 ribbon icons (work-plane/ruler motif)
- [ ] `<Resource>` items in csproj for both icons (lesson from SelectionHistory — missing Resource items crash startup)
- [ ] Wrap icon-setting calls in try/catch in `App.cs` (icon failure must never block startup)
- [ ] Add `ContextualHelp` wiring per App Store compliance requirement (UI Standards guide)

**About Dialog:**
- [ ] `UI/AboutDialog.xaml` using `AboutDialogBase`
- [ ] DiagnosticReport: connector CS dump + axis-intersection results
- [ ] BamlHelper wired for AddInManager testing

**Settings Stub:**
- [ ] `SettingsManager("FabDims3D")` in `App.cs`
- [ ] `settings.json` schema with version field — no user UI in Phase 0

**Unit Tests:**
- [x] Create `FabDims3D.Tests/` project (net8.0, xUnit, no Revit dependency) ✓ 2026-02-27
  - Linked Vec3.cs + AxisIntersection.cs — no ProjectReference to main project, no RevitAPI dep
- [x] `AxisIntersectionTests.cs` ✓ 2026-02-27 — all 8 tests PASS:
  - [x] AI1: 90° intersection — midpoint at known elbow center ✓
  - [x] AI2: 45° intersection — C-E = Tan(22.5°) × radius ✓
  - [x] AI3: Parallel lines — denom < 1e-6 → midpoint fallback + IsParallel flag ✓
  - [x] AI4: Skew within tolerance (<0.01 ft) — midpoint, no warning ✓
  - [x] AI5: Skew beyond tolerance (>0.01 ft) — midpoint + ExceedsDistanceTolerance flag ✓
  - [x] AI6: Identical origins — returns that origin ✓
  - [x] AI7: Zero-length direction — no divide-by-zero, HasZeroDirection flag ✓
  - [x] AI8: Antiparallel rays (180°) — treated as parallel (denom=0), IsParallel flag ✓

**Cleanup:**
- [ ] Remove any hardcoded test element IDs (ConnectorCSPrototype is kept; only disposables go)

**Error Hardening:**
- [ ] Review all code paths for unhandled exceptions
- [ ] Verify TGM cleanup and viewport lock restoration in all finally blocks

**Public Repo Prep:**
- [ ] CLAUDE.md in .gitignore
- [ ] push.ps1 in .gitignore
- [ ] No hardcoded local paths in committed code
- [ ] README.md, LICENSE (MIT or Apache 2.0), DEVLOG.md
- [ ] Run `public-repo-audit` prompt before first push

**All-Config Build Verification:**
- [ ] Debug.R24, Debug.R25, Debug.R26 — 0 errors
- [ ] Release.R24, Release.R25, Release.R26 — 0 errors
- [ ] Unit tests: all 8 AxisIntersection cases pass

**App Store Bundle:**
- [ ] `AppStore/PackageContents.xml` — real ProductCode GUID, ComponentEntry for R24/R25/R26
- [ ] `dotnet list package --vulnerable` → zero results
- [ ] No .pdb files, no test DLLs, no .NET Core 2.1 branch DLLs in net48 output

**Manual Testing Matrix:**

| Test | R24 | R26 | Status |
|------|-----|-----|--------|
| Ribbon button appears on Pixeltools tab | [ ] | [ ] | |
| 3D orthographic → plane selection starts | [ ] | [ ] | |
| 2D view → AlignedDimension launches directly | [ ] | [ ] | |
| Perspective → rejection TaskDialog | [ ] | [ ] | |
| Click 90° elbow → plane preview appears | [ ] | [ ] | |
| Click 45° elbow → plane preview appears | [ ] | [ ] | |
| Click tee → plane preview appears | [ ] | [ ] | |
| Click straight pipe → plane preview appears | [ ] | [ ] | |
| Click non-FabPart → warning, re-prompt | [ ] | [ ] | |
| Click to cycle planes → preview updates | [ ] | [ ] | |
| Click existing dimension → inherits work plane | [ ] | [ ] | |
| Escape → plane accepted, AlignedDimension launches | [ ] | [ ] | |
| Place dimension → command re-activates | [ ] | [ ] | |
| Double-Escape → tool fully deactivates | [ ] | [ ] | |
| TGM preview cleans up on exit | [ ] | [ ] | |
| Viewport lock preserved | [ ] | [ ] | |
| About dialog opens with DiagnosticReport | [ ] | [ ] | |
| Error during command → TaskDialog, no crash | [ ] | [ ] | |
| Sloped pipe (if supported per 0-A gate) | [ ] | [ ] | |

**DEVLOG Entry:** Append Phase 0 MVP ship milestone.

---

### Phase 1: Learn the Spool — Connectivity Graph (Future)
**NOT BUILT IN CURRENT SESSION CYCLE**

While the user dimensions in Phase 0's workflow, silently read the spool's connectivity graph, identify fitting types, determine run vs. branch paths, and store the ordered chain as structured data.

**Key API notes (from FabAPI-Research.md):**
- `Element.AssemblyInstanceId != ElementId.InvalidElementId` → part is in an assembly/spool
- `AssemblyInstance.GetMemberIds()` → filter with `.OfType<FabricationPart>()` for spool members
- `Connector.IsConnected` + `AllRefs` for physical connectivity traversal

**Scope:** SpoolGraphBuilder, SpoolChainCanonicalizer, run/branch ID, storage schema (JSON), inferred connectivity fallback, confidence tagging.

---

### Phase 2+: Recipe Automation (Future)
**NOT BUILT IN CURRENT SESSION CYCLE**

Auto-plan and auto-place dimensions using rule-based recipes that match spool motifs.

**Key constraint:** `Document.NewDimension()` is non-viable on FabParts (zero working examples — see PRD). Phase 2+ uses dimension graphics (detail lines + TextNote) instead.

**Scope:** MotifMiner, RecipeEngine, LayoutEngine, PreviewRenderer, ApplyWriter, recipe JSON import/export, minimal-set heuristic, single-transaction apply.

---

## Test Plan

### Unit Tests (AxisIntersection — No Revit Dependency)

| Test | Setup | Expected |
|------|-------|----------|
| AI1: 90° intersection | Two perpendicular rays | Midpoint within 0.001 ft of known elbow center |
| AI2: 45° intersection | Two 135° rays | C-E = Tan(22.5°) × radius |
| AI3: Parallel lines | Two parallel rays | denom < 1e-6; average of origins; warning flag |
| AI4: Skew within tolerance | Closest distance < 0.01 ft | Midpoint of closest approach; no warning |
| AI5: Skew beyond tolerance | Closest distance > 0.01 ft | Midpoint; warning flag set |
| AI6: Identical origins | Both rays at same point | Returns that origin |
| AI7: Zero-length direction | Direction = (0,0,0) | No divide-by-zero; fallback returned |
| AI8: Antiparallel rays | 180° case | Handled without false parallel detection |

### Prototype Tests (Phase 0-A — Require Revit + Test Model)

See gate matrix above.

### Integration Tests (Phase 0-B/C — Require Revit)

| Test | Action | Expected |
|------|--------|----------|
| IT1: Full 90° elbow workflow | Select, cycle, accept, place dim | Dimension on correct plane |
| IT2: Full tee workflow | Select, cycle, accept, place dim | Dimension on correct plane |
| IT3: 2D passthrough | Activate in floor plan | AlignedDimension launches immediately |
| IT4: Perspective rejection | Activate in perspective 3D | TaskDialog warning |
| IT5: Non-FabPart rejection | Click a wall | Warning, re-prompt |
| IT6: Command repetition | Place dim, verify re-activation | Tool re-enters plane selection |
| IT7: Double-Escape exit | Escape twice | Tool fully deactivates, no orphaned graphics |
| IT8: Viewport lock | Lock viewport, use tool | Lock state unchanged |

---

## Success Criteria (Phase 0 MVP)

- [ ] Click FabPart in 3D orthographic → plane preview appears at connector
- [ ] Click cycles through Model / Connector / Dimension orientations
- [ ] Click existing dimension → inherits work plane
- [ ] Escape → accepts plane, Revit's Aligned Dimension launches
- [ ] After dimension placed → tool re-activates
- [ ] Double-Escape → tool fully exits, no orphaned TGM graphics
- [ ] 2D views → bypass plane selection
- [ ] Perspective views → rejected with clear message
- [ ] Viewport lock state preserved
- [ ] No unhandled exception crashes Revit
- [ ] Works in Revit 2024, 2025, 2026
- [ ] All 8 AxisIntersection unit tests pass

---

## Risk & Notes

### Code Review Bugs (FIXED 2026-02-28)

~~Three confirmed bugs in ConnectorCSPrototype.cs to fix at Phase 0-B session start:~~
1. ✓ FIXED — Null check on `fabPart.ConnectorManager` added before iteration
2. ✓ FIXED — Sort lambda wrapped in try/catch (returns 0 on exception)
3. ✓ FIXED — `catch (Exception ex)` now appends `ex.GetType().Name` to diagnostic output

✓ FIXED — App.cs: `dimBtn` wrapped in `if (dimBtn != null)` block; second button uses `?.` null-conditional chain

---

### Connector CS Reliability (Critical — Phase 0-A Gate)
- `Connector.CoordinateSystem.BasisZ` confirmed for standard MEP connectors but unverified on FabPart sloped/welded fittings
- If BasisZ is fundamentally wrong on FabParts → re-evaluate entire approach before writing UI code

### PostCommand Ordering (Critical)
- `PostableCommand.AlignedDimension` confirmed working R24/R25/R26 — enum value 48955, journal string `ID_ANNOTATIONS_DIMENSION_ALIGNED`
- Must be the LAST API call in Execute; fires AFTER Execute() returns
- One post at a time; second post throws `InvalidOperationException`; cannot pass parameters
- Use `CanPostCommand()` to pre-check availability while still in API context
- **PROHIBITED from Idling handlers** (Revit 2016 SP2+) — causes `InternalException` and freezes Revit; use `ExternalEvent.Raise()` instead
- **PROHIBITED from modeless dialog contexts** — use `ExternalEvent.Raise()` instead

### Work Plane Transaction Ordering (Critical)
- `View3D.SketchPlane` requires committed transaction before PickObject/PickPoint
- Exception between Commit and PostCommand → return `Result.Succeeded` to preserve committed state (NOT `Result.Failed`)

### Command Repetition (Confirmed Architecture)
- Re-activation architecture: `DocumentChanged` detects each placed dimension; `Idling` + `SetRaiseWithoutDelay()` polls for session end; `ExternalEvent.Raise()` re-activates the custom command (NOT PostCommand from Idling)
- Double-Escape heuristic: idle cycle count with no new `Dimension` elements in `DocumentChanged` → user pressed Escape to exit
- All three subscriptions (DocumentChanged, Idling, DC3D server) must be released in finally block

### TGM Bitmap Limitations (ABANDONED — DC3D used instead)
- Replaced by DirectContext3D — GPU-rendered, screen-only overlay, no model footprint
- TGM notes preserved for reference: bitmap-only, no zoom scaling, RGB(0,128,128) transparency key

### DirectContext3D Known Limitations
- **Realistic display style**: DC3D geometry does NOT render (Revit 2021+ confirmed bug). Handle in `CanExecute()` by returning false for `DisplayStyle.Realistic`.
- **No print/export**: DC3D is screen-only — does not appear in printed output, exported images, or rendered exports. Expected and by design.
- **EffectInstance color trap**: with `PositionColored` vertices, calling `effect.SetColor()` (or SetDiffuseColor, SetAmbientColor, SetSpecularColor) overrides ALL vertex color data → black geometry. Leave EffectInstance at defaults when using per-vertex color.
- **Registration timing**: must use `ApplicationInitialized` event handler, not direct `OnStartup()` call

### FabricationPart API Gotchas (from FabAPI-Research.md)
- `FabricationPart.Size` is a **string** — use `Connector.Radius`/`Width`/`Height` for numeric size
- No `IsAnElbow()` or `IsATee()` predicates — infer from connector count + BasisZ angle
- `GetDimensionValue()` dimension names are catalog-defined strings — enumerate `GetDimensions()` first; don't assume "Cut Length" exists
- `FabricationPart.ConnectorManager` is a direct property, not via `MEPModel`
- **Always filter `ConnectorType.PhysicalConn`** when enumerating connectors — blind flanges and end caps have non-PhysicalConn connectors; `Connector.CoordinateSystem` throws `InvalidOperationException` on them
- **dot=+1.0 degenerate case** (confirmed test7): some 2-connector fittings (unions, couplings, possibly incorrectly modeled parts) have both BasisZ pointing in the same direction. Not a straight (dot=-1), not an elbow. Use midpoint of origins as anchor, flag low-confidence.

### Icon Embedding (Lesson from SelectionHistory)
- Icon `<Resource>` items MUST be in csproj — missing items cause pack:// URI to throw → crashes OnStartup silently via base class catch
- Wrap icon-setting calls in try/catch in App.cs

---

## V2 Roadmap

- [ ] Phase 1: Connectivity graph
- [ ] Phase 2+: Recipe automation
- [ ] Slope correction factor (if 0-A Test 4 fails)
- [ ] Spot elevations in elevation views
- [ ] Assembly view support
- [ ] Auto-generate optimal dimensioning view
- [ ] Settings dialog
- [ ] Dimension graphics cleanup command

---

*Created: 2026-02-27*
*Last updated: 2026-02-28*
*Status: Phase 0-B CODE COMPLETE. All 6 core files written, all 6 build configs pass (Debug+Release × R24/R25/R26), 8/8 unit tests pass. Next: Phase 0-C polish — icons, About dialog, settings stub, error hardening, public repo prep, manual Revit testing.*

---

## Resume Prompt

```
Phase 0-B is COMPLETE. Read PLAN.md at C:\Code\VS\FabDims3D\PLAN.md first.

Phase 0-B completed items (2026-02-28):
  - Core/FittingTypeResolver.cs — FabPart classification by connector count + BasisZ dot products
  - Core/AnchorComputer.cs — C-E anchor computation dispatched by fitting type
  - Core/PlaneSelector.cs — Work plane candidates (Model/Connector/Dimension) with legibility filter
  - Core/PlanePreviewServer.cs — DC3D wireframe overlay with per-mode coloring
  - Commands/DimensionModeCommand.cs — Full Phase 0 command: pick → classify → anchor → plane cycle → set work plane → PostCommand
  - App.cs — ApplicationInitialized DC3D registration, ExternalEvent reactivation, Idling+DocumentChanged cycle detection

All 6 build configs pass (Debug+Release × R24/R25/R26). 8/8 unit tests pass.

Next: Phase 0-C polish tasks:
  - Design proper ribbon icons (16x16 + 32x32)
  - About dialog (WPF, AboutDialogBase from Pixeltools.Shared)
  - SettingsManager stub (wired, no UI)
  - ErrorLogger wiring for unexpected exceptions
  - Public repo prep (gitignore audit, path scrub, license choice)
  - Manual Revit testing matrix (see Phase 0-C section in PLAN.md)
  - App Store bundle prep (PackageContents.xml, DLL audit)
```
