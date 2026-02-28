using System;

namespace FabDims3D.Core
{
    /// <summary>
    /// Skew-line closest-approach algorithm for computing fitting axis intersection points.
    ///
    /// Primary use: given two connector rays (origin + BasisZ direction) on a fitting,
    /// find the midpoint of closest approach — which is the fitting's geometric center
    /// (C-E anchor point) for elbows and tees.
    ///
    /// No Revit dependencies — fully unit-testable with Vec3 directly.
    /// Production callers in AnchorComputer.cs convert Revit XYZ to Vec3 before calling.
    ///
    /// Algorithm reference: skew-line closest approach via parametric minimization.
    /// See: https://jeremytammik.github.io/tbc/a/1871_elbow_centre.html
    /// </summary>
    public static class AxisIntersection
    {
        /// <summary>Denominator threshold below which lines are treated as parallel.</summary>
        private const double ParallelEpsilon = 1e-6;

        /// <summary>
        /// Distance threshold in feet. If closest-approach distance exceeds this,
        /// ExceedsDistanceTolerance is set on the result (caller should log a warning).
        /// 0.01 ft ≈ 1/8" — beyond this, BasisZ data may be unreliable.
        /// </summary>
        public const double DistanceToleranceFt = 0.01;

        /// <summary>
        /// Result of a FindClosestPoint call. Check flags before using Midpoint.
        /// </summary>
        public readonly struct Result
        {
            /// <summary>
            /// Midpoint of the closest approach between the two rays.
            /// For true-intersecting lines this is exactly the intersection point.
            /// For parallel lines this is the average of the two origins (fallback).
            /// </summary>
            public readonly Vec3 Midpoint;

            /// <summary>
            /// Distance between the two closest-approach points.
            /// 0 for exact intersections. NaN for parallel lines.
            /// </summary>
            public readonly double Distance;

            /// <summary>
            /// True if lines are parallel or antiparallel (denominator &lt; ParallelEpsilon).
            /// Midpoint is the average of origins as a fallback.
            /// </summary>
            public readonly bool IsParallel;

            /// <summary>
            /// True if Distance &gt; DistanceToleranceFt (0.01 ft ≈ 1/8").
            /// Indicates the connector BasisZ data may be unreliable for this fitting.
            /// </summary>
            public readonly bool ExceedsDistanceTolerance;

            /// <summary>
            /// True if either direction vector had near-zero magnitude.
            /// Midpoint is the average of the two origins as a fallback.
            /// </summary>
            public readonly bool HasZeroDirection;

            internal Result(Vec3 midpoint, double distance, bool isParallel,
                bool exceedsTolerance, bool zeroDir)
            {
                Midpoint = midpoint;
                Distance = distance;
                IsParallel = isParallel;
                ExceedsDistanceTolerance = exceedsTolerance;
                HasZeroDirection = zeroDir;
            }
        }

        /// <summary>
        /// Finds the midpoint of the closest approach between two rays defined by
        /// an origin point and a direction vector each.
        ///
        /// For exactly-intersecting lines (ideal connector data) the result is the
        /// exact intersection. For real-world data with small numerical errors the
        /// result is the midpoint of the shortest segment between the two lines.
        ///
        /// Edge cases handled:
        ///   - Zero-length direction vector: returns average of origins, HasZeroDirection=true
        ///   - Parallel/antiparallel lines (|denom| &lt; 1e-6): returns average of origins, IsParallel=true
        ///   - Distance &gt; 0.01 ft: sets ExceedsDistanceTolerance=true
        /// </summary>
        /// <param name="p1">Origin of ray 1 (e.g. connector 1 origin in feet)</param>
        /// <param name="d1">Direction of ray 1 (e.g. connector 1 BasisZ — need not be normalized)</param>
        /// <param name="p2">Origin of ray 2 (e.g. connector 2 origin in feet)</param>
        /// <param name="d2">Direction of ray 2 (e.g. connector 2 BasisZ — need not be normalized)</param>
        public static Result FindClosestPoint(Vec3 p1, Vec3 d1, Vec3 p2, Vec3 d2)
        {
            // Guard: zero-length direction vectors
            if (d1.MagnitudeSquared < ParallelEpsilon || d2.MagnitudeSquared < ParallelEpsilon)
            {
                return new Result(
                    midpoint: Vec3.Midpoint(p1, p2),
                    distance: (p2 - p1).Magnitude,
                    isParallel: false,
                    exceedsTolerance: false,
                    zeroDir: true);
            }

            // Offset vector from p2 to p1
            Vec3 w = p1 - p2;

            double a = d1.Dot(d1);   // |d1|²
            double b = d1.Dot(d2);   // d1 · d2
            double c = d2.Dot(d2);   // |d2|²
            double d = d1.Dot(w);    // d1 · (p1 - p2)
            double e = d2.Dot(w);    // d2 · (p1 - p2)

            // denom = |d1|²|d2|² - (d1·d2)² = 0 iff lines are parallel/antiparallel
            double denom = a * c - b * b;

            if (Math.Abs(denom) < ParallelEpsilon)
            {
                // Parallel or antiparallel — return midpoint of origins as fallback
                return new Result(
                    midpoint: Vec3.Midpoint(p1, p2),
                    distance: double.NaN,
                    isParallel: true,
                    exceedsTolerance: false,
                    zeroDir: false);
            }

            // Parameters of closest approach points
            double t = (b * e - c * d) / denom;
            double s = (a * e - b * d) / denom;

            Vec3 q1 = p1 + d1 * t;
            Vec3 q2 = p2 + d2 * s;

            Vec3 midpoint = Vec3.Midpoint(q1, q2);
            double distance = (q1 - q2).Magnitude;

            return new Result(
                midpoint: midpoint,
                distance: distance,
                isParallel: false,
                exceedsTolerance: distance > DistanceToleranceFt,
                zeroDir: false);
        }
    }
}
