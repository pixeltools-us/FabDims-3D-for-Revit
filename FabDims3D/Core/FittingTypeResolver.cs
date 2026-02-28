using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Fabrication;

namespace FabDims3D.Core
{
    /// <summary>
    /// Fitting type classification from FabricationPart connector data.
    /// Uses connector count + BasisZ dot products to infer fitting geometry.
    /// Dot-band thresholds derived from Phase 0-A field data (663 parts, plumbing + duct).
    /// </summary>
    public enum FittingType
    {
        Straight,
        Elbow90,
        Elbow45,
        ElbowOther,
        Tee,
        TeeDegenerate,
        Cross,
        Flange,
        Cap,
        Hanger,
        Tap,
        SameDirectionDegenerate,
        Unknown
    }

    /// <summary>
    /// Result of fitting type classification with supporting data.
    /// </summary>
    public readonly struct FittingClassification
    {
        public readonly FittingType Type;
        public readonly double DotProduct;
        public readonly bool LowConfidence;
        public readonly string Description;

        public FittingClassification(FittingType type, double dot, bool lowConfidence, string description)
        {
            Type = type;
            DotProduct = dot;
            LowConfidence = lowConfidence;
            Description = description;
        }
    }

    public static class FittingTypeResolver
    {
        /// <summary>
        /// Classifies a FabricationPart by examining its physical connectors.
        /// Filters out connectors with invalid CoordinateSystem first — blind flanges
        /// and end caps have connectors whose CoordinateSystem throws InvalidOperationException.
        /// </summary>
        public static FittingClassification Classify(FabricationPart fabPart)
        {
            if (fabPart == null)
                return new FittingClassification(FittingType.Unknown, 0, true, "Null FabricationPart");

            // Check built-in API predicates first
            if (fabPart.IsAStraight())
                return new FittingClassification(FittingType.Straight, -1, false, "Straight (API)");
            if (fabPart.IsAHanger())
                return new FittingClassification(FittingType.Hanger, 0, false, "Hanger (API)");
            if (fabPart.IsATap())
                return new FittingClassification(FittingType.Tap, 0, false, "Tap (API)");

            var connectors = GetPhysicalConnectors(fabPart);
            if (connectors.Count == 0)
                return new FittingClassification(FittingType.Unknown, 0, true, "No physical connectors");
            if (connectors.Count == 1)
                return new FittingClassification(FittingType.Cap, 0, false, "Single connector (cap/reducer end)");

            if (connectors.Count == 2)
                return ClassifyTwoConnector(connectors[0], connectors[1]);

            if (connectors.Count == 3)
                return ClassifyThreeConnector(connectors);

            // 4+ connectors
            return new FittingClassification(FittingType.Cross, 0, false,
                $"Multi-port ({connectors.Count} connectors)");
        }

        /// <summary>
        /// Extracts connectors with valid CoordinateSystem from a FabricationPart.
        /// Blind flanges and end caps have connectors where CoordinateSystem throws —
        /// filter those out by testing access. Sorted by origin (X, Y, Z) for deterministic ordering.
        /// </summary>
        public static List<Connector> GetPhysicalConnectors(FabricationPart fabPart)
        {
            var result = new List<Connector>();
            var mgr = fabPart.ConnectorManager;
            if (mgr == null) return result;

            foreach (Connector c in mgr.Connectors)
            {
                try
                {
                    // Test that CoordinateSystem is accessible — throws on non-physical connectors
                    var _ = c.CoordinateSystem;
                    result.Add(c);
                }
                catch { /* skip connectors without valid CS */ }
            }

            // Sort by origin for deterministic ordering (Test 6 fallback)
            result.Sort((a, b) =>
            {
                try
                {
                    var oa = a.CoordinateSystem.Origin;
                    var ob = b.CoordinateSystem.Origin;
                    int cx = oa.X.CompareTo(ob.X);
                    if (cx != 0) return cx;
                    int cy = oa.Y.CompareTo(ob.Y);
                    if (cy != 0) return cy;
                    return oa.Z.CompareTo(ob.Z);
                }
                catch { return 0; }
            });

            return result;
        }

        /// <summary>
        /// Computes the normalized dot product of two connector BasisZ vectors.
        /// </summary>
        public static double ComputeBasisZDot(Connector c0, Connector c1)
        {
            var bz0 = c0.CoordinateSystem.BasisZ;
            var bz1 = c1.CoordinateSystem.BasisZ;
            double dot = bz0.X * bz1.X + bz0.Y * bz1.Y + bz0.Z * bz1.Z;
            double mag0 = Math.Sqrt(bz0.X * bz0.X + bz0.Y * bz0.Y + bz0.Z * bz0.Z);
            double mag1 = Math.Sqrt(bz1.X * bz1.X + bz1.Y * bz1.Y + bz1.Z * bz1.Z);
            double denom = mag0 * mag1;
            return denom > 1e-10 ? dot / denom : 0;
        }

        private static FittingClassification ClassifyTwoConnector(Connector c0, Connector c1)
        {
            double dot = ComputeBasisZDot(c0, c1);

            // dot ∈ [−1.0, −0.95] → Flange (antiparallel, but NOT a straight — IsAStraight()
            // already returned true and exited Classify() before reaching this method).
            // Issue #9 fix: classify as Flange so AnchorComputer can differentiate later.
            if (dot <= -0.95)
                return new FittingClassification(FittingType.Flange, dot, false,
                    $"Flange (dot={dot:F4})");

            // dot ∈ [+0.95, +1.0] → Same-direction degenerate (union/coupling)
            if (dot >= 0.95)
                return new FittingClassification(FittingType.SameDirectionDegenerate, dot, true,
                    $"Same-direction degenerate (dot={dot:F4})");

            // dot ∈ [−0.73, −0.68] → 45° Elbow (cos 135° = −0.707)
            if (dot >= -0.73 && dot <= -0.68)
                return new FittingClassification(FittingType.Elbow45, dot, false,
                    $"45° Elbow (dot={dot:F4})");

            // dot ∈ [−0.05, 0.05] → 90° Elbow (cos 90° = 0)
            if (dot >= -0.05 && dot <= 0.05)
                return new FittingClassification(FittingType.Elbow90, dot, false,
                    $"90° Elbow (dot={dot:F4})");

            // dot < −0.5 but outside 45° band → other angle elbow
            if (dot < -0.5)
                return new FittingClassification(FittingType.ElbowOther, dot, false,
                    $"Elbow other angle (dot={dot:F4})");

            // Remaining range: unusual geometry
            return new FittingClassification(FittingType.Unknown, dot, true,
                $"Unclassified 2-connector (dot={dot:F4})");
        }

        /// <summary>
        /// Classifies 3-connector fittings. Finds the most antiparallel pair (run),
        /// remaining connector is the branch. If best pair dot > −0.5, treat as degenerate.
        /// </summary>
        private static FittingClassification ClassifyThreeConnector(List<Connector> connectors)
        {
            double bestDot = double.MaxValue;
            int bestI = 0, bestJ = 1;

            for (int i = 0; i < 3; i++)
            {
                for (int j = i + 1; j < 3; j++)
                {
                    double dot = ComputeBasisZDot(connectors[i], connectors[j]);
                    if (dot < bestDot)
                    {
                        bestDot = dot;
                        bestI = i;
                        bestJ = j;
                    }
                }
            }

            if (bestDot < -0.5)
                return new FittingClassification(FittingType.Tee, bestDot, false,
                    $"Tee (run pair [{bestI}]·[{bestJ}] dot={bestDot:F4})");

            // Degenerate — no clear run pair (e.g. duct wye with equal angles)
            return new FittingClassification(FittingType.TeeDegenerate, bestDot, true,
                $"Tee degenerate (best dot={bestDot:F4}, no clear run pair)");
        }
    }
}
