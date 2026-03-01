using System;
using System.Collections.Generic;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Fabrication;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using FabDims3D.Core;
using Pixeltools.Shared.Revit;

namespace FabDims3D.Commands
{
    /// <summary>
    /// Phase 0 MVP: Dimension Mode — ISO Dimension workflow
    ///
    /// Workflow (PickObject-based, camera-independent):
    ///   OUTER LOOP:
    ///     PickObject → FabPart or Dimension
    ///     FabPart: find nearest connector → compute 2 planes from connector CS → show DC3D preview
    ///     Dimension: inherit its work plane → accept immediately
    ///
    ///   INNER LOOP (plane selection):
    ///     PickObject again:
    ///       Same FabPart  → rotate (cycle planes)
    ///       Diff FabPart  → move (recompute for new fitting)
    ///       Dimension     → inherit plane → accept
    ///       Escape        → accept current plane
    ///
    ///   ACCEPT:
    ///     Commit SketchPlane, hide DC3D, subscribe Idling+DocChanged, PostCommand AlignedDimension
    ///
    ///   After user places dims, Escape → Idling detects → ExternalEvent → re-enter OUTER LOOP
    ///   Escape from OUTER LOOP → exit tool
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class DimensionModeCommand : ExternalCommand
    {
        public override void Execute()
        {
            ExecuteFromEvent(UiApplication);
        }

        /// <summary>
        /// Static entry point for running the full Dimension Mode workflow.
        /// Called from Execute() (normal button click) and from ReactivateHandler
        /// (ExternalEvent re-invocation after dimension placement).
        /// </summary>
        public static void ExecuteFromEvent(UIApplication uiapp)
        {
            var uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null) return;
            var doc = uidoc.Document;
            var view = doc.ActiveView;

            try
            {
                // ── View validation ──────────────────────────────────────────────
                if (view == null)
                {
                    TaskDialog.Show("FabDims 3D", "No active view.");
                    return;
                }

                if (view.ViewType == ViewType.Schedule ||
                    view.ViewType == ViewType.ProjectBrowser ||
                    view.ViewType == ViewType.SystemBrowser ||
                    view.ViewType == ViewType.DrawingSheet)
                {
                    TaskDialog.Show("FabDims 3D",
                        "Dimension Mode requires a model view.\n\n" +
                        "Please switch to a floor plan, section, or 3D orthographic view.");
                    return;
                }

                // 2D view passthrough: skip plane selection, launch Aligned Dimension directly
                if (!(view is View3D view3D))
                {
                    LaunchAlignedDimension(uiapp);
                    return;
                }

                if (view3D.IsPerspective)
                {
                    TaskDialog.Show("FabDims 3D",
                        "Dimension Mode requires an orthographic 3D view.\n\n" +
                        "Perspective views cannot host dimensions. Switch to an orthographic view " +
                        "(ViewCube → right-click → Set to Orthographic).");
                    return;
                }

                // ── 3D view orientation lock save/restore ────────────────────────
                bool wasLocked = view3D.IsLocked;
                ViewOrientation3D savedOrientation = null;
                if (wasLocked)
                {
                    try { savedOrientation = view3D.GetSavedOrientation(); }
                    catch { /* GetSavedOrientation can throw if no orientation was ever saved */ }
                }

                var previewServer = App.PreviewServer;

                try
                {
                    RunSelectionLoop(doc, uidoc, uiapp, view3D, previewServer);
                }
                finally
                {
                    if (previewServer != null)
                    {
                        previewServer.Hide();
                        uidoc.UpdateAllOpenViews();
                    }

                    RestoreViewLock(doc, view3D, wasLocked, savedOrientation);
                }
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                // User pressed Escape — normal exit path
            }
            catch (Exception ex)
            {
                TaskDialog.Show("FabDims 3D — Error",
                    $"An unexpected error occurred:\n\n{ex.GetType().Name}: {ex.Message}");
            }
        }

        // ── Selection loop: outer (element pick) + inner (plane cycle) ────────────

        private static void RunSelectionLoop(Document doc, UIDocument uidoc, UIApplication uiapp,
            View3D view3D, PlanePreviewServer previewServer)
        {
            var filter = new FabPartOrDimFilter();
            ElementId previousSketchPlaneId = ElementId.InvalidElementId;

            // ── OUTER LOOP: pick an element to start ──────────────────────────
            while (true)
            {
                Reference outerPick;
                try
                {
                    outerPick = uidoc.Selection.PickObject(
                        ObjectType.Element, filter,
                        "Select a fabrication part or dimension (Escape to exit)");
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    // Escape from outer loop → exit tool entirely
                    return;
                }

                if (outerPick == null) return;
                var outerElement = doc.GetElement(outerPick.ElementId);

                // ── Dimension picked → inherit plane, skip to ACCEPT ──────────
                if (outerElement is Dimension)
                {
                    var inheritedPlane = TryGetViewSketchPlane(view3D);
                    if (inheritedPlane != null)
                    {
                        if (previewServer != null)
                        {
                            previewServer.SetPlane(inheritedPlane, PlaneMode.Dimension);
                            uidoc.UpdateAllOpenViews();
                        }

                        if (!SetWorkPlaneTracked(doc, view3D, inheritedPlane, ref previousSketchPlaneId))
                            continue;

                        AcceptAndLaunch(uidoc, uiapp, previewServer, ref previousSketchPlaneId);
                        return;
                    }
                    // Couldn't read plane — fall through to re-pick
                    continue;
                }

                // ── FabPart picked ────────────────────────────────────────────
                if (!(outerElement is FabricationPart fabPart)) continue;

                var connectors = FittingTypeResolver.GetPhysicalConnectors(fabPart);
                if (connectors.Count == 0)
                {
                    TaskDialog.Show("FabDims 3D", "No physical connectors found on this part.");
                    continue;
                }

                var connector = FindNearestConnector(connectors, outerPick);
                var classification = FittingTypeResolver.Classify(fabPart);
                var anchor = AnchorComputer.Compute(classification, connectors).Point;
                var viewDirection = view3D.ViewDirection;

                var candidates = PlaneSelector.GetCandidates(connector, anchor, viewDirection);
                if (candidates.Count == 0)
                {
                    TaskDialog.Show("FabDims 3D", "No valid work planes could be computed for this part.");
                    continue;
                }

                int planeIndex = 0;
                var currentPlane = candidates[planeIndex];

                // Show preview + set initial SketchPlane
                if (previewServer != null)
                {
                    previewServer.SetPlane(currentPlane.Plane, currentPlane.Mode);
                    uidoc.UpdateAllOpenViews();
                }

                if (!SetWorkPlaneTracked(doc, view3D, currentPlane.Plane, ref previousSketchPlaneId))
                    continue;

                // Track the current element for same-element detection
                ElementId currentElementId = outerPick.ElementId;

                // ── INNER LOOP: cycle / move / inherit / accept ───────────────
                bool accepted = false;
                while (!accepted)
                {
                    Reference innerPick;
                    try
                    {
                        string label = candidates[planeIndex].Label;
                        innerPick = uidoc.Selection.PickObject(
                            ObjectType.Element, filter,
                            $"Plane: {label} — Click same part to cycle, different part to move, Escape to accept");
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                    {
                        // Escape from inner loop → accept current plane
                        accepted = true;
                        break;
                    }

                    if (innerPick == null) { accepted = true; break; }
                    var innerElement = doc.GetElement(innerPick.ElementId);

                    // ── Dimension picked → inherit + accept ───────────────────
                    if (innerElement is Dimension)
                    {
                        var inheritedPlane = TryGetViewSketchPlane(view3D);
                        if (inheritedPlane != null)
                        {
                            if (previewServer != null)
                            {
                                previewServer.SetPlane(inheritedPlane, PlaneMode.Dimension);
                                uidoc.UpdateAllOpenViews();
                            }

                            SetWorkPlaneTracked(doc, view3D, inheritedPlane, ref previousSketchPlaneId);
                        }
                        accepted = true;
                        break;
                    }

                    // ── Same FabPart → rotate (cycle planes) ──────────────────
                    if (innerPick.ElementId == currentElementId)
                    {
                        if (candidates.Count > 1)
                        {
                            planeIndex = PlaneSelector.CycleIndex(planeIndex, candidates.Count);
                            currentPlane = candidates[planeIndex];

                            if (previewServer != null)
                            {
                                previewServer.SetPlane(currentPlane.Plane, currentPlane.Mode);
                                uidoc.UpdateAllOpenViews();
                            }

                            SetWorkPlaneTracked(doc, view3D, currentPlane.Plane, ref previousSketchPlaneId);
                        }
                        // If only 1 candidate, clicking same part is a no-op — stay in inner loop
                        continue;
                    }

                    // ── Different FabPart → move to new fitting ───────────────
                    if (innerElement is FabricationPart newFabPart)
                    {
                        var newConnectors = FittingTypeResolver.GetPhysicalConnectors(newFabPart);
                        if (newConnectors.Count == 0)
                        {
                            TaskDialog.Show("FabDims 3D", "No physical connectors found on this part.");
                            continue;
                        }

                        connector = FindNearestConnector(newConnectors, innerPick);
                        classification = FittingTypeResolver.Classify(newFabPart);
                        anchor = AnchorComputer.Compute(classification, newConnectors).Point;
                        viewDirection = view3D.ViewDirection;

                        candidates = PlaneSelector.GetCandidates(connector, anchor, viewDirection);
                        if (candidates.Count == 0)
                        {
                            TaskDialog.Show("FabDims 3D", "No valid work planes could be computed for this part.");
                            continue;
                        }

                        planeIndex = 0;
                        currentPlane = candidates[planeIndex];
                        currentElementId = innerPick.ElementId;

                        if (previewServer != null)
                        {
                            previewServer.SetPlane(currentPlane.Plane, currentPlane.Mode);
                            uidoc.UpdateAllOpenViews();
                        }

                        SetWorkPlaneTracked(doc, view3D, currentPlane.Plane, ref previousSketchPlaneId);
                        continue;
                    }
                }

                // ── ACCEPT: hide preview, subscribe events, launch dim command ─
                AcceptAndLaunch(uidoc, uiapp, previewServer, ref previousSketchPlaneId);
                return;
            }
        }

        /// <summary>
        /// Hides the DC3D preview, subscribes for dimension cycle detection,
        /// and launches the native Aligned Dimension command. Must be the last
        /// thing called before returning from the selection loop.
        /// </summary>
        private static void AcceptAndLaunch(UIDocument uidoc, UIApplication uiapp,
            PlanePreviewServer previewServer, ref ElementId previousSketchPlaneId)
        {
            if (previewServer != null)
            {
                previewServer.Hide();
                uidoc.UpdateAllOpenViews();
            }

            App.PrepareForDimensionCycle(uiapp);
            LaunchAlignedDimension(uiapp);
        }

        // ── Helpers ───────────────────────────────────────────────────────────────

        /// <summary>
        /// Finds the connector whose origin is closest to the pick point.
        /// Falls back to connectors[0] if GlobalPoint is unavailable.
        /// </summary>
        private static Connector FindNearestConnector(List<Connector> connectors, Reference pick)
        {
            if (connectors.Count == 1) return connectors[0];

            XYZ pickPoint = null;
            try { pickPoint = pick.GlobalPoint; }
            catch { /* GlobalPoint can be null/throw on some pick types */ }

            if (pickPoint == null) return connectors[0];

            Connector nearest = connectors[0];
            double bestDist = double.MaxValue;

            foreach (var c in connectors)
            {
                try
                {
                    var origin = c.CoordinateSystem.Origin;
                    double dx = origin.X - pickPoint.X;
                    double dy = origin.Y - pickPoint.Y;
                    double dz = origin.Z - pickPoint.Z;
                    double dist = dx * dx + dy * dy + dz * dz; // squared distance — no sqrt needed
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        nearest = c;
                    }
                }
                catch { /* skip connectors with invalid CS */ }
            }

            return nearest;
        }

        /// <summary>
        /// Tries to read the current SketchPlane from the 3D view and return its Plane.
        /// Returns null if no SketchPlane is set or if reading fails.
        /// </summary>
        private static Plane TryGetViewSketchPlane(View3D view3D)
        {
            try
            {
                var sp = view3D.SketchPlane;
                if (sp != null)
                    return sp.GetPlane();
            }
            catch { /* SketchPlane may not be set */ }
            return null;
        }

        /// <summary>
        /// Creates a SketchPlane from the selected Plane, assigns it to the 3D view,
        /// and deletes the previous SketchPlane to prevent orphan accumulation.
        /// Transaction is committed before returning.
        /// </summary>
        private static bool SetWorkPlaneTracked(Document doc, View3D view3D, Plane plane,
            ref ElementId previousSketchPlaneId)
        {
            using (var txn = new Transaction(doc, "FabDims: Set work plane"))
            {
                try
                {
                    txn.Start();

                    if (previousSketchPlaneId != ElementId.InvalidElementId)
                    {
                        try { doc.Delete(previousSketchPlaneId); }
                        catch { /* previous plane may have been deleted externally */ }
                    }

                    var sketchPlane = SketchPlane.Create(doc, plane);
                    view3D.SketchPlane = sketchPlane;
                    previousSketchPlaneId = sketchPlane.Id;
                    txn.Commit();
                    return true;
                }
                catch (Exception ex)
                {
                    if (txn.GetStatus() == TransactionStatus.Started)
                        txn.RollBack();

                    previousSketchPlaneId = ElementId.InvalidElementId;
                    TaskDialog.Show("FabDims 3D",
                        $"Failed to set work plane:\n\n{ex.GetType().Name}: {ex.Message}");
                    return false;
                }
            }
        }

        /// <summary>
        /// Posts the native Aligned Dimension command. Must be the absolute last API call.
        /// </summary>
        private static void LaunchAlignedDimension(UIApplication uiapp)
        {
            var cmdId = RevitCommandId.LookupPostableCommandId(PostableCommand.AlignedDimension);
            if (uiapp.CanPostCommand(cmdId))
                uiapp.PostCommand(cmdId);
        }

        /// <summary>
        /// Restores 3D view lock state to what it was before the command ran.
        /// </summary>
        private static void RestoreViewLock(Document doc, View3D view3D, bool wasLocked,
            ViewOrientation3D savedOrientation)
        {
            try
            {
                if (wasLocked && !view3D.IsLocked)
                {
                    using (var txn = new Transaction(doc, "FabDims: Restore view lock"))
                    {
                        txn.Start();
                        if (savedOrientation != null)
                            view3D.SetOrientation(savedOrientation);
                        view3D.SaveOrientationAndLock();
                        txn.Commit();
                    }
                }
                else if (!wasLocked && view3D.IsLocked)
                {
                    using (var txn = new Transaction(doc, "FabDims: Restore view unlock"))
                    {
                        txn.Start();
                        view3D.Unlock();
                        txn.Commit();
                    }
                }
            }
            catch
            {
                // View lock restore failure is non-critical
            }
        }

        // ── Selection filter ─────────────────────────────────────────────────────

        /// <summary>
        /// Allows selection of FabricationPart and Dimension elements.
        /// </summary>
        private class FabPartOrDimFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem) =>
                elem is FabricationPart || elem is Dimension;
            public bool AllowReference(Reference reference, XYZ position) => false;
        }
    }
}
