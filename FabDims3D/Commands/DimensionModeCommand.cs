using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Pixeltools.Shared.Revit;

namespace FabDims3D.Commands
{
    /// <summary>
    /// Phase 0 MVP: Dimension Mode
    ///
    /// Workflow:
    ///   1. User clicks a MEP fabrication part in an orthographic 3D view
    ///   2. Tool reads the nearest connector's coordinate system and sets the active work plane
    ///   3. A plane preview symbol shows current orientation (Model / Connector / Dimension)
    ///   4. User clicks to toggle/rotate between plane orientations, or clicks existing dim to inherit
    ///   5. Escape accepts — Revit's native Aligned Dimension command activates
    ///   6. After dimension placed, mode re-activates (repeats)
    ///   7. Second Escape exits the tool entirely
    ///
    /// In 2D views: work plane selection is skipped; Aligned Dimension activates directly.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class DimensionModeCommand : ExternalCommand
    {
        public override void Execute()
        {
            // TODO: Implement Phase 0 MVP
            // Phase 0 prototype first: validate Connector.CoordinateSystem.BasisZ reliability
            // See PRD-MASTER.md §"Connector CS Reliability — Prototype Required" for 7 test cases

            TaskDialog.Show("FabDims 3D",
                "FabDims 3D — Dimension Mode\n\n" +
                "Not yet implemented.\n\n" +
                "Phase 0 prototype: validate connector CS alignment on test spool before full build.");
        }
    }
}
