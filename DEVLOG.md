# FabDims 3D — Dev Log

*Running log of milestones, hard problems, and design decisions. See [pixeltools.us](https://pixeltools.us) for the product page.*

---

## 2026-02-27 — Project Created

Scaffolded the FabDims 3D project from a 10-document research archive on Revit 3D dimensioning for MEP fabrication spools. The core problem: work planes in 3D views must be manually aligned to each fitting's connector orientation before a dimension can be placed — wrong plane means invalid or misaligned dim. The MVP eliminates this friction by reading `Connector.CoordinateSystem.BasisZ` and setting `View3D.SketchPlane` automatically.

**Technical:** Phase 0 uses Revit's native `PostableCommand.AlignedDimension` (confirmed API) — not programmatic `NewDimension()`, which fails on FabricationParts due to missing stable references.
**Story:** Built on a 10-doc research archive that confirmed `NewDimension()` has zero working examples on FabParts across GitHub, Building Coder, and Autodesk SDK.

## 2026-02-27 — Phase 0-A Prototype Shipped: Math Validated, Gate Testing Ready

AxisIntersection.cs is the core of this entire tool — if `Connector.CoordinateSystem.BasisZ` is wrong on FabParts, everything else fails. Today the math layer was built and validated in isolation before touching any Revit testing: `Vec3` (no-dep vector struct) + `AxisIntersection.FindClosestPoint` (skew-line closest-approach), with all 8 edge cases exercised in xUnit tests including parallel, antiparallel, zero-length, and beyond-tolerance paths.

**Technical:** The key insight: `AxisIntersection.cs` uses a custom `Vec3` struct with zero Revit API references, letting it live in a test project that builds without `RevitAPI.dll`. The test project links the two Core files directly — no `ProjectReference` to the main add-in, no Revit dependency in the test runner. `8/8 tests pass`. The prototype command (`ConnectorCSPrototype.cs`) uses `PickObject` instead of hardcoded element IDs — drop it in AddInManager, pick any fitting, and get full connector CS data immediately.
**Story:** Built everything from scratch in one morning session — faster than expected once the Vec3/linking pattern was clear.

Linked source files (`<Compile Include="..." Link="..." />`) in the test csproj is the clean solution to "unit-test Revit math without Revit" — no extra library project needed, no duplication.

## 2026-02-28 — Phase 0-A Gate Passed: ConnectorCS Reliable on FabParts

Ran `ConnectorCSPrototype` against 164 plumbing FabricationParts (domestic water + sanitary drainage). All 41 2-connector axis intersections returned 0.0000" — the BasisZ vectors are accurate enough that the computed fitting center is exact to floating-point precision. 45° elbows show dot products of −0.704946 to −0.707139 (expected −0.707107). Tee run-pair identification: 16/18 correct. Two failures had connector pairs with dot=[0]·[2]=1.0 (same direction) — degenerate wye geometry; algorithm falls apart and returns an 11" intersection miss. Not a BasisZ problem; a geometry edge case.

**Technical:** Revit's fabrication geometry engine injects FP noise on near-vertical parts: BasisZ ≈ (0.00001, 0, ±1.00000) instead of (0, 0, ±1). The original `horiz < 1e-6` threshold missed these, producing bogus slope values in the millions. Fixed to `horiz < 0.01` (~89.4° threshold). The largest legitimate slope in this dataset was 12.25 in/ft (~45°) — well clear of the guard. Dominant drainage slope: 0.1250 in/ft (1/8"/ft uniform across all 41 drainage pipes).
**Story:** The 1/8" tolerance used to flag intersection misses is not a hard gate. Sloped pipe, small pipe, and modeling error all produce legitimate misses that have nothing to do with BasisZ reliability. 11" off means the algorithm failed. 0.2" off might just be a crooked elbow.

## 2026-02-28 — Phase 0-B Architecture Locked: DC3D, Idling, Research Complete

Pre-build research before writing Phase 0-B code. Key decisions made:

TGM bitmap (InCanvasControlData) dropped. Revit API docs acknowledge color/transparency rendering regressions with no workaround; bitmaps don't scale with zoom. DirectContext3D is the correct approach — GPU-rendered, zero model footprint, no element creation, no undo entry, updates without document writes.

Idling event + `SetRaiseWithoutDelay()` confirmed as the community-verified pattern for re-activating an external command after a native PostCommand completes. DialogBoxShowing is unreliable for native commands.

SketchPlane.Create always marks the document modified and creates an undo entry — no stealth API exists. Accepted. Transaction named "FabDims: Set work plane" so undo history is user-readable.

Viewport lock via `Viewport.Locked` is read-only — that's the sheet viewport property, not the 3D ViewCube lock. Other plugins do set the ViewCube lock programmatically. Initial research gave wrong answer — verified against API docs directly.

**Technical:** DC3D server registration pattern requires a persistent server class registered with `DirectContext3DDocumentUtils`. Geometry updates happen on the render thread with no document write — correct for live preview. Server must be unregistered in finally on all exit paths or it leaks for the Revit session.
**Story:** An hour of pre-build research avoided at least one wrong architecture decision (TGM) and one incorrect "known limitation" (viewport lock).

## 2026-02-28 — Phase 0-B Code Complete: Full Dimension Mode Command

Six files written in one session. FittingTypeResolver classifies FabParts by connector count and BasisZ dot products — uses the tight bands from 663-part field testing (Phase 0-A). AnchorComputer dispatches to AxisIntersection for elbows and tees, midpoint for straights, centroid fallback for unknowns. PlaneSelector computes Model/Connector/Dimension candidates and filters out edge-on (illegible) orientations. PlanePreviewServer renders a wireframe quad + crosshairs via DirectContext3D with per-mode coloring (blue/green/orange). DimensionModeCommand ties it all together: pick FabPart → classify → compute anchor → cycle planes → set work plane via transaction → PostCommand AlignedDimension. App.cs wires the repetition loop: Idling + DocumentChanged detect dimension placement, ExternalEvent re-activates the command, double-Escape heuristic deactivates.

**Technical:** `ConnectorType.PhysicalConn` doesn't exist in the Revit API — the PLAN.md spec was wrong. Fixed by testing `CoordinateSystem` access directly (try/catch). Blind flanges and end caps throw `InvalidOperationException` on CS access — this catches them all regardless of enum values. DC3D `FlushBuffer` takes 9 parameters including explicit `VertexFormat` and `VertexFormatBits` — the 6-parameter overload doesn't exist.
**Story:** The whole phase — six files, three build targets, zero errors — took one session. The hardest part was API signatures that don't match any documentation.

## 2026-02-28 — Phase 0-C: Code Hardening + v0.9.0

DC3D memory leak fixed. PlanePreviewServer was creating new VertexBuffer/IndexBuffer every frame and never disposing them. Buffers are now cached as fields, rebuilt only when geometry changes or Revit invalidates them, disposed on unregister. Research confirmed FlushBuffer does NOT take ownership — the SDK sample caches buffers across frames and so does RevitLookup.

Thread safety added. Revit's DC3D docs confirm GetBoundingBox can run on a different thread than RenderScene. Added `_stateLock` following RevitLookup's pattern. State is snapshotted inside the lock, rendering happens with stable local copies.

Null guard on PlaneSelector.GetCandidates, try-catch on AnchorComputer's elbow/tee methods (same pattern as GetPhysicalConnectors — CS access can throw on degenerate fittings). Reactivation guard in App.cs prevents idle counter from incrementing while ExternalEvent is in flight.

GPL v3 for the GitHub repo. Paid App Store version will ship under a separate proprietary license on a separate branch.

**Technical:** DC3D buffers implement IDisposable but FlushBuffer is a read — caller retains ownership. Cache + IsValid() check per frame is the correct pattern.
**Story:** Three audits, five code fixes, one license decision. The boring work that separates a prototype from a release candidate.

## 2026-03-01 — v1.0.0: Phase 0 MVP Release

SketchPlane orphan cleanup. The `view3D.SketchPlane` setter creates internal SP copies — five new elements per session with only one cache create. Fix: before/after ElementId snapshot, then delete any new SPs that host zero dimensions. `GetDependentElements(new ElementClassFilter(typeof(Dimension)))` is the reliable test. Must snapshot to `List<ElementId>` before deletion — `FilteredElementCollector` throws `InvalidOperationException` if you delete during iteration.

Single-button UX. Ctrl+click the ribbon button opens a settings menu (WPF window) with Connector Diagnostic, SketchPlane Audit, About, and Help. Normal click runs Dimension Mode. `GetAsyncKeyState(VK_CONTROL)` reads hardware state reliably even during Revit's modal contexts. Removed two extra ribbon buttons.

Stripped all temp diagnostic code from App.cs, DimensionModeCommand.cs, and SketchPlaneCache.cs. Kept the BUG 3 timing guard (`MinCycleDurationMs = 400`) — that's a real fix for false re-activation during rapid double-escape.

**Technical:** `SketchPlane.Name` is not settable via API — always returns "&lt;not associated&gt;" for API-created planes. Naming strategy abandoned. Orphan cleanup via dependency analysis is the correct approach.
**Story:** The cleanup session that turns a prototype into a tool you'd hand someone without caveats.
