using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace RobotVacuum.LevelEditor
{
    /// <summary>
    /// Zoom and pan for the run view. A full-screen layer sits behind the HUD's bars, so the bars, menus and dialogs
    /// get their own clicks and the floor plan gets the rest:
    ///   * the mouse wheel zooms toward the pointer;
    ///   * dragging with any mouse button pans;
    ///   * double-click, F, or the bar's Fit button fits the whole floor plan again;
    ///   * hovering and single clicks are passed on (<see cref="Hovered"/>, <see cref="Clicked"/>) for the room
    ///     read-out and placing furniture mid-run.
    /// Display only: the camera is never read by the simulation, so runs and their results are unchanged.
    /// Uses UI Toolkit events, so this assembly needs no reference to the Input System package.
    /// </summary>
    public sealed class SimViewControl
    {
        /// <summary>Each wheel notch zooms by this factor.</summary>
        const float ZoomStep = 1.15f;

        /// <summary>Zoom limits, relative to the fitted view: in to 1/20 of it, out to 3×.</summary>
        const float MinSizeOfFit = 0.05f, MaxSizeOfFit = 3f;

        /// <summary>Pointer travel (panel pixels) before a press counts as a drag.</summary>
        const float DragThreshold = 3f;

        /// <summary>A second click within this many real seconds and pixels of the first is a double-click.</summary>
        const float DoubleClickSeconds = 0.4f, DoubleClickPixels = 6f;

        readonly VisualElement layer;
        readonly Func<Rect?> worldBounds;
        int dragPointer = -1;
        Vector2 dragLast;
        bool dragMoved;
        float lastClickTime = -1f; // real time of the last left click that wasn't a drag (double-click detection)
        Vector2 lastClickAt;

        /// <summary>
        /// A single left click on the floor plan (not a drag), with the world point under it. Return true to take the
        /// click (e.g. to place furniture): it then never counts toward a double-click.
        /// </summary>
        public Func<Vector2, bool> Clicked;

        /// <summary>The pointer moved over the floor plan (not while dragging): world point and layer position.</summary>
        public event Action<Vector2, Vector2> Hovered;

        /// <summary>The pointer left the floor plan (onto a bar, a menu, or off the window), or a drag began.</summary>
        public event Action HoverEnded;

        /// <summary>Adds the view layer as the first (lowest) child of <paramref name="screen"/>.</summary>
        /// <param name="worldBounds">The floor plan's bounds in world space, or null when there is no run.</param>
        public SimViewControl(VisualElement screen, Func<Rect?> worldBounds)
        {
            this.worldBounds = worldBounds;
            layer = new VisualElement { name = "sim-view" };
            layer.style.position = Position.Absolute;
            layer.style.left = 0;
            layer.style.top = 0;
            layer.style.right = 0;
            layer.style.bottom = 0;
            layer.pickingMode = PickingMode.Position;
            screen.Insert(0, layer);

            layer.RegisterCallback<WheelEvent>(OnWheel);
            layer.RegisterCallback<PointerDownEvent>(OnPointerDown);
            layer.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            layer.RegisterCallback<PointerUpEvent>(OnPointerUp);
            layer.RegisterCallback<PointerCaptureOutEvent>(_ => dragPointer = -1);
            layer.RegisterCallback<PointerLeaveEvent>(_ => HoverEnded?.Invoke());
        }

        /// <summary>The world point under a layer position (panel coordinates, y down), or null with no camera.</summary>
        public Vector2? WorldAt(Vector2 local)
        {
            var camera = Camera;
            return camera != null ? (Vector2)ToWorld(camera, local) : (Vector2?)null;
        }

        /// <summary>Where a world point shows on the layer (panel coordinates, y down), or null with no camera.</summary>
        public Vector2? LocalOf(Vector2 world)
        {
            var camera = Camera;
            Rect area = layer.worldBound;
            if (camera == null || area.width <= 0f || area.height <= 0f || Screen.width <= 0 || Screen.height <= 0) return null;
            Vector3 screen = camera.WorldToScreenPoint(new Vector3(world.x, world.y, 0f));
            return new Vector2(screen.x / Screen.width * area.width, (1f - screen.y / Screen.height) * area.height);
        }

        static Camera Camera => Camera.main;

        /// <summary>Frames the whole floor plan, as at the start of the run.</summary>
        public void Fit()
        {
            var camera = Camera;
            var bounds = worldBounds();
            if (camera == null || !bounds.HasValue) return;
            SimLauncher.FrameCamera(camera, bounds.Value);
        }

        /// <summary>F (or Home): fit. Ignored while typing in a field.</summary>
        public void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode != KeyCode.F && evt.keyCode != KeyCode.Home) return;
            if (evt.target is VisualElement target && target.GetFirstOfType<TextField>() != null) return;
            if (evt.target is TextField) return;
            Fit();
        }

        void OnWheel(WheelEvent evt)
        {
            var camera = Camera;
            var bounds = worldBounds();
            if (camera == null || !bounds.HasValue || evt.delta.y == 0f) return;

            float fit = SimLauncher.FitSize(camera, bounds.Value);
            Vector3 before = ToWorld(camera, evt.localMousePosition);
            float size = camera.orthographicSize * (evt.delta.y > 0f ? ZoomStep : 1f / ZoomStep);
            camera.orthographicSize = Mathf.Clamp(size, fit * MinSizeOfFit, fit * MaxSizeOfFit);
            Vector3 after = ToWorld(camera, evt.localMousePosition);
            Move(camera, before - after); // the point under the pointer stays under it
            evt.StopPropagation();
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            // Our own double-click test: the event's click count isn't reliable with this project's input setup.
            if (evt.button == 0 && lastClickTime >= 0f &&
                Time.unscaledTime - lastClickTime <= DoubleClickSeconds &&
                ((Vector2)evt.localPosition - lastClickAt).magnitude <= DoubleClickPixels)
            {
                lastClickTime = -1f;
                Fit();
                evt.StopPropagation();
                return;
            }
            dragPointer = evt.pointerId;
            dragLast = evt.localPosition;
            dragMoved = false;
            layer.CapturePointer(evt.pointerId);
            evt.StopPropagation();
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            var camera = Camera;
            if (evt.pointerId != dragPointer)
            {
                if (camera != null) Hovered?.Invoke(ToWorld(camera, evt.localPosition), evt.localPosition);
                return;
            }
            if (camera == null) return;

            Vector2 now = evt.localPosition;
            if (!dragMoved && (now - dragLast).magnitude < DragThreshold)
            {
                Hovered?.Invoke(ToWorld(camera, now), now);
                return;
            }
            if (!dragMoved) HoverEnded?.Invoke();
            dragMoved = true;
            Move(camera, ToWorld(camera, dragLast) - ToWorld(camera, now));
            dragLast = now;
            evt.StopPropagation();
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (evt.pointerId != dragPointer) return;
            dragPointer = -1;
            if (layer.HasPointerCapture(evt.pointerId)) layer.ReleasePointer(evt.pointerId);
            var camera = Camera;
            if (evt.button == 0 && !dragMoved && camera != null && Clicked != null && Clicked(ToWorld(camera, evt.localPosition)))
            {
                lastClickTime = -1f; // taken: not the first half of a double-click
            }
            else if (evt.button == 0 && !dragMoved)
            {
                lastClickTime = Time.unscaledTime;
                lastClickAt = evt.localPosition;
            }
            else lastClickTime = -1f;
            if (camera != null) Hovered?.Invoke(ToWorld(camera, evt.localPosition), evt.localPosition);
            evt.StopPropagation();
        }

        /// <summary>A point on the layer (panel coordinates, y down) in world space. The layer covers the whole screen.</summary>
        Vector3 ToWorld(Camera camera, Vector2 local)
        {
            Rect area = layer.worldBound;
            if (area.width <= 0f || area.height <= 0f) return camera.transform.position;
            float x = local.x / area.width * Screen.width;
            float y = (1f - local.y / area.height) * Screen.height;
            Vector3 world = camera.ScreenToWorldPoint(new Vector3(x, y, 0f));
            world.z = 0f;
            return world;
        }

        static void Move(Camera camera, Vector3 by)
        {
            by.z = 0f;
            camera.transform.position += by;
        }
    }
}
