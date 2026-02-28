using FabDims3D.Core;
using System;
using Xunit;

namespace FabDims3D.Tests;

/// <summary>
/// Unit tests for AxisIntersection.FindClosestPoint.
/// All 8 cases from PLAN.md Phase 0-C test matrix.
/// No Revit dependency — runs with plain dotnet test.
/// </summary>
public class AxisIntersectionTests
{
    // Tolerance for floating-point comparisons (0.001 ft ≈ 0.012" — tight enough for fitting math)
    private const double Tol = 0.001;

    private static void AssertNear(double expected, double actual, double tolerance = Tol,
        string label = "value")
        => Assert.True(Math.Abs(actual - expected) <= tolerance,
            $"{label}: expected {expected:F6} ± {tolerance:F6}, got {actual:F6}");

    private static void AssertVecNear(Vec3 expected, Vec3 actual, double tolerance = Tol)
    {
        AssertNear(expected.X, actual.X, tolerance, "X");
        AssertNear(expected.Y, actual.Y, tolerance, "Y");
        AssertNear(expected.Z, actual.Z, tolerance, "Z");
    }

    // ── AI1: 90° intersection ────────────────────────────────────────────────────
    /// <summary>
    /// Two perpendicular rays meeting at origin.
    /// Validates the basic case for a 90° elbow.
    /// </summary>
    [Fact]
    public void AI1_NinetyDegree_MidpointAtKnownCenter()
    {
        // Ray 1: from (-1, 0, 0) going +X
        // Ray 2: from (0, -1, 0) going +Y
        // Both rays pass through the origin → intersection at (0, 0, 0)
        var p1 = new Vec3(-1, 0, 0);
        var d1 = new Vec3(1, 0, 0);
        var p2 = new Vec3(0, -1, 0);
        var d2 = new Vec3(0, 1, 0);

        var result = AxisIntersection.FindClosestPoint(p1, d1, p2, d2);

        Assert.False(result.HasZeroDirection);
        Assert.False(result.IsParallel);
        Assert.False(result.ExceedsDistanceTolerance);
        AssertNear(0.0, result.Distance);
        AssertVecNear(new Vec3(0, 0, 0), result.Midpoint);
    }

    // ── AI2: 45° intersection ────────────────────────────────────────────────────
    /// <summary>
    /// Two rays at 45° to each other meeting at a known center.
    /// Distance from each connector origin to center = R × tan(22.5°).
    /// Validates the 45° elbow C-E formula.
    /// </summary>
    [Fact]
    public void AI2_FortyFiveDegree_CEMatchesTangentFormula()
    {
        // 6" nominal radius elbow = 0.5 ft. C-E = R × tan(22.5°)
        double R = 0.5;
        double halfAngle = 22.5 * Math.PI / 180.0;
        double ce = R * Math.Tan(halfAngle); // ≈ 0.2071 ft

        // Elbow center at origin.
        // Conn 1: at (-ce, 0, 0), axis points +X toward center.
        var p1 = new Vec3(-ce, 0, 0);
        var d1 = new Vec3(1, 0, 0);

        // Conn 2: at angle 225° from origin (rotated 45° from conn1 direction),
        // axis points toward center at (cos45°, sin45°, 0).
        double cos45 = Math.Sqrt(2.0) / 2.0;
        var p2 = new Vec3(-ce * cos45, -ce * cos45, 0);
        var d2 = new Vec3(cos45, cos45, 0); // unit vector at 45°

        var result = AxisIntersection.FindClosestPoint(p1, d1, p2, d2);

        Assert.False(result.HasZeroDirection);
        Assert.False(result.IsParallel);
        Assert.False(result.ExceedsDistanceTolerance);
        AssertNear(0.0, result.Distance);

        // Center should be at (0, 0, 0)
        AssertVecNear(new Vec3(0, 0, 0), result.Midpoint);

        // Distance from each connector origin to center = ce = R × tan(22.5°)
        double distFromP1 = (result.Midpoint - p1).Magnitude;
        double distFromP2 = (result.Midpoint - p2).Magnitude;
        AssertNear(ce, distFromP1, Tol, "C-E from conn1");
        AssertNear(ce, distFromP2, Tol, "C-E from conn2");
    }

    // ── AI3: Parallel lines ──────────────────────────────────────────────────────
    /// <summary>
    /// Two parallel rays — denom = 0 → IsParallel, returns average of origins.
    /// </summary>
    [Fact]
    public void AI3_ParallelLines_ReturnsAverageOrigins()
    {
        // Both rays point along +X but are offset in Y
        var p1 = new Vec3(0, 0, 0);
        var d1 = new Vec3(1, 0, 0);
        var p2 = new Vec3(0, 1, 0);
        var d2 = new Vec3(1, 0, 0);

        var result = AxisIntersection.FindClosestPoint(p1, d1, p2, d2);

        Assert.True(result.IsParallel);
        Assert.False(result.HasZeroDirection);

        // Midpoint of origins = (0, 0.5, 0)
        AssertVecNear(new Vec3(0, 0.5, 0), result.Midpoint);
        Assert.True(double.IsNaN(result.Distance));
    }

    // ── AI4: Skew within tolerance ───────────────────────────────────────────────
    /// <summary>
    /// Two skew (non-parallel, non-intersecting) rays with closest-approach distance
    /// less than 0.01 ft. No warning flag expected.
    /// </summary>
    [Fact]
    public void AI4_SkewWithinTolerance_NoWarning()
    {
        // Ray 1 along X, ray 2 along Z, offset by 0.005 ft in Y
        var p1 = new Vec3(0, 0, 0);
        var d1 = new Vec3(1, 0, 0);
        var p2 = new Vec3(0, 0.005, 0); // 0.005 ft ≈ 0.06" offset
        var d2 = new Vec3(0, 0, 1);

        var result = AxisIntersection.FindClosestPoint(p1, d1, p2, d2);

        Assert.False(result.IsParallel);
        Assert.False(result.HasZeroDirection);
        Assert.False(result.ExceedsDistanceTolerance); // 0.005 < 0.01
        AssertNear(0.005, result.Distance);
        AssertVecNear(new Vec3(0, 0.0025, 0), result.Midpoint);
    }

    // ── AI5: Skew beyond tolerance ───────────────────────────────────────────────
    /// <summary>
    /// Two skew rays with closest-approach distance greater than 0.01 ft.
    /// ExceedsDistanceTolerance flag must be set.
    /// </summary>
    [Fact]
    public void AI5_SkewBeyondTolerance_WarningFlagSet()
    {
        // Ray 1 along X, ray 2 along Z, offset by 0.02 ft in Y (> 0.01 ft threshold)
        var p1 = new Vec3(0, 0, 0);
        var d1 = new Vec3(1, 0, 0);
        var p2 = new Vec3(0, 0.02, 0); // 0.02 ft ≈ 1/4" offset
        var d2 = new Vec3(0, 0, 1);

        var result = AxisIntersection.FindClosestPoint(p1, d1, p2, d2);

        Assert.False(result.IsParallel);
        Assert.False(result.HasZeroDirection);
        Assert.True(result.ExceedsDistanceTolerance); // 0.02 > 0.01
        AssertNear(0.02, result.Distance);
        AssertVecNear(new Vec3(0, 0.01, 0), result.Midpoint);
    }

    // ── AI6: Identical origins ───────────────────────────────────────────────────
    /// <summary>
    /// Both rays start at the same point — trivial intersection at that point.
    /// </summary>
    [Fact]
    public void AI6_IdenticalOrigins_ReturnsThatOrigin()
    {
        var p1 = new Vec3(5, 3, 2);
        var d1 = new Vec3(1, 0, 0);
        var p2 = new Vec3(5, 3, 2);
        var d2 = new Vec3(0, 1, 0);

        var result = AxisIntersection.FindClosestPoint(p1, d1, p2, d2);

        Assert.False(result.IsParallel);
        Assert.False(result.HasZeroDirection);
        Assert.False(result.ExceedsDistanceTolerance);
        AssertNear(0.0, result.Distance);
        AssertVecNear(new Vec3(5, 3, 2), result.Midpoint);
    }

    // ── AI7: Zero-length direction ───────────────────────────────────────────────
    /// <summary>
    /// One direction vector is zero-length — HasZeroDirection must be true,
    /// no divide-by-zero, midpoint is average of origins.
    /// </summary>
    [Fact]
    public void AI7_ZeroLengthDirection_FallbackNoCrash()
    {
        var p1 = new Vec3(0, 0, 0);
        var d1 = new Vec3(0, 0, 0); // zero vector
        var p2 = new Vec3(2, 0, 0);
        var d2 = new Vec3(0, 1, 0);

        var result = AxisIntersection.FindClosestPoint(p1, d1, p2, d2);

        Assert.True(result.HasZeroDirection);
        Assert.False(result.IsParallel);
        AssertVecNear(new Vec3(1, 0, 0), result.Midpoint); // average of (0,0,0) and (2,0,0)
    }

    // ── AI8: Antiparallel rays (180°) ────────────────────────────────────────────
    /// <summary>
    /// Two rays pointing in exactly opposite directions (antiparallel).
    /// Mathematically this IS the parallel case (denom = 0).
    /// Must not crash, must set IsParallel, returns average of origins.
    /// </summary>
    [Fact]
    public void AI8_AntiparallelRays_TreatedAsParallel()
    {
        // p1 at origin going +X, p2 at (3,0,0) going -X
        // These are collinear antiparallel rays (same axis, opposite directions)
        var p1 = new Vec3(0, 0, 0);
        var d1 = new Vec3(1, 0, 0);
        var p2 = new Vec3(3, 0, 0);
        var d2 = new Vec3(-1, 0, 0);

        var result = AxisIntersection.FindClosestPoint(p1, d1, p2, d2);

        Assert.True(result.IsParallel);  // denom = |d1|²|d2|² - (d1·d2)² = 1 - 1 = 0
        Assert.False(result.HasZeroDirection);

        // Fallback: average of origins = (1.5, 0, 0)
        AssertVecNear(new Vec3(1.5, 0, 0), result.Midpoint);
        Assert.True(double.IsNaN(result.Distance));
    }
}
