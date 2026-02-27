# FabDims 3D — Dev Log

*Running log of milestones, hard problems, and design decisions. See [pixeltools.us](https://pixeltools.us) for the product page.*

---

## 2026-02-27 — Project Created

Scaffolded the FabDims 3D project from a 10-document research archive on Revit 3D dimensioning for MEP fabrication spools. The core problem: work planes in 3D views must be manually aligned to each fitting's connector orientation before a dimension can be placed — wrong plane means invalid or misaligned dim. The MVP eliminates this friction by reading `Connector.CoordinateSystem.BasisZ` and setting `View3D.SketchPlane` automatically.

**Technical:** Phase 0 uses Revit's native `PostableCommand.AlignedDimension` (confirmed API) — not programmatic `NewDimension()`, which fails on FabricationParts due to missing stable references.
**Story:** Built on a 10-doc research archive that confirmed `NewDimension()` has zero working examples on FabParts across GitHub, Building Coder, and Autodesk SDK.
**Process:** PRD synthesized from 10 source documents in one session; project scaffold generated from that PRD directly.
