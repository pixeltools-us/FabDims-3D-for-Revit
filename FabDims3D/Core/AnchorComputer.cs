using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace FabDims3D.Core
{
    /// <summary>
    /// Computes C-E anchor points for FabricationPart fittings.
    /// Dispatches by fitting type to the appropriate geometric strategy:
    ///   - 90°/45°/other elbow: axis intersection of 2 connector rays
    ///   - Tee: run-pair axis intersection (branch near run center validated)
    ///   - Straight/Flange: connector endpoints directly
    ///   - Degenerate/Unknown: centroid of all connector origins
    /// </summary>
    public readonly struct AnchorResult
    {
        /// <summary>The computed anchor point in model coordinates (feet).</summary>
        public readonly XYZ Point;

        /// <summary>True if this anchor was computed by a fallback method (centroid, etc.).</summary>
        public readonly bool LowConfidence;

        /// <summary>Axis intersection distance in feet. 0 for non-intersection methods, NaN for parallel.</summary>
        public readonly double IntersectionDistance;

        public AnchorResult(XYZ point, bool lowConfidence, double intersectionDistance)
        {
            Point = point;
            LowConfidence = lowConfidence;
            IntersectionDistance = intersectionDistance;
        }
    }

    public static class AnchorComputer
    {
        /// <summary>
        /// Computes the anchor point for a fitting given its classification and physical connectors.
        /// </summary>
        public static AnchorResult Compute(FittingClassification classification, List<Connector> connectors)
        {
            switch (classification.Type)
            {
                case FittingType.Elbow90:
                case FittingType.Elbow45:
                case FittingType.ElbowOther:
                    return ComputeElbowAnchor(connectors);

                case FittingType.Tee:
                    return ComputeTeeAnchor(connectors);

                case FittingType.Straight:
                    return ComputeStraightAnchor(connectors);

                case FittingType.Flange:
                    return ComputeFlangeAnchor(connectors);

                case FittingType.SameDirectionDegenerate:
                    return ComputeMidpointAnchor(connectors, lowConfidence: true);

                case FittingType.TeeDegenerate:
                    return ComputeCentroidAnchor(connectors, lowConfidence: true);

                default:
                    return ComputeCentroidAnchor(connectors, lowConfidence: classification.LowConfidence);
            }
        }

        /// <summary>
        /// Axis intersection of two connector rays (negate BasisZ per Revit convention —
        /// BasisZ points outward from the fitting, we need inward rays).
        /// </summary>
        private static AnchorResult ComputeElbowAnchor(List<Connector> connectors)
        {
            if (connectors.Count < 2)
                return ComputeCentroidAnchor(connectors, lowConfidence: true);

            try
            {
                var cs0 = connectors[0].CoordinateSystem;
                var cs1 = connectors[1].CoordinateSystem;

                // Negate BasisZ: connectors point outward, we need inward rays toward fitting center
                var result = AxisIntersection.FindClosestPoint(
                    new Vec3(cs0.Origin.X, cs0.Origin.Y, cs0.Origin.Z),
                    new Vec3(-cs0.BasisZ.X, -cs0.BasisZ.Y, -cs0.BasisZ.Z),
                    new Vec3(cs1.Origin.X, cs1.Origin.Y, cs1.Origin.Z),
                    new Vec3(-cs1.BasisZ.X, -cs1.BasisZ.Y, -cs1.BasisZ.Z));

                if (result.IsParallel || result.HasZeroDirection)
                    return ComputeCentroidAnchor(connectors, lowConfidence: true);

                return new AnchorResult(
                    new XYZ(result.Midpoint.X, result.Midpoint.Y, result.Midpoint.Z),
                    result.ExceedsDistanceTolerance,
                    result.Distance);
            }
            catch
            {
                return ComputeCentroidAnchor(connectors, lowConfidence: true);
            }
        }

        /// <summary>
        /// Tee anchor: find the most antiparallel connector pair (run), intersect their rays.
        /// If best pair dot > −0.5, fall back to centroid (degenerate wye).
        /// </summary>
        private static AnchorResult ComputeTeeAnchor(List<Connector> connectors)
        {
            if (connectors.Count < 3)
                return ComputeCentroidAnchor(connectors, lowConfidence: true);

            try
            {
                // Find most antiparallel pair (run connectors)
                double bestDot = double.MaxValue;
                int bestI = 0, bestJ = 1;

                for (int i = 0; i < connectors.Count; i++)
                {
                    for (int j = i + 1; j < connectors.Count; j++)
                    {
                        double dot = FittingTypeResolver.ComputeBasisZDot(connectors[i], connectors[j]);
                        if (dot < bestDot)
                        {
                            bestDot = dot;
                            bestI = i;
                            bestJ = j;
                        }
                    }
                }

                if (bestDot > -0.5)
                    return ComputeCentroidAnchor(connectors, lowConfidence: true);

                // Intersect the run pair rays
                var cs0 = connectors[bestI].CoordinateSystem;
                var cs1 = connectors[bestJ].CoordinateSystem;

                var result = AxisIntersection.FindClosestPoint(
                    new Vec3(cs0.Origin.X, cs0.Origin.Y, cs0.Origin.Z),
                    new Vec3(-cs0.BasisZ.X, -cs0.BasisZ.Y, -cs0.BasisZ.Z),
                    new Vec3(cs1.Origin.X, cs1.Origin.Y, cs1.Origin.Z),
                    new Vec3(-cs1.BasisZ.X, -cs1.BasisZ.Y, -cs1.BasisZ.Z));

                if (result.IsParallel || result.HasZeroDirection)
                    return ComputeCentroidAnchor(connectors, lowConfidence: true);

                return new AnchorResult(
                    new XYZ(result.Midpoint.X, result.Midpoint.Y, result.Midpoint.Z),
                    result.ExceedsDistanceTolerance,
                    result.Distance);
            }
            catch
            {
                return ComputeCentroidAnchor(connectors, lowConfidence: true);
            }
        }

        /// <summary>
        /// Straight pipe: midpoint of the two connector origins.
        /// C-E distances are NOT assumed symmetric.
        /// </summary>
        private static AnchorResult ComputeStraightAnchor(List<Connector> connectors)
        {
            if (connectors.Count < 2)
                return ComputeCentroidAnchor(connectors, lowConfidence: true);

            var o0 = connectors[0].CoordinateSystem.Origin;
            var o1 = connectors[1].CoordinateSystem.Origin;
            return new AnchorResult(
                new XYZ((o0.X + o1.X) / 2, (o0.Y + o1.Y) / 2, (o0.Z + o1.Z) / 2),
                false, 0);
        }

        /// <summary>
        /// Flange anchor: use the first connector origin (connection face).
        /// For dimensioning, the reference point should be at the connector face
        /// where the pipe connects, not the geometric center of the flange body.
        /// </summary>
        private static AnchorResult ComputeFlangeAnchor(List<Connector> connectors)
        {
            if (connectors.Count < 1)
                return ComputeCentroidAnchor(connectors, lowConfidence: true);

            var origin = connectors[0].CoordinateSystem.Origin;
            return new AnchorResult(origin, false, 0);
        }

        /// <summary>Midpoint of two connector origins (for degenerate 2-connector cases).</summary>
        private static AnchorResult ComputeMidpointAnchor(List<Connector> connectors, bool lowConfidence)
        {
            if (connectors.Count < 2)
                return ComputeCentroidAnchor(connectors, lowConfidence: true);

            var o0 = connectors[0].CoordinateSystem.Origin;
            var o1 = connectors[1].CoordinateSystem.Origin;
            return new AnchorResult(
                new XYZ((o0.X + o1.X) / 2, (o0.Y + o1.Y) / 2, (o0.Z + o1.Z) / 2),
                lowConfidence, 0);
        }

        /// <summary>Centroid of all connector origins — graceful fallback for any fitting type.</summary>
        private static AnchorResult ComputeCentroidAnchor(List<Connector> connectors, bool lowConfidence)
        {
            if (connectors.Count == 0)
                return new AnchorResult(XYZ.Zero, true, 0);

            double sx = 0, sy = 0, sz = 0;
            foreach (var c in connectors)
            {
                var o = c.CoordinateSystem.Origin;
                sx += o.X;
                sy += o.Y;
                sz += o.Z;
            }

            int n = connectors.Count;
            return new AnchorResult(new XYZ(sx / n, sy / n, sz / n), lowConfidence, 0);
        }
    }
}
