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
    /// Phase 0 MVP: Dimension Mode
    ///
    /// Workflow:
    ///   1. User clicks a MEP fabrication part in an orthographic 3D view
    ///   2. Tool reads connector CS, classifies fitting, computes anchor + work plane
    ///   3. DC3D wireframe preview shows current plane orientation
    ///   4. User clicks to cycle planes (Model / Connector); Escape accepts
    ///   5. Work plane is committed via transaction, then Aligned Dimension launches via PostCommand
    ///   6. After dimension placed, command re-activates via ExternalEvent
    ///   7. Double-Escape exits the tool entirely
    ///
    /// In 2D views: work plane selection is skipped; Aligned Dimension activates directly.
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
        /// Issue #3 fix: avoids fragile LookupCommandId for re-activation.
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

                // Reject non-graphical contexts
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

                // Reject perspective 3D views (cannot host annotations)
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
                    // ── Element selection loop ───────────────────────────────────
                    RunSelectionLoop(doc, uidoc, uiapp, view3D, previewServer);
                }
                finally
                {
                    // ── Cleanup: hide DC3D preview ───────────────────────────────
                    if (previewServer != null)
                    {
                        previewServer.Hide();
                        uidoc.UpdateAllOpenViews();
                    }

                    // ── Cleanup: restore 3D view lock state ──────────────────────
                    RestoreViewLock(doc, view3D, wasLocked, savedOrientation);
                }
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                // User pressed Escape during PickObject — normal exit path
            }
            catch (Exception ex)
            {
                TaskDialog.Show("FabDims 3D — Error",
                    $"An unexpected error occurred:\n\n{ex.GetType().Name}: {ex.Message}");
            }
        }

        private static void RunSelectionLoop(Document doc, UIDocument uidoc, UIApplication uiapp,
            View3D view3D, PlanePreviewServer previewServer)
        {
            var filter = new FabPartFilter();

            while (true)
            {
                // ── Re-read view direction each iteration (Issue #2) ─────────
                // User may have orbited the view between picks.
                var viewDirection = view3D.ViewDirection;

                // ── Pick a FabricationPart ───────────────────────────────────
                Reference picked;
                try
                {
                    picked = uidoc.Selection.PickObject(
                        ObjectType.Element, filter,
                        "Select a fabrication part (Escape to exit)");
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    // First Escape: exit the tool
                    return;
                }

                if (picked == null) return;
                var element = doc.GetElement(picked.ElementId);
                if (!(element is FabricationPart fabPart)) continue;

                // ── Classify fitting and compute anchor ──────────────────────
                var classification = FittingTypeResolver.Classify(fabPart);
                var connectors = FittingTypeResolver.GetPhysicalConnectors(fabPart);
                if (connectors.Count == 0)
                {
                    TaskDialog.Show("FabDims 3D", "No physical connectors found on this part.");
                    continue;
                }

                var anchorResult = AnchorComputer.Compute(classification, connectors);
                var anchor = anchorResult.Point;

                // ── Compute candidate planes ─────────────────────────────────
                var candidates = PlaneSelector.GetCandidates(
                    connectors[0], anchor, viewDirection);

                if (candidates.Count == 0)
                {
                    TaskDialog.Show("FabDims 3D", "No valid work planes could be computed for this part.");
                    continue;
                }

                // ── Plane cycle (click to cycle, Escape to accept) ───────────
                int planeIndex = 0;
                var selectedPlane = candidates[planeIndex];

                // Show initial preview
                if (previewServer != null)
                {
                    previewServer.SetPlane(selectedPlane.Plane, selectedPlane.Mode);
                    uidoc.UpdateAllOpenViews();
                }

                // Issue #1 fix: set initial SketchPlane BEFORE PickPoint
                // (PickPoint throws InvalidOperationException if no SketchPlane is set on a 3D view)
                ElementId previousSketchPlaneId = ElementId.InvalidElementId;
                bool initialPlaneSet = SetWorkPlaneTracked(
                    doc, view3D, selectedPlane.Plane, ref previousSketchPlaneId);

                if (!initialPlaneSet)
                    continue;

                // If multiple candidates, let user cycle
                if (candidates.Count > 1)
                {
                    planeIndex = RunPlaneCycle(
                        doc, uidoc, view3D, candidates, previewServer,
                        planeIndex, ref previousSketchPlaneId);
                    selectedPlane = candidates[planeIndex];
                }

                // ── Final work plane commit (may already be set from cycle) ──
                // Issue #4: SetWorkPlaneTracked deletes old SketchPlane before creating new
                bool planeSet = SetWorkPlaneTracked(
                    doc, view3D, selectedPlane.Plane, ref previousSketchPlaneId);
                if (!planeSet) continue;

                // ── Hide preview before launching native command ──────────────
                if (previewServer != null)
                {
                    previewServer.Hide();
                    uidoc.UpdateAllOpenViews();
                }

                // ── Subscribe for command repetition ─────────────────────────
                App.PrepareForDimensionCycle(uiapp);

                // ── Launch Aligned Dimension — MUST be last API call ─────────
                LaunchAlignedDimension(uiapp);

                // Return Result.Succeeded — PostCommand fires after Execute() returns.
                // Command re-activation handled by Idling + ExternalEvent in App.cs.
                return;
            }
        }

        /// <summary>
        /// Cycles through plane candidates using PickPoint. Each click advances
        /// to the next plane; Escape accepts the current selection.
        /// Issue #1: SketchPlane is set before each PickPoint call.
        /// Issue #4: previous SketchPlane is deleted before creating a new one.
        /// </summary>
        private static int RunPlaneCycle(Document doc, UIDocument uidoc, View3D view3D,
            List<PlaneResult> candidates, PlanePreviewServer previewServer,
            int currentIndex, ref ElementId previousSketchPlaneId)
        {
            while (true)
            {
                try
                {
                    string label = candidates[currentIndex].Label;
                    uidoc.Selection.PickPoint(
                        ObjectSnapTypes.None,
                        $"Plane: {label} — Click to cycle, Escape to accept");

                    // Click received -> cycle to next plane
                    currentIndex = PlaneSelector.CycleIndex(currentIndex, candidates.Count);
                    var next = candidates[currentIndex];

                    if (previewServer != null)
                    {
                        previewServer.SetPlane(next.Plane, next.Mode);
                        uidoc.UpdateAllOpenViews();
                    }

                    // Update the SketchPlane for the next PickPoint call
                    SetWorkPlaneTracked(doc, view3D, next.Plane, ref previousSketchPlaneId);
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    // Escape = accept current plane
                    return currentIndex;
                }
            }
        }

        /// <summary>
        /// Creates a SketchPlane from the selected Plane, assigns it to the 3D view,
        /// and deletes the previous SketchPlane to prevent orphan accumulation (Issue #4).
        /// Transaction is committed before returning (required before PostCommand/PickPoint).
        /// </summary>
        /// <param name="previousSketchPlaneId">
        /// Tracks the ElementId of the previous SketchPlane. Updated to the new SketchPlane's Id
        /// on success. The previous one is deleted within the same transaction.
        /// </param>
        private static bool SetWorkPlaneTracked(Document doc, View3D view3D, Plane plane,
            ref ElementId previousSketchPlaneId)
        {
            using (var txn = new Transaction(doc, "FabDims: Set work plane"))
            {
                try
                {
                    txn.Start();

                    // Delete the previous SketchPlane to prevent orphan accumulation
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
        /// Posts the native Aligned Dimension command. Must be the absolute last API call in Execute.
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

        private class FabPartFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem) => elem is FabricationPart;
            public bool AllowReference(Reference reference, XYZ position) => false;
        }
    }
}
