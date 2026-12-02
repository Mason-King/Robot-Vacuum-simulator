using System;
using System.Collections.Generic;
using RobotVacuum.Level;
using UnityEngine;

namespace RobotVacuum.LevelEditor
{
    public enum EditorTool { Select, Rect, Pen, Wall, Doorway, Spawn, Obstacle }

    public enum IssueSeverity { Warning, Error, Critical }

    public struct LevelIssue
    {
        public IssueSeverity severity;
        public string message;

        /// <summary>Room the issue is about, or -1.</summary>
        public int roomIndex;
    }

    /// <summary>
    /// One open floor plan: the live <see cref="LevelData"/>, what is selected, the active tool,
    /// snapping options, and undo history. Every change to the level goes through here so the
    /// canvas, inspector and top bar all hear about it the same way.
    /// </summary>
    public sealed class EditorSession
    {
        public const float HandlePixels = 7f;
        public const float MinDoorwayWidth = 0.3f;
        public const float MaxDoorwayWidth = 3f;
        public const float DefaultDoorwayWidth = 0.9f;

        /// <summary>Least wall left standing between two doorways on the same wall, in metres.</summary>
        public const float MinWallBetweenDoorways = 0.1f;

        /// <summary>Grid steps in metres; the editor offers <see cref="Ui.SnapSteps"/> for the chosen units.</summary>
        public static float[] SnapSteps => Ui.SnapSteps;

        readonly EditHistory history = new EditHistory();
        string savedState;
        string name;
        readonly string id; // the floor plan's id: its version history (empty: none kept)

        // The edits since the last save, for that version's entry in the history ("Add Room", "Undo Move Doorway").
        readonly List<string> editLog = new List<string>();
        string pendingLabel;   // the edit started by the last Checkpoint...
        string pendingBefore;  // ...and the state before it (an edit that changed nothing isn't logged)

        EditorTool tool = EditorTool.Select;
        int selectedRoom = -1;
        int selectedDoorway = -1;
        int selectedObstacle = -1;
        int paintFloor;
        ObstacleKind obstacleKind;
        bool snapToGrid = true;
        bool snapToVertices = true;
        bool snapEnabled = true;
        bool showGrid = true;
        bool newRoomsHaveWalls = true;
        float snapIncrement = SimConfig.UseFeet ? 0.1524f : 0.25f; // 6 in, or 25 cm

        public EditorSession(LevelSnapshot snapshot, FloorPalette palette, string filePath)
        {
            Level = ScriptableObject.CreateInstance<LevelData>();
            Level.name = snapshot.name;
            Level.hideFlags = HideFlags.DontSave;
            Level.Palette = palette;

            snapshot.ApplyTo(Level);
            name = snapshot.name;
            id = snapshot.id ?? string.Empty;
            FilePath = filePath;
            savedState = Serialize();
        }

        /// <summary>Level geometry or properties changed. The flag is true mid-drag, before the edit is committed.</summary>
        public event Action<bool> LevelChanged;
        public event Action SelectionChanged;
        public event Action ToolChanged;

        /// <summary>Name, dirty flag, or undo availability changed.</summary>
        public event Action DocumentChanged;

        /// <summary>Snapping, grid, or new-room defaults changed.</summary>
        public event Action OptionsChanged;

        /// <summary>A short message worth surfacing to the user, such as "No wall there".</summary>
        public event Action<string> Notice;

        public LevelData Level { get; }
        public FloorPalette Palette => Level.Palette;
        public string FilePath { get; }
        public string Name => name;

        /// <summary>The floor plan's id (<see cref="LevelSnapshot.id"/>); empty when it keeps no version history.</summary>
        public string Id => id;

        /// <summary>The floor plan's saved versions, or null when it has no id.</summary>
        public VersionHistory History => string.IsNullOrEmpty(id) ? null : VersionHistory.ForFloorPlan(id);

        /// <summary>The edits since the last save, repeats folded: what the next version will list.</summary>
        public List<string> UnsavedEdits => VersionHistory.Summarise(editLog);
        public bool IsDirty { get; private set; }

        public bool CanUndo => history.CanUndo;
        public bool CanRedo => history.CanRedo;
        public string UndoLabel => history.UndoLabel;
        public string RedoLabel => history.RedoLabel;

        public void Dispose() => UnityEngine.Object.Destroy(Level);

        // ---------------------------------------------------------------- tool & options

        public EditorTool Tool
        {
            get => tool;
            set
            {
                if (tool == value) return;
                tool = value;
                ToolChanged?.Invoke();
            }
        }

        public int PaintFloor
        {
            get => paintFloor;
            set => SetOption(ref paintFloor, Mathf.Max(0, value));
        }

        /// <summary>The kind of object the Objects tool places next.</summary>
        public ObstacleKind ObstacleKind
        {
            get => obstacleKind;
            set => SetOption(ref obstacleKind, value);
        }

        public bool SnapToGrid { get => snapToGrid; set => SetOption(ref snapToGrid, value); }
        public bool SnapToVertices { get => snapToVertices; set => SetOption(ref snapToVertices, value); }
        public bool SnapEnabled { get => snapEnabled; set => SetOption(ref snapEnabled, value); }
        public bool ShowGrid { get => showGrid; set => SetOption(ref showGrid, value); }
        public bool NewRoomsHaveWalls { get => newRoomsHaveWalls; set => SetOption(ref newRoomsHaveWalls, value); }

        public float SnapIncrement
        {
            get => snapIncrement;
            set => SetOption(ref snapIncrement, Mathf.Max(0.01f, value));
        }

        void SetOption<T>(ref T field, T value)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            OptionsChanged?.Invoke();
        }

        public void ToggleSnapEnabled() => SnapEnabled = !SnapEnabled;

        // ---------------------------------------------------------------- selection

        public int SelectedRoom => selectedRoom;
        public int SelectedDoorway => selectedDoorway;
        public int SelectedObstacle => selectedObstacle;
        public Room SelectedRoomData => Level.GetRoom(selectedRoom);
        public Doorway SelectedDoorwayData => GetDoorway(selectedDoorway);
        public Obstacle SelectedObstacleData => GetObstacle(selectedObstacle);
        public bool HasSelection => selectedRoom >= 0 || selectedDoorway >= 0 || selectedObstacle >= 0;

        public Doorway GetDoorway(int index) =>
            index >= 0 && index < Level.Doorways.Count ? Level.Doorways[index] : null;

        public Obstacle GetObstacle(int index) =>
            index >= 0 && index < Level.Obstacles.Count ? Level.Obstacles[index] : null;

        public void SelectRoom(int index)
        {
            if (Level.GetRoom(index) == null) index = -1;
            if (selectedRoom == index && selectedDoorway < 0 && selectedObstacle < 0) return;

            selectedRoom = index;
            selectedDoorway = -1;
            selectedObstacle = -1;
            SelectionChanged?.Invoke();
        }

        public void SelectDoorway(int index)
        {
            if (GetDoorway(index) == null) index = -1;
            if (selectedDoorway == index && selectedRoom < 0 && selectedObstacle < 0) return;

            selectedDoorway = index;
            selectedRoom = -1;
            selectedObstacle = -1;
            SelectionChanged?.Invoke();
        }

        public void SelectObstacle(int index)
        {
            if (GetObstacle(index) == null) index = -1;
            if (selectedObstacle == index && selectedRoom < 0 && selectedDoorway < 0) return;

            selectedObstacle = index;
            selectedRoom = -1;
            selectedDoorway = -1;
            SelectionChanged?.Invoke();
        }

        public void ClearSelection()
        {
            if (!HasSelection) return;
            selectedRoom = -1;
            selectedDoorway = -1;
            selectedObstacle = -1;
            SelectionChanged?.Invoke();
        }

        /// <summary>Drops selections that no longer point at anything, e.g. after an undo.</summary>
        bool ClampSelection()
        {
            bool changed = false;
            if (selectedRoom >= 0 && Level.GetRoom(selectedRoom) == null) { selectedRoom = -1; changed = true; }
            if (selectedDoorway >= 0 && GetDoorway(selectedDoorway) == null) { selectedDoorway = -1; changed = true; }
            if (selectedObstacle >= 0 && GetObstacle(selectedObstacle) == null) { selectedObstacle = -1; changed = true; }
            return changed;
        }

        // ---------------------------------------------------------------- history & persistence

        public string Serialize(bool pretty = false) => LevelSnapshot.Serialize(Level, name, pretty, id);

        /// <summary>
        /// Records the current state for undo. Call once before a discrete edit, or once when a drag
        /// first moves; follow with <see cref="Commit"/> when the edit is finished.
        /// </summary>
        public void Checkpoint(string label)
        {
            string before = Serialize();
            history.Push(label, before);
            pendingLabel = label;
            pendingBefore = before;
        }

        /// <summary>Announces a change made mid-drag. Cheap: no dirty check, no history.</summary>
        public void NotifyLiveChange() => LevelChanged?.Invoke(true);

        /// <summary>Finishes an edit started with <see cref="Checkpoint"/>.</summary>
        public void Commit()
        {
            bool selectionDropped = ClampSelection();
            string current = Serialize();
            history.DiscardIfUnchanged(current);
            IsDirty = current != savedState;
            if (pendingLabel != null && current != pendingBefore) editLog.Add(pendingLabel);
            pendingLabel = pendingBefore = null;

            LevelChanged?.Invoke(false);
            if (selectionDropped) SelectionChanged?.Invoke();
            DocumentChanged?.Invoke();
        }

        void Edit(string label, Action change)
        {
            Checkpoint(label);
            change();
            Commit();
        }

        public bool Undo()
        {
            if (!history.TryUndo(Serialize(), out string state, out string label)) return false;
            Restore(state);
            editLog.Add($"Undo {label}");
            Notice?.Invoke($"Undo {label}");
            return true;
        }

        public bool Redo()
        {
            if (!history.TryRedo(Serialize(), out string state, out string label)) return false;
            Restore(state);
            editLog.Add($"Redo {label}");
            Notice?.Invoke($"Redo {label}");
            return true;
        }

        void Restore(string state)
        {
            var snapshot = LevelSnapshot.Parse(state);
            if (snapshot == null) return;

            snapshot.ApplyTo(Level);
            name = snapshot.name;
            Level.name = name;

            ClampSelection();
            IsDirty = Serialize() != savedState;

            LevelChanged?.Invoke(false);
            SelectionChanged?.Invoke();
            DocumentChanged?.Invoke();
        }

        /// <summary>
        /// Writes the level to its file and records it as a new version in its history (unless nothing changed since
        /// the last version), with the edits made since. Throws on IO failure of the file itself so the caller can
        /// report it. Returns the version recorded, or null.
        /// </summary>
        public VersionInfo Save(string versionLabel = null)
        {
            string json = Serialize(true);
            LevelLibrary.Write(FilePath, json);
            var version = LevelLibrary.RecordVersion(id, json, versionLabel ?? "Saved", VersionHistory.Summarise(editLog));
            editLog.Clear();
            savedState = Serialize();
            IsDirty = false;
            DocumentChanged?.Invoke();
            return version;
        }

        /// <summary>
        /// Brings back saved version <paramref name="number"/> as an ordinary edit: undoable, unsaved until the next
        /// save (which then records it as a new version, so nothing in the history is lost).
        /// </summary>
        public bool RestoreVersion(int number)
        {
            var snapshot = LevelSnapshot.Parse(History?.Read(number));
            if (snapshot == null) return false;
            Edit($"Restore v{number}", () =>
            {
                snapshot.ApplyTo(Level);
                name = snapshot.name;
                Level.name = name;
            });
            return true;
        }

        // ---------------------------------------------------------------- level-wide edits

        public void Rename(string next)
        {
            next = next?.Trim();
            if (string.IsNullOrEmpty(next) || next == name) return;

            Edit("Rename", () =>
            {
                name = next;
                Level.name = next;
            });
        }

        public void SetSpawn(Vector2 point) => Edit("Move Vacuum Start", () => Level.RobotSpawn = point);

        public void SetWallColor(Color color)
        {
            if (Level.WallColor == color) return;
            Edit("Wall Colour", () => Level.WallColor = color);
        }

        /// <summary>For sliders: call <see cref="Checkpoint"/> when the drag starts and <see cref="Commit"/> when it ends.</summary>
        public void SetWallThicknessLive(float value)
        {
            Level.WallThickness = value;
            NotifyLiveChange();
        }

        public void DeleteSelection()
        {
            if (selectedRoom >= 0) DeleteRoom(selectedRoom);
            else if (selectedDoorway >= 0) DeleteDoorway(selectedDoorway);
            else if (selectedObstacle >= 0) DeleteObstacle(selectedObstacle);
        }

        // ---------------------------------------------------------------- rooms

        public bool AddRoom(List<Vector2> outline)
        {
            if (outline == null || outline.Count < 3)
            {
                Notice?.Invoke("A room needs at least 3 corners.");
                return false;
            }

            if (!Poly2D.IsSimple(outline))
            {
                Notice?.Invoke("A room outline can't cross or double back on itself.");
                return false;
            }

            if (!CanPlaceRoom(outline))
            {
                Notice?.Invoke("Rooms can't overlap other rooms.");
                return false;
            }

            Edit("Add Room", () =>
            {
                var room = new Room
                {
                    name = NextRoomName(),
                    outline = outline,
                    floorIndex = paintFloor,
                };
                room.SetAllWalls(newRoomsHaveWalls);

                selectedRoom = Level.AddRoom(room);
                selectedDoorway = -1;
                selectedObstacle = -1;
            });

            SelectionChanged?.Invoke();
            return true;
        }

        public bool CanPlaceRoom(IList<Vector2> outline, int ignoreRoom = -1)
        {
            if (!Poly2D.IsSimple(outline)) return false;

            for (int i = 0; i < Level.Rooms.Count; i++)
            {
                var room = Level.Rooms[i];
                if (i == ignoreRoom || room == null || !room.IsValid) continue;
                if (Poly2D.InteriorsOverlap(outline, room.outline)) return false;
            }

            return true;
        }

        public bool CanAppendRoomPoint(IList<Vector2> outline, Vector2 point)
        {
            if (Poly2D.CanAppendToSimplePolyline(outline, point)) return true;

            Notice?.Invoke("That corner would make the room outline cross or double back on itself.");
            return false;
        }

        string NextRoomName()
        {
            var taken = new List<string>();
            foreach (var room in Level.Rooms)
                if (room != null) taken.Add(room.name);

            for (int n = Level.Rooms.Count + 1; ; n++)
            {
                string candidate = $"Room {n}";
                if (!taken.Contains(candidate)) return candidate;
            }
        }

        public void DeleteRoom(int index)
        {
            var room = Level.GetRoom(index);
            if (room == null) return;

            Edit("Delete Room", () =>
            {
                Level.RemoveRoom(index);
                selectedRoom = -1;
                selectedDoorway = -1;
            });

            SelectionChanged?.Invoke();
            Notice?.Invoke($"Deleted {room.name}");
        }

        public void DuplicateRoom(int index)
        {
            var source = Level.GetRoom(index);
            if (source == null || !source.IsValid) return;

            var copyOutline = new List<Vector2>(source.outline);
            var offset = new Vector2(Poly2D.Bounds(source.outline).width + 0.4f, 0f);
            for (int v = 0; v < copyOutline.Count; v++) copyOutline[v] += offset;
            if (!CanPlaceRoom(copyOutline))
            {
                Notice?.Invoke("Rooms can't overlap other rooms.");
                return;
            }

            Edit("Duplicate Room", () =>
            {
                var copy = new Room
                {
                    name = source.name + " copy",
                    floorIndex = source.floorIndex,
                    rotation = source.rotation,
                    outline = copyOutline,
                    wallEdges = new List<bool>(source.wallEdges ?? new List<bool>()),
                };

                copy.SyncWallEdges();

                selectedRoom = Level.AddRoom(copy);
                selectedDoorway = -1;
                selectedObstacle = -1;
            });

            SelectionChanged?.Invoke();
        }

        public void RenameRoom(int index, string next)
        {
            var room = Level.GetRoom(index);
            next = next?.Trim();
            if (room == null || string.IsNullOrEmpty(next) || room.name == next) return;

            Edit("Rename Room", () => room.name = next);
        }

        /// <summary>Changes a room's covering and remembers it as the covering for the next new room.</summary>
        public void SetRoomFloor(int index, int floor)
        {
            PaintFloor = floor;

            var room = Level.GetRoom(index);
            if (room == null || room.floorIndex == floor) return;

            Edit("Floor Covering", () => room.floorIndex = floor);
        }

        /// <summary>Gives every room the same floor covering, as one undo step.</summary>
        public void SetAllRoomFloors(int floor)
        {
            PaintFloor = floor;

            bool changes = false;
            foreach (var room in Level.Rooms)
                if (room != null && room.floorIndex != floor) changes = true;
            if (!changes) return;

            Edit("Floor Covering for Whole House", () =>
            {
                foreach (var room in Level.Rooms)
                    if (room != null) room.floorIndex = floor;
            });
        }

        /// <summary>The covering every room shares, or -1 when rooms differ or there are none.</summary>
        public int SharedFloor()
        {
            int shared = -1;
            foreach (var room in Level.Rooms)
            {
                if (room == null) continue;
                if (shared < 0) shared = room.floorIndex;
                else if (shared != room.floorIndex) return -1;
            }
            return shared;
        }

        public void SetRoomRotationLive(int index, float degrees)
        {
            var room = Level.GetRoom(index);
            if (room == null || !room.IsValid) return;

            float rotation = Mathf.Repeat(degrees, 360f);
            float delta = Mathf.DeltaAngle(room.rotation, rotation);
            if (Mathf.Abs(delta) < 1e-4f) return;

            Vector2 center = Poly2D.Centroid(room.outline);
            float radius = 0f;
            foreach (var point in room.outline)
                radius = Mathf.Max(radius, Vector2.Distance(center, point));

            float stepDistance = Mathf.Max(0.001f, Level.WallThickness * 0.5f);
            float travel = radius * Mathf.Abs(delta) * Mathf.Deg2Rad;
            int steps = Mathf.Max(1, Mathf.CeilToInt(travel / stepDistance));
            var rotated = new List<Vector2>(room.outline.Count);

            for (int step = 1; step <= steps; step++)
            {
                float stepDelta = delta * step / steps;
                rotated.Clear();
                foreach (var point in room.outline)
                    rotated.Add(center + RotatePoint(point - center, stepDelta));
                if (!CanPlaceRoom(rotated, index)) return;
            }

            for (int i = 0; i < room.outline.Count; i++)
                room.outline[i] = center + RotatePoint(room.outline[i] - center, delta);

            foreach (var doorway in Level.Doorways)
                if (doorway != null && doorway.Links(index))
                    doorway.center = center + RotatePoint(doorway.center - center, delta);

            room.rotation = rotation;
            NotifyLiveChange();
        }

        static Vector2 RotatePoint(Vector2 point, float degrees)
        {
            float radians = degrees * Mathf.Deg2Rad;
            float sin = Mathf.Sin(radians);
            float cos = Mathf.Cos(radians);
            return new Vector2(point.x * cos - point.y * sin, point.x * sin + point.y * cos);
        }

        public void SetWall(int roomIndex, int edge, bool present)
        {
            var room = Level.GetRoom(roomIndex);
            if (room == null || room.HasWall(edge) == present) return;

            if (!present && Level.HasDoorwayOnWall(roomIndex, edge))
            {
                Notice?.Invoke("Remove the doorway before deleting this wall.");
                return;
            }

            Edit(present ? "Restore Wall" : "Remove Wall", () => room.SetWall(edge, present));
        }

        public void SetAllWalls(int roomIndex, bool present)
        {
            var room = Level.GetRoom(roomIndex);
            if (room == null) return;

            if (!present)
            {
                for (int edge = 0; edge < room.EdgeCount; edge++)
                {
                    if (!room.HasWall(edge) || !Level.HasDoorwayOnWall(roomIndex, edge)) continue;
                    Notice?.Invoke("Remove the doorway before deleting this wall.");
                    return;
                }
            }

            Edit(present ? "Add All Walls" : "Remove All Walls", () => room.SetAllWalls(present));
        }

        public int WallCount(Room room)
        {
            if (room == null) return 0;

            int count = 0;
            for (int e = 0; e < room.EdgeCount; e++)
                if (room.HasWall(e)) count++;
            return count;
        }

        public void InsertVertex(int roomIndex, int edge, Vector2 point)
        {
            var room = Level.GetRoom(roomIndex);
            if (room == null) return;

            Edit("Add Point", () => room.InsertVertex(edge, point));
        }

        public void RemoveVertex(int roomIndex, int vertex)
        {
            var room = Level.GetRoom(roomIndex);
            if (room == null || room.outline.Count <= 3) return;

            Edit("Delete Point", () => room.RemoveVertex(vertex));
        }

        // ---------------------------------------------------------------- doorways & walls

        public bool PlaceDoorway(Vector2 point)
        {
            Vector2 snapped = SnapToNearestWall(point, out int roomA, out int roomB);
            if (roomA < 0)
            {
                Notice?.Invoke("Click on a wall to place a doorway");
                return false;
            }

            if (!TryFitDoorwayToWall(roomA, snapped, DefaultDoorwayWidth, out Vector2 fittedCenter, out float fittedWidth))
            {
                Notice?.Invoke("This wall is too short for a doorway.");
                return false;
            }
            snapped = fittedCenter;

            if (TryFindAnyEdge(snapped, Level.DoorwaySnapDistance, out int wallRoom, out int wallEdge, out _) &&
                Level.DoorwayOverlapsOnWall(wallRoom, wallEdge, snapped, fittedWidth, MinWallBetweenDoorways))
            {
                Notice?.Invoke("That would overlap another doorway on this wall.");
                return false;
            }

            Edit("Add Doorway", () =>
            {
                Level.Doorways.Add(new Doorway
                {
                    roomA = roomA,
                    roomB = roomB,
                    center = snapped,
                    width = fittedWidth,
                });

                selectedDoorway = Level.Doorways.Count - 1;
                selectedRoom = -1;
                selectedObstacle = -1;
            });

            SelectionChanged?.Invoke();
            return true;
        }

        /// <summary>Moves a doorway onto the nearest wall and relinks it to the rooms it now joins. No history.</summary>
        public void MoveDoorwayLive(int index, Vector2 point)
        {
            var doorway = GetDoorway(index);
            if (doorway == null) return;

            Vector2 snapped = SnapToNearestWall(point, out int roomA, out int roomB);
            float width = doorway.width;
            if (roomA >= 0)
            {
                if (!TryFitDoorwayToWall(roomA, snapped, doorway.width, out Vector2 fittedCenter, out width)) return;
                snapped = fittedCenter;
            }

            if (TryFindAnyEdge(snapped, Level.DoorwaySnapDistance, out int wallRoom, out int wallEdge, out _) &&
                Level.DoorwayOverlapsOnWall(wallRoom, wallEdge, snapped, width, MinWallBetweenDoorways, index))
                return;

            doorway.center = snapped;
            if (roomA >= 0)
            {
                doorway.roomA = roomA;
                doorway.roomB = roomB;
            }

            NotifyLiveChange();
        }

        public void SetDoorwayWidthLive(int index, float width)
        {
            var doorway = GetDoorway(index);
            if (doorway == null) return;

            Vector2 previousCenter = doorway.center;
            float previousWidth = doorway.width;

            doorway.width = Mathf.Clamp(width, MinDoorwayWidth, MaxDoorwayWidth);
            if (doorway.roomA >= 0 &&
                TryFitDoorwayToWall(doorway.roomA, doorway.center, doorway.width, out Vector2 fittedCenter, out float fittedWidth))
            {
                doorway.center = fittedCenter;
                doorway.width = fittedWidth;
            }

            // Widening into a neighbouring doorway on the same wall is refused.
            if (TryFindAnyEdge(doorway.center, Level.DoorwaySnapDistance, out int wallRoom, out int wallEdge, out _) &&
                Level.DoorwayOverlapsOnWall(wallRoom, wallEdge, doorway.center, doorway.width, MinWallBetweenDoorways, index))
            {
                doorway.center = previousCenter;
                doorway.width = previousWidth;
                return;
            }
            NotifyLiveChange();
        }

        public void DeleteDoorway(int index)
        {
            if (GetDoorway(index) == null) return;

            Edit("Delete Doorway", () =>
            {
                Level.Doorways.RemoveAt(index);
                selectedDoorway = -1;
            });

            SelectionChanged?.Invoke();
        }

        public void AddWallStroke(Vector2 a, Vector2 b) =>
            Edit("Draw Wall", () => Level.WallStrokes.Add(new WallStroke { a = a, b = b }));

        public void DeleteWallStroke(int index)
        {
            if (index < 0 || index >= Level.WallStrokes.Count) return;
            Edit("Delete Wall", () => Level.WallStrokes.RemoveAt(index));
        }

        // ---------------------------------------------------------------- furniture

        /// <summary>Places an object of the current <see cref="ObstacleKind"/> and selects it.</summary>
        public void AddObstacle(Vector2 center, Vector2 size, float rotation = 0f)
        {
            var kind = obstacleKind;
            var obstacle = new Obstacle
            {
                name = NextObstacleName(kind),
                kind = kind,
                center = center,
                size = Vector2.Max(size, Vector2.one * Obstacle.MinSize),
                rotation = Mathf.Repeat(rotation, 360f),
                blocksVacuum = Obstacle.DefaultBlocks(kind),
            };
            if (kind == ObstacleKind.Counter &&
                TryFitCounterToWall(obstacle, obstacle.center, out Vector2 counterCenter, out float counterRotation))
            {
                obstacle.center = counterCenter;
                obstacle.rotation = counterRotation;
            }
            if (kind == ObstacleKind.Stairs)
                SnapStairsToWall(obstacle, obstacle.center, obstacle.center, out obstacle.center, out obstacle.rotation);
            else
                obstacle.center = SnapObstacleToWall(obstacle, obstacle.center, obstacle.size, obstacle.rotation, obstacle.center);
            if (OverlapsWall(obstacle))
            {
                Notice?.Invoke("Furniture can't overlap a wall.");
                return;
            }

            Edit($"Add {Obstacle.DefaultName(kind)}", () =>
            {
                Level.Obstacles.Add(obstacle);

                selectedObstacle = Level.Obstacles.Count - 1;
                selectedRoom = -1;
                selectedDoorway = -1;
            });

            SelectionChanged?.Invoke();
        }

        /// <summary>"Sofa", then "Sofa 2", "Sofa 3" … skipping names in use, optionally ignoring one piece.</summary>
        string NextObstacleName(ObstacleKind kind, int ignore = -1)
        {
            string stem = Obstacle.DefaultName(kind);
            var taken = new List<string>();
            for (int i = 0; i < Level.Obstacles.Count; i++)
                if (i != ignore && Level.Obstacles[i] != null) taken.Add(Level.Obstacles[i].name);

            if (!taken.Contains(stem)) return stem;

            for (int n = 2; ; n++)
            {
                string candidate = $"{stem} {n}";
                if (!taken.Contains(candidate)) return candidate;
            }
        }

        public void DeleteObstacle(int index)
        {
            var obstacle = GetObstacle(index);
            if (obstacle == null) return;

            Edit($"Delete {obstacle.name}", () =>
            {
                Level.Obstacles.RemoveAt(index);
                selectedObstacle = -1;
            });

            SelectionChanged?.Invoke();
            Notice?.Invoke($"Deleted {obstacle.name}");
        }

        public void DuplicateObstacle(int index)
        {
            var source = GetObstacle(index);
            if (source == null) return;

            var copy = source.Clone();
            copy.name = source.name + " copy";
            copy.center += new Vector2(source.Bounds.width + 0.2f, 0f);
            if (copy.kind == ObstacleKind.Stairs)
            {
                SnapStairsToWall(copy, copy.center, copy.center, out Vector2 center, out float rotation);
                copy.center = center;
                copy.rotation = rotation;
            }
            else
                copy.center = SnapObstacleToWall(copy, copy.center, copy.size, copy.rotation, copy.center);
            if (OverlapsWall(copy))
            {
                Notice?.Invoke("Furniture can't overlap a wall.");
                return;
            }

            Edit($"Duplicate {source.name}", () =>
            {
                Level.Obstacles.Add(copy);

                selectedObstacle = Level.Obstacles.Count - 1;
                selectedRoom = -1;
                selectedDoorway = -1;
            });

            SelectionChanged?.Invoke();
        }

        public void RenameObstacle(int index, string next)
        {
            var obstacle = GetObstacle(index);
            next = next?.Trim();
            if (obstacle == null || string.IsNullOrEmpty(next) || obstacle.name == next) return;

            Edit($"Rename {obstacle.name}", () => obstacle.name = next);
        }

        /// <summary>
        /// Changes what the furniture is, taking on that kind's usual passability, and remembers the kind
        /// for the next piece placed. A name still following the old kind is renamed to match.
        /// </summary>
        public void SetObstacleKind(int index, ObstacleKind kind)
        {
            ObstacleKind = kind;

            var obstacle = GetObstacle(index);
            if (obstacle == null || obstacle.kind == kind) return;

            Edit("Object Kind", () =>
            {
                if (obstacle.name.StartsWith(Obstacle.DefaultName(obstacle.kind), StringComparison.Ordinal))
                    obstacle.name = NextObstacleName(kind, index);

                obstacle.kind = kind;
                obstacle.blocksVacuum = Obstacle.DefaultBlocks(kind);
            });
        }

        public void SetObstacleBlocks(int index, bool blocks)
        {
            var obstacle = GetObstacle(index);
            if (obstacle == null || obstacle.kind == ObstacleKind.Cat || obstacle.blocksVacuum == blocks) return;

            Edit(blocks ? "Block Vacuum" : "Let Vacuum Pass", () => obstacle.blocksVacuum = blocks);
        }

        /// <summary>For drags and sliders: call <see cref="Checkpoint"/> first and <see cref="Commit"/> after.</summary>
        public void MoveObstacleLive(int index, Vector2 center)
        {
            var obstacle = GetObstacle(index);
            if (obstacle == null) return;

            float rotation = obstacle.rotation;
            if (obstacle.kind == ObstacleKind.Counter)
            {
                var candidate = obstacle.Clone();
                candidate.center = center;
                if (TryFitCounterToWall(candidate, obstacle.center, out Vector2 fittedCenter, out float fittedRotation))
                {
                    center = fittedCenter;
                    rotation = fittedRotation;
                }
            }

            if (obstacle.kind == ObstacleKind.Stairs)
                SnapStairsToWall(obstacle, center, obstacle.center, out center, out rotation);
            else
                center = SnapObstacleToWall(obstacle, center, obstacle.size, rotation, obstacle.center);
            if (obstacle.center == center && Mathf.Approximately(obstacle.rotation, rotation)) return;
            if (OverlapsWall(obstacle, center, obstacle.size, rotation)) return;
            obstacle.center = center;
            obstacle.rotation = rotation;
            NotifyLiveChange();
        }

        public void SetObstacleSizeLive(int index, Vector2 size)
        {
            var obstacle = GetObstacle(index);
            if (obstacle == null) return;

            size = Vector2.Max(size, Vector2.one * Obstacle.MinSize);
            Vector2 center = obstacle.center;
            float rotation = obstacle.rotation;
            if (obstacle.kind == ObstacleKind.Stairs)
            {
                SnapStairsToWall(obstacle, center, center, out center, out rotation, size, rotation);
            }
            if (OverlapsWall(obstacle, center, size, rotation)) return;
            obstacle.center = center;
            obstacle.rotation = rotation;
            obstacle.size = size;
            NotifyLiveChange();
        }

        public void SetObstacleRotationLive(int index, float degrees)
        {
            var obstacle = GetObstacle(index);
            if (obstacle == null) return;

            float rotation = Mathf.Repeat(degrees, 360f);
            Vector2 center = obstacle.center;
            if (obstacle.kind == ObstacleKind.Stairs)
            {
                SnapStairsToWall(obstacle, center, center, out center, out rotation, obstacle.size, rotation);
            }
            if (OverlapsWall(obstacle, center, obstacle.size, rotation)) return;
            obstacle.center = center;
            obstacle.rotation = rotation;
            NotifyLiveChange();
        }

        /// <summary>Moves and resizes together, as a handle drag does. Sizes are clamped to <see cref="Obstacle.MinSize"/>.</summary>
        public void SetObstacleBoundsLive(int index, Vector2 center, Vector2 size)
        {
            var obstacle = GetObstacle(index);
            if (obstacle == null) return;

            size = Vector2.Max(size, Vector2.one * Obstacle.MinSize);
            float rotation = obstacle.rotation;
            if (obstacle.kind == ObstacleKind.Stairs)
            {
                SnapStairsToWall(obstacle, center, obstacle.center, out center, out rotation, size, obstacle.rotation);
            }
            if (OverlapsWall(obstacle, center, size, rotation)) return;
            obstacle.center = center;
            obstacle.rotation = rotation;
            obstacle.size = size;
            NotifyLiveChange();
        }

        bool OverlapsWall(Obstacle obstacle) =>
            obstacle != null && OverlapsWall(obstacle, obstacle.center, obstacle.size, obstacle.rotation);

        bool OverlapsWall(Obstacle obstacle, Vector2 center, Vector2 size, float rotation)
        {
            if (obstacle == null) return false;
            var candidate = obstacle.Clone();
            candidate.center = center;
            candidate.size = size;
            candidate.rotation = rotation;
            return LevelGeometry.FootprintOverlapsWall(Level, candidate.Corners());
        }

        // Grid snapping can skip the exact wall-contact position, so pull a nearby parallel edge onto the wall face.
        Vector2 SnapObstacleToWall(
            Obstacle obstacle, Vector2 center, Vector2 size, float rotation, Vector2 preferredCenter)
        {
            if (obstacle == null) return center;

            var candidate = obstacle.Clone();
            candidate.center = center;
            candidate.size = size;
            candidate.rotation = rotation;
            var corners = candidate.Corners();
            float snapDistance = snapEnabled && snapToGrid
                ? Mathf.Min(snapIncrement * 0.5f + 1e-4f, 0.25f)
                : 0.03f;
            float wallHalfThickness = Level.WallThickness * 0.5f;
            float bestDistance = float.PositiveInfinity;
            Vector2 bestCenter = center;

            foreach (var wall in LevelGeometry.CollectWallSegments(Level))
            {
                Vector2 wallVector = wall.b - wall.a;
                float wallLength = wallVector.magnitude;
                if (wallLength < 1e-4f) continue;

                Vector2 wallDirection = wallVector / wallLength;
                Vector2 wallNormal = new Vector2(-wallDirection.y, wallDirection.x);
                float centerSide = Vector2.Dot(center - wall.a, wallNormal);
                if (Mathf.Abs(centerSide) < 1e-4f)
                    centerSide = Vector2.Dot(preferredCenter - wall.a, wallNormal);
                if (Mathf.Abs(centerSide) < 1e-4f) continue;
                float side = Mathf.Sign(centerSide);
                float nearestEdgeDistance = float.PositiveInfinity;
                float nearestCorrection = 0f;

                for (int i = 0; i < corners.Count; i++)
                {
                    Vector2 edgeStart = corners[i];
                    Vector2 edgeEnd = corners[(i + 1) % corners.Count];
                    Vector2 edgeVector = edgeEnd - edgeStart;
                    float edgeLength = edgeVector.magnitude;
                    if (edgeLength < 1e-4f ||
                        Mathf.Abs(Vector2.Dot(edgeVector / edgeLength, wallDirection)) < 0.995f)
                        continue;

                    float startAlongWall = Vector2.Dot(edgeStart - wall.a, wallDirection);
                    float endAlongWall = Vector2.Dot(edgeEnd - wall.a, wallDirection);
                    float overlap = Mathf.Min(Mathf.Max(startAlongWall, endAlongWall), wallLength) -
                        Mathf.Max(Mathf.Min(startAlongWall, endAlongWall), 0f);
                    if (overlap < 0.05f) continue;

                    float edgeDistance = side * (
                        Vector2.Dot(edgeStart - wall.a, wallNormal) +
                        Vector2.Dot(edgeEnd - wall.a, wallNormal)) * 0.5f;
                    if (edgeDistance >= nearestEdgeDistance) continue;

                    nearestEdgeDistance = edgeDistance;
                    nearestCorrection = wallHalfThickness - edgeDistance;
                }

                float distance = Mathf.Abs(nearestCorrection);
                if (nearestEdgeDistance == float.PositiveInfinity ||
                    distance > snapDistance || distance >= bestDistance)
                    continue;

                bestDistance = distance;
                bestCenter = center + wallNormal * (side * nearestCorrection);
            }

            return bestCenter;
        }

        /// <summary>
        /// Turns a counter's long side along the nearest wall and puts its back edge flush against the wall's face.
        /// A counter dropped on the wall's centerline goes to the side <paramref name="preferredCenter"/> is on (where a
        /// drag started), as other furniture does; with no side to go by, to the side with floor, else the left of the
        /// wall as drawn.
        /// </summary>
        bool TryFitCounterToWall(Obstacle counter, Vector2 preferredCenter, out Vector2 center, out float rotation)
        {
            center = counter.center;
            rotation = counter.rotation;

            float baseSnapDistance = snapEnabled && snapToGrid
                ? Mathf.Min(snapIncrement * 0.5f + 1e-4f, 0.25f)
                : 0.03f;
            float wallHalfThickness = Level.WallThickness * 0.5f;
            float bestDistance = float.PositiveInfinity;
            bool fitted = false;

            foreach (var wall in LevelGeometry.CollectWallSegments(Level))
            {
                Vector2 wallVector = wall.b - wall.a;
                float wallLength = wallVector.magnitude;
                if (wallLength < 1e-4f) continue;

                Vector2 wallDirection = wallVector / wallLength;
                Vector2 wallNormal = new Vector2(-wallDirection.y, wallDirection.x);
                Vector2 offset = counter.center - wall.a;
                float alongWall = Vector2.Dot(offset, wallDirection);
                float centerSide = Vector2.Dot(offset, wallNormal);

                float nextRotation = counter.rotation;
                float depth;
                if (counter.size.x >= counter.size.y)
                {
                    nextRotation = counter.rotation + Mathf.DeltaAngle(counter.rotation,
                        Mathf.Atan2(wallDirection.y, wallDirection.x) * Mathf.Rad2Deg);
                    depth = counter.size.y;
                }
                else
                {
                    nextRotation = counter.rotation + Mathf.DeltaAngle(counter.rotation,
                        Mathf.Atan2(wallDirection.y, wallDirection.x) * Mathf.Rad2Deg - 90f);
                    depth = counter.size.x;
                }

                float halfLength = Mathf.Max(counter.size.x, counter.size.y) * 0.5f;
                if (alongWall < -halfLength || alongWall > wallLength + halfLength) continue;

                float side;
                float preferredSide = Vector2.Dot(preferredCenter - wall.a, wallNormal);
                if (Mathf.Abs(centerSide) < 1e-4f && Mathf.Abs(preferredSide) >= 1e-4f)
                {
                    side = Mathf.Sign(preferredSide);
                }
                else if (Mathf.Abs(centerSide) < 1e-4f)
                {
                    bool positiveSideHasFloor = Level.RoomIndexAt(counter.center + wallNormal * 0.1f) >= 0;
                    bool negativeSideHasFloor = Level.RoomIndexAt(counter.center - wallNormal * 0.1f) >= 0;
                    side = positiveSideHasFloor != negativeSideHasFloor
                        ? (positiveSideHasFloor ? 1f : -1f)
                        : 1f;
                }
                else
                {
                    side = Mathf.Sign(centerSide);
                }

                float targetOffset = wallHalfThickness + depth * 0.5f;
                float distance = Mathf.Abs(Mathf.Abs(centerSide) - targetOffset);
                bool startsOnWallCenterline = Mathf.Abs(centerSide) < 1e-4f;
                if ((!startsOnWallCenterline && distance > baseSnapDistance) || distance >= bestDistance)
                    continue;

                Vector2 nextCenter = wall.a + wallDirection * alongWall + wallNormal * (side * targetOffset);
                var candidate = counter.Clone();
                candidate.center = nextCenter;
                candidate.rotation = nextRotation;
                if (LevelGeometry.FootprintOverlapsWall(Level, candidate.Corners())) continue;

                bestDistance = distance;
                center = nextCenter;
                rotation = nextRotation;
                fitted = true;
            }

            return fitted;
        }

        void SnapStairsToWall(
            Obstacle stairs, Vector2 center, Vector2 preferredCenter, out Vector2 snappedCenter,
            out float snappedRotation, Vector2? size = null, float? rotation = null)
        {
            snappedCenter = center;
            snappedRotation = rotation ?? stairs.rotation;
            var candidate = stairs.Clone();
            candidate.center = center;
            if (size.HasValue) candidate.size = size.Value;
            candidate.rotation = snappedRotation;
            float wallHalfThickness = Level.WallThickness * 0.5f;
            const float wallClearance = 0.01f;
            const float snapDistance = 1f;
            float bestDistance = float.PositiveInfinity;

            foreach (var wall in LevelGeometry.CollectWallSegments(Level))
            {
                Vector2 wallVector = wall.b - wall.a;
                float wallLength = wallVector.magnitude;
                if (wallLength < 1e-4f) continue;

                Vector2 wallDirection = wallVector / wallLength;
                Vector2 wallNormal = new Vector2(-wallDirection.y, wallDirection.x);
                float centerSide = Vector2.Dot(center - wall.a, wallNormal);
                if (Mathf.Abs(centerSide) < 1e-4f)
                    centerSide = Vector2.Dot(preferredCenter - wall.a, wallNormal);
                if (Mathf.Abs(centerSide) < 1e-4f)
                {
                    bool positiveHasFloor = Level.RoomIndexAt(center + wallNormal * 0.1f) >= 0;
                    bool negativeHasFloor = Level.RoomIndexAt(center - wallNormal * 0.1f) >= 0;
                    centerSide = positiveHasFloor != negativeHasFloor
                        ? (positiveHasFloor ? 1f : -1f)
                        : -1f;
                }

                float side = Mathf.Sign(centerSide);
                float wallAngle = Mathf.Atan2(wallDirection.y, wallDirection.x) * Mathf.Rad2Deg;
                float stairAngle = candidate.size.x >= candidate.size.y ? wallAngle : wallAngle - 90f;
                candidate.rotation = Mathf.Repeat(stairAngle, 360f);
                candidate.center = center;
                var corners = candidate.Corners();
                float nearestEdgeDistance = float.PositiveInfinity;

                for (int i = 0; i < corners.Count; i++)
                {
                    Vector2 edgeStart = corners[i];
                    Vector2 edgeEnd = corners[(i + 1) % corners.Count];
                    Vector2 edgeVector = edgeEnd - edgeStart;
                    float edgeLength = edgeVector.magnitude;
                    if (edgeLength < 1e-4f ||
                        Mathf.Abs(Vector2.Dot(edgeVector / edgeLength, wallDirection)) < 0.995f)
                        continue;

                    float startAlongWall = Vector2.Dot(edgeStart - wall.a, wallDirection);
                    float endAlongWall = Vector2.Dot(edgeEnd - wall.a, wallDirection);
                    float overlap = Mathf.Min(Mathf.Max(startAlongWall, endAlongWall), wallLength) -
                        Mathf.Max(Mathf.Min(startAlongWall, endAlongWall), 0f);
                    if (overlap < 0.05f) continue;

                    float edgeDistance = side * (
                        Vector2.Dot(edgeStart - wall.a, wallNormal) +
                        Vector2.Dot(edgeEnd - wall.a, wallNormal)) * 0.5f;
                    nearestEdgeDistance = Mathf.Min(nearestEdgeDistance, edgeDistance);
                }

                if (nearestEdgeDistance == float.PositiveInfinity) continue;
                float correction = wallHalfThickness + wallClearance - nearestEdgeDistance;
                float distance = Mathf.Abs(correction);
                if (distance > snapDistance || distance >= bestDistance) continue;

                bestDistance = distance;
                snappedCenter = center + wallNormal * (side * correction);
                snappedRotation = candidate.rotation;
            }
        }

        public int FindObstacle(Vector2 point) => Level.ObstacleIndexAt(point);

        // ---------------------------------------------------------------- queries

        public string NameOfRoom(int index)
        {
            var room = Level.GetRoom(index);
            return room != null ? room.name : "Outside";
        }

        public string DoorwayTitle(Doorway doorway) =>
            doorway == null ? string.Empty : $"{NameOfRoom(doorway.roomA)} ↔ {NameOfRoom(doorway.roomB)}";

        /// <summary>
        /// Snaps onto nearby room corners first (so rooms can share exact edges), then onto the
        /// optional alignment grid. <paramref name="zoom"/> is canvas pixels per metre.
        /// A <paramref name="skipRoom"/> with <paramref name="skipVertex"/> of -1 ignores that whole room.
        /// </summary>
        /// <summary>
        /// Where a click at <paramref name="point"/> lands: a room corner within reach, else (with
        /// <paramref name="toWalls"/>) a point on a room's wall within reach, else the alignment grid.
        /// <paramref name="toWalls"/> is for points that shape a room (outline corners, a rectangle's corners, a
        /// dragged corner): a room drawn against another room's wall then shares it exactly. Without it, the grid
        /// point beside a wall that isn't on the grid (a dragged or slanted wall) fell a little inside the other room,
        /// and the room was refused as overlapping. The point on the wall is the grid point moved onto the wall, so
        /// it stays lined up with the grid where it can. Corners and walls both follow "snap to corners"; the room
        /// being edited (<paramref name="skipRoom"/>) never attracts its own points.
        /// </summary>
        public Vector2 Snap(Vector2 point, float zoom, int skipRoom = -1, int skipVertex = -1, bool toWalls = false)
        {
            if (!snapEnabled) return point;

            if (snapToVertices)
            {
                float best = HandlePixels * 1.4f / zoom;
                Vector2 result = point;
                bool found = false;

                for (int r = 0; r < Level.Rooms.Count; r++)
                {
                    var room = Level.Rooms[r];
                    if (room == null) continue;
                    if (r == skipRoom && skipVertex < 0) continue;

                    for (int v = 0; v < room.outline.Count; v++)
                    {
                        if (r == skipRoom && v == skipVertex) continue;

                        float distance = Vector2.Distance(room.outline[v], point);
                        if (distance > best) continue;

                        best = distance;
                        result = room.outline[v];
                        found = true;
                    }
                }

                if (found) return result;

                if (toWalls && TryNearestWall(point, HandlePixels * 1.4f / zoom, skipRoom, out Vector2 wallA, out Vector2 wallB))
                {
                    Poly2D.DistanceToSegment(SnapToGridStep(point), wallA, wallB, out float t);
                    return Vector2.Lerp(wallA, wallB, t);
                }
            }

            return SnapToGridStep(point);
        }

        /// <summary>The room edge nearest <paramref name="point"/> within <paramref name="reach"/>, skipping one room.</summary>
        bool TryNearestWall(Vector2 point, float reach, int skipRoom, out Vector2 a, out Vector2 b)
        {
            a = b = default;
            float best = reach;
            bool found = false;
            for (int r = 0; r < Level.Rooms.Count; r++)
            {
                var room = Level.Rooms[r];
                if (room == null || r == skipRoom || room.outline == null || room.outline.Count < 2) continue;

                for (int v = 0; v < room.outline.Count; v++)
                {
                    Vector2 start = room.outline[v], end = room.outline[(v + 1) % room.outline.Count];
                    float distance = Poly2D.DistanceToSegment(point, start, end, out _);
                    if (distance > best) continue;

                    best = distance;
                    a = start;
                    b = end;
                    found = true;
                }
            }
            return found;
        }

        /// <summary>Rounds to the alignment grid when grid snapping is on, ignoring room corners.</summary>
        public Vector2 SnapToGridStep(Vector2 point)
        {
            if (!snapEnabled || !snapToGrid || snapIncrement <= 0f) return point;

            return new Vector2(
                Mathf.Round(point.x / snapIncrement) * snapIncrement,
                Mathf.Round(point.y / snapIncrement) * snapIncrement);
        }

        bool TryFitDoorwayToWall(int roomIndex, Vector2 point, float requestedWidth, out Vector2 center, out float width)
        {
            center = point;
            width = requestedWidth;

            var room = Level.GetRoom(roomIndex);
            if (room == null || !TryFindEdge(room, point, 1f, out int edge, out _)) return false;

            Vector2 start = room.EdgeStart(edge);
            Vector2 end = room.EdgeEnd(edge);
            float length = Vector2.Distance(start, end);
            if (length < MinDoorwayWidth) return false;

            width = Mathf.Min(Mathf.Clamp(requestedWidth, MinDoorwayWidth, MaxDoorwayWidth), length);
            Poly2D.DistanceToSegment(point, start, end, out float t);
            float halfSpan = width * 0.5f / length;
            center = Vector2.Lerp(start, end, Mathf.Clamp(t, halfSpan, 1f - halfSpan));
            return true;
        }

        public int FindVertex(int roomIndex, Vector2 point, float tolerance)
        {
            var room = Level.GetRoom(roomIndex);
            if (room == null) return -1;

            int best = -1;
            float bestDistance = tolerance;
            for (int v = 0; v < room.outline.Count; v++)
            {
                float distance = Vector2.Distance(room.outline[v], point);
                if (distance > bestDistance) continue;
                bestDistance = distance;
                best = v;
            }
            return best;
        }

        public int FindDoorway(Vector2 point, float tolerance)
        {
            for (int i = 0; i < Level.Doorways.Count; i++)
            {
                var doorway = Level.Doorways[i];
                if (doorway != null && Vector2.Distance(doorway.center, point) <= tolerance) return i;
            }
            return -1;
        }

        public int FindWallStroke(Vector2 point, float tolerance)
        {
            for (int i = 0; i < Level.WallStrokes.Count; i++)
            {
                var stroke = Level.WallStrokes[i];
                if (stroke == null) continue;
                if (Poly2D.DistanceToSegment(point, stroke.a, stroke.b, out _) <= tolerance) return i;
            }
            return -1;
        }

        public static bool TryFindEdge(Room room, Vector2 point, float tolerance, out int edgeIndex, out Vector2 onEdge)
        {
            edgeIndex = -1;
            onEdge = point;
            if (room == null || !room.IsValid) return false;

            float best = tolerance;
            int count = room.outline.Count;

            for (int e = 0; e < count; e++)
            {
                Vector2 a = room.outline[e];
                Vector2 b = room.outline[(e + 1) % count];

                float distance = Poly2D.DistanceToSegment(point, a, b, out float t);
                if (distance > best) continue;

                best = distance;
                edgeIndex = e;
                onEdge = Vector2.Lerp(a, b, t);
            }

            return edgeIndex >= 0;
        }

        /// <summary>Nearest room edge to a point, across every room.</summary>
        public bool TryFindAnyEdge(Vector2 point, float tolerance, out int roomIndex, out int edgeIndex, out Vector2 onEdge)
        {
            roomIndex = -1;
            edgeIndex = -1;
            onEdge = point;

            float best = tolerance;

            for (int r = 0; r < Level.Rooms.Count; r++)
            {
                var room = Level.Rooms[r];
                if (room == null || !room.IsValid) continue;

                int count = room.outline.Count;
                for (int e = 0; e < count; e++)
                {
                    Vector2 a = room.outline[e];
                    Vector2 b = room.outline[(e + 1) % count];

                    float distance = Poly2D.DistanceToSegment(point, a, b, out float t);
                    if (distance > best) continue;

                    best = distance;
                    roomIndex = r;
                    edgeIndex = e;
                    onEdge = Vector2.Lerp(a, b, t);
                }
            }

            return roomIndex >= 0;
        }

        /// <summary>Distance to the closest room edge, and that edge's direction.</summary>
        public float NearestWall(Vector2 point, out Vector2 direction)
        {
            float best = float.MaxValue;
            direction = Vector2.right;

            foreach (var room in Level.Rooms)
            {
                if (room == null || !room.IsValid) continue;

                int count = room.outline.Count;
                for (int e = 0; e < count; e++)
                {
                    Vector2 a = room.outline[e];
                    Vector2 b = room.outline[(e + 1) % count];

                    float distance = Poly2D.DistanceToSegment(point, a, b, out _);
                    if (distance >= best || (b - a).sqrMagnitude < 1e-8f) continue;

                    best = distance;
                    direction = (b - a).normalized;
                }
            }

            return best;
        }

        /// <summary>
        /// Pulls a point onto the closest room edge and reports the two closest rooms, which
        /// become the doorway's endpoints. Room B stays -1 for a wall onto the outside.
        /// </summary>
        public Vector2 SnapToNearestWall(Vector2 point, out int roomA, out int roomB)
        {
            roomA = -1;
            roomB = -1;

            if (!TryFindAnyEdge(point, 1f, out _, out _, out Vector2 bestPoint)) return point;

            // Distances are measured from the snapped point, so both rooms sharing a wall qualify.
            var perRoom = new List<KeyValuePair<int, float>>();
            for (int i = 0; i < Level.Rooms.Count; i++)
            {
                var room = Level.Rooms[i];
                if (room == null || !room.IsValid) continue;

                float roomBest = float.MaxValue;
                int count = room.outline.Count;
                for (int e = 0; e < count; e++)
                {
                    float distance = Poly2D.DistanceToSegment(
                        bestPoint, room.outline[e], room.outline[(e + 1) % count], out _);
                    if (distance < roomBest) roomBest = distance;
                }

                perRoom.Add(new KeyValuePair<int, float>(i, roomBest));
            }

            perRoom.Sort((x, y) => x.Value.CompareTo(y.Value));
            float tolerance = Level.DoorwaySnapDistance;

            if (perRoom.Count > 0 && perRoom[0].Value <= tolerance) roomA = perRoom[0].Key;
            if (perRoom.Count > 1 && perRoom[1].Value <= tolerance) roomB = perRoom[1].Key;

            return bestPoint;
        }

        /// <summary>A dialog message naming the rooms the vacuum can escape from, or null when there are none.</summary>
        public static string DescribeOpenings(LevelData level)
        {
            var names = new List<string>();
            foreach (var opening in LevelGeometry.FindOpenings(level))
            {
                var room = level.GetRoom(opening.roomIndex);
                string name = room != null && !string.IsNullOrEmpty(room.name) ? room.name : "A room";
                if (!names.Contains(name)) names.Add(name);
            }

            if (names.Count == 0) return null;
            return $"{string.Join(", ", names)} {(names.Count == 1 ? "has" : "have")} a gap in the outside wall wide enough for the vacuum. " +
                   "It will drive out of the floor plan and keep going, and the run will be meaningless. Add the missing wall to fix it.";
        }

        /// <summary>Everything that would stop the level playing the way it looks.</summary>
        public List<LevelIssue> Validate()
        {
            var issues = new List<LevelIssue>();

            for (int i = 0; i < Level.Rooms.Count; i++)
            {
                var room = Level.Rooms[i];
                if (room == null) continue;

                if (!room.IsValid)
                    issues.Add(new LevelIssue { severity = IssueSeverity.Error, roomIndex = i, message = $"{room.name} has fewer than 3 corners." });
                else if (!Poly2D.IsSimple(room.outline))
                    issues.Add(new LevelIssue { severity = IssueSeverity.Error, roomIndex = i, message = $"{room.name}'s outline crosses itself." });
            }

            var leakyRooms = new HashSet<int>();
            foreach (var opening in LevelGeometry.FindOpenings(Level))
            {
                if (!leakyRooms.Add(opening.roomIndex)) continue;
                issues.Add(new LevelIssue
                {
                    severity = IssueSeverity.Error,
                    roomIndex = opening.roomIndex,
                    message = $"{NameOfRoom(opening.roomIndex)} has an open wall to the outside. The vacuum will drive out and keep going.",
                });
            }

            foreach (var doorway in Level.Doorways)
            {
                if (doorway == null) continue;
                if (NearestWall(doorway.center, out _) <= Level.DoorwaySnapDistance) continue;

                issues.Add(new LevelIssue { severity = IssueSeverity.Warning, roomIndex = -1, message = "A doorway isn't on a wall, so it opens nothing." });
            }

            foreach (var obstacle in Level.Obstacles)
            {
                if (obstacle == null) continue;

                if (LevelGeometry.FootprintOverlapsWall(Level, obstacle.Corners()))
                    issues.Add(new LevelIssue
                    {
                        severity = IssueSeverity.Critical,
                        roomIndex = -1,
                        message = $"Critical: {obstacle.name} overlaps a wall. Clear the collision before starting a simulation.",
                    });

                if (LevelGeometry.SpawnOverlapsFurniture(Level, obstacle))
                    issues.Add(new LevelIssue
                    {
                        severity = IssueSeverity.Critical,
                        roomIndex = -1,
                        message = $"Critical: the vacuum starts inside {obstacle.name}. Move the vacuum or the furniture before starting a simulation.",
                    });

                if (Level.RoomIndexAt(obstacle.center) < 0)
                    issues.Add(new LevelIssue { severity = IssueSeverity.Warning, roomIndex = -1, message = $"{obstacle.name} isn't inside any room." });
            }

            if (Level.Rooms.Count == 0)
            {
                issues.Add(new LevelIssue { severity = IssueSeverity.Warning, roomIndex = -1, message = "Draw a room to get started." });
            }
            else if (Level.RoomIndexAt(Level.RobotSpawn) < 0)
            {
                issues.Add(new LevelIssue { severity = IssueSeverity.Warning, roomIndex = -1, message = "The vacuum starts outside every room." });
            }
            else
            {
                foreach (int index in Level.UnreachableRooms())
                    issues.Add(new LevelIssue { severity = IssueSeverity.Warning, roomIndex = index, message = $"No doorway path to {NameOfRoom(index)}." });
            }

            return issues;
        }
    }
}
