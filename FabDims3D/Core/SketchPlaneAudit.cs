using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;

namespace FabDims3D.Core
{
    /// <summary>
    /// Standalone SketchPlane/ReferencePlane document audit utility.
    /// Reports totals, orphan counts, active view SP, hosted dimension counts,
    /// and SketchPlaneCache stats.
    /// </summary>
    public static class SketchPlaneAudit
    {
        /// <summary>
        /// Runs a full SketchPlane audit on the document and returns a formatted report string.
        /// </summary>
        public static string Run(Document doc, View view)
        {
            var sb = new StringBuilder();

            try
            {
                sb.AppendLine("SKETCHPLANE / REFERENCEPLANE AUDIT");
                sb.AppendLine("══════════════════════════════════");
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
                    return sb.ToString();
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
                    viewDimCount = new FilteredElementCollector(doc, view.Id)
                        .OfClass(typeof(Dimension))
                        .GetElementCount();
                }
                catch { }
                try
                {
                    docDimCount = new FilteredElementCollector(doc)
                        .OfClass(typeof(Dimension))
                        .GetElementCount();
                }
                catch { }

                // ── 4. Active view's current SketchPlane ─────────────────────────
                string activeViewSPInfo = "none";
                try
                {
                    var sp = view.SketchPlane;
                    if (sp != null)
                        activeViewSPInfo = $"{sp.Id.Value}  \"{sp.Name}\"";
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

                foreach (var sp in allSketchPlanes)
                {
                    try
                    {
                        var dependents = sp.GetDependentElements(dependencyFilter);
                        if (dependents == null || dependents.Count == 0)
                            orphanCount++;
                        else
                            hostedCount++;
                    }
                    catch { }
                }

                sb.AppendLine("DEPENDENCY SUMMARY");
                sb.AppendLine("──────────────────");
                sb.AppendLine($"SketchPlanes hosting dimensions : {hostedCount}");
                sb.AppendLine($"Orphan SketchPlanes (0 dims)    : {orphanCount}");
                sb.AppendLine();

                // ── 6. SketchPlaneCache stats ────────────────────────────────────
                var (hits, misses, created) = SketchPlaneCache.GetStats();
                sb.AppendLine("SKETCHPLANECACHE");
                sb.AppendLine("────────────────");
                sb.AppendLine($"Hits    : {hits}");
                sb.AppendLine($"Misses  : {misses}");
                sb.AppendLine($"Created : {created}");
                sb.AppendLine($"Tracked : {SketchPlaneCache.GetTrackedIds().Count}");
                sb.AppendLine();

                // ── 7. Recent SketchPlane creation history ─────────────────────────
                var creationLog = SketchPlaneCache.GetCreationLog(30);
                sb.AppendLine("RECENT SKETCHPLANE CREATIONS");
                sb.AppendLine("────────────────────────────");
                if (creationLog.Count == 0)
                {
                    sb.AppendLine("(none this session)");
                }
                else
                {
                    sb.AppendLine($"{"#",-4} {"ElementId",-12} {"Time",-12} {"Normal",-28} {"Origin"}");
                    sb.AppendLine(new string('─', 90));
                    int idx = 1;
                    foreach (var entry in creationLog)
                    {
                        string name = "(unknown)";
                        try
                        {
                            var elem = doc.GetElement(entry.Id) as SketchPlane;
                            if (elem != null) name = $"\"{elem.Name}\"";
                        }
                        catch { }

                        sb.AppendLine($"{idx,-4} {entry.Id.Value,-12} {entry.Created:HH:mm:ss}   {entry.Normal,-28} {entry.Origin}");
                        sb.AppendLine($"     Name: {name}");
                        idx++;
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"[Audit error: {ex.GetType().Name}: {ex.Message}]");
            }

            return sb.ToString();
        }
    }
}
