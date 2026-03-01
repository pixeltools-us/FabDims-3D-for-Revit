using System;
using System.Reflection;
using System.Windows;
using Autodesk.Revit.UI;
using Pixeltools.Shared.Diagnostics;
using Pixeltools.Shared.Settings;
using Pixeltools.Shared.UI.Dialogs;

namespace FabDims3D.UI
{
    public class AboutDialog : AboutDialogBase
    {
        private readonly UIApplication _uiApp;

        public AboutDialog(UIApplication uiApp)
        {
            _uiApp = uiApp;

            var version = Assembly.GetExecutingAssembly().GetName().Version;

            AppName = "FabDims 3D for Revit";
            Version = $"Version {version.Major}.{version.Minor}.{version.Build}";
            Copyright = "\u00a9 2026 Pixeltools";
            WebsiteUrl = "https://pixeltools.us";
            WebsiteDisplayText = "pixeltools.us";
            ShowLicenseStatus = true;

            try { SettingsFolderPath = new SettingsManager("FabDims3D").BasePath; }
            catch { /* settings path failure non-critical */ }

            try { SetIcon("/FabDims3D;component/Resources/icon32.png"); }
            catch { /* icon failure non-critical */ }

            DiagnosticReportRequested += OnDiagnosticReportRequested;

            SetFreeVersionStatus();
            Initialize();
        }

        private bool OnDiagnosticReportRequested()
        {
            try
            {
                var version = Assembly.GetExecutingAssembly().GetName().Version;
                var report = DiagnosticReport.Generate(new DiagnosticReportOptions
                {
                    AppName = "FabDims3D",
                    AppVersion = $"{version.Major}.{version.Minor}.{version.Build}",
                    RevitVersion = _uiApp?.Application?.VersionName,
                    RevitLanguage = _uiApp?.Application?.Language.ToString(),
                    PluginFolderPath = PluginFolderPath
                });
                Clipboard.SetText(report);
                return true;
            }
            catch (Exception ex)
            {
                if (ErrorLogger.IsInitialized)
                    ErrorLogger.Instance.Log(ex, "AboutDialog.DiagnosticReport");
                return false;
            }
        }
    }
}
