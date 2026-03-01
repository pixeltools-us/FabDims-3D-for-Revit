using System;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using FabDims3D.Core;
using Pixeltools.Shared.Diagnostics;
using Pixeltools.Shared.Revit;
using Pixeltools.Shared.Settings;

namespace FabDims3D
{
    /// <summary>
    /// FabDims 3D - Revit Add-in
    /// Registers ribbon, DC3D server, ExternalEvent for command re-activation,
    /// and Idling/DocumentChanged handlers for dimension cycle detection.
    /// </summary>
    public class App : ExternalApplication
    {
        /// <summary>DC3D server for plane preview overlay. Registered in ApplicationInitialized.</summary>
        public static PlanePreviewServer PreviewServer { get; private set; }

        private static ExternalEvent _reactivateEvent;
        private static UIApplication _cachedUiApp;
        private static SettingsManager _settingsManager;
        private static Autodesk.Revit.ApplicationServices.ControlledApplication _controlledApp;

        // ── Dimension cycle state ────────────────────────────────────────────────
        private static bool _dimensionCycleActive;
        private static int _idleCyclesWithNoDimension;
        private static bool _dimensionPlacedThisCycle;
        private static bool _anyDimensionPlaced;
        private static bool _reactivateInProgress;
        private const int EscapeIdleThreshold = 12;
        /// <summary>
        /// Number of idle cycles after which we stop calling SetRaiseWithoutDelay.
        /// Issue #5 fix: prevents 100% CPU by only polling aggressively for a short burst.
        /// </summary>
        private const int FastPollCycleLimit = 14;
        /// <summary>
        /// Minimum elapsed time (ms) after PrepareForDimensionCycle before a re-activation
        /// is allowed. Prevents false re-activation from rapid double-escape where the
        /// AlignedDimension command is cancelled immediately.
        /// </summary>
        private const int MinCycleDurationMs = 400;
        private static DateTime _cycleStartTime;

        public override void OnStartup()
        {
            // ── ErrorLogger (must be first — other components may log) ────────
            try
            {
                var version = Assembly.GetExecutingAssembly().GetName().Version;
                ErrorLogger.Initialize("FabDims3D", $"{version.Major}.{version.Minor}.{version.Build}");
            }
            catch { /* ErrorLogger failure must not block startup */ }

            // ── Settings ─────────────────────────────────────────────────────
            try
            {
                _settingsManager = new SettingsManager("FabDims3D");
            }
            catch { /* Settings failure must not block startup */ }

            // ── Ribbon ───────────────────────────────────────────────────────
            RibbonPanel panel = Application.CreatePanel("FabDims 3D");

            var dimBtn = panel.AddPushButton<Commands.DimensionModeCommand>("Dimension\nMode");
            if (dimBtn != null)
            {
                try
                {
                    dimBtn
                        .SetImage("pack://application:,,,/FabDims3D;component/Resources/icon16.png")
                        .SetLargeImage("pack://application:,,,/FabDims3D;component/Resources/icon32.png");
                }
                catch { /* icon load failure must not block startup */ }
                dimBtn
                    .SetToolTip("Set work plane from fabrication connector and activate Aligned Dimension (Ctrl+click for settings)")
                    .SetLongDescription("Automatically sets the active work plane aligned to the nearest fabrication part connector, then activates Revit's native Aligned Dimension command. Repeats until cancelled.\n\nCtrl+click opens the settings and tools menu.");
                try
                {
                    dimBtn.SetContextualHelp(new ContextualHelp(
                        ContextualHelpType.Url,
                        "https://github.com/pixeltools-us/FabDims-3D-for-Revit"));
                }
                catch { /* ContextualHelp failure non-critical */ }
            }

            // ── DC3D server: register in ApplicationInitialized (not here — service may not be ready) ──
            PreviewServer = new PlanePreviewServer();
            _controlledApp = Application.ControlledApplication;
            _controlledApp.ApplicationInitialized += OnApplicationInitialized;
            _controlledApp.DocumentClosed += OnDocumentClosed;

            // ── ExternalEvent for command re-activation ──────────────────────
            _reactivateEvent = ExternalEvent.Create(new ReactivateHandler());

            // ── Keyboard hook for spacebar-accept and Ctrl+click (FD-02/FD-03) ──
            try { KeyboardHook.Install(); }
            catch { /* Hook install failure must not block startup */ }
        }

        public override void OnShutdown()
        {
            try { KeyboardHook.Uninstall(); } catch { }
            try { PreviewServer?.Unregister(); } catch { }
            try
            {
                if (_controlledApp != null)
                    _controlledApp.DocumentClosed -= OnDocumentClosed;
            }
            catch { }
        }

        // ── ApplicationInitialized: register DC3D server ─────────────────────────

        private void OnApplicationInitialized(object sender, Autodesk.Revit.DB.Events.ApplicationInitializedEventArgs e)
        {
            PreviewServer?.Register();
            // Unsubscribe — only need this once
            _controlledApp.ApplicationInitialized -= OnApplicationInitialized;
        }

        // ── Document closed: clear SketchPlane cache ─────────────────────────────

        /// <summary>
        /// Clears the SketchPlaneCache when a document closes so that ElementIds from
        /// the closed document do not pollute cache lookups in subsequently opened documents.
        /// </summary>
        private static void OnDocumentClosed(object sender, Autodesk.Revit.DB.Events.DocumentClosedEventArgs e)
        {
            Core.SketchPlaneCache.Clear();
        }

        // ── Dimension cycle management (called by DimensionModeCommand) ──────────

        /// <summary>
        /// Subscribes to Idling and DocumentChanged BEFORE PostCommand.
        /// Called by DimensionModeCommand just before launching AlignedDimension.
        /// </summary>
        public static void PrepareForDimensionCycle(UIApplication uiapp)
        {
            // Guard against double-subscribe if called without an intervening DeactivateCycle
            // (e.g., FD-05 pre-selection → ReactivateHandler → ExecuteFromEvent → FD-05 again)
            if (_dimensionCycleActive) DeactivateCycle();

            _cachedUiApp = uiapp;
            _dimensionCycleActive = true;
            _idleCyclesWithNoDimension = 0;
            _dimensionPlacedThisCycle = false;
            _anyDimensionPlaced = false;
            _reactivateInProgress = false; // Reset in case stuck from a previous failed Raise()
            _cycleStartTime = DateTime.UtcNow;

            uiapp.Idling += OnIdling;
            uiapp.Application.DocumentChanged += OnDocumentChanged;
        }

        /// <summary>
        /// Idling handler: polls for dimension cycle completion.
        /// - If dimension was placed + idle cycle → re-activate command via ExternalEvent
        /// - If no dimension after N idle cycles → user double-escaped → full deactivation
        /// PROHIBITED: PostCommand from Idling handler (R2016 SP2+) — use ExternalEvent.Raise()
        /// </summary>
        private static void OnIdling(object sender, IdlingEventArgs e)
        {
            if (!_dimensionCycleActive) return;

            try
            {
                // Issue #5 fix: only poll aggressively for the first few cycles after
                // a dimension is placed (to catch re-activation quickly). After that,
                // let Revit use its default idle frequency to avoid 100% CPU.
                if (_idleCyclesWithNoDimension < FastPollCycleLimit)
                    e.SetRaiseWithoutDelay();

                if (_dimensionPlacedThisCycle)
                {
                    // Guard: if the cycle was very short (< MinCycleDurationMs), the
                    // DocumentChanged event is likely from Revit's internal processing
                    // during a rapid double-escape, not from a user-placed dimension.
                    // Reset the flag and let the idle counter handle deactivation.
                    double elapsedMs = (DateTime.UtcNow - _cycleStartTime).TotalMilliseconds;
                    if (elapsedMs < MinCycleDurationMs)
                    {
                        _dimensionPlacedThisCycle = false;
                        // Fall through to idle counter
                    }
                    else
                    {
                        // Dimension was placed — re-activate the command
                        _dimensionPlacedThisCycle = false;
                        _idleCyclesWithNoDimension = 0;
                        _anyDimensionPlaced = true;

                        DeactivateCycle();
                        _reactivateInProgress = true;
                        _reactivateEvent?.Raise();
                        return;
                    }
                }

                if (!_reactivateInProgress)
                    _idleCyclesWithNoDimension++;

                if (_idleCyclesWithNoDimension >= EscapeIdleThreshold)
                {
                    // User likely pressed Escape to exit the native dimension command
                    DeactivateCycle();
                    // Do NOT raise reactivate event — user wants to fully exit

                    // Run final orphan cleanup for SPs created during the session,
                    // including any created by the native AlignedDimension command
                    // (which runs AFTER our cleanup in ExecuteFromEvent's finally block).
                    RunFinalSketchPlaneCleanup();
                }
            }
            catch (Exception ex)
            {
                // Idling handler must never crash Revit
                if (ErrorLogger.IsInitialized)
                    ErrorLogger.Instance.Log(ex, "App.OnIdling");
                DeactivateCycle();
                RunFinalSketchPlaneCleanup();
            }
        }

        /// <summary>
        /// DocumentChanged handler: detects dimension placement.
        /// Read-only — no transactions allowed in this handler.
        /// </summary>
        private static void OnDocumentChanged(object sender, DocumentChangedEventArgs e)
        {
            if (!_dimensionCycleActive) return;

            try
            {
                var addedIds = e.GetAddedElementIds();
                if (addedIds == null || addedIds.Count == 0) return;

                var doc = e.GetDocument();
                foreach (var id in addedIds)
                {
                    var elem = doc.GetElement(id);
                    if (elem is Dimension)
                    {
                        _dimensionPlacedThisCycle = true;
                        _idleCyclesWithNoDimension = 0;
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                // DocumentChanged handler must never crash Revit
                if (ErrorLogger.IsInitialized)
                    ErrorLogger.Instance.Log(ex, "App.OnDocumentChanged");
            }
        }

        /// <summary>
        /// Unsubscribes all event handlers. Must be called on all exit paths.
        /// </summary>
        private static void DeactivateCycle()
        {
            _dimensionCycleActive = false;
            if (_cachedUiApp != null)
            {
                try { _cachedUiApp.Idling -= OnIdling; } catch { }
                try { _cachedUiApp.Application.DocumentChanged -= OnDocumentChanged; } catch { }
            }
        }

        /// <summary>
        /// Runs final orphan SketchPlane cleanup using the session-level baseline.
        /// Called from the Idling handler when the dimension cycle fully ends
        /// (user escaped the native command) — this catches SPs created by the
        /// native AlignedDimension command that run AFTER ExecuteFromEvent's cleanup.
        /// </summary>
        private static void RunFinalSketchPlaneCleanup()
        {
            try
            {
                if (_cachedUiApp == null) return;

                var uidoc = _cachedUiApp.ActiveUIDocument;
                if (uidoc == null) return;

                var doc = uidoc.Document;
                var view = doc.ActiveView as View3D;
                if (view == null) return;

                Commands.DimensionModeCommand.FinalCleanupAndResetBaseline(doc, view);
            }
            catch
            {
                // Cleanup must never crash the idle handler
            }
        }

        // ── ExternalEvent handler for re-activation ──────────────────────────────

        private class ReactivateHandler : IExternalEventHandler
        {
            public string GetName() => "FabDims3D Reactivate";

            public void Execute(UIApplication app)
            {
                _reactivateInProgress = false;
                try
                {
                    // Issue #3 fix: directly execute the Dimension Mode workflow instead of
                    // using LookupCommandId with a fragile internal name that varies across
                    // Revit versions. ExternalEvent context is safe for full API calls.
                    Commands.DimensionModeCommand.ExecuteFromEvent(app);
                }
                catch (Exception ex)
                {
                    // Re-activation failure is non-critical — user can click the button again
                    if (ErrorLogger.IsInitialized)
                        ErrorLogger.Instance.Log(ex, "ReactivateHandler.Execute");
                }
            }
        }
    }
}
