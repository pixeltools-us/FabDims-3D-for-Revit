using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace FabDims3D.Core
{
    /// <summary>
    /// Find-or-create cache for SketchPlane elements, keyed by plane geometry.
    ///
    /// Problem: SketchPlane.Create() never deduplicates — every call produces a new element.
    /// In production models this accumulates thousands of orphaned SketchPlanes that bloat
    /// the file and slow down element queries.
    ///
    /// Strategy (Building Coder "find-or-create" pattern):
    ///   1. Check the in-memory cache (fast path, no DB query).
    ///   2. If the cached ElementId no longer exists (deleted externally), evict and continue.
    ///   3. Search the document for an existing SketchPlane that matches the plane geometry.
    ///   4. If none found, create a new SketchPlane and cache its ElementId.
    ///
    /// The cache key is a rounded (normal + signed distance) pair to handle floating-point
    /// noise from connector CS reads. Normal sign is canonicalized so flipped normals that
    /// represent the same geometric plane hash identically.
    ///
    /// Thread safety: not required — Revit API is single-threaded.
    /// </summary>
    public static class SketchPlaneCache
    {
        // ── Cache key ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Immutable struct identifying a plane by its canonicalized normal and signed distance
        /// from the world origin. Both values are rounded to 6 decimal places to absorb
        /// floating-point noise while still distinguishing geometrically distinct planes.
        /// </summary>
        private readonly struct PlaneKey : IEquatable<PlaneKey>
        {
            // Rounded, canonicalized normal components
            public readonly double Nx;
            public readonly double Ny;
            public readonly double Nz;

            // Signed distance of the plane from the world origin: dot(normal, origin)
            public readonly double Distance;

            public PlaneKey(double nx, double ny, double nz, double distance)
            {
                Nx = nx;
                Ny = ny;
                Nz = nz;
                Distance = distance;
            }

            public bool Equals(PlaneKey other)
            {
                return Nx == other.Nx
                    && Ny == other.Ny
                    && Nz == other.Nz
                    && Distance == other.Distance;
            }

            public override bool Equals(object obj) =>
                obj is PlaneKey other && Equals(other);

            public override int GetHashCode()
            {
                // Stable hash combining four doubles. FNV-style mixing avoids collisions
                // on the common case where only one component differs.
                unchecked
                {
                    int hash = 17;
                    hash = hash * 31 + Nx.GetHashCode();
                    hash = hash * 31 + Ny.GetHashCode();
                    hash = hash * 31 + Nz.GetHashCode();
                    hash = hash * 31 + Distance.GetHashCode();
                    return hash;
                }
            }
        }

        // ── Internal state ────────────────────────────────────────────────────────

        private static readonly Dictionary<PlaneKey, ElementId> _cache =
            new Dictionary<PlaneKey, ElementId>();

        private static int _hits;
        private static int _misses;
        private static int _created;

        /// <summary>
        /// Tracks ElementIds of SketchPlanes created by this cache. Used by orphan cleanup
        /// at tool exit to identify API-created planes that can be safely deleted.
        /// </summary>
        private static readonly HashSet<ElementId> _createdIds = new HashSet<ElementId>();

        /// <summary>
        /// Ordered log of every SketchPlane creation for diagnostic display.
        /// Stores (ElementId, timestamp, plane normal, plane origin).
        /// </summary>
        private static readonly List<(ElementId Id, DateTime Created, string Normal, string Origin)> _creationLog
            = new List<(ElementId, DateTime, string, string)>();

        // Document discriminator: cache is invalidated when the active document changes.
        // Prevents cross-document ElementId contamination in multi-document sessions.
        private static string _cachedDocPath;

        /// <summary>Tolerance for document-scan matching (6 decimal places in feet ≈ 0.3 microns).</summary>
        private const double MatchTolerance = 1e-6;

        // ── Public API ────────────────────────────────────────────────────────────

        /// <summary>
        /// Returns the ElementId of a SketchPlane that matches <paramref name="plane"/>,
        /// reusing an existing one when possible and creating a new one only when necessary.
        ///
        /// IMPORTANT: Must be called inside an open Transaction.
        /// </summary>
        /// <param name="doc">The active Revit document.</param>
        /// <param name="plane">The desired work plane (normal + origin).</param>
        /// <returns>ElementId of a valid, document-resident SketchPlane.</returns>
        public static ElementId GetOrCreate(Document doc, Plane plane)
        {
            // Invalidate the entire cache if the document has changed.
            // ElementIds are integers that can collide across documents.
            string docPath = doc.PathName ?? doc.Title ?? "";
            if (_cachedDocPath != docPath)
            {
                _cache.Clear();
                _cachedDocPath = docPath;
            }

            var key = MakePlaneKey(plane);

            // ── 1. In-memory cache check ──────────────────────────────────────────
            if (_cache.TryGetValue(key, out ElementId cachedId))
            {
                // Verify the element still exists in the document (could have been
                // deleted externally — undo, purge, model reload, etc.)
                if (doc.GetElement(cachedId) is SketchPlane)
                {
                    _hits++;
                    return cachedId;
                }

                // Stale entry — evict and continue to document scan
                _cache.Remove(key);
            }

            _misses++;

            // ── 2. Document scan: search existing SketchPlanes ───────────────────
            // FilteredElementCollector implements IDisposable — wrap in using to release
            // native Revit handles promptly rather than waiting for GC.
            double planeDistance = SignedDistance(plane);

            using (var collector = new FilteredElementCollector(doc)
                .OfClass(typeof(SketchPlane)))
            {
                foreach (Element elem in collector)
                {
                    if (!(elem is SketchPlane candidate)) continue;

                    Plane candidatePlane;
                    try { candidatePlane = candidate.GetPlane(); }
                    catch { continue; }

                    if (PlaneMatches(candidatePlane, plane, planeDistance))
                    {
                        _cache[key] = candidate.Id;
                        return candidate.Id;
                    }
                }
            }

            // ── 3. Create new SketchPlane ─────────────────────────────────────────
            var newPlane = SketchPlane.Create(doc, plane);
            _cache[key] = newPlane.Id;
            _created++;
            _createdIds.Add(newPlane.Id);
            _creationLog.Add((newPlane.Id, DateTime.Now,
                $"({plane.Normal.X:F3}, {plane.Normal.Y:F3}, {plane.Normal.Z:F3})",
                $"({plane.Origin.X:F3}, {plane.Origin.Y:F3}, {plane.Origin.Z:F3})"));
            return newPlane.Id;
        }

        /// <summary>
        /// Clears the in-memory cache. Call this when a document is closed so stale
        /// ElementIds from the previous document do not pollute the next session.
        /// </summary>
        public static void Clear()
        {
            _cache.Clear();
            _cachedDocPath = null;
            _hits = 0;
            _misses = 0;
            _created = 0;
            _createdIds.Clear();
            _creationLog.Clear();
        }

        /// <summary>
        /// Returns a snapshot of cache performance counters for diagnostic logging.
        /// </summary>
        /// <returns>Tuple of (hits, misses, created).</returns>
        public static (int hits, int misses, int created) GetStats()
        {
            return (_hits, _misses, _created);
        }

        /// <summary>
        /// Returns a defensive copy of all ElementIds created by this cache.
        /// Used by orphan cleanup to identify API-created SketchPlanes.
        /// </summary>
        public static HashSet<ElementId> GetTrackedIds()
        {
            return new HashSet<ElementId>(_createdIds);
        }

        /// <summary>
        /// Returns the most recent N entries from the creation log for diagnostic display.
        /// </summary>
        public static List<(ElementId Id, DateTime Created, string Normal, string Origin)> GetCreationLog(int maxEntries = 30)
        {
            int skip = Math.Max(0, _creationLog.Count - maxEntries);
            return _creationLog.Skip(skip).ToList();
        }

        // ── Private helpers ───────────────────────────────────────────────────────

        /// <summary>
        /// Builds a <see cref="PlaneKey"/> from a Revit <see cref="Plane"/>.
        /// Normal sign is canonicalized (first non-zero component must be positive)
        /// so that a flipped normal describing the same geometric plane maps to the
        /// same key.
        /// </summary>
        private static PlaneKey MakePlaneKey(Plane plane)
        {
            var n = plane.Normal;

            // Round each component to 6 decimal places
            double nx = Math.Round(n.X, 6);
            double ny = Math.Round(n.Y, 6);
            double nz = Math.Round(n.Z, 6);

            // Canonicalize sign: ensure first non-zero component is positive.
            // This makes (0,0,1) and (0,0,-1) hash to the same key when they
            // represent the same plane (just opposite facing normals).
            double sign = CanonicalSign(nx, ny, nz);
            if (sign < 0)
            {
                nx = -nx;
                ny = -ny;
                nz = -nz;
            }

            // Signed distance: dot(canonicalized_normal, origin).
            // Uses the rounded, canonicalized normal (not the raw one) so that
            // planes with nearly-equal normals that round to the same key also
            // produce the same distance. Without this, floating-point noise in the
            // raw normal could cause near-miss distance values on geometrically
            // identical planes.
            double distance = Math.Round(
                nx * plane.Origin.X + ny * plane.Origin.Y + nz * plane.Origin.Z, 6);

            return new PlaneKey(nx, ny, nz, distance);
        }

        /// <summary>
        /// Returns +1.0 if the first non-zero rounded component is positive, −1.0 if negative.
        /// Returns +1.0 if all components are zero (degenerate normal — let it through).
        /// </summary>
        private static double CanonicalSign(double nx, double ny, double nz)
        {
            if (nx != 0) return nx > 0 ? 1.0 : -1.0;
            if (ny != 0) return ny > 0 ? 1.0 : -1.0;
            if (nz != 0) return nz > 0 ? 1.0 : -1.0;
            return 1.0;
        }

        /// <summary>
        /// Computes the signed distance of the plane from the world origin.
        /// Equivalent to dot(normal, any point on the plane).
        /// </summary>
        private static double SignedDistance(Plane plane)
        {
            return plane.Normal.X * plane.Origin.X
                 + plane.Normal.Y * plane.Origin.Y
                 + plane.Normal.Z * plane.Origin.Z;
        }

        /// <summary>
        /// Returns true if <paramref name="candidate"/> and <paramref name="target"/> represent
        /// the same geometric plane within <see cref="MatchTolerance"/>.
        ///
        /// Two planes are geometrically equivalent when they have:
        ///   - parallel normals (|dot| ≥ 1 − ε), AND
        ///   - equal signed distances from the origin (within ε)
        /// The signed-distance comparison handles the sign flip automatically:
        /// if the normals are antiparallel, the distances have opposite signs, so
        /// the equality check still rejects them correctly.
        /// </summary>
        private static bool PlaneMatches(Plane candidate, Plane target, double targetDistance)
        {
            var cn = candidate.Normal;
            var tn = target.Normal;

            double dot = cn.X * tn.X + cn.Y * tn.Y + cn.Z * tn.Z;

            // Normals must be parallel (same or opposite direction)
            if (Math.Abs(dot) < 1.0 - MatchTolerance)
                return false;

            double candidateDistance = SignedDistance(candidate);

            // For antiparallel normals, distances have opposite signs — not the same plane
            if (dot < 0)
                candidateDistance = -candidateDistance;

            return Math.Abs(candidateDistance - targetDistance) < MatchTolerance;
        }
    }
}
