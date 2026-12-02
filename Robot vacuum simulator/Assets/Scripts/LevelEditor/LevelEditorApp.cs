using System;
using System.Collections.Generic;
using System.IO;
using RobotVacuum.Level;
using RobotVacuum.Sim;
using UnityEngine;
using UnityEngine.UIElements;

namespace RobotVacuum.LevelEditor
{
    /// <summary>
    /// The in-game level editor. Drop this on an empty GameObject and press Play: it builds its own
    /// UI Toolkit panel, shows the floor-plan library, and lets the player draw, save and run levels.
    /// Nothing here depends on the Unity Editor, so it ships in player builds as-is.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class LevelEditorApp : MonoBehaviour
    {
        [Tooltip("Floor coverings rooms can use. Left empty, the built-in six-covering palette is used.")]
        [SerializeField] FloorPalette palette;

        [Tooltip("Optional level assets offered as starting points under New floor plan.")]
        [SerializeField] LevelData[] templates = Array.Empty<LevelData>();

        [Tooltip("Multiplies the UI size on top of the screen's DPI scaling.")]
        [SerializeField, Range(0.6f, 2f)] float uiScale = 1f;

        /// <summary>A drawing tool: its rail button, its tooltip, and the steps the tool guide walks through.</summary>
        sealed class ToolInfo
        {
            public EditorTool tool;
            public IconKind icon;
            public string name;
            public string key;
            public string summary;
            public string[] steps;
            public string tip;
        }

        static readonly ToolInfo[] Tools =
        {
            new ToolInfo
            {
                tool = EditorTool.Select, icon = IconKind.Select, name = "Select", key = "V",
                summary = "Pick, move and reshape rooms, doorways and furniture.",
                steps = new[]
                {
                    "Click a room, doorway or piece of furniture to select it. Its settings open in the panel on the right.",
                    "Drag it to move it.",
                    "Drag a corner to reshape a room, or drag the middle of a side to add a corner.",
                    "Right-click for more: duplicate, delete, add or remove walls.",
                },
                tip = "Delete removes the selection · Esc deselects · hold Space and drag to pan",
            },
            new ToolInfo
            {
                tool = EditorTool.Rect, icon = IconKind.Rect, name = "Rectangle room", key = "R",
                summary = "Draw a rectangular room with walls on every side.",
                steps = new[]
                {
                    "Press on the canvas where one corner should go.",
                    "Drag to the opposite corner. The size shows next to the cursor.",
                    "Let go to create the room, then choose its floor covering in the panel.",
                },
                tip = "Hold Shift for a square without grid snapping",
            },
            new ToolInfo
            {
                tool = EditorTool.Pen, icon = IconKind.Pen, name = "Pen room", key = "P",
                summary = "Draw a room of any shape, one corner at a time.",
                steps = new[]
                {
                    "Click to place each corner of the room in turn.",
                    "Close the shape by clicking the first corner again, or press Enter (needs 3 or more corners).",
                    "Choose the new room's floor covering in the panel.",
                },
                tip = "Backspace removes the last corner · Esc cancels the room",
            },
            new ToolInfo
            {
                tool = EditorTool.Wall, icon = IconKind.Wall, name = "Walls", key = "W",
                summary = "Remove or restore room walls, or draw free-standing walls.",
                steps = new[]
                {
                    "Click a room's side to remove its wall. Click it again to put the wall back.",
                    "Remove the wall between two touching rooms to join them into one open space.",
                    "Drag across open floor to draw a free-standing wall or partition.",
                },
                tip = "Never leave an outside side without a wall: the vacuum will drive straight out",
            },
            new ToolInfo
            {
                tool = EditorTool.Doorway, icon = IconKind.Doorway, name = "Doorway", key = "D",
                summary = "Cut an opening in a wall so the vacuum can pass between rooms.",
                steps = new[]
                {
                    "Click on a wall that two rooms share, where the door should be.",
                    "Select the doorway to change its width in the panel.",
                    "Rooms with no doorway path from the vacuum's start stay dirty; the level checks list them.",
                },
                tip = "A doorway in an outside wall leads nowhere and lets the vacuum escape",
            },
            new ToolInfo
            {
                tool = EditorTool.Spawn, icon = IconKind.Spawn, name = "Vacuum start", key = "S",
                summary = "Choose where the vacuum begins each run.",
                steps = new[]
                {
                    "Click inside a room to put the vacuum's dock there.",
                    "Keep it clear of furniture so the vacuum can drive away.",
                },
                tip = "Every run, including restarts, begins from this spot",
            },
            new ToolInfo
            {
                tool = EditorTool.Obstacle, icon = IconKind.Obstacle, name = "Objects", key = "O",
                summary = "Add furniture, boxes and pets for the vacuum to work around.",
                steps = new[]
                {
                    "Choose what to place (sofa, bed, table, cat…) in the panel on the right.",
                    "Drag on the floor to size it, or just click to drop it at its usual size.",
                    "Select it later to move, resize or rotate it, or to let the vacuum pass underneath.",
                },
                tip = "Floor under solid furniture is left out of the coverage score",
            },
        };

        const string ToolGuidePrefsKey = "RobotVacuum.ShowToolGuide";

        VisualElement root;
        PanelSettings panelSettings;
        FloorPalette runtimePalette;
        VisualElement app;
        OverlayLayer overlay;
        LibraryView library;

        // Editor screen, rebuilt per session.
        EditorSession session;
        VisualElement editorScreen;
        FloorPlanCanvas canvas;
        InspectorPanel inspector;
        TextField nameField;
        VisualElement statusChip;
        Label statusLabel;
        VisualElement issuesChip;
        VisualElement undoButton;
        VisualElement redoButton;
        Label hintLabel;
        VisualElement toolGuide;
        VisualElement guideToggle;
        Label coordsLabel;
        Label zoomLabel;
        VisualElement gridToggle;
        VisualElement pointsToggle;
        Label snapLabel;
        readonly Dictionary<EditorTool, VisualElement> toolButtons = new Dictionary<EditorTool, VisualElement>();

        LevelRun run;

        // Shared with the Configuration screen and the simulator.
        static VacuumSettings VacuumConfig => SimConfig.Vacuum;

        FloorPalette Palette => palette != null ? palette : runtimePalette;

        // ---------------------------------------------------------------- lifecycle

        void Start()
        {
            if (palette == null) runtimePalette = FloorPalette.CreateDefault();

            CreatePanel();

            // Coming back from the simulator reopens the floor plan that was playing.
            string returning = SimLauncher.TakeReturnPath();
            if (!string.IsNullOrEmpty(returning) && File.Exists(returning)) OpenLevel(returning);
            else ShowLibrary();
        }

        void OnDestroy()
        {
            run?.Stop();
            CloseSession();

            if (runtimePalette != null)
            {
                foreach (var floor in runtimePalette.Entries) Destroy(floor);
                Destroy(runtimePalette);
            }

            if (panelSettings != null) Destroy(panelSettings);
        }

        void OnApplicationQuit()
        {
            // Losing work to a closed window is worse than an unexpected save.
            if (session != null && session.IsDirty) TrySave(false);
        }

        void CreatePanel()
        {
            root = UiPanel.Create(transform, "Level Editor UI", uiScale, out panelSettings);

            app = Ui.Div(root, "le-app");
            overlay = new OverlayLayer();

            library = new LibraryView(Palette);
            library.OpenRequested += OpenLevel;
            library.NewRequested += ShowNewLevelMenu;
            library.CardMenuRequested += ShowCardMenu;
            library.HomeRequested += () => SimLauncher.OpenStartScreen();
            library.ImportRequested += ShowImportMenu;

            // Keyboard events go to the focused element, or the panel root when nothing has focus,
            // so listen on the panel root during trickle-down to see both.
            root.RegisterCallback<AttachToPanelEvent>(_ => HookKeyboard(root));
            if (root.panel != null) HookKeyboard(root);
        }

        bool keyboardHooked;

        void HookKeyboard(VisualElement root)
        {
            if (keyboardHooked || root.panel == null) return;
            keyboardHooked = true;

            root.panel.visualTree.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            root.panel.visualTree.RegisterCallback<KeyUpEvent>(OnKeyUp, TrickleDown.TrickleDown);
        }

        void ShowScreen(VisualElement screen)
        {
            app.Clear();
            if (screen != null) app.Add(screen);
            app.Add(overlay);
        }

        // ---------------------------------------------------------------- library

        void ShowLibrary()
        {
            library.Refresh();
            ShowScreen(library);
        }

        void ShowNewLevelMenu(VisualElement anchor)
        {
            var entries = new List<MenuEntry>
            {
                MenuEntry.Item("Blank room", () => CreateLevel(LevelSnapshot.DefaultName, SampleLevels.PopulateBlank), IconKind.Rect),
                MenuEntry.Item("Sample apartment", () => CreateLevel("Sample apartment", SampleLevels.PopulateApartment), IconKind.Grid),
            };

            bool headed = false;
            foreach (var template in templates)
            {
                if (template == null) continue;
                if (!headed)
                {
                    entries.Add(MenuEntry.Separator());
                    entries.Add(MenuEntry.Heading("TEMPLATES"));
                    headed = true;
                }

                var captured = template;
                entries.Add(MenuEntry.Item(captured.name, () => CreateLevel(captured.name, level =>
                    LevelSnapshot.FromLevel(captured, captured.name).ApplyTo(level)), IconKind.Duplicate));
            }

            overlay.ShowMenuBelow(anchor, entries);
        }

        void CreateLevel(string wantedName, Action<LevelData> populate)
        {
            var snapshot = LevelSnapshot.Create(UniqueLevelName(wantedName), populate);

            try
            {
                OpenLevel(LevelLibrary.Create(snapshot));
            }
            catch (Exception exception)
            {
                ReportError("Couldn't create the floor plan", exception);
            }
        }

        string UniqueLevelName(string wanted)
        {
            var taken = new List<string>();
            foreach (var entry in library.Entries) taken.Add(entry.level.name);
            return LevelLibrary.UniqueName(wanted, taken);
        }

        void ShowCardMenu(LevelLibrary.Entry entry, VisualElement anchor)
        {
            overlay.ShowMenuBelow(anchor, new List<MenuEntry>
            {
                MenuEntry.Item("Open", () => OpenLevel(entry.path), IconKind.Select),
                MenuEntry.Item("Simulate", () => SimulateLevel(entry.level, entry.path), IconKind.Play),
                MenuEntry.Item("Duplicate", () => DuplicateLevel(entry), IconKind.Duplicate),
                MenuEntry.Item("Version history…", () =>
                {
                    OpenLevel(entry.path);
                    if (session != null) ShowHistory();
                }, IconKind.Undo),
                MenuEntry.Item("Export…", () => ExportLevel(entry.level), IconKind.Save),
                MenuEntry.Separator(),
                MenuEntry.Item("Delete…", () => ConfirmDeleteLevel(entry), IconKind.Trash, danger: true),
            });
        }

        void ExportLevel(LevelSnapshot level)
        {
            try
            {
                string path = FloorPlanFiles.Export(level, Palette);
                if (path != null)
                    overlay.Toast($"Exported to {path}", "Show", () => FloorPlanFiles.Reveal(Path.GetDirectoryName(path)));
            }
            catch (Exception exception)
            {
                overlay.Toast($"Couldn't export: {exception.Message}");
            }
        }

        /// <summary>Import offers the furnished sample houses first, then floor plan files.</summary>
        void ShowImportMenu(VisualElement anchor)
        {
            var entries = new List<MenuEntry> { MenuEntry.Heading("SAMPLE HOUSES") };
            foreach (var plan in SampleLevels.HousePlans)
            {
                var captured = plan;
                entries.Add(MenuEntry.Item(captured.Name, () => ImportHousePlan(captured), IconKind.Grid));
            }

            entries.Add(MenuEntry.Separator());
            entries.Add(MenuEntry.Item("From a file…", ImportLevels, IconKind.Plus));
            overlay.ShowMenuBelow(anchor, entries);
        }

        void ImportHousePlan(SampleLevels.HousePlan plan)
        {
            try
            {
                var entry = LevelLibrary.AddHousePlan(plan);
                library.Refresh();
                overlay.Toast($"Added {entry.level.name} to your floor plans. {plan.Description}.", "Open", () => OpenLevel(entry.path));
            }
            catch (Exception exception)
            {
                ReportError("Couldn't add the sample house", exception);
            }
        }

        void ImportLevels()
        {
            var paths = FloorPlanFiles.PickImports("Import floor plan");
            if (paths.Count == 0)
            {
                if (!Application.isEditor)
                    overlay.Toast($"Put floor plan .json files in {FloorPlanFiles.ImportFolder}, then press Import again.",
                        "Show folder", () => FloorPlanFiles.Reveal(FloorPlanFiles.ImportFolder));
                return;
            }

            int imported = 0;
            var problems = new List<string>();
            foreach (string path in paths)
            {
                var level = FloorPlanFiles.Import(path, Palette, out string problem);
                if (level == null)
                {
                    problems.Add(string.IsNullOrEmpty(problem) ? $"{System.IO.Path.GetFileName(path)} couldn't be read." : problem);
                    continue;
                }

                var taken = new List<string>();
                foreach (var entry in LevelLibrary.LoadAll()) taken.Add(entry.level.name);
                level.name = LevelLibrary.UniqueName(level.name, taken);
                LevelLibrary.Create(level, "Imported");
                FloorPlanFiles.MarkImported(path);
                imported++;
            }

            library.Refresh();
            string done = imported == 1 ? "Imported 1 floor plan" : $"Imported {imported} floor plans";
            if (problems.Count == 0)
            {
                if (imported > 0) overlay.Toast(done);
            }
            else
            {
                string failed = problems.Count == 1
                    ? problems[0]
                    : $"{problems.Count} files couldn't be imported: {string.Join(" ", problems)}";
                overlay.Toast(imported > 0 ? $"{done}. {failed}" : failed, durationMs: 8000);
            }
        }

        void DuplicateLevel(LevelLibrary.Entry entry)
        {
            try
            {
                var copy = LevelSnapshot.Parse(entry.level.ToJson(false));
                copy.name = UniqueLevelName(entry.level.name + " copy");
                LevelLibrary.Create(copy, $"Duplicated from “{entry.level.name}”");
                library.Refresh();
            }
            catch (Exception exception)
            {
                ReportError("Couldn't duplicate the floor plan", exception);
            }
        }

        void ConfirmDeleteLevel(LevelLibrary.Entry entry)
        {
            overlay.ShowDialog(
                $"Delete “{entry.level.name}”?",
                "This removes the floor plan and all its saved versions from this device. It can't be undone.",
                null,
                new DialogButton("Cancel", ButtonStyle.Ghost, null),
                new DialogButton("Delete", ButtonStyle.Danger, () =>
                {
                    try
                    {
                        LevelLibrary.Delete(entry.path);
                        library.Refresh();
                    }
                    catch (Exception exception)
                    {
                        ReportError("Couldn't delete the floor plan", exception);
                    }
                }));
        }

        // ---------------------------------------------------------------- session

        void OpenLevel(string path)
        {
            LevelSnapshot snapshot;
            try
            {
                snapshot = LevelLibrary.Read(path);
            }
            catch (Exception exception)
            {
                ReportError("Couldn't open the floor plan", exception);
                return;
            }

            if (snapshot == null)
            {
                overlay.Toast("That file isn't a readable floor plan.");
                return;
            }

            // A plan from before version history gets its id (and its current state as version 1) now.
            try
            {
                LevelLibrary.EnsureId(path, snapshot);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"Version history: couldn't start a history for '{path}': {exception.Message}");
            }

            CloseSession();
            session = new EditorSession(snapshot, Palette, path);
            session.DocumentChanged += RefreshDocumentState;
            session.LevelChanged += OnLevelChanged;
            session.ToolChanged += RefreshTools;
            session.OptionsChanged += RefreshViewBar;
            session.Notice += message => overlay.Toast(message);

            BuildEditorScreen();
            ShowScreen(editorScreen);
            canvas.Focus();
        }

        void CloseSession()
        {
            if (session == null) return;

            canvas?.Unbind();
            inspector?.Unbind();
            session.Dispose();

            session = null;
            canvas = null;
            inspector = null;
            editorScreen = null;
            toolButtons.Clear();
        }

        /// <summary>Back to the library, offering to save first when there are unsaved edits.</summary>
        void RequestCloseEditor()
        {
            if (session == null) return;

            if (!session.IsDirty)
            {
                CloseSession();
                ShowLibrary();
                return;
            }

            overlay.ShowDialog(
                "Save changes?",
                $"“{session.Name}” has edits that haven't been saved.",
                null,
                new DialogButton("Cancel", ButtonStyle.Ghost, null),
                new DialogButton("Don't save", ButtonStyle.Ghost, () =>
                {
                    CloseSession();
                    ShowLibrary();
                }),
                new DialogButton("Save", ButtonStyle.Primary, () =>
                {
                    if (!TrySave(false)) return;
                    CloseSession();
                    ShowLibrary();
                }));
        }

        bool TrySave(bool announce)
        {
            if (session == null) return false;

            try
            {
                session.Save();
                if (announce) overlay.Toast("Saved");
                return true;
            }
            catch (Exception exception)
            {
                ReportError("Couldn't save", exception);
                return false;
            }
        }

        /// <summary>The open floor plan's saved versions: compare, rename, restore.</summary>
        void ShowHistory()
        {
            if (session == null) return;
            var history = session.History;
            if (history == null)
            {
                overlay.Toast("This floor plan has no version history (it couldn't be given one when opened).");
                return;
            }

            var palette = Palette;
            VersionHistoryDialog.Show(overlay, new VersionHistoryDialog.Source
            {
                Name = $"“{session.Name}”",
                History = history,
                CurrentContent = () => session?.Serialize(true),
                UnsavedEdits = () => session != null ? session.UnsavedEdits : new List<string>(),
                Compare = (a, b) => LevelDiff.Compare(LevelSnapshot.Parse(a), LevelSnapshot.Parse(b), palette),
                Preview = json =>
                {
                    var level = LevelSnapshot.Parse(json);
                    return level != null ? new FloorMapView(level, palette) : null;
                },
                Restore = number => session != null && session.RestoreVersion(number),
                RestoredNote = "Undo puts it back; Save keeps it as a new version.",
            });
        }

        void ReportError(string title, Exception exception)
        {
            Debug.LogException(exception);
            string detail = exception is IOException || exception is UnauthorizedAccessException
                ? exception.Message
                : "Something went wrong. Details are in the log.";
            overlay.ShowDialog(title, detail, null, new DialogButton("OK", ButtonStyle.Primary, null));
        }

        // ---------------------------------------------------------------- editor screen

        void BuildEditorScreen()
        {
            editorScreen = Ui.Div(null, "le-screen");
            BuildTopBar(Ui.Div(editorScreen, "le-topbar"));

            var body = Ui.Div(editorScreen, "le-body");
            var stage = Ui.Div(body, "le-stage");

            canvas = new FloorPlanCanvas(session);
            canvas.ViewChanged += RefreshViewReadouts;
            canvas.ContextRequested += ShowCanvasMenu;
            stage.Add(canvas);

            BuildToolRail(Ui.Div(stage, "le-float le-toolrail"));
            toolGuide = Ui.Div(stage, "le-float le-toolguide");

            var hint = Ui.Div(stage, "le-float le-hint");
            hint.pickingMode = PickingMode.Ignore;
            hintLabel = Ui.Text(hint, string.Empty);
            hintLabel.pickingMode = PickingMode.Ignore;

            BuildViewBar(Ui.Div(stage, "le-float le-bar le-viewbar"));
            BuildZoomBar(Ui.Div(stage, "le-float le-bar le-zoombar"));
            var snapHelp = Ui.Text(stage, "Press Shift to enable/disable snapping · light on means snapping is off", "le-snap-help");
            snapHelp.pickingMode = PickingMode.Ignore;

            inspector = new InspectorPanel(session);
            inspector.FrameRoomRequested += index => canvas.FrameRoom(index);
            body.Add(inspector);

            RefreshDocumentState();
            RefreshTools();
            RefreshViewBar();
            RefreshViewReadouts();
        }

        void BuildTopBar(VisualElement bar)
        {
            Ui.IconButton(bar, IconKind.Back, "All floor plans", RequestCloseEditor, "le-btn--ghost");

            nameField = Ui.TextInput(bar, session.Name, value =>
            {
                if (string.IsNullOrWhiteSpace(value)) nameField.SetValueWithoutNotify(session.Name);
                else session.Rename(value);
            }, "le-name-input");
            nameField.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter) canvas.Focus();
            });

            statusChip = Ui.Div(bar, "le-status-chip");
            Ui.Div(statusChip, "le-status-chip__dot");
            statusLabel = Ui.Text(statusChip, string.Empty);

            Ui.Div(bar, "le-topbar__spacer");

            issuesChip = Ui.Button(bar, string.Empty, IconKind.Check, () =>
            {
                session.ClearSelection();
                inspector.Rebuild();
            }, "le-issues-chip");
            Ui.Tooltip(issuesChip, "Show level checks");

            Ui.Div(bar, "le-divider");
            undoButton = Ui.IconButton(bar, IconKind.Undo, $"Undo ({Shortcut("Z")})", () => session.Undo(), "le-btn--ghost");
            redoButton = Ui.IconButton(bar, IconKind.Redo, $"Redo ({Shortcut("⇧Z")})", () => session.Redo(), "le-btn--ghost");
            var history = Ui.Button(bar, "History", null, ShowHistory, "le-btn--ghost");
            Ui.Tooltip(history, "Saved versions of this floor plan: compare or restore them");
            Ui.Div(bar, "le-divider");

            Ui.Button(bar, "Save", IconKind.Save, () => TrySave(true), "le-btn--ghost");

            var preview = Ui.Button(bar, "Preview", IconKind.Spawn, StartRun, "le-btn--ghost");
            Ui.Tooltip(preview, "Quick test run without leaving the editor");

            var simulate = Ui.Button(bar, "Simulate", IconKind.Play, Simulate, "le-btn--primary");
            Ui.Tooltip(simulate, "Save, then open this floor plan in the simulator");
        }

        void BuildToolRail(VisualElement rail)
        {
            foreach (var entry in Tools)
            {
                var tool = entry.tool;
                var button = Ui.IconButton(rail, entry.icon, $"<b>{entry.name}</b>   {entry.key}\n{entry.summary}",
                    () => session.Tool = tool, "le-tool", TooltipSide.Right);
                toolButtons[tool] = button;
            }

            Ui.Div(rail, "le-toolrail__divider");
            guideToggle = Ui.IconButton(rail, IconKind.Help, "<b>Tool guide</b>\nShow or hide step-by-step help for the current tool.",
                () => SetToolGuideVisible(!ToolGuideVisible), "le-tool", TooltipSide.Right);
        }

        void BuildViewBar(VisualElement bar)
        {
            gridToggle = Ui.IconButton(bar, IconKind.Grid, "Show grid   G", () => session.ShowGrid = !session.ShowGrid,
                "le-toggle", TooltipSide.Above);
            Ui.Div(bar, "le-bar__divider");

            VisualElement stepButton = null;
            stepButton = Ui.Button(bar, string.Empty, null, () => ShowSnapStepMenu(stepButton), "le-toggle");
            snapLabel = stepButton.Q<Label>() ?? Ui.Text(stepButton, string.Empty, "le-btn__label");
            stepButton.RemoveFromClassList("le-btn--icon");
            Ui.Tooltip(stepButton, "Grid step", TooltipSide.Above);

            pointsToggle = Ui.IconButton(bar, IconKind.Points, "Snapping · press Shift to enable/disable · light on means snapping is on", session.ToggleSnapEnabled,
                "le-toggle", TooltipSide.Above);
        }

        void ShowSnapStepMenu(VisualElement anchor)
        {
            var entries = new List<MenuEntry> { MenuEntry.Heading("GRID STEP") };
            foreach (float step in EditorSession.SnapSteps)
            {
                float captured = step;
                var item = MenuEntry.Item(FormatStep(step), () =>
                {
                    session.SnapIncrement = captured;
                    session.SnapToGrid = true;
                    session.SnapEnabled = true;
                });
                item.isChecked = Mathf.Approximately(step, session.SnapIncrement);
                entries.Add(item);
            }

            var bounds = anchor.worldBound;
            overlay.ShowMenu(new Vector2(bounds.xMin, bounds.yMin - 6f - 34f * (entries.Count + 0.5f)), entries);
        }

        static string FormatStep(float step) => Ui.FormatStep(step);

        void BuildZoomBar(VisualElement bar)
        {
            coordsLabel = Ui.Text(bar, string.Empty, "le-coords");
            Ui.Div(bar, "le-bar__divider");

            VisualElement unitsButton = null;
            unitsButton = Ui.Button(bar, SimConfig.UseFeet ? "ft" : "m", null, () =>
            {
                SimConfig.UseFeet = !SimConfig.UseFeet;
                unitsButton.Q<Label>().text = SimConfig.UseFeet ? "ft" : "m";
                RefreshViewBar();
                RefreshViewReadouts();
                canvas.Invalidate();
                inspector.Rebuild();
            }, "le-zoom-label");
            Ui.Tooltip(unitsButton, "Units: switch between feet and metres everywhere", TooltipSide.Above);
            Ui.Div(bar, "le-bar__divider");
            Ui.IconButton(bar, IconKind.Minus, "Zoom out   −", () => canvas.ZoomBy(1f / 1.25f), null, TooltipSide.Above);

            var zoomButton = Ui.Button(bar, "100%", null, () => canvas.FrameAll(), "le-zoom-label");
            zoomLabel = zoomButton.Q<Label>();
            Ui.Tooltip(zoomButton, "Fit floor plan   F", TooltipSide.Above);

            Ui.IconButton(bar, IconKind.Plus, "Zoom in   +", () => canvas.ZoomBy(1.25f), null, TooltipSide.Above);
            Ui.IconButton(bar, IconKind.Fit, "Fit floor plan   F", () => canvas.FrameAll(), null, TooltipSide.Above);
        }

        // ---------------------------------------------------------------- refresh

        void OnLevelChanged(bool live)
        {
            if (!live) RefreshIssues();
        }

        void RefreshDocumentState()
        {
            if (session == null || editorScreen == null) return;

            if (nameField.focusController?.focusedElement != nameField) nameField.SetValueWithoutNotify(session.Name);

            statusChip.EnableInClassList("le-status-chip--dirty", session.IsDirty);
            statusLabel.text = session.IsDirty ? "Unsaved changes" : "Saved";

            undoButton.SetEnabled(session.CanUndo);
            redoButton.SetEnabled(session.CanRedo);
            RefreshIssues();
        }

        void RefreshIssues()
        {
            if (session == null || issuesChip == null) return;

            int count = session.Validate().Count;
            var icon = issuesChip.Q<IconElement>();
            var label = issuesChip.Q<Label>();

            if (label == null)
            {
                label = Ui.Text(issuesChip, string.Empty, "le-btn__label");
                issuesChip.RemoveFromClassList("le-btn--icon");
            }

            icon.Kind = count == 0 ? IconKind.Check : IconKind.Warning;
            label.text = count == 0 ? "Ready to run" : count == 1 ? "1 issue" : $"{count} issues";
            Ui.SetClass(issuesChip, "le-issues-chip--ok", count == 0);
            Ui.SetClass(issuesChip, "le-issues-chip--warn", count > 0);
        }

        void RefreshTools()
        {
            if (session == null) return;

            foreach (var pair in toolButtons)
                Ui.SetClass(pair.Value, "le-tool--active", pair.Key == session.Tool);

            RefreshHint();
            RefreshToolGuide();
        }

        static bool ToolGuideVisible
        {
            get { try { return PlayerPrefs.GetInt(ToolGuidePrefsKey, 1) == 1; } catch { return true; } }
        }

        void SetToolGuideVisible(bool visible)
        {
            PlayerPrefs.SetInt(ToolGuidePrefsKey, visible ? 1 : 0);
            RefreshToolGuide();
        }

        /// <summary>Fills the guide card with the steps for the active tool, or hides it.</summary>
        void RefreshToolGuide()
        {
            if (toolGuide == null || session == null) return;

            bool visible = ToolGuideVisible;
            Ui.SetVisible(toolGuide, visible);
            if (guideToggle != null) Ui.SetClass(guideToggle, "le-tool--active", visible);
            if (!visible) return;

            var info = Array.Find(Tools, t => t.tool == session.Tool);
            toolGuide.Clear();
            if (info == null) return;

            var header = Ui.Div(toolGuide, "le-toolguide__header");
            var tile = Ui.Div(header, "le-start__step-icon");
            tile.Add(new IconElement(info.icon));
            var titles = Ui.Div(header, "le-toolguide__titles");
            Ui.Text(titles, info.name, "le-toolguide__title");
            Ui.Text(titles, $"Shortcut {info.key}", "le-toolguide__key");
            Ui.IconButton(header, IconKind.Close, "Hide the tool guide", () => SetToolGuideVisible(false), "le-btn--ghost le-btn--small");

            Ui.Text(toolGuide, info.summary, "le-toolguide__summary");

            for (int i = 0; i < info.steps.Length; i++)
            {
                var step = Ui.Div(toolGuide, "le-toolguide__step");
                Ui.Text(step, (i + 1).ToString(), "le-toolguide__number");
                Ui.Text(step, info.steps[i], "le-toolguide__text");
            }

            if (!string.IsNullOrEmpty(info.tip)) Ui.Text(toolGuide, info.tip, "le-toolguide__tip");
        }

        void RefreshHint()
        {
            if (hintLabel == null) return;

            hintLabel.text = session.Tool switch
            {
                EditorTool.Select => "Drag rooms to move · drag corners to reshape · drag a midpoint to add a corner",
                EditorTool.Rect => "Drag to draw a room · press Shift to toggle snapping · hold Shift to draw a square",
                EditorTool.Pen => canvas != null && canvas.PenPointCount >= 3
                    ? "Click the first point or press Enter to finish · Backspace removes a point"
                    : "Click to place corners",
                EditorTool.Wall => "Click a side to remove or restore its wall · drag in open space to draw a wall · press Shift to toggle snapping",
                EditorTool.Doorway => "Click on a wall to cut a doorway",
                EditorTool.Spawn => "Click to set where the vacuum starts",
                EditorTool.Obstacle => $"Drag to size a {Obstacle.DefaultName(session.ObstacleKind).ToLowerInvariant()}, or click to drop one · change the kind in the panel",
                _ => string.Empty,
            };
        }

        void RefreshViewBar()
        {
            if (session == null || gridToggle == null) return;

            Ui.SetClass(gridToggle, "le-toggle--on", session.ShowGrid);
            Ui.SetClass(pointsToggle, "le-toggle--on", session.SnapEnabled);
            snapLabel.text = FormatStep(session.SnapIncrement);
            snapLabel.parent.SetEnabled(session.SnapToGrid);
            RefreshHint(); // the object hint names the selected kind
        }

        void RefreshViewReadouts()
        {
            if (canvas == null) return;

            zoomLabel.text = $"{canvas.ZoomPercent}%";
            var p = canvas.CursorLevel;
            coordsLabel.text = canvas.CursorInside ? Ui.FormatPoint(p) : string.Empty;

            if (session.Tool == EditorTool.Pen) RefreshHint();
        }

        // ---------------------------------------------------------------- context menu

        void ShowCanvasMenu(Vector2 panelPosition, Vector2 point)
        {
            var level = session.Level;
            float grab = EditorSession.HandlePixels / canvas.Zoom;
            var entries = new List<MenuEntry>();

            int obstacleIndex = level.ObstacleIndexAt(point);
            if (obstacleIndex >= 0)
            {
                var obstacle = level.Obstacles[obstacleIndex];
                session.SelectObstacle(obstacleIndex);

                entries.Add(MenuEntry.Heading(obstacle.name.ToUpperInvariant()));
                var passItem = MenuEntry.Item("Vacuum can pass under", () => session.SetObstacleBlocks(obstacleIndex, !obstacle.blocksVacuum));
                passItem.isChecked = !obstacle.blocksVacuum;
                entries.Add(passItem);
                entries.Add(MenuEntry.Separator());
                entries.Add(MenuEntry.Item("Duplicate", () => session.DuplicateObstacle(obstacleIndex), IconKind.Duplicate, Shortcut("D")));
                entries.Add(MenuEntry.Item("Delete object", () => session.DeleteObstacle(obstacleIndex), IconKind.Trash, "⌫", danger: true));

                overlay.ShowMenu(panelPosition, entries);
                return;
            }

            int roomIndex = session.SelectedRoomData != null && session.SelectedRoomData.Contains(point)
                ? session.SelectedRoom
                : level.RoomIndexAt(point);
            var room = level.GetRoom(roomIndex);

            if (room != null)
            {
                entries.Add(MenuEntry.Heading(room.name.ToUpperInvariant()));

                int vertex = session.FindVertex(roomIndex, point, grab * 1.5f);
                if (vertex >= 0)
                {
                    entries.Add(MenuEntry.Item("Delete corner", () => session.RemoveVertex(roomIndex, vertex), IconKind.Minus,
                        enabled: room.outline.Count > 3));
                }
                else if (EditorSession.TryFindEdge(room, point, grab * 2f, out int edge, out Vector2 onEdge))
                {
                    entries.Add(MenuEntry.Item("Add corner here", () => session.InsertVertex(roomIndex, edge, onEdge), IconKind.Plus));
                }

                if (session.TryFindAnyEdge(point, grab * 3f, out int wallRoom, out int wallEdge, out _))
                {
                    bool present = level.Rooms[wallRoom].HasWall(wallEdge);
                    entries.Add(MenuEntry.Item(present ? "Remove this wall" : "Restore this wall",
                        () => session.SetWall(wallRoom, wallEdge, !present), present ? IconKind.WallsOff : IconKind.WallsOn));
                }

                entries.Add(MenuEntry.Item("Place object here",
                    () => session.AddObstacle(session.Snap(point, canvas.Zoom), Obstacle.DefaultSize(session.ObstacleKind)), IconKind.Obstacle));

                entries.Add(MenuEntry.Separator());
                entries.Add(MenuEntry.Heading("FLOOR"));
                entries.Add(MenuEntry.Custom(close => BuildSwatchRow(roomIndex, room.floorIndex, close)));
                entries.Add(MenuEntry.Separator());

                int walls = session.WallCount(room);
                entries.Add(MenuEntry.Item("Add all walls", () => session.SetAllWalls(roomIndex, true), IconKind.WallsOn,
                    enabled: walls < room.EdgeCount));
                entries.Add(MenuEntry.Item("Remove all walls", () => session.SetAllWalls(roomIndex, false), IconKind.WallsOff,
                    enabled: walls > 0));
                entries.Add(MenuEntry.Separator());
                entries.Add(MenuEntry.Item("Duplicate", () => session.DuplicateRoom(roomIndex), IconKind.Duplicate, Shortcut("D")));
                entries.Add(MenuEntry.Item("Delete room", () => session.DeleteRoom(roomIndex), IconKind.Trash, "⌫", danger: true));
            }
            else
            {
                entries.Add(MenuEntry.Item("Draw rectangle room", () => session.Tool = EditorTool.Rect, IconKind.Rect, "R"));
                entries.Add(MenuEntry.Item("Draw pen room", () => session.Tool = EditorTool.Pen, IconKind.Pen, "P"));
                entries.Add(MenuEntry.Item("Start vacuum here", () => session.SetSpawn(session.Snap(point, canvas.Zoom)), IconKind.Spawn));
                entries.Add(MenuEntry.Item("Place object here",
                    () => session.AddObstacle(session.Snap(point, canvas.Zoom), Obstacle.DefaultSize(session.ObstacleKind)), IconKind.Obstacle));
                entries.Add(MenuEntry.Separator());
                entries.Add(MenuEntry.Item("Fit floor plan", canvas.FrameAll, IconKind.Fit, "F"));
            }

            overlay.ShowMenu(panelPosition, entries);
        }

        VisualElement BuildSwatchRow(int roomIndex, int current, Action close)
        {
            var row = Ui.Div(null, "le-menu__swatches");
            if (Palette == null) return row;

            for (int i = 0; i < Palette.Count; i++)
            {
                var floor = Palette.Get(i);
                if (floor != null && !floor.isFloor) continue;

                int index = i;
                var swatch = Ui.Swatch(row, Palette.ColorOf(i), i == current ? "le-menu__swatch le-menu__swatch--selected" : "le-menu__swatch");
                Ui.Tooltip(swatch, Palette.LabelOf(i), TooltipSide.Above);
                swatch.AddManipulator(new Clickable(() =>
                {
                    close();
                    session.SetRoomFloor(roomIndex, index);
                }));
            }

            return row;
        }

        // ---------------------------------------------------------------- keyboard

        static bool IsMac =>
            Application.platform == RuntimePlatform.OSXPlayer || Application.platform == RuntimePlatform.OSXEditor;

        static string Shortcut(string key) => IsMac ? $"⌘{key}" : $"Ctrl+{key.Replace("⇧", "Shift+")}";

        void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.None) return;
            if ((evt.keyCode == KeyCode.LeftShift || evt.keyCode == KeyCode.RightShift) && canvas != null)
                canvas.SetShiftKeyHeld(evt.keyCode, true);

            if (evt.keyCode == KeyCode.Escape && overlay.Dismiss())
            {
                evt.StopPropagation();
                return;
            }

            if (overlay.HasPopup) return;

            if (run != null)
            {
                if (evt.keyCode == KeyCode.Escape) { StopRun(); evt.StopPropagation(); }
                return;
            }

            if (session == null || editorScreen == null) return;

            bool typing = Ui.IsTyping(root.panel);
            if (HandleCommandShortcut(evt, typing) || (!typing && HandleEditorKey(evt)))
                evt.StopPropagation();
        }

        void OnKeyUp(KeyUpEvent evt)
        {
            if (evt.keyCode == KeyCode.Space && canvas != null) canvas.SpaceHeld = false;
            if ((evt.keyCode == KeyCode.LeftShift || evt.keyCode == KeyCode.RightShift) && canvas != null)
                canvas.SetShiftKeyHeld(evt.keyCode, false);
        }

        bool HandleCommandShortcut(KeyDownEvent evt, bool typing)
        {
            if (!evt.actionKey) return false;

            switch (evt.keyCode)
            {
                case KeyCode.S:
                    if (typing) canvas.Focus();
                    TrySave(true);
                    return true;

                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    StartRun();
                    return true;
            }

            if (typing) return false;

            switch (evt.keyCode)
            {
                case KeyCode.Z when evt.shiftKey:
                case KeyCode.Y:
                    session.Redo();
                    return true;

                case KeyCode.Z:
                    session.Undo();
                    return true;

                case KeyCode.D:
                    if (session.SelectedRoom >= 0) session.DuplicateRoom(session.SelectedRoom);
                    else if (session.SelectedObstacle >= 0) session.DuplicateObstacle(session.SelectedObstacle);
                    return true;

                default:
                    return false;
            }
        }

        bool HandleEditorKey(KeyDownEvent evt)
        {
            if (evt.ctrlKey || evt.commandKey || evt.altKey) return false;

            switch (evt.keyCode)
            {
                case KeyCode.V: session.Tool = EditorTool.Select; return true;
                case KeyCode.R: session.Tool = EditorTool.Rect; return true;
                case KeyCode.P: session.Tool = EditorTool.Pen; return true;
                case KeyCode.W: session.Tool = EditorTool.Wall; return true;
                case KeyCode.D: session.Tool = EditorTool.Doorway; return true;
                case KeyCode.S: session.Tool = EditorTool.Spawn; return true;
                case KeyCode.O: session.Tool = EditorTool.Obstacle; return true;
                case KeyCode.G: session.ShowGrid = !session.ShowGrid; return true;
                case KeyCode.F: canvas.FrameAll(); return true;

                case KeyCode.Equals:
                case KeyCode.KeypadPlus:
                    canvas.ZoomBy(1.25f);
                    return true;

                case KeyCode.Minus:
                case KeyCode.KeypadMinus:
                    canvas.ZoomBy(1f / 1.25f);
                    return true;

                case KeyCode.Space:
                    canvas.SpaceHeld = true;
                    return true;

                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    return canvas.ClosePen();

                case KeyCode.Escape:
                    if (canvas.CancelInteraction()) return true;
                    if (session.HasSelection) { session.ClearSelection(); return true; }
                    if (session.Tool != EditorTool.Select) { session.Tool = EditorTool.Select; return true; }
                    return false;

                case KeyCode.Backspace:
                case KeyCode.Delete:
                    if (canvas.RemoveLastPenPoint()) return true;
                    if (!session.HasSelection) return false;
                    session.DeleteSelection();
                    return true;

                default:
                    return false;
            }
        }

        // ---------------------------------------------------------------- simulator

        /// <summary>Saves the open floor plan, then plays it in the simulation scene.</summary>
        void Simulate()
        {
            if (session == null) return;
            if (!CanStartSimulation()) return;

            var snapshot = LevelSnapshot.Parse(session.Serialize());
            if (!HasRooms(snapshot)) return;
            RunChecks.ConfirmThen(overlay, RunChecks.Problems(session.Level), () => SimulateChecked(snapshot));
        }

        void SimulateChecked(LevelSnapshot snapshot)
        {
            // Loading the simulator tears down this scene, and the session with it.
            if (session.IsDirty && !TrySave(false)) return;

            SimulateLevelChecked(snapshot, session.FilePath);
        }

        void SimulateLevel(LevelSnapshot snapshot, string path)
        {
            if (!HasRooms(snapshot)) return;
            RunChecks.ConfirmThen(overlay, RunChecks.Problems(snapshot), () => SimulateLevelChecked(snapshot, path));
        }

        void SimulateLevelChecked(LevelSnapshot snapshot, string path)
        {
            // Only the serialized palette asset outlives this scene; the built-in one is destroyed with it,
            // so leave it out and let the launcher supply its own.
            if (!SimLauncher.Simulate(snapshot, palette, path))
                overlay.Toast("The simulator scene isn't in the build's scene list.");
        }

        bool HasRooms(LevelSnapshot snapshot)
        {
            if (snapshot != null && snapshot.ValidRoomCount > 0) return true;

            overlay.Toast("Draw a room before running the vacuum.");
            return false;
        }

        // ---------------------------------------------------------------- run mode

        void StartRun()
        {
            if (session == null || run != null) return;
            if (!CanStartSimulation()) return;

            if (session.Level.Rooms.Count == 0)
            {
                overlay.Toast("Draw a room before running the vacuum.");
                return;
            }

            RunChecks.ConfirmThen(overlay, RunChecks.Problems(session.Level), () =>
            {
                SimConfig.CommitVersion("Before a run"); // the settings this run uses are in the history
                BeginRun();
            });
        }

        bool CanStartSimulation()
        {
            var criticalIssues = session.Validate().FindAll(issue => issue.severity == IssueSeverity.Critical);
            if (criticalIssues.Count == 0) return true;

            var explanations = new List<string>();
            foreach (var issue in criticalIssues) explanations.Add(issue.message);

            overlay.ShowDialog(
                "Critical warning: collision detected",
                "You can't start a simulation until every piece of furniture is clear of the walls and the vacuum.\n\n" +
                string.Join("\n", explanations),
                null,
                new DialogButton("OK", ButtonStyle.Danger, null));
            return false;
        }

        void BeginRun()
        {
            overlay.CloseMenu();
            run = new LevelRun(session.Level);

            VacuumConfig.ApplyTo(run.Robot, run.Battery);

            ShowScreen(BuildRunHud());
            app.AddToClassList("le-app--running");
        }

        void StopRun()
        {
            if (run == null) return;

            run.Stop();
            run = null;
            app.RemoveFromClassList("le-app--running");

            ShowScreen(editorScreen);
            canvas.Focus();
        }

        VisualElement BuildRunHud()
        {
            var screen = Ui.Div(null, "le-screen");
            screen.pickingMode = PickingMode.Ignore;

            var bar = Ui.Div(screen, "le-float le-run-bar");
            Ui.Button(bar, "Stop", IconKind.Stop, StopRun, "le-btn--ghost");
            Ui.IconButton(bar, IconKind.Undo, "Restart", () => run?.Restart(), "le-btn--ghost");

            Ui.Text(bar, "Speed", "le-field-label");
            var simSpeed = new ValueSlider(1f, SimulationSpeed.MaxPlaybackSpeed, 1f, value => $"{value:0.##}×", true);
            simSpeed.ValueChanged += value => run?.SetSpeed(value);
            Ui.Tooltip(simSpeed, "Simulation speed");
            bar.Add(simSpeed);

            var pauseButton = Ui.IconButton(bar, IconKind.Pause, "Pause or resume the simulation",
                () => run?.TogglePause(), "le-btn--ghost");
            if (run != null) run.PauseStateChanged += paused =>
            {
                pauseButton.Q<IconElement>().Kind = paused ? IconKind.Play : IconKind.Pause;
            };

            VisualElement settingsButton = null;
            settingsButton = Ui.Button(bar, "Settings", IconKind.Spawn, () => ShowVacuumSettings(settingsButton), "le-btn--ghost");
            Ui.Tooltip(settingsButton, "Vacuum speed and battery");

            var live = Ui.Div(bar, "le-run-live");
            Ui.Div(live, "le-run-live__dot");
            Ui.Text(live, session.Name);

            var runtime = Ui.RunStat(bar, "Runtime");
            var speed = Ui.RunStat(bar, "Speed");
            var battery = Ui.RunStat(bar, "Battery");
            var distance = Ui.RunStat(bar, "Distance");
            var surface = Ui.RunStat(bar, "Surface");
            var blocked = Ui.RunStat(bar, "Blocked");
            blocked.text = Ui.FormatArea(session.Level.BlockedFloorArea());
            var cleaned = Ui.RunStat(bar, "Cleaned");

            float offFloorSince = -1f;
            screen.schedule.Execute(() =>
            {
                if (run == null) return;
                var robot = run.Robot;

                // A vacuum that drove out through an open wall would go on forever; stop and say why.
                if (robot != null && !run.IsPaused && LevelGeometry.IsOffFloor(session.Level, robot.LevelPosition))
                {
                    if (offFloorSince < 0f) offFloorSince = Time.time;
                    else if (Time.time - offFloorSince >= 0.5f)
                    {
                        offFloorSince = -1f;
                        run.TogglePause();
                        overlay.ShowDialog("The vacuum escaped",
                            "It drove out through a gap in an outside wall and will keep going forever. Add the missing wall, then run it again.",
                            null,
                            new DialogButton("Restart", ButtonStyle.Ghost, () =>
                            {
                                run?.Restart();
                                if (run != null && run.IsPaused) run.TogglePause();
                            }),
                            new DialogButton("Stop and fix", ButtonStyle.Primary, StopRun));
                    }
                }
                else offFloorSince = -1f;

                runtime.text = VacuumSettings.FormatDuration(run.Elapsed);
                speed.text = VacuumConfig.FormatSpeed(robot != null ? robot.SpeedMetersPerSecond : 0f);

                if (run.Battery != null)
                {
                    battery.text = VacuumSettings.FormatBattery(run.Battery.CurrentCharge, run.Battery.Capacity);
                    Ui.SetClass(battery, "le-run-stat__value--warn",
                        VacuumSettings.IsBatteryLow(run.Battery.CurrentCharge, run.Battery.Capacity));
                }

                distance.text = Ui.FormatLength(robot != null ? robot.DistanceTravelled : 0f);
                var floor = robot != null ? robot.CurrentFloor : null;
                surface.text = floor != null ? floor.Label : "—";
                cleaned.text = run.Cleaning != null && run.Cleaning.Grid != null ? $"{run.Cleaning.CoveragePercent:0.0}%" : "—";
            }).Every(150);

            return screen;
        }

        void ShowVacuumSettings(VisualElement anchor)
        {
            if (run == null) return;

            overlay.ShowMenuBelow(anchor, new List<MenuEntry>
            {
                MenuEntry.Heading("VACUUM"),
                MenuEntry.Custom(_ => BuildVacuumSettings(anchor)),
            });
        }

        VisualElement BuildVacuumSettings(VisualElement anchor)
        {
            var settings = VacuumConfig;
            var panel = Ui.Div(null, "le-run-settings");

            var units = new Segmented(new[] { "m/s", "ft/s" }, settings.useFeet ? 1 : 0);
            units.SelectionChanged += index =>
            {
                settings.useFeet = index == 1;
                SimConfig.Save();
                ShowVacuumSettings(anchor); // rebuild so the slider read-outs switch unit too
            };
            panel.Add(units);

            AddVacuumSetting(panel, "Drive speed", 0.05f, 2f, settings.driveSpeed, settings.FormatSpeed, v => settings.driveSpeed = v)
                .InputScale = Ui.LengthInputScale;
            AddVacuumSetting(panel, "Reverse speed", 0.05f, 1.5f, settings.reverseSpeed, settings.FormatSpeed, v => settings.reverseSpeed = v)
                .InputScale = Ui.LengthInputScale;
            AddVacuumSetting(panel, "Turn speed", 30f, 720f, settings.turnSpeed, v => $"{v:0} °/s", v => settings.turnSpeed = v);
            AddVacuumSetting(panel, "Battery capacity", 10f, Battery.MaxCapacity, settings.batteryCapacity, VacuumSettings.FormatCapacity,
                v => settings.batteryCapacity = v);
            Ui.Text(panel, "Changing battery capacity recharges the vacuum.", "le-empty-hint");

            return panel;
        }

        ValueSlider AddVacuumSetting(VisualElement parent, string label, float min, float max, float value,
            Func<float, string> format, Action<float> store)
        {
            Ui.Text(parent, label, "le-field-label");

            var slider = new ValueSlider(min, max, value, format, true) { Label = label };
            slider.ValueChanged += next =>
            {
                store(next);
                SimConfig.Save();
                if (run != null) VacuumConfig.ApplyTo(run.Robot, run.Battery);
            };
            parent.Add(slider);
            return slider;
        }
    }

    /// <summary>
    /// A live simulation of the level being edited: builds the floor meshes and wall colliders,
    /// drops in the vacuum, and frames an orthographic camera. <see cref="Stop"/> puts everything back.
    /// </summary>
    public sealed class LevelRun
    {
        readonly LevelData level;
        readonly GameObject root;
        readonly Camera camera;
        readonly bool createdCamera;
        readonly CameraState savedCamera;
        readonly float savedTimeScale;
        readonly float savedMaximumDeltaTime;
        readonly float startTime;
        readonly List<MovingCat> cats;
        float playbackSpeed = 1f;
        bool isPaused;

        public event Action<bool> PauseStateChanged;

        struct CameraState
        {
            public bool orthographic;
            public float orthographicSize;
            public Vector3 position;
            public Quaternion rotation;
            public CameraClearFlags clearFlags;
            public Color background;
        }

        public LevelRun(LevelData level)
        {
            this.level = level;
            savedTimeScale = Time.timeScale;
            savedMaximumDeltaTime = Time.maximumDeltaTime;
            startTime = Time.time;

            root = new GameObject("Level Run");
            var levelObject = new GameObject("Level");
            levelObject.transform.SetParent(root.transform, false);
            var renderer = levelObject.AddComponent<LevelRenderer>();
            renderer.Level = level;

            // The robot finds the renderer in Awake, so the level must exist first.
            var robotObject = new GameObject("Vacuum Robot");
            robotObject.transform.SetParent(root.transform, false);
            Robot = robotObject.AddComponent<VacuumRobot>();
            Robot.ShapeKind = SimConfig.Vacuum.shape;
            Battery = robotObject.GetComponent<Battery>();
            Robot.AlgorithmId = SimConfig.RunSettings.algorithmId;
            // The run's configured seed (a fresh one when "new random seed every run" is on), not the default.
            Robot.Seed = SimConfig.ToRunSettings().Resolved().seed;

            // Coverage tracking and its heatmap, as in the simulation scene.
            Cleaning = robotObject.AddComponent<VacuumCleaningController>();
            var heatmap = new GameObject("Coverage Heatmap");
            heatmap.transform.SetParent(root.transform, false);
            heatmap.AddComponent<CoverageHeatmapRenderer>();

            // ResetToSpawn rebuilds Robot.RandomSource from the seed, so the cats draw their seeds after it.
            Robot.ResetToSpawn();
            cats = MovingCat.SpawnPlacedCats(renderer, root.transform, Robot.RandomSource);

            camera = Camera.main;
            if (camera == null)
            {
                camera = new GameObject("Run Camera").AddComponent<Camera>();
                camera.transform.SetParent(root.transform, false);
                createdCamera = true;
            }
            else
            {
                savedCamera = new CameraState
                {
                    orthographic = camera.orthographic,
                    orthographicSize = camera.orthographicSize,
                    position = camera.transform.position,
                    rotation = camera.transform.rotation,
                    clearFlags = camera.clearFlags,
                    background = camera.backgroundColor,
                };
            }

            FrameCamera();
        }

        public VacuumRobot Robot { get; }
        public VacuumCleaningController Cleaning { get; }
        public Battery Battery { get; }
        public float Elapsed => (Time.time - startTime);
        public bool IsPaused => isPaused;

        void FrameCamera()
        {
            SimLauncher.FrameCamera(camera, level.Bounds());
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.063f, 0.075f, 0.094f);
        }

        public void Restart()
        {
            if (Robot != null) Robot.ResetToSpawn();
            foreach (var cat in cats) if (cat != null && Robot != null) cat.ResetToSpawn(Robot.RandomSource);
            if (Cleaning != null) Cleaning.ResetCoverage();
        }

        public void SetSpeed(float multiplier)
        {
            playbackSpeed = SimulationSpeed.ClampPlaybackSpeed(multiplier);
            if (!isPaused) SimulationSpeed.Apply(playbackSpeed, savedMaximumDeltaTime);
        }

        public void TogglePause()
        {
            isPaused = !isPaused;
            if (isPaused) Time.timeScale = 0f;
            else SimulationSpeed.Apply(playbackSpeed, savedMaximumDeltaTime);
            PauseStateChanged?.Invoke(isPaused);
        }

        public void Stop()
        {
            PauseStateChanged = null;
            Time.timeScale = savedTimeScale;
            Time.maximumDeltaTime = savedMaximumDeltaTime;

            if (!createdCamera && camera != null)
            {
                camera.orthographic = savedCamera.orthographic;
                camera.orthographicSize = savedCamera.orthographicSize;
                camera.transform.SetPositionAndRotation(savedCamera.position, savedCamera.rotation);
                camera.clearFlags = savedCamera.clearFlags;
                camera.backgroundColor = savedCamera.background;
            }

            if (root != null) UnityEngine.Object.Destroy(root);
        }
    }
}
