using System;
using System.Collections.Generic;
using RobotVacuum.Level;
using RobotVacuum.LevelEditor;
using UnityEngine;

namespace RobotVacuum.Headless
{
    /// <summary>
    /// Checks on a job's floor plans beyond "has a room". Two kinds:
    /// <list type="bullet">
    /// <item><see cref="Refusals"/>: plans that can't mean anything (a self-crossing or zero-area room, a negative size, a
    /// doorway to a room that doesn't exist, coordinates too far out for the simulator's precision). The job is rejected.
    /// They must see the plan as written, before <see cref="LevelSnapshot"/> quietly lifts small sizes to its minimums.</item>
    /// <item><see cref="Warnings"/>: plans that will run but probably not as meant (overlapping rooms, a room smaller than
    /// the vacuum, a wall with no length) or are big enough to run out of memory or time. The job runs, the log and
    /// results.json carry the warning, and so does every run of that plan.</item>
    /// </list>
    /// cloud/vacuumctl/campaign.py makes the same checks with the same limits.
    /// </summary>
    public static class FloorPlanChecks
    {
        /// <summary>Farthest any point may be from 0,0. A float has about 1 mm of precision at 10 km.</summary>
        public const float MaxCoordinate = 10000f;

        public const float MinWallThickness = 0.01f;
        public const float MinDoorwayWidth = 0.05f;
        public const float MaxAngle = 100000f;

        /// <summary>Above this many corners the O(n²) self-crossing test is skipped (and a size warning given instead).</summary>
        public const int MaxCornersToCheck = 5000;

        // Size warnings. Measured on a Windows build (see cloud/docs/job-format.md, "Size warnings").
        public const long WarnGridCells = 40_000_000;
        public const int WarnCornersPerRoom = 2000;
        public const int WarnRooms = 100;

        static float VacuumArea => Mathf.PI * LevelGeometry.VacuumRadius * LevelGeometry.VacuumRadius;

        // ---------------------------------------------------------------- refusals

        public static List<string> Refusals(IList<LevelSnapshot> plans)
        {
            var errors = new List<string>();
            if (plans == null) return errors;
            for (int i = 0; i < plans.Count; i++)
                if (plans[i] != null) Refusals(plans[i], $"floorPlans[{i}] \"{plans[i].name}\"", errors);
            return errors;
        }

        static void Refusals(LevelSnapshot plan, string at, List<string> errors)
        {
            var rooms = plan.rooms ?? new List<Room>();
            for (int r = 0; r < rooms.Count; r++)
            {
                var room = rooms[r];
                if (room == null) continue;
                string roomAt = $"{at} room \"{room.name}\" (rooms[{r}])";
                var outline = room.outline ?? new List<Vector2>();

                bool far = false;
                for (int p = 0; p < outline.Count && !far; p++)
                    far = Far(errors, $"{roomAt} corner {p}", outline[p]);
                if (far) continue;

                if (outline.Count < 3) { errors.Add($"{roomAt} has {outline.Count} corner(s); a room needs at least 3."); continue; }
                Angle(errors, $"{roomAt}.rotation", room.rotation);

                var corners = WithoutRepeats(outline);
                if (corners.Count < 3 || AllOnOneLine(corners))
                    errors.Add($"{roomAt} encloses no area: its corners are all on one line or on top of each other.");
                else if (Poly2D.Area(corners) <= 1e-6f || (corners.Count <= MaxCornersToCheck && !Poly2D.IsSimple(corners)))
                    errors.Add($"{roomAt}: the outline crosses or touches itself, or doubles back on itself. Sides may only meet at the corners they share.");
            }

            if (float.IsNaN(plan.wallThickness) || plan.wallThickness < MinWallThickness)
                errors.Add($"{at}.wallThickness = {plan.wallThickness} must be at least {MinWallThickness} m.");

            var doorways = plan.doorways ?? new List<Doorway>();
            for (int d = 0; d < doorways.Count; d++)
            {
                var doorway = doorways[d];
                if (doorway == null) continue;
                string doorAt = $"{at} doorways[{d}]";
                if (doorway.roomA < -1 || doorway.roomA >= rooms.Count)
                    errors.Add($"{doorAt}.roomA = {doorway.roomA}: there is no room with that index (0-{rooms.Count - 1}, or -1 for none).");
                if (doorway.roomB < -1 || doorway.roomB >= rooms.Count)
                    errors.Add($"{doorAt}.roomB = {doorway.roomB}: there is no room with that index (0-{rooms.Count - 1}, or -1 for none).");
                if (float.IsNaN(doorway.width) || doorway.width < MinDoorwayWidth)
                    errors.Add($"{doorAt}.width = {doorway.width} must be at least {MinDoorwayWidth} m.");
                Far(errors, $"{doorAt}.center", doorway.center);
            }

            var strokes = plan.wallStrokes ?? new List<WallStroke>();
            for (int s = 0; s < strokes.Count; s++)
                if (strokes[s] != null && !Far(errors, $"{at} wallStrokes[{s}].a", strokes[s].a))
                    Far(errors, $"{at} wallStrokes[{s}].b", strokes[s].b);

            var obstacles = plan.obstacles ?? new List<Obstacle>();
            for (int o = 0; o < obstacles.Count; o++)
            {
                var obstacle = obstacles[o];
                if (obstacle == null) continue;
                string obstacleAt = $"{at} obstacles[{o}] \"{obstacle.name}\"";
                if (float.IsNaN(obstacle.size.x) || float.IsNaN(obstacle.size.y) || obstacle.size.x < Obstacle.MinSize || obstacle.size.y < Obstacle.MinSize)
                    errors.Add($"{obstacleAt}.size = {obstacle.size.x} x {obstacle.size.y}: both sides must be at least {Obstacle.MinSize} m.");
                if (!Enum.IsDefined(typeof(ObstacleKind), obstacle.kind))
                    errors.Add($"{obstacleAt}.kind = {(int)obstacle.kind} is not a furniture kind.");
                Angle(errors, $"{obstacleAt}.rotation", obstacle.rotation);
                Far(errors, $"{obstacleAt}.center", obstacle.center);
            }

            Far(errors, $"{at}.robotSpawn", plan.robotSpawn);
        }

        static bool Far(List<string> errors, string what, Vector2 point)
        {
            if (!float.IsNaN(point.x) && !float.IsNaN(point.y) && Mathf.Abs(point.x) <= MaxCoordinate && Mathf.Abs(point.y) <= MaxCoordinate)
                return false;
            errors.Add($"{what} ({point.x}, {point.y}) is too far from 0,0. Keep the floor plan within {MaxCoordinate:0} m of the origin: " +
                       "further out the simulator can't place things precisely enough.");
            return true;
        }

        static void Angle(List<string> errors, string what, float degrees)
        {
            if (float.IsNaN(degrees) || Mathf.Abs(degrees) > MaxAngle)
                errors.Add($"{what} = {degrees} degrees is not a usable angle; give one between -360 and 360.");
        }

        static bool AllOnOneLine(List<Vector2> corners)
        {
            Vector2 origin = corners[0], far = origin;
            foreach (var point in corners)
                if ((point - origin).sqrMagnitude > (far - origin).sqrMagnitude) far = point;
            float length = (far - origin).magnitude;
            if (length <= 1e-6f) return true;
            foreach (var point in corners)
                if (Mathf.Abs(Poly2D.Cross(far - origin, point - origin)) > 1e-6f * length) return false;
            return true;
        }

        /// <summary>The outline with repeated neighbouring corners dropped (they draw nothing, and the simulator copes).</summary>
        static List<Vector2> WithoutRepeats(List<Vector2> outline)
        {
            var corners = new List<Vector2>(outline.Count);
            foreach (var point in outline)
                if (corners.Count == 0 || (point - corners[corners.Count - 1]).sqrMagnitude > 1e-12f) corners.Add(point);
            while (corners.Count > 1 && (corners[0] - corners[corners.Count - 1]).sqrMagnitude <= 1e-12f) corners.RemoveAt(corners.Count - 1);
            return corners;
        }

        // ---------------------------------------------------------------- warnings

        /// <summary>
        /// Warnings about one floor plan (index <paramref name="index"/>), as run with the given cell sizes. Each names the
        /// plan, so it reads on its own in the log.
        /// </summary>
        public static List<string> Warnings(LevelSnapshot plan, int index, IEnumerable<float> cellSizes)
        {
            var warnings = new List<string>();
            if (plan == null) return warnings;
            string at = $"Floor plan \"{plan.name}\" (floorPlans[{index}])";

            int validRooms = 0;
            var rooms = plan.rooms ?? new List<Room>();
            for (int r = 0; r < rooms.Count; r++)
            {
                var room = rooms[r];
                if (room == null || !room.IsValid) continue;
                validRooms++;
                float area = room.Area;
                if (area > 1e-6f && area < VacuumArea)
                    warnings.Add($"{at}: room \"{room.name}\" is {area:0.###} m², smaller than the vacuum, so it can't be cleaned and will register 0% coverage.");
                if (room.outline.Count > WarnCornersPerRoom)
                    warnings.Add($"{at}: room \"{room.name}\" has {room.outline.Count} corners. Above about {WarnCornersPerRoom} each run sets up and runs slowly" +
                                 (room.outline.Count > MaxCornersToCheck ? ", and the outline was too big to check for crossings." : "."));
            }

            if (validRooms > WarnRooms)
                warnings.Add($"{at} has {validRooms} rooms. Above about {WarnRooms} rooms, setting up each run can take many minutes " +
                             "(the wall and doorway checks grow with the square of the walls), and the time before a run starts isn't covered by maxRealSecondsPerRun.");

            for (int a = 0; a < rooms.Count; a++)
            {
                var first = rooms[a];
                if (first == null || !first.IsValid || first.outline.Count > WarnCornersPerRoom) continue;
                Rect firstBounds = Poly2D.Bounds(first.outline);
                for (int b = a + 1; b < rooms.Count; b++)
                {
                    var second = rooms[b];
                    if (second == null || !second.IsValid || second.outline.Count > WarnCornersPerRoom) continue;
                    if (!firstBounds.Overlaps(Poly2D.Bounds(second.outline))) continue;
                    if (Poly2D.InteriorsOverlap(first.outline, second.outline))
                        warnings.Add($"{at}: rooms \"{first.name}\" (rooms[{a}]) and \"{second.name}\" (rooms[{b}]) overlap. The shared floor is counted in both rooms, " +
                                     "and walls may cross the floor where you don't expect them.");
                }
            }

            var strokes = plan.wallStrokes ?? new List<WallStroke>();
            for (int s = 0; s < strokes.Count; s++)
                if (strokes[s] != null && strokes[s].Length < 1e-4f)
                    warnings.Add($"{at}: wallStrokes[{s}] starts and ends at the same point, so it draws no wall.");

            if (validRooms > 0)
            {
                Rect bounds = plan.Bounds();
                float finest = float.MaxValue;
                foreach (float size in cellSizes) if (size > 0f) finest = Mathf.Min(finest, size);
                if (finest < float.MaxValue)
                {
                    double cells = Math.Ceiling(bounds.width / finest) * Math.Ceiling(bounds.height / finest);
                    if (cells > WarnGridCells)
                        warnings.Add($"{at} is {bounds.width:0.#} x {bounds.height:0.#} m: at {finest} m cells that is {cells / 1e6:0.#} million grid cells. " +
                                     $"Above about {WarnGridCells / 1_000_000} million a run is likely to run out of memory or take a very long time. Use bigger cells or a smaller plan.");
                }
            }

            return warnings;
        }

        /// <summary>
        /// Warnings about one run's built level that need the live geometry: where the vacuum starts. As with the GUI's
        /// pre-run checks, the run still goes ahead.
        /// </summary>
        public static List<string> StartWarnings(LevelData level)
        {
            var warnings = new List<string>();
            if (level == null) return warnings;

            foreach (var obstacle in level.Obstacles)
                if (LevelGeometry.SpawnOverlapsFurniture(level, obstacle))
                    warnings.Add($"The vacuum starts inside or against {obstacle.name}, which it can't drive through. It may be stuck from the start.");

            if (LevelGeometry.IsInsideWall(level, level.RobotSpawn))
                warnings.Add("The vacuum starts inside a wall. It may be stuck from the start, or pushed out on either side.");

            return warnings;
        }

        /// <summary>The names of furniture that overlaps a wall (such a run can't be simulated).</summary>
        public static List<string> FurnitureInWalls(LevelData level)
        {
            var names = new List<string>();
            if (level == null) return names;
            for (int i = 0; i < level.Obstacles.Count; i++)
            {
                var obstacle = level.Obstacles[i];
                if (obstacle != null && LevelGeometry.FootprintOverlapsWall(level, obstacle.Corners()))
                    names.Add($"{obstacle.name} (obstacles[{i}])");
            }
            return names;
        }
    }
}
