using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace FabDims3D.Core
{
    /// <summary>
    /// Plane orientation mode for the work plane selector.
    /// </summary>
    public enum PlaneMode
    {
        /// <summary>Normal = connector BasisX → plane spans BasisZ (pipe) + BasisY.</summary>
        ConnectorA,
        /// <summary>Normal = connector BasisY → plane spans BasisZ (pipe) + BasisX.</summary>
        ConnectorB,
        /// <summary>Normal = connector BasisZ (pipe direction) → atypical plane for olets/branches.</summary>
        ConnectorC,
        /// <summary>Inherited from an existing dimension's work plane.</summary>
        Dimension
    }

    /// <summary>
    /// Result of a plane computation — the Plane object and metadata for preview.
    /// </summary>
    public readonly struct PlaneResult
    {
        public readonly Plane Plane;
        public readonly PlaneMode Mode;
        public readonly string Label;

        public PlaneResult(Plane plane, PlaneMode mode, string label)
        {
            Plane = plane;
            Mode = mode;
            Label = label;
        }
    }

    /// <summary>
    /// Computes candidate work planes for dimensioning from connector data.
    /// Planes are derived from the connector coordinate system so they are
    /// camera-independent — orbiting the 3D view does NOT change the plane.
    /// Both candidate planes always contain the pipe centerline (BasisZ).
    /// </summary>
    public static class PlaneSelector
    {
        /// <summary>
        /// Computes candidate planes from the connector's coordinate system.
        /// Returns up to 3 candidates (ConnectorA, ConnectorB, and optionally Dimension).
        /// Filters out planes that would appear edge-on in the current view.
        /// </summary>
        /// <param name="connector">The selected connector whose CS defines the plane orientations.</param>
        /// <param name="anchor">The computed anchor point (plane passes through this).</param>
        /// <param name="viewDirection">The current 3D view's forward direction (for legibility filter only).</param>
        /// <param name="inheritedPlane">Optional: plane inherited from an existing dimension.</param>
        public static List<PlaneResult> GetCandidates(
            Connector connector, XYZ anchor, XYZ viewDirection, Plane inheritedPlane = null)
        {
            if (connector == null) return new List<PlaneResult>();

            var candidates = new List<PlaneResult>();
            var cs = connector.CoordinateSystem;

            // Plane A: normal = BasisX → plane spans BasisZ (pipe direction) + BasisY
            var normalA = cs.BasisX;
            var planeA = Plane.CreateByNormalAndOrigin(normalA, anchor);
            bool aLegible = IsLegibleInView(normalA, viewDirection);

            // Plane B: normal = BasisY → plane spans BasisZ (pipe direction) + BasisX
            var normalB = cs.BasisY;
            var planeB = Plane.CreateByNormalAndOrigin(normalB, anchor);
            bool bLegible = IsLegibleInView(normalB, viewDirection);

            // Skip duplicate: if A and B normals are nearly parallel (|dot| > 0.99),
            // only offer one. This can happen with degenerate connector CS.
            double abDot = Math.Abs(
                normalA.X * normalB.X +
                normalA.Y * normalB.Y +
                normalA.Z * normalB.Z);
            bool bIsDuplicate = abDot > 0.99;

            // Add planes that pass the legibility filter
            if (aLegible)
                candidates.Add(new PlaneResult(planeA, PlaneMode.ConnectorA, "Plane A"));

            if (!bIsDuplicate && bLegible)
                candidates.Add(new PlaneResult(planeB, PlaneMode.ConnectorB, "Plane B"));

            // Dimension plane: inherited from existing dimension
            if (inheritedPlane != null)
            {
                if (IsLegibleInView(inheritedPlane.Normal, viewDirection))
                    candidates.Add(new PlaneResult(inheritedPlane, PlaneMode.Dimension, "Dimension"));
            }

            // Fallback: if no planes passed legibility, offer both anyway
            // (user may be at an oblique angle — better to have a plane than none)
            if (candidates.Count == 0)
            {
                candidates.Add(new PlaneResult(planeA, PlaneMode.ConnectorA, "Plane A"));
                if (!bIsDuplicate)
                    candidates.Add(new PlaneResult(planeB, PlaneMode.ConnectorB, "Plane B"));
            }

            return candidates;
        }

        /// <summary>
        /// Computes the 3rd (atypical) plane from a connector's BasisZ.
        /// This is the plane perpendicular to the pipe direction — useful for olets
        /// and branch fittings where BasisX/BasisY planes don't capture the branch axis.
        /// </summary>
        /// <param name="connector">The selected connector.</param>
        /// <param name="anchor">The anchor point for the plane.</param>
        public static PlaneResult GetThirdPlane(Connector connector, XYZ anchor)
        {
            var normalC = connector.CoordinateSystem.BasisZ;
            var planeC = Plane.CreateByNormalAndOrigin(normalC, anchor);
            return new PlaneResult(planeC, PlaneMode.ConnectorC, "Plane C (atypical)");
        }

        /// <summary>
        /// Returns the next plane in the cycle. Wraps around to index 0.
        /// </summary>
        public static int CycleIndex(int current, int count)
        {
            return (current + 1) % count;
        }

        /// <summary>
        /// Checks if a plane with the given normal would produce legible dimensions
        /// when viewed from the given direction. A plane whose normal is near-perpendicular
        /// to the view direction appears edge-on and is illegible.
        ///
        /// Threshold: |dot(normal, viewDir)| > 0.15 (~81 deg from edge-on).
        /// </summary>
        public static bool IsLegibleInView(XYZ planeNormal, XYZ viewDirection)
        {
            double dot = Math.Abs(
                planeNormal.X * viewDirection.X +
                planeNormal.Y * viewDirection.Y +
                planeNormal.Z * viewDirection.Z);
            return dot > 0.15;
        }
    }
}
