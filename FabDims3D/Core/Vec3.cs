using System;

namespace FabDims3D.Core
{
    /// <summary>
    /// Lightweight immutable 3D vector with no external dependencies.
    /// Used by AxisIntersection for pure-math operations that are unit-testable without Revit.
    ///
    /// Production callers convert from/to Revit XYZ as needed:
    ///   var v = new Vec3(xyz.X, xyz.Y, xyz.Z);
    ///   XYZ xyz = new XYZ(v.X, v.Y, v.Z);
    /// </summary>
    public readonly struct Vec3
    {
        public readonly double X;
        public readonly double Y;
        public readonly double Z;

        public Vec3(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double MagnitudeSquared => X * X + Y * Y + Z * Z;
        public double Magnitude => Math.Sqrt(MagnitudeSquared);

        public double Dot(Vec3 other) => X * other.X + Y * other.Y + Z * other.Z;

        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator *(Vec3 v, double s) => new Vec3(v.X * s, v.Y * s, v.Z * s);
        public static Vec3 operator *(double s, Vec3 v) => v * s;
        public static Vec3 operator -(Vec3 v) => new Vec3(-v.X, -v.Y, -v.Z);

        public static Vec3 Midpoint(Vec3 a, Vec3 b) => (a + b) * 0.5;

        public override string ToString() => $"({X:F4}, {Y:F4}, {Z:F4})";
    }
}
