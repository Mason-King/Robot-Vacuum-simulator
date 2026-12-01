using System.Collections.Generic;
using RobotVacuum.Level;
using RobotVacuum.Sim;
using UnityEngine;
using UnityEngine.UIElements;

namespace RobotVacuum.LevelEditor
{
    /// <summary>
    /// A fitted drawing of a floor plan with an optional coverage heatmap over it and, for replays, the
    /// vacuum's path up to a moment and the vacuum itself. Used by the Analysis page for single-run
    /// replays and for batch-averaged heatmaps.
    /// </summary>
    public sealed class FloorMapView : VisualElement
    {
        const float Padding = 14f;

        readonly LevelSnapshot level;
        readonly FloorPalette palette;
        readonly List<WallSegment> walls;
        readonly VisualElement heatmap;
        readonly VisualElement overlay;
        Texture2D texture;
        bool ownsTexture;
        Rect mapRect;
        List<Vector2> path;
        int pathCount;
        Vector2 robot;
        float robotHeading;
        float robotRadius = 0.17f;
        VacuumShapeKind robotShape;
        bool showRobot;

        public FloorMapView(LevelSnapshot level, FloorPalette palette)
        {
            this.level = level;
            this.palette = palette;
            AddToClassList("le-floor-map");

            var scratch = ScriptableObject.CreateInstance<LevelData>();
            LevelSnapshot.Parse(level.ToJson(false))?.ApplyTo(scratch);
            walls = LevelGeometry.CollectWallSegments(scratch);
            Object.Destroy(scratch);

            heatmap = Ui.Div(this, "le-floor-map__heat");
            heatmap.pickingMode = PickingMode.Ignore;
            overlay = Ui.Div(this, "le-floor-map__overlay");
            overlay.pickingMode = PickingMode.Ignore;

            generateVisualContent += DrawFloor;
            overlay.generateVisualContent += DrawPath;
            RegisterCallback<GeometryChangedEvent>(_ => PlaceHeatmap());
            RegisterCallback<DetachFromPanelEvent>(_ => ReleaseTexture());
        }

        /// <summary>
        /// Shows a coverage map: cleanliness 0–1 per block (a fraction of the target), -1 for no floor, covering
        /// <paramref name="rect"/>. Coloured like the simulator's Floor Cleanliness heatmap (<see cref="HeatmapColors"/>),
        /// so the replay, batch averages and the full heat map all read the same way.
        /// </summary>
        public void SetCoverage(float[] values, int width, int height, Rect rect)
        {
            if (values == null || width <= 0 || height <= 0 || values.Length != width * height)
            {
                Ui.SetVisible(heatmap, false);
                return;
            }

            if (texture == null || !ownsTexture || texture.width != width || texture.height != height)
            {
                ReleaseTexture();
                texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
                {
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.DontSave,
                };
                ownsTexture = true;
            }

            var palette = HeatmapColors.Palette(HeatmapMode.FloorCleanliness);
            var pixels = new Color32[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] < 0f)
                {
                    pixels[i] = CoverageImage.Outside;
                    continue;
                }
                // The values are fractions of the target, so the target is 1 here.
                int index = HeatmapColors.PaletteIndex(
                    HeatmapColors.Normalize(HeatmapMode.FloorCleanliness, 0f, Mathf.Clamp01(values[i]), 1f));
                Color32 color = index == 0 ? CoverageImage.Untouched : palette[index];
                color.a = 255;
                pixels[i] = color;
            }
            texture.SetPixels32(pixels);
            texture.Apply(false);

            mapRect = rect;
            heatmap.style.backgroundImage = new StyleBackground(texture);
            Ui.SetVisible(heatmap, true);
            PlaceHeatmap();
        }

        /// <summary>
        /// Shows a ready-made heat map image (<see cref="CoverageImage"/>) covering <paramref name="rect"/> in floor-plan
        /// coordinates. The view takes ownership of the texture and destroys it when replaced or detached.
        /// </summary>
        public void SetHeatmapImage(Texture2D image, Rect rect)
        {
            if (image == null)
            {
                Ui.SetVisible(heatmap, false);
                return;
            }

            ReleaseTexture();
            texture = image;
            ownsTexture = true;
            mapRect = rect;
            heatmap.style.backgroundImage = new StyleBackground(texture);
            Ui.SetVisible(heatmap, true);
            PlaceHeatmap();
        }

        /// <summary>Shows the vacuum's path through its first <paramref name="count"/> points, and the vacuum at the last.</summary>
        public void SetPath(List<Vector2> points, int count, float heading, float radius,
            VacuumShapeKind shape = VacuumShapeKind.Round)
        {
            robotShape = shape;
            path = points;
            pathCount = Mathf.Clamp(count, 0, points?.Count ?? 0);
            showRobot = pathCount > 0;
            if (showRobot) robot = points[pathCount - 1];
            robotHeading = heading;
            robotRadius = radius;
            overlay.MarkDirtyRepaint();
        }

        bool TryFit(out Rect bounds, out float scale, out Rect rect)
        {
            rect = contentRect;
            bounds = level.Bounds();
            scale = 0f;
            if (rect.width < 4f || rect.height < 4f || level.ValidRoomCount == 0) return false;

            scale = Mathf.Min(
                (rect.width - Padding * 2f) / Mathf.Max(bounds.width, 0.5f),
                (rect.height - Padding * 2f) / Mathf.Max(bounds.height, 0.5f));
            return scale > 0f;
        }

        Vector2 ToLocal(Vector2 p, Rect bounds, float scale, Rect rect) => new Vector2(
            rect.center.x + (p.x - bounds.center.x) * scale,
            rect.center.y - (p.y - bounds.center.y) * scale);

        void PlaceHeatmap()
        {
            if (texture == null || !TryFit(out var bounds, out float scale, out var rect)) return;

            // A texture's first row draws at the bottom, which is the map's lowest y: no flip needed.
            Vector2 topLeft = ToLocal(new Vector2(mapRect.xMin, mapRect.yMax), bounds, scale, rect);
            heatmap.style.left = topLeft.x;
            heatmap.style.top = topLeft.y;
            heatmap.style.width = mapRect.width * scale;
            heatmap.style.height = mapRect.height * scale;
            overlay.MarkDirtyRepaint();
        }

        void DrawFloor(MeshGenerationContext context)
        {
            if (!TryFit(out var bounds, out float scale, out var rect)) return;
            var painter = context.painter2D;
            painter.lineJoin = LineJoin.Round;

            foreach (var room in level.rooms)
            {
                if (room == null || !room.IsValid) continue;

                painter.BeginPath();
                painter.MoveTo(ToLocal(room.outline[0], bounds, scale, rect));
                for (int i = 1; i < room.outline.Count; i++) painter.LineTo(ToLocal(room.outline[i], bounds, scale, rect));
                painter.ClosePath();

                var floor = palette != null && palette.Get(room.floorIndex) != null ? palette.ColorOf(room.floorIndex) : Color.gray;
                floor = Color.Lerp(floor, new Color(0.08f, 0.09f, 0.11f), 0.55f);
                floor.a = 1f;
                painter.fillColor = floor;
                painter.Fill(FillRule.NonZero);
            }
        }

        void DrawPath(MeshGenerationContext context)
        {
            if (!TryFit(out var bounds, out float scale, out var rect)) return;
            var painter = context.painter2D;
            painter.lineJoin = LineJoin.Round;
            painter.lineCap = LineCap.Round;

            foreach (var obstacle in level.obstacles)
            {
                if (obstacle == null || obstacle.kind == ObstacleKind.Cat) continue;

                var corners = obstacle.Corners();
                painter.BeginPath();
                painter.MoveTo(ToLocal(corners[0], bounds, scale, rect));
                for (int i = 1; i < corners.Count; i++) painter.LineTo(ToLocal(corners[i], bounds, scale, rect));
                painter.ClosePath();
                var color = Obstacle.ColorOf(obstacle.kind);
                color.a = obstacle.blocksVacuum ? 0.9f : 0.35f;
                painter.fillColor = color;
                painter.Fill(FillRule.NonZero);
            }

            painter.lineWidth = Mathf.Clamp(level.wallThickness * scale, 1.5f, 4f);
            painter.strokeColor = new Color(0.93f, 0.94f, 0.96f);
            painter.BeginPath();
            foreach (var segment in walls)
            {
                painter.MoveTo(ToLocal(segment.a, bounds, scale, rect));
                painter.LineTo(ToLocal(segment.b, bounds, scale, rect));
            }
            painter.Stroke();

            if (path == null || pathCount < 2) return;

            painter.lineWidth = 1.5f;
            painter.strokeColor = new Color(1f, 1f, 1f, 0.55f);
            painter.BeginPath();
            painter.MoveTo(ToLocal(path[0], bounds, scale, rect));
            for (int i = 1; i < pathCount; i++) painter.LineTo(ToLocal(path[i], bounds, scale, rect));
            painter.Stroke();

            if (!showRobot) return;

            Vector2 centre = ToLocal(robot, bounds, scale, rect);
            float radius = Mathf.Max(4f, robotRadius * scale);
            painter.fillColor = new Color(0.93f, 0.94f, 0.96f);
            painter.BeginPath();
            if (robotShape == VacuumShapeKind.Round || robotRadius * scale < 4f)
            {
                painter.Arc(centre, radius, 0f, 360f);
            }
            else
            {
                // The body's real outline, turned to its heading (3.3).
                var outline = VacuumShape.For(robotShape, robotRadius).Outline(4);
                for (int i = 0; i < outline.Count; i++)
                {
                    Vector2 point = ToLocal(robot + VacuumShape.ToWorld(outline[i], robotHeading), bounds, scale, rect);
                    if (i == 0) painter.MoveTo(point);
                    else painter.LineTo(point);
                }
                painter.ClosePath();
            }
            painter.Fill();

            float radians = robotHeading * Mathf.Deg2Rad;
            Vector2 nose = new Vector2(-Mathf.Sin(radians), -Mathf.Cos(radians)); // +y is up in level space, down in UI
            painter.lineWidth = 2f;
            painter.strokeColor = new Color(0.2f, 0.72f, 0.95f);
            painter.BeginPath();
            painter.MoveTo(centre);
            painter.LineTo(centre + nose * radius);
            painter.Stroke();
        }

        void ReleaseTexture()
        {
            if (texture == null) return;
            if (ownsTexture) Object.Destroy(texture);
            texture = null;
            ownsTexture = false;
        }
    }
}
