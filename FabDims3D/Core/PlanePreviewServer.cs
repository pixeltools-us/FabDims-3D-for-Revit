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
    ///
    /// Thread safety: GetBoundingBox() can be called on a different thread than RenderScene().
    /// All shared state access is protected by _stateLock. Pattern follows RevitLookup's
    /// MeshVisualizationServer.cs.
    ///
    /// Buffer lifetime: FlushBuffer() does NOT take ownership. Buffers are cached as fields,
    /// rebuilt only when geometry changes or IsValid() returns false, and disposed on unregister.
    /// </summary>
    public class PlanePreviewServer : IDirectContext3DServer
    {
        private static readonly Guid ServerId = new Guid("A3B7C8D9-1234-5678-9ABC-DEF012345678");

        // Thread synchronization — GetBoundingBox can run on a different thread than RenderScene
        private readonly object _stateLock = new object();

        // Current plane state (set by command, read by RenderScene)
        private Plane _plane;
        private double _size = 2.0; // half-size in feet
        private bool _visible;
        private PlaneMode _mode;
        private bool _geometryDirty;

        // Cached GPU buffers — rebuilt only when _geometryDirty or IsValid() returns false
        private VertexBuffer _vertexBuffer;
        private IndexBuffer _indexBuffer;
        private VertexFormat _vertexFormat;
        private EffectInstance _effectInstance;

        // Color per mode
        private static readonly ColorWithTransparency ColorConnectorA = MakeColor(0, 120, 215);    // Blue
        private static readonly ColorWithTransparency ColorConnectorB = MakeColor(0, 180, 80);     // Green
        private static readonly ColorWithTransparency ColorDimension = MakeColor(200, 120, 0);     // Orange

        /// <summary>
        /// Sets the plane to display and marks buffers dirty.
        /// Call UpdateAllOpenViews() after this to trigger a redraw.
        /// </summary>
        public void SetPlane(Plane plane, PlaneMode mode, double halfSize = 2.0)
        {
            lock (_stateLock)
            {
                _plane = plane;
                _mode = mode;
                _size = halfSize;
                _visible = true;
                _geometryDirty = true;
            }
        }

        /// <summary>
        /// Hides the overlay. Call UpdateAllOpenViews() after this.
        /// </summary>
        public void Hide()
        {
            lock (_stateLock)
            {
                _visible = false;
            }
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
            Plane plane;
            bool visible;
            double size;

            lock (_stateLock)
            {
                plane = _plane;
                visible = _visible;
                size = _size;
            }

            // Issue #8 fix: return minimal outline when invisible to avoid wasting culling.
            if (plane == null || !visible)
                return new Outline(XYZ.Zero, new XYZ(0.001, 0.001, 0.001));

            var o = plane.Origin;
            double s = size + 1;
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

            lock (_stateLock)
            {
                return _visible;
            }
        }

        public void RenderScene(View dBView, DisplayStyle displayStyle)
        {
            Plane plane;
            bool visible;
            double size;
            PlaneMode mode;
            bool needsRebuild;

            lock (_stateLock)
            {
                plane = _plane;
                visible = _visible;
                size = _size;
                mode = _mode;
                needsRebuild = _geometryDirty || !BuffersValid();
            }

            if (plane == null || !visible)
                return;

            try
            {
                if (needsRebuild)
                {
                    DisposeBuffers();
                    BuildBuffers(plane, mode, size);

                    lock (_stateLock)
                    {
                        _geometryDirty = false;
                    }
                }

                if (_vertexBuffer != null && _indexBuffer != null &&
                    _vertexFormat != null && _effectInstance != null)
                {
                    int lineCount = 6; // 4 border + 2 crosshair
                    DrawContext.FlushBuffer(_vertexBuffer, 8, _indexBuffer, 12,
                        _vertexFormat, _effectInstance, PrimitiveType.LineList, 0, lineCount);
                }
            }
            catch
            {
                // Never crash Revit's render thread
            }
        }

        private void BuildBuffers(Plane plane, PlaneMode mode, double size)
        {
            var origin = plane.Origin;
            var xAxis = plane.XVec;
            var yAxis = plane.YVec;

            // Four corners of the plane quad
            var c0 = origin + xAxis * (-size) + yAxis * (-size);
            var c1 = origin + xAxis * size + yAxis * (-size);
            var c2 = origin + xAxis * size + yAxis * size;
            var c3 = origin + xAxis * (-size) + yAxis * size;

            // Cross-hairs through center for orientation clarity
            var xNeg = origin + xAxis * (-size);
            var xPos = origin + xAxis * size;
            var yNeg = origin + yAxis * (-size);
            var yPos = origin + yAxis * size;

            // Pick color based on mode
            var color = mode switch
            {
                PlaneMode.ConnectorA => ColorConnectorA,
                PlaneMode.ConnectorB => ColorConnectorB,
                PlaneMode.Dimension => ColorDimension,
                _ => ColorConnectorA,
            };

            // 8 vertices: 4 corners + 4 crosshair endpoints
            int vertexCount = 8;
            int indexCount = 12; // 4 border lines + 2 crosshair lines = 6 lines x 2 indices

            _vertexBuffer = new VertexBuffer(vertexCount * VertexPositionColored.GetSizeInFloats());
            _vertexBuffer.Map(vertexCount * VertexPositionColored.GetSizeInFloats());
            var vStream = _vertexBuffer.GetVertexStreamPositionColored();
            vStream.AddVertex(new VertexPositionColored(c0, color));  // 0
            vStream.AddVertex(new VertexPositionColored(c1, color));  // 1
            vStream.AddVertex(new VertexPositionColored(c2, color));  // 2
            vStream.AddVertex(new VertexPositionColored(c3, color));  // 3
            vStream.AddVertex(new VertexPositionColored(xNeg, color)); // 4
            vStream.AddVertex(new VertexPositionColored(xPos, color)); // 5
            vStream.AddVertex(new VertexPositionColored(yNeg, color)); // 6
            vStream.AddVertex(new VertexPositionColored(yPos, color)); // 7
            _vertexBuffer.Unmap();

            _indexBuffer = new IndexBuffer(indexCount);
            _indexBuffer.Map(indexCount);
            var iStream = _indexBuffer.GetIndexStreamLine();
            // Border: c0→c1, c1→c2, c2→c3, c3→c0
            iStream.AddLine(new IndexLine(0, 1));
            iStream.AddLine(new IndexLine(1, 2));
            iStream.AddLine(new IndexLine(2, 3));
            iStream.AddLine(new IndexLine(3, 0));
            // Crosshairs: xNeg→xPos, yNeg→yPos
            iStream.AddLine(new IndexLine(4, 5));
            iStream.AddLine(new IndexLine(6, 7));
            _indexBuffer.Unmap();

            var formatBits = VertexFormatBits.PositionColored;
            _vertexFormat = new VertexFormat(formatBits);
            _effectInstance = new EffectInstance(formatBits);
            // CRITICAL: Do NOT call effect.SetColor() with PositionColored — produces black geometry.
        }

        /// <summary>
        /// Returns true if all cached buffers exist and are still valid (not invalidated by device reset).
        /// </summary>
        private bool BuffersValid()
        {
            return _vertexBuffer != null && _vertexBuffer.IsValid()
                && _indexBuffer != null && _indexBuffer.IsValid()
                && _vertexFormat != null && _vertexFormat.IsValid()
                && _effectInstance != null && _effectInstance.IsValid();
        }

        /// <summary>
        /// Disposes all cached GPU buffers and nulls the references.
        /// </summary>
        private void DisposeBuffers()
        {
            try { _vertexBuffer?.Dispose(); } catch { }
            try { _indexBuffer?.Dispose(); } catch { }
            try { _vertexFormat?.Dispose(); } catch { }
            try { _effectInstance?.Dispose(); } catch { }
            _vertexBuffer = null;
            _indexBuffer = null;
            _vertexFormat = null;
            _effectInstance = null;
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
        /// Unregisters this server and disposes all cached buffers.
        /// Call in finally block on all exit paths.
        /// </summary>
        public void Unregister()
        {
            try
            {
                lock (_stateLock)
                {
                    _visible = false;
                }

                DisposeBuffers();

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
