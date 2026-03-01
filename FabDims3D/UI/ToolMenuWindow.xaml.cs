using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using Autodesk.Revit.UI;

namespace FabDims3D.UI
{
    /// <summary>
    /// Settings and tools menu for FabDims 3D.
    /// Opened via Ctrl+click on the Dimension Mode ribbon button.
    /// </summary>
    public partial class ToolMenuWindow : Window
    {
        private readonly UIApplication _uiApp;

        /// <summary>
        /// The action selected by the user. None if the window was closed without selection.
        /// </summary>
        public ToolMenuAction SelectedAction { get; private set; } = ToolMenuAction.None;

        public ToolMenuWindow(UIApplication uiApp)
        {
            InitializeComponent();
            _uiApp = uiApp;

            var version = Assembly.GetExecutingAssembly().GetName().Version;
            VersionText.Text = $"Version {version.Major}.{version.Minor}.{version.Build}";
        }

        private void ConnectorDiagnostic_Click(object sender, RoutedEventArgs e)
        {
            SelectedAction = ToolMenuAction.ConnectorDiagnostic;
            Close();
        }

        private void SketchPlaneAudit_Click(object sender, RoutedEventArgs e)
        {
            SelectedAction = ToolMenuAction.SketchPlaneAudit;
            Close();
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            SelectedAction = ToolMenuAction.About;
            Close();
        }

        private void Help_Click(object sender, RoutedEventArgs e)
        {
            SelectedAction = ToolMenuAction.Help;
            Close();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }

    /// <summary>
    /// Actions available from the tool menu.
    /// </summary>
    public enum ToolMenuAction
    {
        None,
        ConnectorDiagnostic,
        SketchPlaneAudit,
        About,
        Help
    }
}
