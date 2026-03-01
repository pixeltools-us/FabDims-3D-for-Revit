using System;
using Autodesk.Revit.Attributes;
using Pixeltools.Shared.Diagnostics;
using Pixeltools.Shared.Revit;

namespace FabDims3D.Commands
{
    [Transaction(TransactionMode.ReadOnly)]
    public class AboutCommand : ExternalCommand
    {
        public override void Execute()
        {
            try
            {
                var dialog = new UI.AboutDialog(UiApplication);
                dialog.ShowAsOwnedDialog(UiApplication.MainWindowHandle);
            }
            catch (Exception ex)
            {
                if (ErrorLogger.IsInitialized)
                    ErrorLogger.Instance.Log(ex, "AboutCommand.Execute");
            }
        }
    }
}
