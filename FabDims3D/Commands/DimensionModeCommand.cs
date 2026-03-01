using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Fabrication;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using FabDims3D.Core;
using Pixeltools.Shared.Diagnostics;
using Pixeltools.Shared.Revit;
using Pixeltools.Shared.UI.Dialogs;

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
        // ── Session-level baseline for orphan SketchPlane cleanup (Fix B) ────
        // Captured once on the FIRST invocation of ExecuteFromEvent per dimension
        // cycle and kept across reactivations. This lets the final cleanup identify
        // ALL SPs created during the entire session — including copies made by the
        // native AlignedDimension command and "rollover" actives from prior cycles.
        private static HashSet<ElementId> _sessionBaseline;

        /// <summary>
        /// Runs orphan cleanup using the session baseline and resets the baseline.
        /// Called on full cycle exit — either from the finally block in ExecuteFromEvent
        /// (user escaped the outer loop) or from App when the idle threshold fires
        /// (user escaped the native dimension command without placing dims).
        /// </summary>
        public static void FinalCleanupAndResetBaseline(Document doc, View3D view3D)
        {
            if (_sessionBaseline == null) return;
            try
            {
                CleanupOrphanSketchPlanes(doc, view3D, _sessionBaseline);
            }
            finally
            {
                _sessionBaseline = null;
            }
        }

        public override void Execute()
        {
            // Ctrl+click → open settings/tools menu instead of Dimension Mode
            if (KeyboardHook.IsCtrlDown())
            {
                var menu = new UI.ToolMenuWindow(UiApplication);
                menu.ShowAsOwnedDialog(UiApplication.MainWindowHandle);

                switch (menu.SelectedAction)
                {
                    case UI.ToolMenuAction.ConnectorDiagnostic:
                        ConnectorCSPrototype.RunDiagnostic(UiApplication);
                        break;

                    case UI.ToolMenuAction.SketchPlaneAudit:
                        var auditResult = Core.SketchPlaneAudit.Run(Document, Document.ActiveView);
                        DiagnosticOutputWindow.Show("FabDims 3D — SketchPlane Audit", auditResult);
                        break;

                    case UI.ToolMenuAction.About:
                        var aboutDialog = new UI.AboutDialog(UiApplication);
                        aboutDialog.ShowAsOwnedDialog(UiApplication.MainWindowHandle);
                        break;

                    case UI.ToolMenuAction.Help:
                        try
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                                "https://github.com/pixeltools-us/FabDims-3D-for-Revit")
                                { UseShellExecute = true });
                        }
                        catch { }
                        break;
                }
                return;
            }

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

                // ── FD-05: Pre-selection shortcut ────────────────────────────────
                // If the user had exactly one Dimension element selected before clicking
                // the ribbon button, inherit its work plane and launch immediately —
                // skipping the full plane-cycling workflow.
                //
                // A Dimension has no SketchPlane property. The plane is reconstructed
                // geometrically: normal = view direction (all 3D dims are perpendicular
                // to the view), origin = a point on the dim's Curve (anchors the plane
                // at the correct depth). This matches the plane the dim was originally
                // placed on.
                {
                    var preSelIds = uidoc.Selection.GetElementIds();

                    if (preSelIds.Count == 1)
                    {
                        var preSelElem = doc.GetElement(preSelIds.First());
                        if (preSelElem is Dimension preSelDim)
                        {
                            Plane inheritedPlane = TryGetDimensionPlane(preSelDim, view3D);
                            if (inheritedPlane != null)
                            {
                                // Clear the pre-selection so Aligned Dimension starts clean
                                uidoc.Selection.SetElementIds(new List<ElementId>());

                                // Initialize session baseline if this is the first invocation
                                if (_sessionBaseline == null)
                                {
                                    _sessionBaseline = new HashSet<ElementId>(
                                        new FilteredElementCollector(doc)
                                            .OfClass(typeof(SketchPlane)).ToElementIds());
                                }

                                ElementId dummyId = ElementId.InvalidElementId;
                                if (SetWorkPlaneTracked(doc, view3D, inheritedPlane, ref dummyId))
                                {
                                    App.PrepareForDimensionCycle(uiapp);
                                    LaunchAlignedDimension(uiapp);
                                }
                                return;
                            }
                            // Plane reconstruction failed — fall through to normal workflow
                        }
                        // Not a Dimension — fall through to normal workflow
                    }
                    // 0 or 2+ selected, or no Dimension — fall through to normal workflow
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

                // ── Session-level baseline (Fix B) ──────────────────────────────
                // On the FIRST invocation, snapshot all existing SketchPlanes.
                // On reactivation cycles, keep using the original baseline so that
                // the final cleanup can identify ALL SPs created during the entire
                // session — including Revit's internal copies from view3D.SketchPlane
                // assignment, and "rollover" actives from prior cycles.
                if (_sessionBaseline == null)
                {
                    _sessionBaseline = new HashSet<ElementId>(
                        new FilteredElementCollector(doc).OfClass(typeof(SketchPlane)).ToElementIds());
                }

                // Track whether AcceptAndLaunch was called (mid-cycle) or user
                // escaped the outer loop (full exit). Exceptions also count as full exit.
                bool launchedDimCommand = false;

                try
                {
                    // Returns true if user accepted a plane (AcceptAndLaunch path),
                    // false if user escaped the outer loop (full exit).
                    launchedDimCommand = RunSelectionLoop(
                        doc, uidoc, uiapp, view3D, previewServer);
                }
                finally
                {
                    if (previewServer != null)
                    {
                        previewServer.Hide();
                        uidoc.UpdateAllOpenViews();
                    }

                    RestoreViewLock(doc, view3D, wasLocked, savedOrientation);

                    if (launchedDimCommand)
                    {
                        // Mid-cycle: run partial cleanup against session baseline
                        // to remove plane-cycling orphans. Don't reset the baseline —
                        // more cycles may follow, and the native command hasn't
                        // run yet (PostCommand is deferred).
                        if (_sessionBaseline != null)
                            CleanupOrphanSketchPlanes(doc, view3D, _sessionBaseline);
                    }
                    else
                    {
                        // Full exit (escape or exception): clean up ALL orphans from
                        // the entire session and reset the baseline.
                        FinalCleanupAndResetBaseline(doc, view3D);
                    }
                }
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                // User pressed Escape — normal exit path
            }
            catch (Exception ex)
            {
                if (ErrorLogger.IsInitialized)
                    ErrorLogger.Instance.Log(ex, "DimensionModeCommand.ExecuteFromEvent");
                TaskDialog.Show("FabDims 3D — Error",
                    $"An unexpected error occurred:\n\n{ex.GetType().Name}: {ex.Message}");
            }
        }

        // ── Selection loop: outer (element pick) + inner (plane cycle) ────────────

        /// <returns>
        /// True if AcceptAndLaunch was called (mid-cycle, native command pending),
        /// false if user escaped the outer loop (full exit).
        /// </returns>
        private static bool RunSelectionLoop(Document doc, UIDocument uidoc, UIApplication uiapp,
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
                    return false;
                }

                if (outerPick == null) return false;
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
                        return true;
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

                // FD-03: Ctrl+click state — tracks when user has moved the plane
                // origin to a specific connector via Ctrl+click
                XYZ originalAnchor = anchor;
                XYZ ctrlConnectorOrigin = null; // null = at original computed anchor

                // ── INNER LOOP: cycle / move / inherit / accept ───────────────
                // FD-02: Enable keyboard hook so spacebar triggers accept
                KeyboardHook.IsListening = true;
                KeyboardHook.SpacebarAccepted = false;
                bool accepted = false;
                try
                {
                    while (!accepted)
                    {
                        Reference innerPick;
                        try
                        {
                            string label = candidates[planeIndex].Label;
                            innerPick = uidoc.Selection.PickObject(
                                ObjectType.Element, filter,
                                $"Plane: {label} — Click to cycle, Ctrl+click connector, Alt+click 3rd plane, Space/Esc to accept");
                        }
                        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                        {
                            // FD-02: Escape or Spacebar → accept current plane
                            // (both are valid accept gestures in the inner loop)
                            KeyboardHook.SpacebarAccepted = false;
                            accepted = true;
                            break;
                        }

                        if (innerPick == null) { accepted = true; break; }
                        var innerElement = doc.GetElement(innerPick.ElementId);

                        // Check modifier key states immediately after pick returns
                        bool altHeld = KeyboardHook.IsAltDown();
                        bool ctrlHeld = !altHeld && KeyboardHook.IsCtrlDown(); // Alt overrides Ctrl

                        // ── Dimension picked → inherit + accept ───────────────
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

                                if (!SetWorkPlaneTracked(doc, view3D, inheritedPlane, ref previousSketchPlaneId))
                                    continue; // transaction failed — let user try again
                            }
                            accepted = true;
                            break;
                        }

                        if (!(innerElement is FabricationPart innerFabPart))
                            continue;

                        bool isSameElement = innerPick.ElementId == currentElementId;

                        // ── Alt+click → activate 3rd (atypical) reference plane ──
                        // For olets/branches where BasisZ plane is needed.
                        // First alt-click: places 3rd plane at computed anchor.
                        // Subsequent alt-clicks on same part: cycle connectors (like Ctrl+click).
                        if (altHeld)
                        {
                            List<Connector> targetConnectors;
                            if (!isSameElement)
                            {
                                // Different part — update tracking
                                targetConnectors = FittingTypeResolver.GetPhysicalConnectors(innerFabPart);
                                if (targetConnectors.Count == 0) continue;
                                connectors = targetConnectors;
                                classification = FittingTypeResolver.Classify(innerFabPart);
                                originalAnchor = AnchorComputer.Compute(classification, targetConnectors).Point;
                                currentElementId = innerPick.ElementId;
                                ctrlConnectorOrigin = null;
                            }
                            else
                            {
                                targetConnectors = connectors;
                            }

                            var nearestConn = FindNearestConnector(targetConnectors, innerPick);
                            XYZ altAnchor;

                            if (ctrlConnectorOrigin != null &&
                                IsSameConnectorOrigin(ctrlConnectorOrigin, nearestConn.CoordinateSystem.Origin))
                            {
                                // Same connector alt-click → cycle to next connector (like Ctrl behavior)
                                altAnchor = nearestConn.CoordinateSystem.Origin;
                            }
                            else if (ctrlConnectorOrigin != null)
                            {
                                // Different connector — move there
                                altAnchor = nearestConn.CoordinateSystem.Origin;
                                ctrlConnectorOrigin = altAnchor;
                            }
                            else
                            {
                                // First alt-click — use computed anchor (same position as normal click)
                                altAnchor = originalAnchor;
                                ctrlConnectorOrigin = nearestConn.CoordinateSystem.Origin;
                            }

                            connector = nearestConn;
                            var thirdPlane = PlaneSelector.GetThirdPlane(connector, altAnchor);
                            currentPlane = thirdPlane;
                            // Replace candidates with just the third plane for display
                            candidates = new List<PlaneResult> { thirdPlane };
                            planeIndex = 0;
                            UpdatePreviewAndPlane(previewServer, uidoc, doc, view3D,
                                currentPlane, ref previousSketchPlaneId);
                            continue;
                        }

                        // ── FD-03: Ctrl+click → snap plane to nearest connector ──
                        if (ctrlHeld)
                        {
                            List<Connector> targetConnectors;
                            if (isSameElement)
                            {
                                targetConnectors = connectors;
                            }
                            else
                            {
                                targetConnectors = FittingTypeResolver.GetPhysicalConnectors(innerFabPart);
                                if (targetConnectors.Count == 0)
                                {
                                    TaskDialog.Show("FabDims 3D", "No physical connectors found on this part.");
                                    continue;
                                }
                                // Update element tracking for the new FabPart
                                connectors = targetConnectors;
                                classification = FittingTypeResolver.Classify(innerFabPart);
                                originalAnchor = AnchorComputer.Compute(classification, targetConnectors).Point;
                                currentElementId = innerPick.ElementId;
                            }

                            var nearestConn = FindNearestConnector(targetConnectors, innerPick);
                            XYZ nearestOrigin = nearestConn.CoordinateSystem.Origin;

                            if (ctrlConnectorOrigin != null &&
                                IsSameConnectorOrigin(ctrlConnectorOrigin, nearestOrigin))
                            {
                                // Same connector Ctrl+click → cycle orientation at this connector
                                if (candidates.Count > 1)
                                {
                                    planeIndex = PlaneSelector.CycleIndex(planeIndex, candidates.Count);
                                    currentPlane = candidates[planeIndex];
                                    UpdatePreviewAndPlane(previewServer, uidoc, doc, view3D,
                                        currentPlane, ref previousSketchPlaneId);
                                }
                            }
                            else
                            {
                                // New connector → compute planes at connector origin
                                connector = nearestConn;
                                ctrlConnectorOrigin = nearestOrigin;
                                viewDirection = view3D.ViewDirection;

                                candidates = PlaneSelector.GetCandidates(connector, nearestOrigin, viewDirection);
                                if (candidates.Count == 0)
                                {
                                    TaskDialog.Show("FabDims 3D", "No valid work planes at this connector.");
                                    continue;
                                }

                                planeIndex = 0;
                                currentPlane = candidates[planeIndex];
                                UpdatePreviewAndPlane(previewServer, uidoc, doc, view3D,
                                    currentPlane, ref previousSketchPlaneId);
                            }
                            continue;
                        }

                        // ── Same FabPart, normal click ────────────────────────
                        if (isSameElement)
                        {
                            if (ctrlConnectorOrigin != null)
                            {
                                // FD-03: Normal click after Ctrl+click → reset to original anchor
                                ctrlConnectorOrigin = null;
                                connector = FindNearestConnector(connectors, innerPick);
                                viewDirection = view3D.ViewDirection;

                                candidates = PlaneSelector.GetCandidates(connector, originalAnchor, viewDirection);
                                if (candidates.Count == 0) continue;

                                planeIndex = 0;
                                currentPlane = candidates[planeIndex];
                                UpdatePreviewAndPlane(previewServer, uidoc, doc, view3D,
                                    currentPlane, ref previousSketchPlaneId);
                            }
                            else if (candidates.Count > 1)
                            {
                                // Normal cycle
                                planeIndex = PlaneSelector.CycleIndex(planeIndex, candidates.Count);
                                currentPlane = candidates[planeIndex];
                                UpdatePreviewAndPlane(previewServer, uidoc, doc, view3D,
                                    currentPlane, ref previousSketchPlaneId);
                            }
                            // If only 1 candidate, clicking same part is a no-op
                            continue;
                        }

                        // ── Different FabPart, normal click → move to new fitting ─
                        var newConnectors = FittingTypeResolver.GetPhysicalConnectors(innerFabPart);
                        if (newConnectors.Count == 0)
                        {
                            TaskDialog.Show("FabDims 3D", "No physical connectors found on this part.");
                            continue;
                        }

                        connectors = newConnectors;
                        connector = FindNearestConnector(newConnectors, innerPick);
                        classification = FittingTypeResolver.Classify(innerFabPart);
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
                        originalAnchor = anchor;
                        ctrlConnectorOrigin = null; // Reset Ctrl state on element change

                        UpdatePreviewAndPlane(previewServer, uidoc, doc, view3D,
                            currentPlane, ref previousSketchPlaneId);
                        continue;
                    }
                }
                finally
                {
                    // FD-02: Always disable hook when leaving inner loop
                    KeyboardHook.IsListening = false;
                    KeyboardHook.SpacebarAccepted = false;
                }

                // ── ACCEPT: hide preview, subscribe events, launch dim command ─
                AcceptAndLaunch(uidoc, uiapp, previewServer, ref previousSketchPlaneId);
                return true;
            }

            // Should not be reached, but treat as full exit if it is
            return false;
        }

        /// <summary>
        /// Updates the DC3D preview and commits the work plane in a single helper.
        /// Reduces repetition in the inner loop branching.
        /// </summary>
        private static void UpdatePreviewAndPlane(PlanePreviewServer previewServer,
            UIDocument uidoc, Document doc, View3D view3D,
            PlaneResult planeResult, ref ElementId previousSketchPlaneId)
        {
            if (previewServer != null)
            {
                previewServer.SetPlane(planeResult.Plane, planeResult.Mode);
                uidoc.UpdateAllOpenViews();
            }

            SetWorkPlaneTracked(doc, view3D, planeResult.Plane, ref previousSketchPlaneId);
        }

        /// <summary>
        /// Returns true if two connector origins are within tolerance (0.01 ft ≈ 1/8").
        /// Used by FD-03 Ctrl+click to detect re-clicking the same connector.
        /// </summary>
        private static bool IsSameConnectorOrigin(XYZ a, XYZ b)
        {
            if (a == null || b == null) return false;
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            double dz = a.Z - b.Z;
            return (dx * dx + dy * dy + dz * dz) < 0.0001; // 0.01 ft squared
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
        /// Reconstructs the work plane of an existing Dimension in a 3D view.
        ///
        /// The Dimension class has no SketchPlane property. The plane is derived
        /// geometrically:
        ///   - Normal  = view direction (all dims in a 3D view are perpendicular to it)
        ///   - Origin  = a point on the dimension's Curve (anchors the plane at the
        ///               correct depth in the view)
        ///
        /// Returns null if the dimension has no Curve, or if the Curve is not bound
        /// (e.g. SpotDimension), or if geometry retrieval fails.
        /// </summary>
        private static Plane TryGetDimensionPlane(Dimension dim, View3D view3D)
        {
            try
            {
                var curve = dim.Curve;
                if (curve == null || !curve.IsBound) return null;

                // Use the start point as the plane origin — this anchors the plane
                // at the exact depth the dimension was placed at.
                XYZ origin = curve.GetEndPoint(0);

                // All dimensions in a 3D view are placed on a plane whose normal
                // is the view direction. This is a Revit constraint, not an assumption.
                XYZ normal = view3D.ViewDirection;

                return Plane.CreateByNormalAndOrigin(normal, origin);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Finds or creates a SketchPlane matching the given Plane and assigns it to the 3D view.
        /// Uses SketchPlaneCache to reuse existing planes rather than creating a new element every
        /// call — prevents the orphaned-SketchPlane accumulation that occurs when SketchPlane.Create()
        /// is called unconditionally.
        ///
        /// Fix C (previous active SP cleanup): After assigning the new SP, checks whether the
        /// previous active SP (from the last SetWorkPlaneTracked call) hosts any dimensions.
        /// If it doesn't and wasn't in the session baseline (pre-existing), deletes it immediately.
        /// This prevents the "rollover orphan" that accumulates once per tool invocation when
        /// the old active SP falls into the next cycle's pre-existing bucket.
        /// </summary>
        private static bool SetWorkPlaneTracked(Document doc, View3D view3D, Plane plane,
            ref ElementId previousSketchPlaneId)
        {
            using (var txn = new Transaction(doc, "FabDims: Set work plane"))
            {
                try
                {
                    txn.Start();

                    // Find or create a SketchPlane matching the requested geometry.
                    // SketchPlaneCache searches existing planes before creating a new element.
                    var sketchPlaneId = SketchPlaneCache.GetOrCreate(doc, plane);
                    var sketchPlane = doc.GetElement(sketchPlaneId) as SketchPlane;
                    if (sketchPlane == null)
                        throw new InvalidOperationException(
                            "SketchPlane element was not found after GetOrCreate.");

                    view3D.SketchPlane = sketchPlane;

                    // ── Fix C: Clean up previous active SP immediately ──────────
                    // When we assign a new SP to the view, the old one becomes
                    // orphaned if it doesn't host any dimensions. Deleting it now
                    // (in the same transaction) prevents it from rolling over into
                    // the next cycle's "pre-existing" bucket.
                    TryDeletePreviousSketchPlane(doc, previousSketchPlaneId, sketchPlaneId);

                    previousSketchPlaneId = sketchPlaneId;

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
        /// Attempts to delete a SketchPlane that is no longer active on the view.
        /// Only deletes if:
        ///   - The ID is valid and different from the new active SP
        ///   - The element still exists in the document
        ///   - It was NOT in the session baseline (i.e., it was created during this session)
        ///   - It hosts zero Dimension dependents
        ///
        /// Must be called inside an open Transaction.
        /// Swallows all exceptions — cleanup failure must never block the tool.
        /// </summary>
        private static void TryDeletePreviousSketchPlane(Document doc,
            ElementId previousId, ElementId newActiveId)
        {
            try
            {
                if (previousId == null || previousId == ElementId.InvalidElementId)
                    return;
                if (previousId == newActiveId)
                    return;

                // Don't delete SPs that existed before the tool session started
                if (_sessionBaseline != null && _sessionBaseline.Contains(previousId))
                    return;

                var prevSp = doc.GetElement(previousId) as SketchPlane;
                if (prevSp == null) return;

                // Check if it hosts any dimensions — if so, leave it alone
                var dimFilter = new ElementClassFilter(typeof(Dimension));
                var dependents = prevSp.GetDependentElements(dimFilter);
                if (dependents != null && dependents.Count > 0)
                    return;

                doc.Delete(previousId);
            }
            catch
            {
                // Deletion failure is non-critical — the batch cleanup will catch it later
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
        /// Deletes SketchPlane elements created during the tool session that are not hosting
        /// any dimensions. The view3D.SketchPlane setter creates internal SP copies, and
        /// SketchPlane.Create() also adds elements — both accumulate orphans that bloat the model.
        ///
        /// Strategy: compare the current SP set against the pre-tool snapshot. Any new SPs that
        /// host zero Dimension dependents (and are not the view's active SP) are deleted.
        /// Must snapshot to List before deletion — FilteredElementCollector throws
        /// InvalidOperationException if elements are deleted during iteration.
        /// </summary>
        private static void CleanupOrphanSketchPlanes(Document doc, View3D view3D,
            HashSet<ElementId> snapshotBefore)
        {
            try
            {
                // Snapshot current SPs to a concrete list (required for deletion during iteration)
                var currentIds = new FilteredElementCollector(doc)
                    .OfClass(typeof(SketchPlane))
                    .ToElementIds()
                    .ToList();

                // Find IDs that didn't exist before the tool ran
                var newIds = new List<ElementId>();
                foreach (var id in currentIds)
                {
                    if (!snapshotBefore.Contains(id))
                        newIds.Add(id);
                }

                if (newIds.Count == 0) return;

                // Don't delete the view's current active SketchPlane
                ElementId activeSpId = ElementId.InvalidElementId;
                try { activeSpId = view3D.SketchPlane?.Id ?? ElementId.InvalidElementId; }
                catch { }

                // Find orphans: new SPs hosting zero dimensions
                var dimFilter = new ElementClassFilter(typeof(Dimension));
                var toDelete = new List<ElementId>();

                foreach (var id in newIds)
                {
                    if (id == activeSpId) continue;

                    var sp = doc.GetElement(id) as SketchPlane;
                    if (sp == null) continue;

                    try
                    {
                        var dependents = sp.GetDependentElements(dimFilter);
                        if (dependents == null || dependents.Count == 0)
                            toDelete.Add(id);
                    }
                    catch { }
                }

                if (toDelete.Count == 0) return;

                using (var txn = new Transaction(doc, "FabDims: Clean up work planes"))
                {
                    txn.Start();
                    foreach (var id in toDelete)
                    {
                        try { doc.Delete(id); }
                        catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                    }
                    txn.Commit();
                }
            }
            catch
            {
                // Cleanup must never crash the command
            }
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
