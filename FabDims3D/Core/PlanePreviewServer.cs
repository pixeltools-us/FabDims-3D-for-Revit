using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Autodesk.Revit.DB.ExternalService;

namespace FabDims3D.Core
{
    /// <summary>
    /// DirectContext3D server for rendering a wireframe plane quad overlay in the 3D view.
    /// Pull-based: Revit calls RenderScene() on every view redraw.
    /// Geometry update pattern: command sets plane data + dirty flag → UpdateAllOpenViews() →
    /// Revit calls RenderScene() → server rebuilds vertex/index buffers from current state.
    ///
    /// CRITICAL: With PositionColored vertices, NEVER call effect.SetColor() / effect.SetDiffuseColor() —
    /// it overrides vertex colors producing all-black geometry. Leave EffectInstance at defaults.
    /// </summary>
    public class PlanePreviewServer : IDirectContext3DServer
    {
        private static readonly Guid ServerId = new Guid("A3B7C8D9-1234-5678-9ABC-DEF012345678");

        // Current plane state (set by command, read by RenderScene)
        private Plane _plane;
        private double _size = 2.0; // half-size in feet
        private bool _visible;
        private PlaneMode _mode;

        // Color per mode
        private static readonly ColorWithTransparency ColorModel = MakeColor(0, 120, 215);       // Blue
        private static readonly ColorWithTransparency ColorConnector = MakeColor(0, 180, 80);     // Green
        private static readonly ColorWithTransparency ColorDimension = MakeColor(200, 120, 0);    // Orange

        /// <summary>
        /// Sets the plane to display and marks buffers dirty.
        /// Call UpdateAllOpenViews() after this to trigger a redraw.
        /// </summary>
        public void SetPlane(Plane plane, PlaneMode mode, double halfSize = 2.0)
        {
            _plane = plane;
            _mode = mode;
            _size = halfSize;
            _visible = true;
        }

        /// <summary>
        /// Hides the overlay. Call UpdateAllOpenViews() after this.
        /// </summary>
        public void Hide()
        {
            _visible = false;
        }

        // ── IDirectContext3DServer implementation ─────────────────────────────────

        public Guid GetServerId() => ServerId;
        public string GetVendorId() => "Pixeltools";
        public string GetName() => "FabDims3D Plane Preview";
        public string GetDescription() => "Wireframe plane preview for work plane selection";
        public ExternalServiceId GetServiceId() => ExternalServices.BuiltInExternalServices.DirectContext3DService;

        public string GetApplicationId() => string.Empty;
        public string GetSourceId() => string.Empty;
        public bool UsesHandles() => false;
        public bool UseInTransparentPass(View dBView) => true;

        public Outline GetBoundingBox(View dBView)
        {
            // Issue #8 fix: return minimal outline when invisible to avoid wasting culling.
            // Previous 2000x2000x2000 ft box caused Revit to consider this server for all views.
            if (_plane == null || !_visible)
                return new Outline(XYZ.Zero, new XYZ(0.001, 0.001, 0.001));

            var o = _plane.Origin;
            double s = _size + 1;
            return new Outline(
                new XYZ(o.X - s, o.Y - s, o.Z - s),
                new XYZ(o.X + s, o.Y + s, o.Z + s));
        }

        public bool CanExecute(View dBView)
        {
            // DC3D doesn't render in Realistic display style (confirmed Revit 2021+ bug)
            if (dBView.DisplayStyle == DisplayStyle.Realistic)
                return false;

            // Only render in 3D views
            if (!(dBView is View3D v3d))
                return false;

            // Don't render in perspective views (can't host annotations anyway)
            if (v3d.IsPerspective)
                return false;

            return _visible;
        }

        public void RenderScene(View dBView, DisplayStyle displayStyle)
        {
            if (_plane == null || !_visible)
                return;

            try
            {
                DrawWireframePlane(dBView);
            }
            catch
            {
                // Never crash Revit's render thread
            }
        }

        private void DrawWireframePlane(View dBView)
        {
            var origin = _plane.Origin;
            var xAxis = _plane.XVec;
            var yAxis = _plane.YVec;

            // Four corners of the plane quad
            var c0 = origin + xAxis * (-_size) + yAxis * (-_size);
            var c1 = origin + xAxis * _size + yAxis * (-_size);
            var c2 = origin + xAxis * _size + yAxis * _size;
            var c3 = origin + xAxis * (-_size) + yAxis * _size;

            // Also draw cross-hairs through center for orientation clarity
            var xNeg = origin + xAxis * (-_size);
            var xPos = origin + xAxis * _size;
            var yNeg = origin + yAxis * (-_size);
            var yPos = origin + yAxis * _size;

            // Pick color based on mode
            var color = _mode switch
            {
                PlaneMode.Connector => ColorConnector,
                PlaneMode.Dimension => ColorDimension,
                _ => ColorModel,
            };

            // Vertices: 4 corners + 4 crosshair endpoints = 8 vertices
            // But corner vertices are reused for crosshairs:
            // c0=corner0, c1=corner1, c2=corner2, c3=corner3
            // xNeg=midLeft, xPos=midRight, yNeg=midBottom, yPos=midTop
            int vertexCount = 8;
            int indexCount = 12; // 4 border lines + 2 crosshair lines = 6 lines × 2 indices

            var vb = new VertexBuffer(vertexCount * VertexPositionColored.GetSizeInFloats());
            var ib = new IndexBuffer(indexCount);

            vb.Map(vertexCount * VertexPositionColored.GetSizeInFloats());
            var vStream = vb.GetVertexStreamPositionColored();
            vStream.AddVertex(new VertexPositionColored(c0, color));  // 0
            vStream.AddVertex(new VertexPositionColored(c1, color));  // 1
            vStream.AddVertex(new VertexPositionColored(c2, color));  // 2
            vStream.AddVertex(new VertexPositionColored(c3, color));  // 3
            vStream.AddVertex(new VertexPositionColored(xNeg, color)); // 4
            vStream.AddVertex(new VertexPositionColored(xPos, color)); // 5
            vStream.AddVertex(new VertexPositionColored(yNeg, color)); // 6
            vStream.AddVertex(new VertexPositionColored(yPos, color)); // 7
            vb.Unmap();

            ib.Map(indexCount);
            var iStream = ib.GetIndexStreamLine();
            // Border: c0→c1, c1→c2, c2→c3, c3→c0
            iStream.AddLine(new IndexLine(0, 1));
            iStream.AddLine(new IndexLine(1, 2));
            iStream.AddLine(new IndexLine(2, 3));
            iStream.AddLine(new IndexLine(3, 0));
            // Crosshairs: xNeg→xPos, yNeg→yPos
            iStream.AddLine(new IndexLine(4, 5));
            iStream.AddLine(new IndexLine(6, 7));
            ib.Unmap();

            var formatBits = VertexFormatBits.PositionColored;
            var vertexFormat = new VertexFormat(formatBits);
            var effect = new EffectInstance(formatBits);
            // CRITICAL: Do NOT call effect.SetColor() with PositionColored — produces black geometry.
            // Leave EffectInstance at defaults. Vertex colors handle it.

            int lineCount = indexCount / 2; // 6 lines
            DrawContext.FlushBuffer(vb, vertexCount, ib, indexCount, vertexFormat, effect,
                PrimitiveType.LineList, 0, lineCount);
        }

        // ── Registration helpers ─────────────────────────────────────────────────

        /// <summary>
        /// Registers this server with Revit's DirectContext3D service.
        /// Call from ApplicationInitialized handler (not OnStartup — service may not be ready).
        /// Must call BOTH AddServer AND SetActiveServers.
        /// </summary>
        public void Register()
        {
            var service = ExternalServiceRegistry.GetService(
                ExternalServices.BuiltInExternalServices.DirectContext3DService) as MultiServerService;
            if (service == null) return;

            service.AddServer(this);
            var active = new List<Guid>(service.GetActiveServerIds()) { ServerId };
            service.SetActiveServers(active);
        }

        /// <summary>
        /// Unregisters this server. Call in finally block on all exit paths.
        /// </summary>
        public void Unregister()
        {
            try
            {
                _visible = false;
                var service = ExternalServiceRegistry.GetService(
                    ExternalServices.BuiltInExternalServices.DirectContext3DService) as MultiServerService;
                if (service == null) return;

                var active = new List<Guid>(service.GetActiveServerIds());
                active.Remove(ServerId);
                service.SetActiveServers(active);
                service.RemoveServer(ServerId);
            }
            catch
            {
                // Cleanup must never throw
            }
        }

        private static ColorWithTransparency MakeColor(byte r, byte g, byte b, uint transparency = 0)
        {
            return new ColorWithTransparency(r, g, b, transparency);
        }
    }
}
