using System;
using System.Collections.Generic;
using System.IO;
using RobotVacuum.Level;
using RobotVacuum.Sim;
using UnityEngine;
using UnityEngine.UIElements;

using AlgorithmCatalog = RobotVacuum.Sim.Control.AlgorithmCatalog;

namespace RobotVacuum.LevelEditor
{
    /// <summary>
    /// The start screen's Analysis page. On the left, every recorded run and batch experiment, each with a
    /// box to pick it for comparison. On the right, the selection's results, or the comparison of the picked
    /// runs. A single run shows its metrics, a replay you can scrub through, coverage over time, per-room
    /// coverage and the log of settings changed mid-run. A batch shows each algorithm's mean, variance and
    /// 95% confidence interval on identical seeds, an averaged heatmap and an averaged coverage curve. The
    /// comparison pools the picked runs per algorithm (or keeps each pick apart), ranks them on a chosen
    /// metric and says whether the leader is clearly best. Cloud and local headless campaigns are brought in with
    /// Import results (<see cref="CampaignImport"/>) and shown, and compared, the same way as batches.
    /// </summary>
    public sealed class AnalysisView : VisualElement
    {
        readonly OverlayLayer overlay;
        readonly FloorPalette palette;
        readonly VisualElement body;
        readonly Label subtitle;
        readonly VisualElement clearButton;
        readonly VisualElement reportButton;
        List<RunReport> runs = new List<RunReport>();
        List<BatchResult> batches = new List<BatchResult>();
        RunReport selectedRun;
        BatchResult selectedBatch;
        string batchAlgorithm;

        // Runs and batches picked for comparison, by id, and how the comparison is shown.
        readonly HashSet<string> picked = new HashSet<string>();
        bool comparing;

        // How the list is sorted (AnalysisSort); kept for the rest of the session, across visits to the page.
        static AnalysisSortOrder sortOrder = AnalysisSortOrder.Newest;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => sortOrder = AnalysisSortOrder.Newest;

        // The selected batch's statistical report (ComparativeReport), kept while the batch stays selected.
        int reportMetric;
        ComparativeReport cachedReport;
        string cachedReportKey;

        // The seed "Run again" uses, chosen beside the button; kept while the screen is open.
        enum RerunSeed { Reuse, Random, New }
        static readonly List<string> RerunSeedChoices = new List<string> { "Reuse current seed", "Use random seed", "Use new seed" };
        RerunSeed rerunSeed = RerunSeed.Reuse;
        int rerunNewSeed = 1;

        public event Action BackRequested;
        public event Action SimulateRequested;

        /// <summary>Run this floor plan again with the current configuration and this seed (chosen beside the button).</summary>
        public event Action<RunReport, int> RerunRequested;

        public event Action<string> EditRequested;

        /// <summary>Open the Configuration screen with this run's settings and seed loaded.</summary>
        public event Action<RunReport> ConfigureRunRequested;

        /// <summary>
        /// The seed choice beside "Run again": reuse this run's seed (the default, so the run repeats), draw a random
        /// one, or type a new one in the box, which is only editable for that choice.
        /// </summary>
        void BuildRerunSeed(VisualElement header, RunReport run)
        {
            var row = Ui.Div(header, "le-analysis-rerun");
            var mode = new DropdownField(RerunSeedChoices, (int)rerunSeed);
            mode.AddToClassList("le-analysis-rerun__mode");
            row.Add(mode);
            Ui.Tooltip(mode, $"Reuse current seed: {run.seed}, so the run repeats. Use random seed: a fresh one, drawn when you press Run again. Use new seed: the one in the box.");

            var seed = Ui.TextInput(row, rerunNewSeed.ToString(System.Globalization.CultureInfo.InvariantCulture), text =>
            {
                if (int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int value))
                    rerunNewSeed = value;
            }, "le-analysis-rerun__seed");
            seed.SetEnabled(rerunSeed == RerunSeed.New);
            Ui.Tooltip(seed, "The seed for \"Use new seed\"");

            mode.RegisterValueChangedCallback(_ =>
            {
                if (mode.index >= 0) rerunSeed = (RerunSeed)mode.index;
                seed.SetEnabled(rerunSeed == RerunSeed.New);
            });
        }

        int RerunSeedFor(RunReport run) => rerunSeed switch
        {
            RerunSeed.Random => Guid.NewGuid().GetHashCode() & int.MaxValue, // as RunSettings draws a fresh seed
            RerunSeed.New => rerunNewSeed,
            _ => run.seed,
        };

        public AnalysisView(OverlayLayer overlay, FloorPalette palette, string focusedId)
        {
            this.overlay = overlay;
            this.palette = palette;
            AddToClassList("le-screen");

            var header = Ui.PageHeader(this, "Analysis", "Start screen", () => BackRequested?.Invoke(), out subtitle);
            header.AddToClassList("le-analysis__topbar");
            var actions = Ui.Div(header, "le-analysis__actions");
            var folder = Ui.Button(actions, "Data folder", IconKind.Save,
                () => FloorPlanFiles.Reveal(Application.persistentDataPath), "le-btn--ghost");
            Ui.Tooltip(folder, "Open the folder holding every run's telemetry CSVs and replays, and each batch's results file and CSV");
            reportButton = Ui.Button(actions, "Full report", IconKind.Chart, ExportFullReport, "le-btn--ghost");
            Ui.Tooltip(reportButton, "Compare every recorded run and batch trial across algorithms and conditions with significance tests, and save the report (Markdown + CSV)");
            var import = Ui.Button(actions, "Import results", IconKind.Plus, () => CampaignImportView.Show(overlay, Reload), "le-btn--ghost");
            Ui.Tooltip(import, "Bring in a cloud campaign fetched with vacuumctl, or a local headless campaign");
            clearButton = Ui.Button(actions, "Clear history", IconKind.Trash, ConfirmClear, "le-btn--ghost");
            Ui.Button(actions, "Start simulation", IconKind.Play, () => SimulateRequested?.Invoke(), "le-btn--primary");

            body = Ui.Div(this, "le-analysis");
            Reload(focusedId);

            // A rescan can remove or bring back a run's algorithm: show its "no longer installed" mark as it is now.
            RegisterCallback<AttachToPanelEvent>(_ => AlgorithmCatalog.Changed += OnAlgorithmsChanged);
            RegisterCallback<DetachFromPanelEvent>(_ => AlgorithmCatalog.Changed -= OnAlgorithmsChanged);
        }

        void OnAlgorithmsChanged() => Rebuild();

        void Reload(string focusId)
        {
            // Batches first: loading them moves any batch trials still in the run history into batch files.
            batches = BatchArchive.LoadAll();
            runs = RunHistory.LoadAll();
            selectedRun = null;
            selectedBatch = null;
            picked.RemoveWhere(id => !runs.Exists(run => run.id == id) && !batches.Exists(batch => batch.batchId == id));
            if (picked.Count == 0) comparing = false;

            var focusedBatch = batches.Find(batch => batch.batchId == focusId);
            if (focusedBatch != null) SelectBatch(focusedBatch);
            else selectedRun = runs.Find(run => run.id == focusId);

            if (selectedRun == null && selectedBatch == null)
            {
                var newest = Entries();
                if (newest.Count > 0)
                {
                    if (newest[0].batch != null) SelectBatch(newest[0].batch);
                    else selectedRun = newest[0].single;
                }
            }

            int trials = 0;
            foreach (var batch in batches) trials += batch.trials.Count;
            subtitle.text = $"{(runs.Count == 1 ? "1 run" : $"{runs.Count} runs")}" +
                            (batches.Count > 0 ? $" · {batches.Count} batch{(batches.Count == 1 ? "" : "es")} of {trials} trials" : string.Empty) +
                            " · tick runs on one floor plan to compare them";
            Ui.SetVisible(clearButton, runs.Count > 0 || batches.Count > 0);
            Ui.SetVisible(reportButton, runs.Count > 0 || batches.Count > 0);
            cachedReport = null;
            Rebuild();
        }

        /// <summary>Single runs and batches together, in the list's sort order.</summary>
        List<CompareSource> Entries() => SortedEntries().ConvertAll(key => key.source);

        List<AnalysisSort.Key> SortedEntries()
        {
            var entries = new List<CompareSource>(runs.Count + batches.Count);
            foreach (var run in runs) entries.Add(CompareSource.Of(run));
            foreach (var batch in batches) entries.Add(CompareSource.Of(batch));
            return AnalysisSort.Sort(entries, sortOrder);
        }

        void SelectBatch(BatchResult batch)
        {
            selectedBatch = batch;
            selectedRun = null;
            if (batch.algorithms.Count > 0 && batch.Algorithm(batchAlgorithm) == null)
                batchAlgorithm = BatchStats.Summarise(batch.Reports())[0].algorithmId;
        }

        void Rebuild()
        {
            body.Clear();

            if (runs.Count == 0 && batches.Count == 0)
            {
                var empty = Ui.Div(body, "le-empty le-analysis__empty");
                var icon = new IconElement(IconKind.Chart);
                icon.AddToClassList("le-empty__icon");
                empty.Add(icon);
                Ui.Text(empty, "No runs yet", "le-empty__title");
                Ui.Text(empty, "Run a floor plan in the simulator and press Finish, start a batch experiment from a floor plan's card, " +
                               "or import a cloud or headless campaign with Import results. Results land here.",
                    "le-empty__text");
                Ui.Button(Ui.Div(empty, "le-empty__actions"), "Start simulation", IconKind.Play,
                    () => SimulateRequested?.Invoke(), "le-btn--primary");
                return;
            }

            var side = Ui.Div(body, "le-analysis__list");
            BuildCompareBar(side);
            BuildSortBar(side);

            var list = new ScrollView(ScrollViewMode.Vertical);
            list.AddToClassList("le-analysis__scroll");
            list.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            side.Add(list);

            var entries = SortedEntries();
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                string group = entry.Group(sortOrder);
                if (group != null && (i == 0 || !SameGroup(entries[i - 1].Group(sortOrder), group)))
                {
                    int count = 0;
                    for (int j = i; j < entries.Count && SameGroup(entries[j].Group(sortOrder), group); j++) count++;
                    Ui.Text(list, $"{group} · {count}", "le-analysis__group");
                }
                list.Add(entry.source.batch != null ? BuildBatchRow(entry.source.batch, entry) : BuildRunRow(entry.source.single, entry));
            }

            var detail = new ScrollView(ScrollViewMode.Vertical);
            detail.AddToClassList("le-analysis__detail");
            detail.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            body.Add(detail);

            var column = Ui.Div(detail, "le-page__column le-page__column--wide");
            if (comparing && picked.Count > 0) BuildCompare(column);
            else if (selectedBatch != null) BuildBatchDetail(column, selectedBatch);
            else if (selectedRun != null) BuildRunDetail(column, selectedRun);
        }

        // ---------------------------------------------------------------- list

        /// <summary>"Sort by" above the list: newest, oldest, house plan, algorithm, coverage, run time, battery or source.</summary>
        void BuildSortBar(VisualElement side)
        {
            var bar = Ui.Div(side, "le-analysis__sort");
            Ui.Text(bar, "Sort by", "le-analysis__sort-label");
            var labels = new List<string>();
            foreach (var order in AnalysisSort.Orders) labels.Add(AnalysisSort.Label(order));
            var choice = new DropdownField(labels, Math.Max(0, IndexOf(sortOrder)));
            choice.AddToClassList("le-analysis__sort-choice");
            bar.Add(choice);
            Ui.Tooltip(choice, "A batch sorts by its best algorithm: the one with the highest mean coverage, whose number its row shows");
            choice.RegisterValueChangedCallback(_ =>
            {
                if (choice.index < 0 || AnalysisSort.Orders[choice.index] == sortOrder) return;
                sortOrder = AnalysisSort.Orders[choice.index];
                Rebuild();
            });
        }

        // House plans and algorithms sort ignoring case, so "Ranch house" and "ranch house" share one heading.
        static bool SameGroup(string a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);

        static int IndexOf(AnalysisSortOrder order)
        {
            for (int i = 0; i < AnalysisSort.Orders.Count; i++)
                if (AnalysisSort.Orders[i] == order) return i;
            return -1;
        }

        /// <summary>The number on the right of a row: what the list is sorted by when that's run time or battery, else coverage.</summary>
        static void RowValue(VisualElement row, AnalysisSort.Key key)
        {
            if (sortOrder == AnalysisSortOrder.RunTime && !double.IsNaN(key.seconds))
                Ui.Text(row, VacuumSettings.FormatDuration((float)key.seconds), "le-run-row__value");
            else if (sortOrder == AnalysisSortOrder.BatteryUsed && !double.IsNaN(key.battery))
                Ui.Text(row, $"{key.battery:0} units", "le-run-row__value");
            else if (!double.IsNaN(key.coverage))
                Ui.Text(row, $"{key.coverage:0.0}%", $"le-run-row__value le-tone-text--{CoverageTone((float)key.coverage)}");
        }

        /// <summary>The bar above the list: which floor plan is being compared, how much is ticked, and Compare.</summary>
        void BuildCompareBar(VisualElement side)
        {
            var bar = Ui.Div(side, "le-analysis__compare-bar");
            var sources = PickedSources();
            var text = Ui.Div(bar, "le-analysis__compare-text");

            if (sources.Count == 0)
            {
                Ui.Text(text, "Tick runs or batches on one floor plan to compare them", "le-analysis__compare-hint");
                return;
            }

            int runCount = 0;
            foreach (var source in sources) runCount += source.RunCount;
            Ui.Text(text, sources[0].LevelName, "le-analysis__compare-plan");
            Ui.Text(text, $"{sources.Count} picked · {(runCount == 1 ? "1 run" : $"{runCount} runs")}", "le-analysis__compare-hint");

            Ui.IconButton(bar, IconKind.Close, "Untick everything", () =>
            {
                picked.Clear();
                comparing = false;
                Rebuild();
            }, "le-btn--ghost le-btn--small");

            if (!comparing)
            {
                var compare = Ui.Button(bar, "Compare", IconKind.Chart, () =>
                {
                    comparing = true;
                    Rebuild();
                }, "le-btn--primary le-analysis__compare-button");
                Ui.Tooltip(compare, "Rank the ticked runs and batches, per algorithm");
            }
        }

        /// <summary>The floor plan the current picks are on, or null when nothing is picked.</summary>
        string PickedPlan()
        {
            var sources = PickedSources();
            return sources.Count > 0 ? sources[0].PlanKey : null;
        }

        /// <summary>The box that ticks a row for comparison, without opening it. Rows on another floor plan than the picks can't be ticked.</summary>
        VisualElement PickBox(VisualElement row, CompareSource source)
        {
            string id = source.Id;
            bool on = picked.Contains(id);
            string plan = PickedPlan();
            bool allowed = on || plan == null || plan == source.PlanKey;

            var box = Ui.Div(row, "le-run-row__check");
            if (on)
            {
                box.AddToClassList("le-run-row__check--on");
                box.Add(new IconElement(IconKind.Check));
            }
            if (!allowed) box.AddToClassList("le-run-row__check--off");
            Ui.Tooltip(box, on ? "Take out of the comparison"
                : allowed ? "Add to the comparison"
                : "Only runs on the same floor plan can be compared. Untick the current picks to compare this plan instead.");

            // Handled here and stopped, so ticking doesn't also open the row.
            box.RegisterCallback<PointerDownEvent>(evt =>
            {
                evt.StopPropagation();
                if (!allowed) return;
                if (!picked.Remove(id)) picked.Add(id);
                if (picked.Count == 0) comparing = false;
                Rebuild();
            });
            box.RegisterCallback<PointerUpEvent>(evt => evt.StopPropagation());
            return box;
        }

        VisualElement BuildRunRow(RunReport run, AnalysisSort.Key key)
        {
            var row = Ui.Div(null, "le-run-row");
            if (!comparing && run == selectedRun) row.AddToClassList("le-run-row--selected");
            PickBox(row, CompareSource.Of(run));

            var text = Ui.Div(row, "le-run-row__text");
            Ui.Text(text, run.levelName, "le-run-row__title");
            Ui.Text(text, $"{run.AlgorithmName} · {VacuumSettings.FormatDuration(run.durationSeconds)} · {FormatWhen(run.FinishedAt)}",
                "le-run-row__meta");
            RowValue(row, key);

            row.AddManipulator(new Clickable(() =>
            {
                selectedRun = run;
                selectedBatch = null;
                comparing = false;
                Rebuild();
            }));
            return row;
        }

        VisualElement BuildBatchRow(BatchResult batch, AnalysisSort.Key key)
        {
            var row = Ui.Div(null, "le-run-row le-run-row--batch");
            if (!comparing && batch == selectedBatch) row.AddToClassList("le-run-row--selected");
            PickBox(row, CompareSource.Of(batch));

            var icon = new IconElement(IconKind.Chart);
            icon.AddToClassList("le-run-row__icon");
            row.Add(icon);

            var summaries = BatchStats.Summarise(batch.Reports());
            var text = Ui.Div(row, "le-run-row__text");
            Ui.Text(text, batch.Title, "le-run-row__title");
            Ui.Text(text, (batch.IsImported ? $"{batch.levelName} · {batch.configuration} · " : string.Empty) +
                          $"{summaries.Count} algorithm(s) · {batch.trials.Count} runs · {FormatWhen(batch.FinishedAt)}", "le-run-row__meta");
            RowValue(row, key);

            row.AddManipulator(new Clickable(() =>
            {
                SelectBatch(batch);
                comparing = false;
                Rebuild();
            }));
            return row;
        }

        // ---------------------------------------------------------------- comparison

        /// <summary>The picked runs and batches, in list order.</summary>
        List<CompareSource> PickedSources() => Entries().FindAll(entry => picked.Contains(entry.Id));

        /// <summary>The comparison of the picked runs and batches (<see cref="ComparisonView"/>).</summary>
        void BuildCompare(VisualElement column)
        {
            var view = new ComparisonView(overlay, palette, PickedSources(), LoadLevelFor);
            view.PickRemoved += id =>
            {
                picked.Remove(id);
                if (picked.Count == 0) comparing = false;
                Rebuild();
            };
            view.RunOpened += run =>
            {
                if (run.IsBatch) OpenTrial(run);
                else
                {
                    selectedRun = run;
                    selectedBatch = null;
                    comparing = false;
                    Rebuild();
                }
            };
            column.Add(view);
        }

        // ---------------------------------------------------------------- batch

        void BuildBatchDetail(VisualElement column, BatchResult batch)
        {
            var members = batch.Reports();
            if (members.Count == 0) return;
            var summaries = BatchStats.Summarise(members);

            var panel = Ui.Div(column, "le-panel");
            var header = Ui.Div(panel, "le-panel__header");
            var titles = Ui.Div(header, "le-panel__titles");
            if (batch.IsImported)
            {
                Ui.Text(titles, $"{batch.SourceLabel} campaign · {batch.campaignName}", "le-panel__title");
                Ui.Text(titles, $"{batch.levelName} · configuration {batch.configuration} · {batch.FinishedAt:d MMM yyyy, HH:mm} · " +
                                $"{members.Count} runs · seeds {batch.MinSeed}–{batch.MaxSeed}", "le-panel__text");
            }
            else
            {
                Ui.Text(titles, $"Batch experiment · {batch.levelName}", "le-panel__title");
                Ui.Text(titles, $"{batch.FinishedAt:d MMM yyyy, HH:mm} · {members.Count} runs · seeds {batch.MinSeed}–{batch.MaxSeed}" +
                                (batch.headless ? " · headless" : string.Empty), "le-panel__text");
            }

            var compare = Ui.Button(header, "Compare", IconKind.Chart, () =>
            {
                // A comparison is on one floor plan, so picks on another plan make way for this batch.
                if (PickedPlan() != CompareSource.Of(batch).PlanKey) picked.Clear();
                picked.Add(batch.batchId);
                comparing = true;
                Rebuild();
            }, "le-btn--ghost");
            Ui.Tooltip(compare, "Add this batch to the comparison and open it. Tick other runs or batches to compare against them.");
            if (!string.IsNullOrEmpty(batch.levelPath) && File.Exists(batch.levelPath))
                Ui.IconButton(header, IconKind.Pen, "Open in level editor", () => EditRequested?.Invoke(batch.levelPath),
                    "le-btn--ghost le-btn--small");
            Ui.IconButton(header, IconKind.Save, "Export every trial and the statistics as CSV, to check or analyse them elsewhere",
                () => ExportCsv(batch), "le-btn--ghost le-btn--small");
            Ui.IconButton(header, IconKind.Trash, "Delete this batch", () => ConfirmDeleteBatch(batch),
                "le-btn--ghost le-btn--small");

            Ui.Text(panel, "PER-ALGORITHM STATISTICS · IDENTICAL SEEDS", "le-section__title");
            BuildStatsTable(panel, summaries);
            BuildSignificancePanel(column, batch);

            // Coverage bars with the confidence interval as an error bar (|—|), so overlaps read at a glance. No error bar
            // when there is no interval: one run, or every run identical (a deterministic algorithm on fixed seeds).
            Ui.Text(panel, "COVERAGE", "le-section__title le-analysis__chart-title");
            foreach (var summary in summaries)
            {
                var row = Ui.Div(panel, "le-compare-row");
                var name = Ui.Text(row, summary.Label, "le-compare-row__label");
                Ui.Tooltip(name, summary.Label);
                var track = Ui.Div(row, "le-compare-row__track le-compare-row__track--ci");
                var fill = Ui.Div(track, "le-compare-row__fill");
                double mean = summary.coverage.mean, ci = summary.coverage.ci95;
                fill.style.width = Length.Percent(Mathf.Clamp((float)mean, 0f, 100f));

                bool hasInterval = HasInterval(summary.coverage) && ci >= 0.05;
                if (hasInterval) ErrorBar(track, mean - ci, mean + ci, 100);

                Ui.Text(row, hasInterval ? $"{mean:0.0}% ± {ci:0.0}" : $"{mean:0.0}%", "le-compare-row__value le-compare-row__value--ci");
            }
            Ui.Text(panel, "Bar: mean coverage. |—|: its 95% confidence interval (none when every run came out the same). Few seeds give wide intervals.",
                "le-empty-hint le-analysis__chart-note");

            // Averaged heatmap and coverage curve for one algorithm at a time.
            var mapPanel = Ui.Div(column, "le-panel");
            var mapHeader = Ui.Div(mapPanel, "le-panel__header");
            var mapTitles = Ui.Div(mapHeader, "le-panel__titles");
            Ui.Text(mapTitles, "Averaged across seeds", "le-panel__title");
            var chosen = summaries.Find(s => s.algorithmId == batchAlgorithm) ?? summaries[0];
            Ui.Text(mapTitles, $"{chosen.Label}: mean coverage map and curve over {chosen.runs.Count} runs", "le-panel__text");

            var labels = summaries.ConvertAll(s => s.Label).ToArray();
            var picker = new Segmented(labels, summaries.IndexOf(chosen));
            picker.SelectionChanged += index =>
            {
                batchAlgorithm = summaries[index].algorithmId;
                Rebuild();
            };
            mapPanel.Add(picker);

            var averages = batch.Algorithm(chosen.algorithmId);
            var level = LoadLevelFor(chosen.runs);
            var map = averages != null ? BatchStats.DecodeMap(averages.map, batch.mapWidth * batch.mapHeight) : null;
            if (level != null && map != null)
            {
                var view = new FloorMapView(level, palette);
                view.AddToClassList("le-analysis__map");
                view.SetCoverage(map, batch.mapWidth, batch.mapHeight, batch.mapRect);
                mapPanel.Add(view);
                Ui.Text(mapPanel, "Blue is floor cleaned in every run; red is floor left dirty.", "le-empty-hint");
            }
            else Ui.Text(mapPanel, "No coverage maps were saved for these runs.", "le-empty-hint");

            Ui.Text(mapPanel, "MEAN COVERAGE OVER TIME", "le-section__title le-analysis__chart-title");
            if (averages != null && averages.curve.Count > 1) mapPanel.Add(new CoverageChart(averages.curve, averages.curveDuration));
            else Ui.Text(mapPanel, "These runs were imported without their coverage timelines.", "le-empty-hint");

            BuildBatchRoomTable(column, chosen);

            // Every trial, so any one can be opened and replayed in full.
            var trials = Ui.Div(column, "le-panel");
            Ui.Text(trials, $"{chosen.Label.ToUpperInvariant()} TRIALS", "le-section__title");
            foreach (var run in chosen.runs)
            {
                var row = Ui.Div(trials, "le-run-row");
                var text = Ui.Div(row, "le-run-row__text");
                Ui.Text(text, $"Seed {run.seed}", "le-run-row__title");
                Ui.Text(text, $"{VacuumSettings.FormatDuration(run.durationSeconds)} · {run.endReason}" +
                              (string.IsNullOrEmpty(run.failure) ? string.Empty : $" · algorithm failed{(string.IsNullOrEmpty(run.failureKind) ? "" : $" ({run.failureKind})")}"), "le-run-row__meta");
                Ui.Text(row, $"{run.coveragePercent:0.0}%", $"le-run-row__value le-tone-text--{CoverageTone(run.coveragePercent)}");
                var captured = run;
                row.AddManipulator(new Clickable(() => OpenTrial(captured)));
            }
        }

        /// <summary>Opens one batch trial in full, from the report saved in its data folder.</summary>
        void OpenTrial(RunReport trial)
        {
            var full = BatchArchive.LoadTrial(trial.dataFolder);
            if (full == null)
            {
                overlay.Toast("This trial's saved data is gone, so it can't be opened.");
                return;
            }

            // The batch's record of what was run wins: an imported trial's own summary.json predates the import.
            full.id = trial.id;
            full.batchId = trial.batchId;
            full.algorithmId = trial.algorithmId;
            full.algorithmName = trial.algorithmName;
            full.seed = trial.seed;
            full.failure = trial.failure;
            full.source = trial.source;
            full.campaignName = trial.campaignName;
            full.configuration = trial.configuration;
            if (string.IsNullOrEmpty(full.levelName)) full.levelName = trial.levelName;
            selectedRun = full;
            selectedBatch = null;
            comparing = false;
            Rebuild();
        }

        /// <summary>
        /// Requirement 2.8: for each algorithm (or compared group), the mean, sample variance, standard deviation and
        /// 95% confidence interval of coverage, time and battery used, over the trials that succeeded. Then the other measures.
        /// </summary>
        void BuildStatsTable(VisualElement parent, List<AlgorithmSummary> summaries)
        {
            var table = Ui.Div(parent, "le-table");
            var head = Ui.Div(table, "le-table__row le-table__row--head");
            foreach (string heading in new[] { "Algorithm", "Measure", "Runs", "Mean", "Variance", "SD", "95% CI" })
                Ui.Text(head, heading, "le-table__cell");

            foreach (var s in summaries)
            {
                string runs = s.failed > 0 ? $"{s.coverage.count} (+{s.failed} failed)" : s.coverage.count.ToString();
                StatsRow(table, s.Label, "Coverage (%)", runs, s.coverage, "0.00");
                StatsRow(table, string.Empty, "Time (s)", string.Empty, s.seconds, "0.0");
                StatsRow(table, string.Empty, "Battery used", string.Empty, s.batteryUsed, "0.0");
            }

            Ui.Text(parent, "Variance is the sample variance (n − 1) across seeds and SD its square root. The 95% confidence interval " +
                            "is for the mean, using Student's t with n − 1 degrees of freedom. Time is simulated seconds; battery is " +
                            "in work units. Failed runs are listed but left out of the statistics.", "le-empty-hint");

            var more = Ui.Div(parent, "le-table le-panel__gap");
            var moreHead = Ui.Div(more, "le-table__row le-table__row--head");
            foreach (string heading in new[] { "Algorithm", "Path length", "Revisits", "To 90%" })
                Ui.Text(moreHead, heading, "le-table__cell");
            foreach (var s in summaries)
            {
                var row = Ui.Div(more, "le-table__row");
                var name = Ui.Text(row, s.Label, "le-table__cell le-table__cell--strong");
                Ui.Tooltip(name, s.Label);
                Ui.Text(row, s.distance.count > 0 ? Ui.FormatLength((float)s.distance.mean) : "—", "le-table__cell");
                Ui.Text(row, s.revisits.count > 0 ? $"{s.revisits.mean:0}" : "—", "le-table__cell");
                Ui.Text(row, s.timeTo90.count > 0 ? $"{VacuumSettings.FormatDuration((float)s.timeTo90.mean)} ({s.timeTo90.count}/{s.succeeded.Count})" : "never",
                    "le-table__cell");
            }
        }

        static void StatsRow(VisualElement table, string algorithm, string measure, string runs, Summary summary, string format)
        {
            var row = Ui.Div(table, "le-table__row");
            var name = Ui.Text(row, algorithm, "le-table__cell le-table__cell--strong");
            if (!string.IsNullOrEmpty(algorithm)) Ui.Tooltip(name, algorithm);
            Ui.Text(row, measure, "le-table__cell");
            Ui.Text(row, runs, "le-table__cell");
            if (summary.count == 0)
            {
                for (int i = 0; i < 4; i++) Ui.Text(row, "—", "le-table__cell");
                return;
            }
            Ui.Text(row, summary.mean.ToString(format), "le-table__cell le-table__cell--strong");
            Ui.Text(row, summary.variance.ToString(format), "le-table__cell");
            Ui.Text(row, summary.StandardDeviation.ToString(format), "le-table__cell");
            Ui.Text(row, summary.count > 1 ? $"{summary.Low.ToString(format)} – {summary.High.ToString(format)}" : "needs 2+ runs", "le-table__cell");
        }

        /// <summary>True when a summary has a confidence interval worth drawing: two or more runs that didn't all come out the same.</summary>
        internal static bool HasInterval(Summary summary) =>
            summary.count >= 2 && !double.IsNaN(summary.ci95) && !double.IsInfinity(summary.ci95) && summary.ci95 > 0;

        /// <summary>An error bar (|—|) from <paramref name="low"/> to <paramref name="high"/> on a track that spans 0 to <paramref name="scale"/>.</summary>
        internal static void ErrorBar(VisualElement track, double low, double high, double scale)
        {
            var whisker = Ui.Div(track, "le-compare-row__ci");
            Ui.Div(whisker, "le-compare-row__ci-line");
            float from = Mathf.Clamp((float)(low / scale * 100), 0f, 100f);
            float to = Mathf.Clamp((float)(high / scale * 100), 0f, 100f);
            whisker.style.left = Length.Percent(from);
            whisker.style.width = Length.Percent(Mathf.Max(0.4f, to - from));
        }

        void ExportCsv(BatchResult batch)
        {
            string name = batch.IsImported ? $"{batch.campaignName} {batch.levelName} {batch.configuration}" : $"batch {batch.levelName}";
            try
            {
                string path = FloorPlanFiles.PickSavePath("Export batch results", name, "csv");
                if (path == null) return;
                File.WriteAllText(path, BatchStats.ToCsv(batch.Reports()));
                overlay.Toast($"Saved to {path}", "Show", () => FloorPlanFiles.Reveal(Path.GetDirectoryName(path)));
            }
            catch (Exception exception)
            {
                overlay.Toast($"Couldn't export: {exception.Message}");
            }
        }

        // ---------------------------------------------------------------- comparative report

        /// <summary>The batch's statistical report, built once per batch (and per ML-assisted setting).</summary>
        ComparativeReport BatchReport(BatchResult batch)
        {
            var members = batch.Reports();
            string key = $"{batch.batchId}|{members.Count}|{ComparativeReport.AssistedEnabled}";
            if (cachedReport == null || cachedReportKey != key)
            {
                cachedReport = ComparativeReport.Build(members, ComparativeReport.BatchOptions(batch.levelName));
                cachedReportKey = key;
            }
            return cachedReport;
        }

        /// <summary>
        /// Significance tests between the batch's algorithms on a chosen metric, the auto-generated summary and,
        /// when switched on, the ML-assisted findings: anomalous trials and outcome clusters.
        /// </summary>
        void BuildSignificancePanel(VisualElement column, BatchResult batch)
        {
            var report = BatchReport(batch);
            string batchId = batch.batchId;

            var panel = Ui.Div(column, "le-panel");
            var header = Ui.Div(panel, "le-panel__header");
            var titles = Ui.Div(header, "le-panel__titles");
            Ui.Text(titles, "Statistical comparison", "le-panel__title");
            Ui.Text(titles, "Rank tests on identical seeds (Wilcoxon signed-rank, Friedman), Holm-corrected, with effect sizes and bootstrap CIs of the median.",
                "le-panel__text");
            var export = Ui.Button(header, "Export report", IconKind.Save,
                () => ExportReport(report, ComparativeReport.BatchFolder(batchId)), "le-btn--ghost");
            export.style.flexShrink = 0;
            Ui.Tooltip(export, "Save this batch's full report: report.md plus groups, pairwise, anomaly and cluster CSVs");

            Ui.Text(panel, "SUMMARY", "le-section__title");
            foreach (string line in report.summary)
                Ui.Text(panel, "• " + line.Replace("**", string.Empty), "le-panel__text");

            foreach (var section in report.conditions)
            {
                if (section.algorithms.Count < 2) continue;
                if (report.conditions.Count > 1) Ui.Text(panel, section.label.ToUpperInvariant(), "le-section__title le-analysis__chart-title");

                var metrics = ReportMetrics.All;
                reportMetric = Mathf.Clamp(reportMetric, 0, metrics.Length - 1);
                var picker = new Segmented(Array.ConvertAll(metrics, m => m.label), reportMetric);
                picker.SelectionChanged += index =>
                {
                    reportMetric = index;
                    Rebuild();
                };
                panel.Add(picker);

                var comparison = section.For(metrics[reportMetric]);
                var metric = comparison.metric;
                Ui.Text(panel, $"{metric.label} ({(metric.higherIsBetter ? "higher" : "lower")} is better). Omnibus: {ComparativeReport.DescribeTest(comparison.omnibus)}",
                    "le-panel__text");

                var medians = Ui.Div(panel, "le-table");
                var medianHead = Ui.Div(medians, "le-table__row le-table__row--head");
                foreach (string heading in new[] { "Algorithm", "n", "Median", "95% CI of median", "IQR", "Failed" })
                    Ui.Text(medianHead, heading, "le-table__cell");
                foreach (var group in comparison.ranking)
                {
                    var d = group[metric];
                    var row = Ui.Div(medians, "le-table__row");
                    Ui.Text(row, group.name, "le-table__cell le-table__cell--strong");
                    Ui.Text(row, d.n.ToString(), "le-table__cell");
                    Ui.Text(row, metric.Format(d.median), "le-table__cell");
                    Ui.Text(row, $"{metric.Format(d.medianLow)} – {metric.Format(d.medianHigh)}", "le-table__cell");
                    Ui.Text(row, $"{metric.Format(d.q1)} – {metric.Format(d.q3)}", "le-table__cell");
                    int failed = group.Failed;
                    var failedCell = Ui.Text(row, failed > 0 ? $"{failed} of {group.runs.Count}" : "–",
                        failed > 0 ? "le-table__cell le-tone-text--low" : "le-table__cell");
                    if (failed > 0) Ui.Tooltip(failedCell, $"Failed {group.DescribeFailures()}. Failed runs are kept in these comparisons.");
                }

                var table = Ui.Div(panel, "le-table");
                var head = Ui.Div(table, "le-table__row le-table__row--head");
                foreach (string heading in new[] { "Comparison", "Δ median", "Test", "p (Holm)", "Effect", "Verdict" })
                    Ui.Text(head, heading, "le-table__cell");
                foreach (var pair in comparison.pairs)
                {
                    var row = Ui.Div(table, "le-table__row");
                    Ui.Text(row, $"{pair.a.name} vs {pair.b.name}", "le-table__cell le-table__cell--strong");
                    Ui.Text(row, metric.FormatDifference(pair.difference), "le-table__cell");
                    Ui.Text(row, pair.test.Valid ? $"{pair.test.test}{(pair.paired ? $", {pair.test.n} seeds" : string.Empty)}" : pair.test.note, "le-table__cell");
                    Ui.Text(row, ComparativeReport.FormatP(pair.pAdjusted), "le-table__cell");
                    Ui.Text(row, pair.test.Valid ? $"{pair.test.effect:0.00} ({pair.test.Magnitude})" : "–", "le-table__cell");
                    Ui.Text(row, pair.Significant ? $"{pair.better.name} better" : pair.test.Valid ? "no clear difference" : "–",
                        pair.Significant ? "le-table__cell le-tone-text--good" : "le-table__cell");
                }
                Ui.Text(panel, "Δ is A − B (median of per-seed differences when paired). p is adjusted for every comparison on this metric (Holm). " +
                               "Effect is the rank-biserial r or Cliff's δ: around 0.15 small, 0.33 medium, 0.47 large.", "le-empty-hint");
            }

            BuildAssistedSection(panel, report);
        }

        void BuildAssistedSection(VisualElement panel, ComparativeReport report)
        {
            Ui.Text(panel, "ML-ASSISTED ANALYSIS", "le-section__title le-analysis__chart-title");
            var toggle = new Segmented(new[] { "Off", "Anomalies + clustering" }, ComparativeReport.AssistedEnabled ? 1 : 0);
            toggle.SelectionChanged += index =>
            {
                ComparativeReport.AssistedEnabled = index == 1;
                cachedReport = null;
                Rebuild();
            };
            panel.Add(toggle);

            var findings = report.assisted;
            if (findings == null)
            {
                Ui.Text(panel, "Optional. Switch on to flag trials that stand out from their algorithm's other seeds (robust z-scores) and to group runs by outcome (k-means).",
                    "le-empty-hint");
                return;
            }

            // The narrative lines are already in the summary above; here, the runs to look at.
            if (findings.anomalies.Count == 0) Ui.Text(panel, "No anomalous trials.", "le-panel__text");
            foreach (var anomaly in findings.anomalies.GetRange(0, Math.Min(6, findings.anomalies.Count)))
            {
                var row = Ui.Div(panel, "le-run-row");
                var text = Ui.Div(row, "le-run-row__text");
                Ui.Text(text, $"{anomaly.algorithm} · seed {anomaly.run.seed}", "le-run-row__title");
                Ui.Text(text, double.IsNaN(anomaly.score)
                    ? anomaly.reason
                    : $"{anomaly.metric} {anomaly.value:0.##} vs median {anomaly.groupMedian:0.##} · robust z {anomaly.score:+0.0;-0.0} · {anomaly.reason}", "le-run-row__meta");
                Ui.Text(row, $"{anomaly.run.coveragePercent:0.0}%", $"le-run-row__value le-tone-text--{CoverageTone(anomaly.run.coveragePercent)}");
                var captured = anomaly.run;
                row.AddManipulator(new Clickable(() =>
                {
                    if (captured.IsBatch) OpenTrial(captured);
                    else
                    {
                        selectedRun = captured;
                        selectedBatch = null;
                        comparing = false;
                        Rebuild();
                    }
                }));
            }
            if (findings.anomalies.Count > 6) Ui.Text(panel, $"…and {findings.anomalies.Count - 6} more in the exported report.", "le-empty-hint");

            if (findings.clusters.Count == 0) Ui.Text(panel, findings.clusteringNote ?? "No clusters.", "le-empty-hint");
            foreach (var cluster in findings.clusters)
                Ui.Text(panel, $"Group {cluster.index + 1} · {cluster.description} · {cluster.runs.Count} runs · {cluster.centroid[0]:0.0}% mean coverage · " +
                               AssistedAnalysis.Composition(cluster.algorithms, cluster.runs.Count), "le-panel__text");
            Ui.Text(panel, "Exploratory: these point at runs worth replaying. They are not significance tests.", "le-empty-hint");
        }

        /// <summary>
        /// A report over every recorded run, comparing algorithms within and across conditions: the single runs in
        /// the history and every batch's trials, which live in batch files (<see cref="BatchArchive"/>), not the history.
        /// </summary>
        void ExportFullReport()
        {
            var report = ComparativeReport.Build(AllRecordedRuns(runs, batches), new ReportOptions
            {
                title = "Comparative performance report · all recorded runs",
                assisted = ComparativeReport.AssistedEnabled,
            });
            ExportReport(report, Path.Combine(ComparativeReport.ReportsFolder, $"all-{DateTime.Now:yyyyMMdd-HHmmss}"));
        }

        /// <summary>Single runs from the history plus every batch's trials, each once.</summary>
        public static List<RunReport> AllRecordedRuns(IEnumerable<RunReport> history, IEnumerable<BatchResult> batchResults)
        {
            var all = new List<RunReport>();
            var archived = new HashSet<string>();
            foreach (var batch in batchResults)
            {
                archived.Add(batch.batchId);
                all.AddRange(batch.Reports());
            }
            // A batch trial still in the history (moved to its batch file on the next load) is counted from the file.
            foreach (var run in history)
                if (!run.IsBatch || !archived.Contains(run.batchId)) all.Add(run);
            return all;
        }

        void ExportReport(ComparativeReport report, string folder)
        {
            try
            {
                report.WriteTo(folder);
                overlay.Toast($"Report saved: {report.conditions.Count} condition(s), {report.runCount} runs", "Open folder", () => FloorPlanFiles.Reveal(folder));
            }
            catch (Exception exception)
            {
                overlay.Toast($"Could not write the report: {exception.Message}");
            }
        }

        LevelSnapshot LoadLevelFor(IEnumerable<RunReport> group)
        {
            foreach (var run in group)
            {
                if (string.IsNullOrEmpty(run.dataFolder)) continue;
                var replay = RunReplay.Load(run.dataFolder);
                var level = replay != null ? LevelSnapshot.Parse(replay.levelJson) : null;
                if (level != null) return level;
            }
            return null;
        }

        // ---------------------------------------------------------------- single run

        void BuildRunDetail(VisualElement column, RunReport run)
        {
            var panel = Ui.Div(column, "le-panel");
            var header = Ui.Div(panel, "le-panel__header");
            var titles = Ui.Div(header, "le-panel__titles");
            // The run records its algorithm by name and id only (versions are the user's to manage): say so when
            // nothing by that id is installed any more.
            bool algorithmGone = AlgorithmCatalog.Find(run.AlgorithmKey) == null;
            Ui.Text(titles, $"{run.levelName} · {run.AlgorithmName}" + (algorithmGone ? " (algorithm no longer installed)" : ""), "le-panel__title");
            Ui.Text(titles, $"{run.FinishedAt:d MMM yyyy, HH:mm} · {run.endReason} · seed {run.seed}", "le-panel__text");
            if (run.algorithmSwitches != null && run.algorithmSwitches.Count > 0)
            {
                // Mid-run switches (2.16): the run is filed under the algorithm it started with.
                var switches = new List<string>();
                foreach (var change in run.algorithmSwitches)
                    switches.Add($"switched to {change.toName} at {change.simSeconds:0.0} s");
                Ui.Text(titles, $"Started with {run.AlgorithmName}; {string.Join("; ", switches)}.", "le-panel__text");
            }

            var parentBatch = run.IsBatch ? batches.Find(batch => batch.batchId == run.batchId) : null;
            if (parentBatch != null)
                Ui.Button(header, "Batch", IconKind.Back, () =>
                {
                    batchAlgorithm = run.AlgorithmKey;
                    SelectBatch(parentBatch);
                    Rebuild();
                }, "le-btn--ghost");

            bool levelExists = !string.IsNullOrEmpty(run.levelPath) && File.Exists(run.levelPath);
            if (levelExists)
            {
                var again = Ui.Button(header, "Run again", IconKind.Play, () => RerunRequested?.Invoke(run, RerunSeedFor(run)), "le-btn--ghost");
                Ui.Tooltip(again, "Run this floor plan with the current configuration and the seed chosen beside this button");
                BuildRerunSeed(header, run);
                Ui.IconButton(header, IconKind.Pen, "Open in level editor", () => EditRequested?.Invoke(run.levelPath),
                    "le-btn--ghost le-btn--small");
            }
            Ui.IconButton(header, IconKind.Sliders,
                "Open in Configuration screen: this run's algorithm, vacuum, sensors and seed replace the current configuration (Undo brings it back)",
                () => ConfigureRunRequested?.Invoke(run), "le-btn--ghost le-btn--small");
            if (!string.IsNullOrEmpty(run.dataFolder) && Directory.Exists(run.dataFolder))
                Ui.IconButton(header, IconKind.Save, "Open this run's data: telemetry.csv, cell_events.csv, cells_final.csv, parameters.csv, replay.json",
                    () => FloorPlanFiles.Reveal(run.dataFolder), "le-btn--ghost le-btn--small");
            if (!run.IsBatch)
                Ui.IconButton(header, IconKind.Trash, "Delete this run", () => ConfirmDelete(run.id, $"the {run.AlgorithmName} run on {run.levelName}"),
                    "le-btn--ghost le-btn--small");

            if (!string.IsNullOrEmpty(run.failure))
                Ui.Text(panel, $"Stopped by a failure{(string.IsNullOrEmpty(run.failureKind) ? "" : $" ({run.failureKind})")}: {run.failure}", "le-analysis__failure");
            if (algorithmGone)
                Ui.Text(panel, $"'{run.AlgorithmName}' ({run.AlgorithmKey}) is no longer in the Algorithms folder, or no longer loads. " +
                               "An algorithm added later under the same name may not be the same code.", "le-empty-hint");

            // Headline numbers, each with a bar where a fraction makes sense.
            var kpis = Ui.Div(panel, "le-kpis");
            Kpi(kpis, "Coverage", $"{run.coveragePercent:0.0}%", $"{Ui.FormatArea(run.CleanedArea)} of {Ui.FormatArea(run.CleanableArea)} cleaned",
                run.coveragePercent / 100f, CoverageTone(run.coveragePercent));
            Kpi(kpis, "Sim time", VacuumSettings.FormatDuration(run.durationSeconds), $"{run.CoveragePerMinute:0.0}% per minute");
            Kpi(kpis, "Battery used", $"{run.BatteryUsedPercent:0}%",
                run.batteryEmptied ? $"{run.batteryUsed:0} units · ran flat" : $"{run.batteryUsed:0} units",
                run.BatteryUsedPercent / 100f, run.batteryEmptied ? "low" : "battery");
            Kpi(kpis, "Path length", Ui.FormatLength(run.distanceMeters), $"{Ui.FormatLength(run.AverageSpeed)}/s average");
            if (kpis.childCount > 0) kpis[kpis.childCount - 1].AddToClassList("le-kpi--last"); // USS has no :last-child

            // How quickly the run got there.
            var milestones = Ui.Div(panel, "le-milestones");
            Milestone(milestones, "50%", run.timeTo50, run.durationSeconds);
            Milestone(milestones, "75%", run.timeTo75, run.durationSeconds);
            Milestone(milestones, "90%", run.timeTo90, run.durationSeconds);

            var metrics = Ui.Div(panel, "le-metrics");
            Metric(metrics, "Area per battery unit", run.batteryUsed > 0f ? Ui.FormatArea(run.CleanedPerBatteryUnit) : "—",
                "Floor cleaned for each battery work unit spent. Higher means the charge goes further.");
            Metric(metrics, "Revisits", run.revisitCount.ToString("N0"),
                "Times the vacuum went back over floor it had already covered and left.");
            Metric(metrics, "Revisits per metre", run.distanceMeters > 0f ? $"{run.revisitCount / run.distanceMeters:0.0}" : "—",
                "Revisits per metre driven: how much of the path retraced old ground.");
            Metric(metrics, "Floor area", Ui.FormatArea(run.floorArea), "Total floor area of every room.");
            Metric(metrics, "Under furniture", Ui.FormatArea(run.blockedArea),
                "Floor the vacuum can't reach because furniture blocks it. Left out of coverage.");
            Metric(metrics, "Battery left", run.vacuum != null ? $"{Mathf.Max(0f, run.vacuum.batteryCapacity - run.batteryUsed):0} units" : "—",
                "Charge remaining when the run ended.");

            var replay = !string.IsNullOrEmpty(run.dataFolder) ? RunReplay.Load(run.dataFolder) : null;
            var replayPanel = Ui.Div(column, "le-panel");
            Ui.Text(replayPanel, "REPLAY", "le-section__title");
            if (replay != null && replay.SampleCount > 1) replayPanel.Add(new ReplayPlayer(replay, palette));
            else Ui.Text(replayPanel, "No replay was saved for this run.", "le-empty-hint");

            Ui.Text(replayPanel, replay != null ? "COVERAGE AND BATTERY OVER TIME" : "COVERAGE OVER TIME",
                "le-section__title le-analysis__chart-title");
            replayPanel.Add(new CoverageChart(run, replay));

            var heatPanel = Ui.Div(column, "le-panel");
            Ui.Text(heatPanel, "HEAT MAP", "le-section__title");
            if (replay != null && !string.IsNullOrEmpty(run.dataFolder))
                heatPanel.Add(new RunHeatmap(run.dataFolder, replay, palette));
            else
                Ui.Text(heatPanel, "No heat map was saved for this run.", "le-empty-hint");

            if (run.roomCoverage.Count > 0) BuildRoomTable(Ui.Div(column, "le-panel"), run);

            var log = Ui.Div(column, "le-panel");
            Ui.Text(log, "SETTINGS CHANGED DURING THE RUN", "le-section__title");
            if (run.parameterEvents.Count == 0) Ui.Text(log, "None. The run used one set of settings throughout.", "le-empty-hint");
            foreach (var change in run.parameterEvents)
            {
                var row = Ui.Div(log, "le-log-row");
                Ui.Text(row, VacuumSettings.FormatDuration(change.time), "le-log-row__time");
                Ui.Text(row, change.parameter, "le-log-row__name");
                Ui.Text(row, $"{change.from} → {change.to}", "le-log-row__change");
            }

            if (run.vacuum != null)
            {
                var v = run.vacuum;
                Ui.Text(log,
                    $"Final settings: {VacuumShape.Label(v.shape).ToLowerInvariant()} body · drive {v.FormatSpeed(v.driveSpeed)} · reverse {v.FormatSpeed(v.reverseSpeed)} · turn {v.turnSpeed:0} °/s · " +
                    $"battery {VacuumSettings.FormatCapacity(v.batteryCapacity)} · grid {Ui.FormatSmallLength(run.cellSize)} · " +
                    $"telemetry every {run.telemetryInterval:0.##} s",
                    "le-empty-hint");
            }
        }

        /// <summary>
        /// Each room's coverage, time and battery. The cost per square metre shows which rooms are expensive
        /// to clean for their size: thick carpet, clutter or awkward shapes.
        /// </summary>
        void BuildRoomTable(VisualElement panel, RunReport run)
        {
            int count = Mathf.Min(run.roomNames.Count, run.roomCoverage.Count);
            bool energy = run.HasRoomEnergy;

            var header = Ui.Div(panel, "le-panel__header");
            var titles = Ui.Div(header, "le-panel__titles");
            Ui.Text(titles, "Rooms", "le-panel__title");

            float totalBattery = 0f;
            int hungriest = -1;
            if (energy)
                for (int i = 0; i < count; i++)
                {
                    totalBattery += run.roomBattery[i];
                    if (hungriest < 0 || run.roomBattery[i] > run.roomBattery[hungriest]) hungriest = i;
                }

            Ui.Text(titles, energy && hungriest >= 0 && totalBattery > 0f
                    ? $"Most battery went to {run.roomNames[hungriest]}: {run.roomBattery[hungriest] / totalBattery * 100f:0}% of the charge used."
                    : "Coverage of each room on its own.",
                "le-panel__text");

            var table = Ui.Div(panel, "le-table");
            var head = Ui.Div(table, "le-table__row le-table__row--head");
            Ui.Text(head, "Room", "le-table__cell le-table__cell--name");
            Ui.Text(head, "Coverage", "le-table__cell le-table__cell--bar");
            if (energy)
            {
                Ui.Text(head, "Battery", "le-table__cell le-table__cell--bar");
                Ui.Text(head, "Per m²", "le-table__cell le-table__cell--num");
                Ui.Text(head, "Time", "le-table__cell le-table__cell--num");
                Ui.Text(head, "Entries", "le-table__cell le-table__cell--num");
            }

            for (int i = 0; i < count; i++)
            {
                var row = Ui.Div(table, "le-table__row");
                Ui.Text(row, run.roomNames[i], "le-table__cell le-table__cell--name le-table__cell--strong");
                BarCell(row, run.roomCoverage[i] / 100f, $"{run.roomCoverage[i]:0}%", CoverageTone(run.roomCoverage[i]));
                if (!energy) continue;

                float share = totalBattery > 0f ? run.roomBattery[i] / totalBattery : 0f;
                BarCell(row, share, $"{run.roomBattery[i]:0} · {share * 100f:0}%", "battery");
                Ui.Text(row, run.roomArea[i] > 0f ? $"{run.roomBattery[i] / run.roomArea[i]:0.0}" : "—", "le-table__cell le-table__cell--num");
                Ui.Text(row, VacuumSettings.FormatDuration(run.roomSeconds[i]), "le-table__cell le-table__cell--num");
                Ui.Text(row, run.roomVisits[i].ToString(), "le-table__cell le-table__cell--num");
            }

            Ui.Text(panel, energy
                    ? "Battery is in work units and its share is of everything this run used. Per m² is battery units per square metre of the room. Time in a doorway counts toward the room the vacuum came from."
                    : "This run was recorded before per-room battery and time were tracked. Run it again to see them.",
                "le-empty-hint");
        }

        /// <summary>The batch version of the room table: each room's mean coverage, battery and time over one algorithm's trials.</summary>
        void BuildBatchRoomTable(VisualElement column, AlgorithmSummary summary)
        {
            var tracked = summary.runs.FindAll(run => run.HasRoomEnergy);
            if (tracked.Count == 0) return;

            var names = tracked[0].roomNames;
            tracked = tracked.FindAll(run => run.roomNames.Count == names.Count);

            int rooms = names.Count;
            var coverage = new double[rooms];
            var battery = new double[rooms];
            var seconds = new double[rooms];
            foreach (var run in tracked)
                for (int i = 0; i < rooms; i++)
                {
                    coverage[i] += run.roomCoverage[i];
                    battery[i] += run.roomBattery[i];
                    seconds[i] += run.roomSeconds[i];
                }

            double total = 0;
            for (int i = 0; i < rooms; i++)
            {
                coverage[i] /= tracked.Count;
                battery[i] /= tracked.Count;
                seconds[i] /= tracked.Count;
                total += battery[i];
            }

            var panel = Ui.Div(column, "le-panel");
            var header = Ui.Div(panel, "le-panel__header");
            var titles = Ui.Div(header, "le-panel__titles");
            Ui.Text(titles, "Rooms", "le-panel__title");
            Ui.Text(titles, $"{summary.Label}: mean per room over {tracked.Count} run{(tracked.Count == 1 ? "" : "s")}", "le-panel__text");

            var table = Ui.Div(panel, "le-table");
            var head = Ui.Div(table, "le-table__row le-table__row--head");
            Ui.Text(head, "Room", "le-table__cell le-table__cell--name");
            Ui.Text(head, "Coverage", "le-table__cell le-table__cell--bar");
            Ui.Text(head, "Battery", "le-table__cell le-table__cell--bar");
            Ui.Text(head, "Per m²", "le-table__cell le-table__cell--num");
            Ui.Text(head, "Time", "le-table__cell le-table__cell--num");

            for (int i = 0; i < rooms; i++)
            {
                float area = tracked[0].roomArea[i];
                float share = total > 0 ? (float)(battery[i] / total) : 0f;
                var row = Ui.Div(table, "le-table__row");
                Ui.Text(row, names[i], "le-table__cell le-table__cell--name le-table__cell--strong");
                BarCell(row, (float)coverage[i] / 100f, $"{coverage[i]:0}%", CoverageTone((float)coverage[i]));
                BarCell(row, share, $"{battery[i]:0} · {share * 100f:0}%", "battery");
                Ui.Text(row, area > 0f ? $"{battery[i] / area:0.0}" : "—", "le-table__cell le-table__cell--num");
                Ui.Text(row, VacuumSettings.FormatDuration((float)seconds[i]), "le-table__cell le-table__cell--num");
            }

            if (tracked.Count < summary.runs.Count)
                Ui.Text(panel, $"{summary.runs.Count - tracked.Count} older run(s) without per-room data are left out.", "le-empty-hint");
        }

        static void BarCell(VisualElement row, float fraction, string text, string tone)
        {
            var cell = Ui.Div(row, "le-table__cell le-table__cell--bar le-bar-cell");
            var track = Ui.Div(cell, "le-bar-cell__track");
            var fill = Ui.Div(track, $"le-bar-cell__fill le-tone--{tone}");
            fill.style.width = Length.Percent(Mathf.Clamp01(fraction) * 100f);
            Ui.Text(cell, text, "le-bar-cell__value");
        }

        static void Kpi(VisualElement parent, string label, string value, string note, float? fraction = null,
            string tone = null)
        {
            var tile = Ui.Div(parent, "le-kpi");
            Ui.Text(tile, label, "le-kpi__label");
            if (fraction.HasValue)
            {
                var track = Ui.Div(tile, "le-kpi__track");
                var fill = Ui.Div(track, $"le-kpi__fill le-tone--{tone ?? "accent"}");
                fill.style.width = Length.Percent(Mathf.Clamp01(fraction.Value) * 100f);
            }

            var valueLabel = Ui.Text(tile, value,
                fraction.HasValue ? "le-kpi__value le-kpi__value--tracked" : "le-kpi__value");
            if (tone == "low") valueLabel.AddToClassList("le-kpi__value--low");

            if (!string.IsNullOrEmpty(note)) Ui.Text(tile, note, "le-kpi__note");
        }

        static void Milestone(VisualElement parent, string label, float seconds, float duration)
        {
            var item = Ui.Div(parent, "le-milestone");
            if (seconds < 0f) item.AddToClassList("le-milestone--missed");
            var dot = Ui.Div(item, "le-milestone__dot");
            dot.pickingMode = PickingMode.Ignore;
            var text = Ui.Div(item, "le-milestone__text");
            Ui.Text(text, $"{label} clean", "le-milestone__label");
            Ui.Text(text, seconds >= 0f
                ? $"{VacuumSettings.FormatDuration(seconds)}{(duration > 0f ? $"  ·  {seconds / duration * 100f:0}% of the run" : string.Empty)}"
                : "never reached", "le-milestone__value");
        }

        static void Metric(VisualElement parent, string label, string value, string tooltip)
        {
            var row = Ui.Div(parent, "le-metric");
            Ui.Text(row, label, "le-metric__label");
            Ui.Text(row, value, "le-metric__value");
            Ui.Tooltip(row, tooltip);
        }

        /// <summary>Colour band for a coverage percentage: good, middling or poor.</summary>
        static string CoverageTone(float percent) => percent >= 90f ? "good" : percent >= 60f ? "mid" : "low";

        // ---------------------------------------------------------------- actions

        void ConfirmDelete(string id, string what)
        {
            overlay.ShowDialog("Delete?", $"{char.ToUpperInvariant(what[0])}{what.Substring(1)} will be removed from the history, with its saved data.", null,
                new DialogButton("Cancel", ButtonStyle.Ghost, null),
                new DialogButton("Delete", ButtonStyle.Danger, () =>
                {
                    RunHistory.Delete(id);
                    Reload(null);
                }));
        }

        void ConfirmDeleteBatch(BatchResult batch)
        {
            overlay.ShowDialog("Delete batch?", $"The batch on {batch.levelName} and its {batch.trials.Count} runs will be removed, with their saved data.", null,
                new DialogButton("Cancel", ButtonStyle.Ghost, null),
                new DialogButton("Delete", ButtonStyle.Danger, () =>
                {
                    BatchArchive.Delete(batch.batchId);
                    Reload(null);
                }));
        }

        void ConfirmClear()
        {
            overlay.ShowDialog("Clear all runs?", "Every recorded run and batch will be deleted, with their saved data. Floor plans and configuration are kept.", null,
                new DialogButton("Cancel", ButtonStyle.Ghost, null),
                new DialogButton("Clear history", ButtonStyle.Danger, () =>
                {
                    RunHistory.Clear();
                    BatchArchive.Clear();
                    Reload(null);
                }));
        }

        static string FormatWhen(DateTime time)
        {
            if (time == DateTime.MinValue) return "unknown";
            var span = DateTime.Now - time;
            if (span.TotalMinutes < 1) return "just now";
            if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min ago";
            if (span.TotalDays < 1) return $"{(int)span.TotalHours} h ago";
            return time.ToString("d MMM");
        }
    }

    /// <summary>
    /// Plays a finished run back from its saved replay: drag the slider to scrub forward or backward through
    /// simulated time, or press play. The map shows the coverage at the nearest saved moment and the exact
    /// path and position of the vacuum.
    /// </summary>
    /// <summary>
    /// A finished run's full-resolution heat map, drawn from its saved External Model (external_model.json) in the
    /// same colours as the simulator's live overlay, with the simulator's three views to switch between. The model is
    /// read after the page appears, so a large file doesn't hold up opening the run.
    /// </summary>
    public sealed class RunHeatmap : VisualElement
    {
        static readonly HeatmapMode[] Modes = { HeatmapMode.FloorCleanliness, HeatmapMode.FloorCoverage, HeatmapMode.FloorOverCoverage };

        /// <summary>The view last picked, kept when another run is opened.</summary>
        static HeatmapMode chosenMode = HeatmapMode.FloorCleanliness;

        readonly string runFolder;
        readonly Rect replayRect;
        readonly FloorMapView map;
        readonly Label hint;
        readonly Segmented picker;
        ExternalModelData data;
        float scalar;
        bool loaded;

        public RunHeatmap(string runFolder, RunReplay replay, FloorPalette palette)
        {
            this.runFolder = runFolder;
            replayRect = replay.mapRect;
            AddToClassList("le-replay");

            picker = new Segmented(Array.ConvertAll(Modes, HeatmapDefaults.DisplayName), Array.IndexOf(Modes, chosenMode));
            picker.SelectionChanged += index =>
            {
                chosenMode = Modes[index];
                Render();
            };
            Add(picker);

            map = new FloorMapView(LevelSnapshot.Parse(replay.levelJson) ?? new LevelSnapshot(), palette);
            map.AddToClassList("le-analysis__map");
            Add(map);

            hint = Ui.Text(this, "Loading the heat map…", "le-empty-hint");
            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                if (!loaded) schedule.Execute(Load);
            });
        }

        void Load()
        {
            loaded = true;
            data = RunArtifacts.LoadModel(Path.Combine(runFolder, RunArtifacts.ModelFileName));
            if (data == null)
            {
                Ui.SetVisible(picker, false);
                Ui.SetVisible(map, false);
                hint.text = "No heat map was saved for this run (its external_model.json is missing).";
                return;
            }
            scalar = RunArtifacts.OverCoverageScalarFor(runFolder);
            Render();
        }

        void Render()
        {
            if (data == null) return;

            var image = CoverageImage.Create(data, chosenMode, scalar);
            if (image == null) return;

            // One pixel covers `step` cells (large grids are sampled down to CoverageImage.MaxSize).
            int step = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(data.rows, data.cols) / (float)CoverageImage.MaxSize));
            float pixelMetres = step * data.cellSizeMeters;
            // The replay's map rectangle starts at the same grid corner, already in floor-plan coordinates.
            Vector2 origin = replayRect.width > 0f ? replayRect.position : new Vector2(data.originX, data.originY);
            map.SetHeatmapImage(image, new Rect(origin, new Vector2(image.width * pixelMetres, image.height * pixelMetres)));

            hint.text = Describe(chosenMode);
        }

        string Describe(HeatmapMode mode)
        {
            string untouched = "Dark: never cleaned. Grey: under furniture.";
            switch (mode)
            {
                case HeatmapMode.FloorCoverage:
                    return $"Time spent over each spot: cool colours up to the time the target needs, warm past it (to {HeatmapDefaults.DwellTargetScalar:0.#}×). {untouched}";
                case HeatmapMode.FloorOverCoverage:
                    return $"Cleaning beyond the target: warm colours show floor cleaned past it (to {scalar:0.#}× the target), i.e. repeat passes. {untouched}";
                default:
                    return $"How close each spot got to clean: blue (barely) through to indigo (at the target, or past it). Floor Overcoverage shows the cleaning past the target. {untouched}";
            }
        }
    }

    public sealed class ReplayPlayer : VisualElement
    {
        /// <summary>Playing from start to end takes this many real seconds, whatever the run's length.</summary>
        const float PlaybackSeconds = 20f;

        readonly RunReplay replay;
        readonly FloorMapView map;
        readonly ValueSlider slider;
        readonly Label readout;
        readonly List<Vector2> path = new List<Vector2>();
        readonly VisualElement playButton;
        IVisualElementScheduledItem ticker;
        ReplayKeyframe shownKeyframe;
        float time;
        bool playing;

        public ReplayPlayer(RunReplay replay, FloorPalette palette)
        {
            this.replay = replay;
            AddToClassList("le-replay");

            for (int i = 0; i < replay.SampleCount; i++) path.Add(new Vector2(replay.x[i], replay.y[i]));

            var level = LevelSnapshot.Parse(replay.levelJson) ?? new LevelSnapshot();
            map = new FloorMapView(level, palette);
            map.AddToClassList("le-analysis__map");
            Add(map);

            var controls = Ui.Div(this, "le-replay__controls");
            playButton = Ui.IconButton(controls, IconKind.Play, "Play or pause the replay", TogglePlay, "le-btn--ghost");
            Ui.IconButton(controls, IconKind.Undo, "Back to the start", () => Seek(0f), "le-btn--ghost");

            float duration = Mathf.Max(0.01f, replay.Duration);
            slider = new ValueSlider(0f, duration, duration, VacuumSettings.FormatDuration);
            slider.AddToClassList("le-replay__slider");
            slider.ValueChanged += Seek;
            controls.Add(slider);
            readout = Ui.Text(controls, string.Empty, "le-replay__readout");

            RegisterCallback<DetachFromPanelEvent>(_ => ticker?.Pause());
            Seek(duration);
        }

        void TogglePlay()
        {
            playing = !playing;
            playButton.Q<IconElement>().Kind = playing ? IconKind.Pause : IconKind.Play;
            if (!playing)
            {
                ticker?.Pause();
                return;
            }

            if (time >= replay.Duration - 1e-3f) Seek(0f);
            ticker ??= schedule.Execute(Tick).Every(33);
            ticker.Resume();
        }

        void Tick()
        {
            if (!playing) return;

            float next = time + replay.Duration / PlaybackSeconds * 0.033f;
            if (next >= replay.Duration)
            {
                next = replay.Duration;
                TogglePlay();
            }
            Seek(next);
        }

        void Seek(float t)
        {
            time = Mathf.Clamp(t, 0f, replay.Duration);
            slider.SetValueWithoutNotify(time);

            int index = Mathf.Clamp(Mathf.RoundToInt(time / Mathf.Max(1e-4f, replay.sampleInterval)), 0, replay.SampleCount - 1);
            map.SetPath(path, index + 1, replay.heading[index], replay.robotRadius, replay.robotShape);

            var keyframe = replay.KeyframeAt(time);
            if (keyframe != null && keyframe != shownKeyframe)
            {
                shownKeyframe = keyframe;
                map.SetCoverage(BatchStats.DecodeMap(keyframe.map, replay.mapWidth * replay.mapHeight),
                    replay.mapWidth, replay.mapHeight, replay.mapRect);
            }

            readout.text = $"{VacuumSettings.FormatDuration(time)} · {replay.coverage[index]:0.0}% clean · battery {replay.battery[index]:0}";
        }
    }

    /// <summary>
    /// A line chart of a run's coverage against simulated time, drawn with Painter2D, optionally with the
    /// battery charge as a second line and markers where coverage first reached 50, 75 and 90%. Hovering
    /// shows the values at that moment.
    /// </summary>
    public sealed class CoverageChart : VisualElement
    {
        const float AxisWidth = 40f;
        const float AxisHeight = 20f;
        const float LegendHeight = 24f;

        static readonly Color Accent = new Color(0.357f, 0.553f, 0.937f);  // --accent
        static readonly Color BatteryColor = new Color(0.949f, 0.702f, 0.298f); // --warning

        readonly IReadOnlyList<float> samples;
        readonly IReadOnlyList<float> battery;
        readonly float duration;
        readonly VisualElement plot;
        readonly VisualElement crosshair;
        readonly Label readout;
        readonly List<(float time, Label label)> markers = new List<(float, Label)>();
        float maxPercent = 100f;

        public CoverageChart(RunReport run) : this(run, null) { }

        /// <summary>A run's coverage, plus its battery from the replay when there is one.</summary>
        public CoverageChart(RunReport run, RunReplay replay)
            : this(run.coverageSamples, run.durationSeconds, BatteryPercent(run, replay), new[]
            {
                (run.timeTo50, "50%"), (run.timeTo75, "75%"), (run.timeTo90, "90%"),
            })
        {
        }

        /// <summary>
        /// Evenly spaced coverage percentages from time zero to <paramref name="duration"/> seconds, with an
        /// optional evenly spaced battery percentage series over the same span and coverage milestones.
        /// </summary>
        public CoverageChart(IReadOnlyList<float> samples, float duration, IReadOnlyList<float> battery = null,
            IEnumerable<(float time, string label)> milestones = null)
        {
            this.samples = samples ?? Array.Empty<float>();
            this.battery = battery != null && battery.Count > 1 ? battery : null;
            this.duration = duration;
            AddToClassList("le-chart");

            float top = 8f;
            if (this.battery != null)
            {
                AddToClassList("le-chart--legend");
                var legend = Ui.Div(this, "le-chart__legend");
                LegendItem(legend, "Coverage", "le-chart__key--coverage");
                LegendItem(legend, "Battery remaining", "le-chart__key--battery");
                top = LegendHeight;
            }

            plot = Ui.Div(this, "le-chart__plot");
            plot.style.left = AxisWidth;
            plot.style.bottom = AxisHeight;
            plot.style.top = top;
            plot.generateVisualContent += Draw;

            // Fit the y axis to the run, rounded up to a 25% step, so a short run still shows its curve. With
            // battery on the same axis it stays at 100%.
            float peak = 0f;
            foreach (float sample in this.samples) peak = Mathf.Max(peak, sample);
            maxPercent = this.battery != null ? 100f : Mathf.Clamp(Mathf.Ceil(peak / 25f) * 25f, 25f, 100f);

            for (int i = 0; i <= 4; i++)
            {
                float t = i / 4f;
                var tick = Ui.Text(this, $"{maxPercent * t:0}%", "le-chart__y-label");
                tick.userData = t;
            }

            var start = Ui.Text(this, "0:00", "le-chart__x-label");
            start.style.left = AxisWidth;
            var end = Ui.Text(this, VacuumSettings.FormatDuration(duration), "le-chart__x-label le-chart__x-label--end");
            end.style.right = 0f;

            if (milestones != null && duration > 0f)
            {
                foreach (var (time, label) in milestones)
                {
                    if (time < 0f || time > duration) continue;
                    var marker = Ui.Text(plot, label, "le-chart__marker");
                    marker.pickingMode = PickingMode.Ignore;
                    markers.Add((time, marker));
                }
            }

            crosshair = Ui.Div(plot, "le-chart__crosshair");
            crosshair.pickingMode = PickingMode.Ignore;
            readout = Ui.Text(plot, string.Empty, "le-chart__readout");
            readout.pickingMode = PickingMode.Ignore;
            Ui.SetVisible(crosshair, false);
            Ui.SetVisible(readout, false);

            plot.RegisterCallback<PointerMoveEvent>(evt => ShowHover(evt.localPosition.x));
            plot.RegisterCallback<PointerLeaveEvent>(_ =>
            {
                Ui.SetVisible(crosshair, false);
                Ui.SetVisible(readout, false);
            });
            RegisterCallback<GeometryChangedEvent>(_ => PlaceTicks());
        }

        internal static IReadOnlyList<float> BatteryPercent(RunReport run, RunReplay replay)
        {
            if (replay == null || replay.battery.Count < 2) return null;

            // Each sample against the capacity at that moment: the simulator's bar can change it mid-run. Older replays
            // only have the run's final capacity.
            float finalCapacity = run.vacuum != null ? run.vacuum.batteryCapacity : 0f;
            bool perSample = replay.batteryCapacity != null && replay.batteryCapacity.Count == replay.battery.Count;
            if (!perSample && finalCapacity <= 0f) return null;

            var percent = new List<float>(replay.battery.Count);
            for (int i = 0; i < replay.battery.Count; i++)
            {
                float capacity = perSample && replay.batteryCapacity[i] > 0f ? replay.batteryCapacity[i] : finalCapacity;
                percent.Add(capacity > 0f ? Mathf.Clamp(replay.battery[i] / capacity * 100f, 0f, 100f) : 0f);
            }
            return percent;
        }

        static void LegendItem(VisualElement legend, string text, string keyClass)
        {
            var item = Ui.Div(legend, "le-chart__legend-item");
            Ui.Div(item, $"le-chart__key {keyClass}");
            Ui.Text(item, text, "le-chart__legend-label");
        }

        void PlaceTicks()
        {
            float height = plot.layout.height;
            float width = plot.layout.width;
            if (float.IsNaN(height) || float.IsNaN(width)) return;

            float top = plot.resolvedStyle.top;
            foreach (var child in Children())
            {
                if (child.userData is float t) child.style.top = top + height * (1f - t) - 7f;
            }

            foreach (var (time, label) in markers) label.style.left = width * time / duration + 3f;
        }

        static float At(IReadOnlyList<float> series, float fraction) =>
            series[Mathf.Clamp(Mathf.RoundToInt(fraction * (series.Count - 1)), 0, series.Count - 1)];

        void ShowHover(float x)
        {
            float width = plot.layout.width;
            if (samples.Count < 2 || width <= 1f) return;

            int index = Mathf.Clamp(Mathf.RoundToInt(x / width * (samples.Count - 1)), 0, samples.Count - 1);
            float fraction = (float)index / (samples.Count - 1);
            float px = fraction * width;
            float seconds = fraction * duration;

            crosshair.style.left = px;
            readout.text = $"{VacuumSettings.FormatDuration(seconds)} · {samples[index]:0.0}% clean" +
                           (battery != null ? $" · battery {At(battery, fraction):0}%" : string.Empty);
            readout.style.left = Mathf.Clamp(px + 8f, 0f, Mathf.Max(0f, width - (battery != null ? 230f : 130f)));
            Ui.SetVisible(crosshair, true);
            Ui.SetVisible(readout, true);
        }

        void Draw(MeshGenerationContext context)
        {
            var rect = plot.contentRect;
            if (rect.width < 4f || rect.height < 4f) return;

            var painter = context.painter2D;

            // Recessive grid: one hairline per tick.
            painter.lineWidth = 1f;
            painter.strokeColor = new Color(1f, 1f, 1f, 0.07f);
            painter.BeginPath();
            for (int i = 0; i <= 4; i++)
            {
                float y = rect.yMax - rect.height * i / 4f;
                painter.MoveTo(new Vector2(rect.xMin, y));
                painter.LineTo(new Vector2(rect.xMax, y));
            }
            painter.Stroke();

            // Milestone markers: a faint vertical rule where coverage first crossed each threshold.
            if (markers.Count > 0)
            {
                painter.strokeColor = new Color(1f, 1f, 1f, 0.18f);
                painter.BeginPath();
                foreach (var (time, _) in markers)
                {
                    float x = rect.xMin + rect.width * time / duration;
                    painter.MoveTo(new Vector2(x, rect.yMin));
                    painter.LineTo(new Vector2(x, rect.yMax));
                }
                painter.Stroke();
            }

            if (samples.Count < 2) return;

            Vector2 Point(IReadOnlyList<float> series, int i) => new Vector2(
                rect.xMin + rect.width * i / (series.Count - 1),
                rect.yMax - rect.height * Mathf.Clamp01(series[i] / maxPercent));

            // Soft area under the coverage line, then the 2px line itself.
            painter.fillColor = new Color(Accent.r, Accent.g, Accent.b, 0.14f);
            painter.BeginPath();
            painter.MoveTo(new Vector2(rect.xMin, rect.yMax));
            for (int i = 0; i < samples.Count; i++) painter.LineTo(Point(samples, i));
            painter.LineTo(new Vector2(rect.xMax, rect.yMax));
            painter.ClosePath();
            painter.Fill();

            painter.lineJoin = LineJoin.Round;
            painter.lineCap = LineCap.Round;

            if (battery != null)
            {
                painter.lineWidth = 1.5f;
                painter.strokeColor = BatteryColor;
                painter.BeginPath();
                painter.MoveTo(Point(battery, 0));
                for (int i = 1; i < battery.Count; i++) painter.LineTo(Point(battery, i));
                painter.Stroke();
            }

            painter.lineWidth = 2f;
            painter.strokeColor = Accent;
            painter.BeginPath();
            painter.MoveTo(Point(samples, 0));
            for (int i = 1; i < samples.Count; i++) painter.LineTo(Point(samples, i));
            painter.Stroke();
        }
    }
}
