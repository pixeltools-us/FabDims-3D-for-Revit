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
        /// <summary>Aligned with project X/Y/Z axes (quantized to nearest orthogonal).</summary>
        Model,
        /// <summary>Aligned with the connector's BasisX/BasisY/BasisZ coordinate system.</summary>
        Connector,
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
    /// Computes candidate work planes for dimensioning from connector data and view direction.
    /// Provides toggle/cycle between Model, Connector, and Dimension modes.
    /// </summary>
    public static class PlaneSelector
    {
        /// <summary>
        /// Computes available planes for the given connector and view direction.
        /// Returns up to 3 candidates (Model, Connector, and optionally Dimension).
        /// Filters out planes that would produce edge-on (illegible) dimensions in the current view.
        /// </summary>
        /// <param name="connector">The selected connector whose CS defines the plane orientations.</param>
        /// <param name="anchor">The computed anchor point (plane passes through this).</param>
        /// <param name="viewDirection">The current 3D view's forward direction (ViewDirection property).</param>
        /// <param name="inheritedPlane">Optional: plane inherited from an existing dimension. Null if none.</param>
        public static List<PlaneResult> GetCandidates(
            Connector connector, XYZ anchor, XYZ viewDirection, Plane inheritedPlane = null)
        {
            var candidates = new List<PlaneResult>();

            // Model plane: quantize the VIEW direction to nearest project axis.
            // The plane normal faces the viewer, so dimensions lie along the pipe run.
            var modelNormal = QuantizeToProjectAxis(viewDirection);
            var modelPlane = Plane.CreateByNormalAndOrigin(modelNormal, anchor);
            if (IsLegibleInView(modelNormal, viewDirection))
                candidates.Add(new PlaneResult(modelPlane, PlaneMode.Model, "Model"));

            // Connector plane: pick the connector basis vector (BasisX or BasisY) most
            // aligned with the view direction. Both are perpendicular to BasisZ (flow),
            // so the resulting plane contains the pipe run. Choosing the one closer to
            // the view direction makes the plane face the viewer.
            var cs = connector.CoordinateSystem;
            double dotX = Math.Abs(
                cs.BasisX.X * viewDirection.X +
                cs.BasisX.Y * viewDirection.Y +
                cs.BasisX.Z * viewDirection.Z);
            double dotY = Math.Abs(
                cs.BasisY.X * viewDirection.X +
                cs.BasisY.Y * viewDirection.Y +
                cs.BasisY.Z * viewDirection.Z);
            var connNormal = dotX >= dotY ? cs.BasisX : cs.BasisY;

            // Issue #7 fix: skip Connector plane if its normal is nearly parallel to Model plane
            // (|dot| > 0.99). For orthogonal routing, both planes are identical — cycling
            // between them is confusing.
            double modelConnDot = Math.Abs(
                modelNormal.X * connNormal.X +
                modelNormal.Y * connNormal.Y +
                modelNormal.Z * connNormal.Z);
            bool connectorIsDuplicate = modelConnDot > 0.99;

            if (!connectorIsDuplicate)
            {
                var connPlane = Plane.CreateByNormalAndOrigin(connNormal, anchor);
                if (IsLegibleInView(connNormal, viewDirection))
                    candidates.Add(new PlaneResult(connPlane, PlaneMode.Connector, "Connector"));
            }

            // Dimension plane: inherited from existing dimension
            if (inheritedPlane != null)
            {
                if (IsLegibleInView(inheritedPlane.Normal, viewDirection))
                    candidates.Add(new PlaneResult(inheritedPlane, PlaneMode.Dimension, "Dimension"));
            }

            // If no planes passed legibility filter, offer Model and Connector anyway
            // (user may be at an oblique angle — better to have a plane than none)
            if (candidates.Count == 0)
            {
                candidates.Add(new PlaneResult(modelPlane, PlaneMode.Model, "Model"));
                if (!connectorIsDuplicate)
                {
                    var connPlane = Plane.CreateByNormalAndOrigin(connNormal, anchor);
                    candidates.Add(new PlaneResult(connPlane, PlaneMode.Connector, "Connector"));
                }
            }

            return candidates;
        }

        /// <summary>
        /// Returns the next plane in the cycle. Wraps around to index 0.
        /// </summary>
        public static int CycleIndex(int current, int count)
        {
            return (current + 1) % count;
        }

        /// <summary>
        /// Quantizes a direction vector to the nearest project axis (±X, ±Y, ±Z).
        /// Used for Model plane mode — snaps the view direction onto the closest axis.
        /// </summary>
        public static XYZ QuantizeToProjectAxis(XYZ direction)
        {
            double ax = Math.Abs(direction.X);
            double ay = Math.Abs(direction.Y);
            double az = Math.Abs(direction.Z);

            if (ax >= ay && ax >= az)
                return direction.X >= 0 ? XYZ.BasisX : -XYZ.BasisX;
            if (ay >= ax && ay >= az)
                return direction.Y >= 0 ? XYZ.BasisY : -XYZ.BasisY;
            return direction.Z >= 0 ? XYZ.BasisZ : -XYZ.BasisZ;
        }

        /// <summary>
        /// Checks if a plane with the given normal would produce legible dimensions
        /// when viewed from the given direction. A plane whose normal is near-perpendicular
        /// to the view direction appears edge-on and is illegible.
        ///
        /// Threshold: |dot(normal, viewDir)| > 0.15 (~81° from edge-on).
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
