using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using FabDims3D.Core;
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
    /// Also validates Phase 0-A gate criteria (ConnectorCS reliability on FabParts):
    ///   Test 1: 90° elbow — C-E distance matches spec sheet within 1/8"
    ///   Test 2: 45° elbow — C-E = Tan(22.5°) × radius
    ///   Test 3: Tee — dot product identifies correct run pair
    ///   Test 4: Sloped pipe — BasisZ reflects actual slope + slope in/ft reported
    ///   Test 5: Welded fitting — no unexpected CS offsets vs threaded
    ///   Test 6: Connector iteration — same order each session (re-run same element to verify)
    ///   Test 7: TGM bitmap quality — fold into DimensionModeCommand preview testing
    ///
    /// Usage: pick one or more FabricationParts. Output shown in DiagnosticOutputWindow.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ConnectorCSPrototype : ExternalCommand
    {
        public override void Execute()
        {
            IList<Reference> picked;
            try
            {
                picked = UiDocument.Selection.PickObjects(
                    ObjectType.Element,
                    new FabPartFilter(),
                    "Window-select or click FabricationParts — press Finish when done");
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine($"CONNECTOR CS PROTOTYPE — Phase 0-A Gate  ({picked.Count} parts)");
            sb.AppendLine("════════════════════════════════════════");
            sb.AppendLine();

            int partIndex = 1;
            foreach (var reference in picked)
            {
                var elem = Document.GetElement(reference);
                if (!(elem is FabricationPart fabPart))
                    continue;

                sb.AppendLine($"━━━ PART {partIndex++} of {picked.Count} ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━");
                AppendPartData(sb, fabPart);
            }

            DiagnosticOutputWindow.Show($"Connector CS Prototype — {picked.Count} FabricationParts", sb.ToString());
        }

        private void AppendPartData(StringBuilder sb, FabricationPart fabPart)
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

        private void AppendIntersectionResult(StringBuilder sb, AxisIntersection.Result result)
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

        private void AppendTeeAnalysis(StringBuilder sb, List<(Vec3 origin, Vec3 basisZ)> vecs)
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

        private class FabPartFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem) => elem is FabricationPart;
            public bool AllowReference(Reference reference, XYZ position) => true;
        }
    }
}
