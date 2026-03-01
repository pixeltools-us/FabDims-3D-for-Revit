using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Fabrication;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using FabDims3D.Core;
using Pixeltools.Shared.Diagnostics;
using Pixeltools.Shared.Revit;
using Pixeltools.Shared.UI.Dialogs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FabDims3D.Commands
{
    /// <summary>
    /// Connector CS diagnostic tool — permanent troubleshooting and data collection utility.
    ///
    /// Outputs connector coordinate system data for selected FabricationParts:
    /// BasisZ, origin, IsConnected, axis-intersection results (C-E distance), fitting type
    /// inference, tee run/branch identification, and slope detection on straight pipes.
    ///
    /// Also accepts Dimension elements — dumps SketchPlane info for each picked dimension,
    /// and appends a full SketchPlane audit section covering the entire document.
    ///
    /// Also validates Phase 0-A gate criteria (ConnectorCS reliability on FabParts):
    ///   Test 1: 90° elbow — C-E distance matches spec sheet within 1/8"
    ///   Test 2: 45° elbow — C-E = Tan(22.5°) × radius
    ///   Test 3: Tee — dot product identifies correct run pair
    ///   Test 4: Sloped pipe — BasisZ reflects actual slope + slope in/ft reported
    ///   Test 5: Welded fitting — no unexpected CS offsets vs threaded
    ///   Test 6: Connector iteration — same order each session (re-run same element to verify)
    ///   Test 7: TGM bitmap quality — fold into DimensionModeCommand preview testing
    ///
    /// Usage: pick one or more FabricationParts and/or Dimensions. Output shown in DiagnosticOutputWindow.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ConnectorCSPrototype : ExternalCommand
    {
        public override void Execute()
        {
            RunDiagnostic(UiApplication);
        }

        /// <summary>
        /// Runs the connector diagnostic workflow. Can be invoked from the ribbon button
        /// (via Execute) or from the settings menu (ToolMenuWindow).
        /// </summary>
        public static void RunDiagnostic(UIApplication uiApp)
        {
            var uidoc = uiApp.ActiveUIDocument;
            if (uidoc == null) return;
            var doc = uidoc.Document;

            IList<Reference> picked;
            try
            {
                picked = uidoc.Selection.PickObjects(
                    ObjectType.Element,
                    new FabPartOrDimFilter(),
                    "Window-select FabricationParts or click Dimensions — press Finish when done");
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return;
            }

            try
            {
                var sb = new StringBuilder();
                sb.AppendLine($"CONNECTOR CS PROTOTYPE — Phase 0-A Gate  ({picked.Count} elements)");
                sb.AppendLine("════════════════════════════════════════");
                sb.AppendLine();

                int partIndex = 1;
                int dimIndex = 1;
                foreach (var reference in picked)
                {
                    var elem = doc.GetElement(reference);
                    if (elem is FabricationPart fabPart)
                    {
                        sb.AppendLine($"━━━ PART {partIndex++} ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━");
                        AppendPartData(sb, fabPart);
                    }
                    else if (elem is Dimension dimension)
                    {
                        sb.AppendLine($"━━━ DIMENSION {dimIndex++} ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━");
                        AppendDimensionData(sb, dimension);
                    }
                }

                AppendSketchPlaneAudit(sb, doc);

                DiagnosticOutputWindow.Show($"Connector CS Prototype — {picked.Count} elements", sb.ToString());
            }
            catch (Exception ex)
            {
                if (ErrorLogger.IsInitialized)
                    ErrorLogger.Instance.Log(ex, "ConnectorCSPrototype.RunDiagnostic");
                TaskDialog.Show("FabDims 3D — Diagnostic Error",
                    $"An error occurred during diagnostic:\n\n{ex.GetType().Name}: {ex.Message}");
            }
        }

        // ── Dimension data dump ───────────────────────────────────────────────────

        private static void AppendDimensionData(StringBuilder sb, Dimension dimension)
        {
            try
            {
                sb.AppendLine($"ElementId     : {dimension.Id.Value}");
                sb.AppendLine($"Name          : {dimension.Name}");

                try
                {
                    var dimType = dimension.DimensionType;
                    sb.AppendLine($"DimensionType : {(dimType != null ? dimType.Name : "null")}");
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"DimensionType : [error: {ex.GetType().Name}]");
                }

                // View and its SketchPlane
                View dimView = null;
                try
                {
                    dimView = dimension.View;
                    if (dimView != null)
                    {
                        sb.AppendLine($"View          : \"{dimView.Name}\"  Id={dimView.Id.Value}");

                        try
                        {
                            var sp = dimView.SketchPlane;
                            if (sp != null)
                            {
                                sb.AppendLine($"View.SketchPlane Id   : {sp.Id.Value}");
                                sb.AppendLine($"View.SketchPlane Name : \"{sp.Name}\"");
                                try
                                {
                                    var plane = sp.GetPlane();
                                    sb.AppendLine($"  Plane Origin : {FmtXYZ(plane.Origin)}");
                                    sb.AppendLine($"  Plane Normal : {FmtXYZ(plane.Normal)}");
                                }
                                catch (Exception ex)
                                {
                                    sb.AppendLine($"  Plane data   : [error: {ex.GetType().Name}]");
                                }
                            }
                            else
                            {
                                sb.AppendLine("View.SketchPlane : null");
                            }
                        }
                        catch (Exception ex)
                        {
                            sb.AppendLine($"View.SketchPlane : [error: {ex.GetType().Name}]");
                        }
                    }
                    else
                    {
                        sb.AppendLine("View          : null");
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"View          : [error: {ex.GetType().Name}]");
                }

                // Curve / line direction
                try
                {
                    var curve = dimension.Curve;
                    if (curve != null)
                    {
                        sb.AppendLine($"Curve type    : {curve.GetType().Name}");
                        if (curve is Line line)
                        {
                            sb.AppendLine($"  Line Origin  : {FmtXYZ(line.Origin)}");
                            sb.AppendLine($"  Line Dir     : {FmtXYZ(line.Direction)}");
                        }
                        else
                        {
                            sb.AppendLine($"  Start        : {FmtXYZ(curve.GetEndPoint(0))}");
                            sb.AppendLine($"  End          : {FmtXYZ(curve.GetEndPoint(1))}");
                        }
                    }
                    else
                    {
                        sb.AppendLine("Curve         : null");
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"Curve         : [error: {ex.GetType().Name}]");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"[AppendDimensionData error: {ex.GetType().Name}: {ex.Message}]");
            }

            sb.AppendLine();
        }

        // ── SketchPlane & ReferencePlane audit ─────────────────────────────────

        private static void AppendSketchPlaneAudit(StringBuilder sb, Document doc)
        {
            try
            {
                sb.AppendLine();
                sb.AppendLine("════════════════════════════════════════");
                sb.AppendLine("SKETCHPLANE / REFERENCEPLANE AUDIT");
                sb.AppendLine("════════════════════════════════════════");
                sb.AppendLine();

                // ── 1. Collect ALL SketchPlanes ──────────────────────────────────
                List<SketchPlane> allSketchPlanes;
                try
                {
                    allSketchPlanes = new FilteredElementCollector(doc)
                        .OfClass(typeof(SketchPlane))
                        .Cast<SketchPlane>()
                        .ToList();
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"[Error collecting SketchPlanes: {ex.GetType().Name}: {ex.Message}]");
                    return;
                }

                // ── 2. Collect ALL ReferencePlanes ───────────────────────────────
                int refPlaneCount = 0;
                try
                {
                    refPlaneCount = new FilteredElementCollector(doc)
                        .OfClass(typeof(ReferencePlane))
                        .GetElementCount();
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"[Error collecting ReferencePlanes: {ex.GetType().Name}: {ex.Message}]");
                }

                // ── 3. Dimensions: active view + entire document ─────────────────
                int viewDimCount = 0;
                int docDimCount = 0;
                try
                {
                    viewDimCount = new FilteredElementCollector(doc, doc.ActiveView.Id)
                        .OfClass(typeof(Dimension))
                        .GetElementCount();
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"[Error collecting view Dimensions: {ex.GetType().Name}: {ex.Message}]");
                }
                try
                {
                    docDimCount = new FilteredElementCollector(doc)
                        .OfClass(typeof(Dimension))
                        .GetElementCount();
                }
                catch { }

                // ── 4. Active view's current SketchPlane ─────────────────────────
                string activeViewSPInfo = "none";
                var activeView = doc.ActiveView;
                try
                {
                    var activeViewSP = activeView.SketchPlane;
                    if (activeViewSP != null)
                        activeViewSPInfo = $"{activeViewSP.Id.Value}  \"{activeViewSP.Name}\"";
                }
                catch { }

                sb.AppendLine($"Total SketchPlanes in document  : {allSketchPlanes.Count}");
                sb.AppendLine($"Total ReferencePlanes in doc    : {refPlaneCount}");
                sb.AppendLine($"Total Dimensions in document    : {docDimCount}");
                sb.AppendLine($"Dimensions in active view       : {viewDimCount}");
                sb.AppendLine($"Active view SketchPlane         : {activeViewSPInfo}");
                sb.AppendLine();

                // ── 5. Dependency analysis: which SketchPlanes host dimensions? ──
                var dependencyFilter = new ElementClassFilter(typeof(Dimension));
                int orphanCount = 0;
                int hostedCount = 0;
                int errorCount = 0;
                var orphans = new List<(SketchPlane sp, string planeInfo)>();
                var hosted = new List<(SketchPlane sp, int depCount, string planeInfo)>();

                foreach (var sp in allSketchPlanes)
                {
                    try
                    {
                        string planeInfo;
                        try
                        {
                            var plane = sp.GetPlane();
                            planeInfo = $"Origin={FmtXYZ(plane.Origin)} Normal={FmtXYZ(plane.Normal)}";
                        }
                        catch
                        {
                            planeInfo = "[plane data unavailable]";
                        }

                        var dependents = sp.GetDependentElements(dependencyFilter);
                        int depCount = dependents?.Count ?? 0;

                        if (depCount == 0)
                        {
                            orphanCount++;
                            orphans.Add((sp, planeInfo));
                        }
                        else
                        {
                            hostedCount++;
                            hosted.Add((sp, depCount, planeInfo));
                        }
                    }
                    catch
                    {
                        errorCount++;
                    }
                }

                sb.AppendLine("DEPENDENCY SUMMARY");
                sb.AppendLine("──────────────────");
                sb.AppendLine($"SketchPlanes hosting dimensions : {hostedCount}");
                sb.AppendLine($"Orphan SketchPlanes (0 dims)    : {orphanCount}");
                if (errorCount > 0)
                    sb.AppendLine($"Error reading dependencies      : {errorCount}");
                sb.AppendLine();

                // ── 6. Group SketchPlanes by name pattern ────────────────────────
                try
                {
                    var byName = allSketchPlanes
                        .GroupBy(sp => sp.Name)
                        .OrderByDescending(g => g.Count());

                    sb.AppendLine("SketchPlanes by name:");
                    foreach (var group in byName)
                        sb.AppendLine($"  \"{group.Key}\" × {group.Count()}");
                    sb.AppendLine();
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"[Error grouping by name: {ex.GetType().Name}: {ex.Message}]");
                }

                // ── 7. Hosted SketchPlanes (have dimension dependents) ───────────
                if (hosted.Count > 0)
                {
                    sb.AppendLine($"HOSTED SKETCHPLANES ({hosted.Count})");
                    sb.AppendLine("─────────────────────────────");
                    foreach (var (sp, depCount, planeInfo) in hosted.Take(30))
                        sb.AppendLine($"  [{sp.Id.Value}] \"{sp.Name}\"  dims={depCount}  {planeInfo}");
                    if (hosted.Count > 30)
                        sb.AppendLine($"  ... and {hosted.Count - 30} more");
                    sb.AppendLine();
                }

                // ── 8. Orphan SketchPlanes (no dimension dependents) ─────────────
                if (orphans.Count > 0)
                {
                    sb.AppendLine($"ORPHAN SKETCHPLANES ({orphans.Count}) — no dimension dependents");
                    sb.AppendLine("─────────────────────────────────────────────────────");
                    foreach (var (sp, planeInfo) in orphans.Take(50))
                        sb.AppendLine($"  [{sp.Id.Value}] \"{sp.Name}\"  {planeInfo}");
                    if (orphans.Count > 50)
                        sb.AppendLine($"  ... and {orphans.Count - 50} more");
                    sb.AppendLine();
                }

                // ── 9. Shared-plane detection ────────────────────────────────────
                // Check if multiple SketchPlanes define the same infinite plane
                // (same normal direction, same distance from origin). These could be
                // deduplicated with a reuse cache.
                try
                {
                    AppendDuplicatePlaneAnalysis(sb, allSketchPlanes);
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"[Duplicate analysis error: {ex.GetType().Name}: {ex.Message}]");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"[AppendSketchPlaneAudit error: {ex.GetType().Name}: {ex.Message}]");
            }
        }

        /// <summary>
        /// Identifies groups of SketchPlanes that define the same infinite plane
        /// (same normal and on-plane origin). These are deduplication candidates.
        /// Two planes are "same" if normals are parallel (dot ≈ ±1) and the vector
        /// between origins is perpendicular to the normal (distance ≈ 0).
        /// </summary>
        private static void AppendDuplicatePlaneAnalysis(StringBuilder sb, List<SketchPlane> sketchPlanes)
        {
            const double NormalTolerance = 0.001;  // ~0.06° angular tolerance
            const double DistanceTolerance = 0.001; // ft (~0.012")

            // Extract plane data, skip any that fail
            var planeData = new List<(SketchPlane sp, XYZ normal, XYZ origin)>();
            foreach (var sp in sketchPlanes)
            {
                try
                {
                    var plane = sp.GetPlane();
                    planeData.Add((sp, plane.Normal, plane.Origin));
                }
                catch { }
            }

            if (planeData.Count < 2) return;

            // Group by same infinite plane using union-find-style clustering
            var visited = new bool[planeData.Count];
            var groups = new List<List<int>>();

            for (int i = 0; i < planeData.Count; i++)
            {
                if (visited[i]) continue;
                var group = new List<int> { i };
                visited[i] = true;

                for (int j = i + 1; j < planeData.Count; j++)
                {
                    if (visited[j]) continue;

                    var (_, nI, oI) = planeData[i];
                    var (_, nJ, oJ) = planeData[j];

                    // Check normals are parallel (dot ≈ ±1)
                    double dot = nI.DotProduct(nJ);
                    if (Math.Abs(Math.Abs(dot) - 1.0) > NormalTolerance) continue;

                    // Check origins are coplanar (distance from origin to other plane ≈ 0)
                    XYZ delta = oJ - oI;
                    double dist = Math.Abs(delta.DotProduct(nI));
                    if (dist > DistanceTolerance) continue;

                    group.Add(j);
                    visited[j] = true;
                }

                groups.Add(group);
            }

            // Report only groups with duplicates (size > 1)
            var dupeGroups = groups.Where(g => g.Count > 1).ToList();

            if (dupeGroups.Count == 0)
            {
                sb.AppendLine("DUPLICATE PLANE ANALYSIS");
                sb.AppendLine("────────────────────────");
                sb.AppendLine("No duplicate planes detected — each SketchPlane defines a unique infinite plane.");
                sb.AppendLine();
                return;
            }

            int totalDupes = dupeGroups.Sum(g => g.Count) - dupeGroups.Count; // excess beyond 1 per group
            sb.AppendLine($"DUPLICATE PLANE ANALYSIS — {totalDupes} reuse candidates across {dupeGroups.Count} plane groups");
            sb.AppendLine("──────────────────────────────────────────────────────────────────────────");
            sb.AppendLine("These SketchPlanes define the same infinite plane and could share one element:");
            sb.AppendLine();

            int shown = 0;
            foreach (var group in dupeGroups.Take(15))
            {
                var (_, normal, origin) = planeData[group[0]];
                sb.AppendLine($"  Plane: Normal={FmtXYZ(normal)} thru Origin={FmtXYZ(origin)}");
                foreach (int idx in group.Take(10))
                {
                    var sp = planeData[idx].sp;
                    sb.AppendLine($"    [{sp.Id.Value}] \"{sp.Name}\"");
                }
                if (group.Count > 10)
                    sb.AppendLine($"    ... and {group.Count - 10} more");
                sb.AppendLine();
                shown++;
            }
            if (dupeGroups.Count > 15)
                sb.AppendLine($"  ... and {dupeGroups.Count - 15} more plane groups");
        }

        // ── FabricationPart data dump ─────────────────────────────────────────────

        private static void AppendPartData(StringBuilder sb, FabricationPart fabPart)
        {
            sb.AppendLine($"ElementId : {fabPart.Id.Value}");
            sb.AppendLine($"Name      : {fabPart.Name}");
            try { sb.AppendLine($"ServiceId : {fabPart.ServiceId}  CustomId: {fabPart.ItemCustomId}"); }
            catch (Exception ex) { sb.AppendLine($"ServiceId : [error reading: {ex.GetType().Name}]"); }

            var connectors = new List<Connector>();
            if (fabPart.ConnectorManager != null)
            {
                foreach (Connector conn in fabPart.ConnectorManager.Connectors)
                {
                    try
                    {
                        var _ = conn.CoordinateSystem;
                        connectors.Add(conn);
                    }
                    catch { /* skip connectors without valid CS */ }
                }
            }

            connectors.Sort((a, b) =>
            {
                try
                {
                    var ao = a.CoordinateSystem.Origin;
                    var bo = b.CoordinateSystem.Origin;
                    int cx = ao.X.CompareTo(bo.X); if (cx != 0) return cx;
                    int cy = ao.Y.CompareTo(bo.Y); if (cy != 0) return cy;
                    return ao.Z.CompareTo(bo.Z);
                }
                catch { return 0; }
            });

            int count = connectors.Count;
            string inferredType = InferFittingType(connectors);
            sb.AppendLine($"Connectors: {count}  Inferred: {inferredType}");
            sb.AppendLine();

            var vecs = new List<(Vec3 origin, Vec3 basisZ)>();
            for (int i = 0; i < connectors.Count; i++)
            {
                var conn = connectors[i];
                var cs = conn.CoordinateSystem;
                vecs.Add((new Vec3(cs.Origin.X, cs.Origin.Y, cs.Origin.Z),
                          new Vec3(cs.BasisZ.X, cs.BasisZ.Y, cs.BasisZ.Z)));

                sb.AppendLine($"[{i}] Origin : {FmtXYZ(cs.Origin)} ft");
                sb.AppendLine($"    BasisZ : {FmtXYZ(cs.BasisZ)}");
                sb.AppendLine($"    IsConn : {conn.IsConnected}");
                sb.AppendLine();
            }

            if (count == 2)
            {
                sb.AppendLine("AXIS INTERSECTION");
                sb.AppendLine("─────────────────");
                var (o0, bz0) = vecs[0];
                var (o1, bz1) = vecs[1];
                var result = AxisIntersection.FindClosestPoint(o0, -bz0, o1, -bz1);
                AppendIntersectionResult(sb, result);

                if (!result.IsParallel && !result.HasZeroDirection)
                {
                    double d0 = (result.Midpoint - o0).Magnitude;
                    double d1 = (result.Midpoint - o1).Magnitude;
                    double dot = bz0.Dot(bz1) / (bz0.Magnitude * bz1.Magnitude);
                    sb.AppendLine($"C0→center : {d0 * 12:F4}\"  C1→center : {d1 * 12:F4}\"");
                    sb.AppendLine($"BasisZ dot: {dot:F6}  (0=90°, −1=straight)");
                }
                else if (result.IsParallel)
                {
                    double dot = vecs[0].basisZ.Dot(vecs[1].basisZ) /
                                 (vecs[0].basisZ.Magnitude * vecs[1].basisZ.Magnitude);
                    sb.AppendLine($"STRAIGHT — BasisZ dot: {dot:F6}");
                    AppendSlopeData(sb, vecs[0].basisZ);
                }
            }
            else if (count == 3)
            {
                sb.AppendLine("TEE ANALYSIS");
                sb.AppendLine("────────────");
                AppendTeeAnalysis(sb, vecs);
            }
            else if (count >= 4)
            {
                sb.AppendLine($"NOTE: {count} connectors — multi-port, manual inspection required.");
            }

            sb.AppendLine();
        }

        private static void AppendIntersectionResult(StringBuilder sb, AxisIntersection.Result result)
        {
            if (result.HasZeroDirection)
            {
                sb.AppendLine("⚠ ZERO-LENGTH direction vector detected — BasisZ may be invalid.");
                sb.AppendLine($"  Fallback midpoint: {result.Midpoint}");
            }
            else if (result.IsParallel)
            {
                sb.AppendLine("Intersection: parallel/antiparallel (no intersection possible)");
                sb.AppendLine($"  Fallback midpoint (avg origins): {result.Midpoint}");
            }
            else
            {
                string distFlag = result.ExceedsDistanceTolerance
                    ? $"⚠ WARNING: {result.Distance * 12:F4}\" — EXCEEDS 1/8\" tolerance. BasisZ may be unreliable."
                    : $"OK ({result.Distance * 12:F4}\" < 1/8\")";
                sb.AppendLine($"Midpoint  : {result.Midpoint} ft");
                sb.AppendLine($"Distance  : {distFlag}");
            }
            sb.AppendLine();
        }

        private static void AppendTeeAnalysis(StringBuilder sb, List<(Vec3 origin, Vec3 basisZ)> vecs)
        {
            // Find run pair: most antiparallel BasisZ vectors (dot product closest to -1)
            var pairs = new (int i, int j, double dot)[]
            {
                (0, 1, NormalizedDot(vecs[0].basisZ, vecs[1].basisZ)),
                (0, 2, NormalizedDot(vecs[0].basisZ, vecs[2].basisZ)),
                (1, 2, NormalizedDot(vecs[1].basisZ, vecs[2].basisZ)),
            };

            sb.AppendLine("BasisZ dot products (−1 = antiparallel = run pair, 0 = perpendicular = branch):");
            foreach (var (i, j, dot) in pairs)
                sb.AppendLine($"  [{i}]·[{j}] = {dot:F4}");
            sb.AppendLine();

            // Run pair has most negative dot (most antiparallel)
            var runPair = pairs.OrderBy(p => p.dot).First();
            int branchIdx = 3 - runPair.i - runPair.j; // 0+1+2=3

            sb.AppendLine($"→ Run pair   : connectors [{runPair.i}] and [{runPair.j}]  (dot = {runPair.dot:F4})");
            sb.AppendLine($"→ Branch     : connector [{branchIdx}]");
            sb.AppendLine();

            // Axis intersection on the run pair
            var (o0, bz0) = vecs[runPair.i];
            var (o1, bz1) = vecs[runPair.j];
            var runResult = AxisIntersection.FindClosestPoint(o0, -bz0, o1, -bz1);
            sb.AppendLine("Run axis intersection:");
            AppendIntersectionResult(sb, runResult);

            if (!runResult.IsParallel && !runResult.HasZeroDirection)
            {
                // Verify branch axis passes near the center
                var (ob, bzb) = vecs[branchIdx];
                var branchResult = AxisIntersection.FindClosestPoint(
                    runResult.Midpoint, -vecs[runPair.i].basisZ,  // run axis direction
                    ob, -bzb);

                sb.AppendLine($"Branch axis offset from run center: {branchResult.Distance * 12:F4}\"");
                if (branchResult.ExceedsDistanceTolerance)
                    sb.AppendLine("  ⚠ Branch axis does not intersect run center within 1/8\".");
            }
        }

        private static double NormalizedDot(Vec3 a, Vec3 b)
        {
            double magA = a.Magnitude;
            double magB = b.Magnitude;
            if (magA < 1e-9 || magB < 1e-9) return 0;
            return a.Dot(b) / (magA * magB);
        }

        private static void AppendSlopeData(StringBuilder sb, Vec3 basisZ)
        {
            double horiz = Math.Sqrt(basisZ.X * basisZ.X + basisZ.Y * basisZ.Y);
            double vert = Math.Abs(basisZ.Z);

            sb.AppendLine("SLOPE");
            sb.AppendLine("─────");

            if (horiz < 0.01)  // ~89.4° from horizontal — handles FP noise from Revit's geometry engine on risers (e.g. BasisZ=(0.00001,0,±1))
            {
                sb.AppendLine("Slope     : vertical pipe");
                sb.AppendLine();
                return;
            }

            double slopeInPerFt = (vert / horiz) * 12.0;

            if (slopeInPerFt < 0.005)
            {
                sb.AppendLine("Slope     : flat");
                sb.AppendLine();
                return;
            }

            sb.AppendLine($"Slope     : {slopeInPerFt:F4} in/ft  ({vert / horiz * 100:F3}%)");

            // Snap to nearest common MEP slope
            var standards = new[] { (0.0625, "1/16\""), (0.125, "1/8\""), (0.25, "1/4\""), (0.5, "1/2\""), (1.0, "1\"") };
            double minDiff = double.MaxValue;
            string bestLabel = null;
            foreach (var (val, label) in standards)
            {
                double diff = Math.Abs(slopeInPerFt - val);
                if (diff < minDiff) { minDiff = diff; bestLabel = label; }
            }
            if (bestLabel != null && minDiff < 0.03)
                sb.AppendLine($"Nearest   : {bestLabel}/ft");

            sb.AppendLine();
        }

        private static string InferFittingType(List<Connector> connectors)
        {
            int count = connectors.Count;
            if (count == 0) return "Unknown (no connectors)";
            if (count == 1) return "Cap / Reducer-end";

            if (count == 2)
            {
                var cs0 = connectors[0].CoordinateSystem;
                var cs1 = connectors[1].CoordinateSystem;
                double dot = NormalizedDot(
                    new Vec3(cs0.BasisZ.X, cs0.BasisZ.Y, cs0.BasisZ.Z),
                    new Vec3(cs1.BasisZ.X, cs1.BasisZ.Y, cs1.BasisZ.Z));

                if (dot < -0.95) return "Straight (pipe / flange — antiparallel)";
                if (Math.Abs(dot) < 0.15) return "90° Elbow (approx)";
                if (dot < -0.6) return "45° Elbow (approx)";
                return $"Elbow/fitting (dot={dot:F3})";
            }

            if (count == 3) return "Tee / Wye";
            if (count == 4) return "Cross";
            return $"Multi-port ({count} connectors)";
        }

        private static string FmtXYZ(XYZ v) => $"({v.X:F5}, {v.Y:F5}, {v.Z:F5})";

        // ── Selection filter ─────────────────────────────────────────────────────

        private class FabPartOrDimFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem) => elem is FabricationPart || elem is Dimension;
            public bool AllowReference(Reference reference, XYZ position) => true;
        }
    }
}
