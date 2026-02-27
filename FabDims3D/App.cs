using Autodesk.Revit.UI;
using Pixeltools.Shared.Revit;

namespace FabDims3D
{
    /// <summary>
    /// FabDims 3D - Revit Add-in
    /// Registers the Dimension Mode button on the Add-Ins ribbon tab.
    /// </summary>
    public class App : ExternalApplication
    {
        public override void OnStartup()
        {
            RibbonPanel panel = Application.CreatePanel("FabDims 3D");

            panel.AddPushButton<Commands.DimensionModeCommand>("Dimension\nMode")
                .SetImage("/FabDims3D;component/Resources/icon16.png")
                .SetLargeImage("/FabDims3D;component/Resources/icon32.png")
                .SetToolTip("Set work plane from fabrication connector and activate Aligned Dimension")
                .SetLongDescription("Automatically sets the active work plane aligned to the nearest fabrication part connector, then activates Revit's native Aligned Dimension command. Repeats until cancelled.");
        }
    }
}
