using System;
using System.Collections.Generic;
using System.IO;
using RobotVacuum.Level;
using RobotVacuum.LevelEditor;
using RobotVacuum.Sim;
using RobotVacuum.Sim.Control;
using UnityEngine;

namespace RobotVacuum.Headless
{
    /// <summary>
    /// Carries out one shard of a headless job: each run goes through a <see cref="SimulationSession"/> started
    /// with headless = true, exactly the way the GUI starts a run, so a headless run and a rendered run of the
    /// same configuration and seed are built and recorded by the same code (2.17). A <see cref="RunRecorder"/>
    /// adds the per-run metrics and telemetry (2.4, 2.19).
    ///
    /// Output folder layout:
    /// <code>
    ///   results.json            ShardResults: every finished run's outcome (rewritten as it goes)
    ///   heartbeat.json          progress, every ~2 real seconds
    ///   runs/&lt;guid&gt;/           one folder per run: config.json, result.json, summary.json, telemetry.csv,
    ///                           replay.json, external_model.json, heatmap PNGs (same as a GUI run)
    /// </code>
    /// One run failing (bad floor plan, algorithm crash, wall-clock limit) is recorded and the shard moves on (4.5, 2.11).
    /// </summary>
    public sealed class HeadlessJobRunner : MonoBehaviour
    {
        const float HeartbeatInterval = 2f;

        HeadlessArgs args;
        HeadlessJob job;
        string outputFolder;
        FileStream outputLock;
        FloorPalette palette;
        ShardResults results;
        readonly List<RunSpec> queue = new List<RunSpec>();
        int nextInQueue;
        int sinceReport;
        bool done;
        float nextHeartbeat;

        // The run in progress
        RunSpec currentRun;
        RunConfiguration currentConfig;
        RunOutcome currentOutcome;
        LevelData currentLevel;
        SimulationSession session;
        RunRecorder recorder;
        bool sessionEnded;
        float runStartedRealtime;

        public void Begin(HeadlessArgs launchArgs)
        {
            args = launchArgs;
            Application.runInBackground = true;
            Application.targetFrameRate = -1;
            QualitySettings.vSyncCount = 0;

            try
            {
                BeginJob();
            }
            catch (Exception ex)
            {
                Crash(ex);
            }
        }

        void BeginJob()
        {
            job = HeadlessJob.Load(args.configPath, out var errors);
            if (!TryClaimOutputFolder(job?.campaignId)) return;

            if (args.errors.Count > 0)
            {
                Reject(args.errors);
                return;
            }

            if (job == null)
            {
                Reject(errors);
                return;
            }

            int shardCount = args.shardCount > 0 ? args.shardCount : job.execution.shardCount;
            int shardIndex = Mathf.Max(0, args.shardIndex);
            if (shardIndex >= shardCount)
            {
                Reject(new List<string> { $"Shard index {shardIndex} is outside the {shardCount} shard(s) of this job." });
                return;
            }

            foreach (string note in job.loadNotes) Log(note);
            foreach (string warning in job.warnings) Debug.LogWarning($"[headless] Warning: {warning}");

            var mine = job.RunsForShard(shardIndex, shardCount);
            Log($"Job \"{job.campaignName}\" ({job.campaignId}) is valid: {job.runs.Count} run(s) in total, {mine.Count} in shard {shardIndex + 1} of {shardCount}.");

            if (args.validateOnly)
            {
                Quit(HeadlessBootstrap.ExitOk);
                return;
            }

            // Every run folder goes under this node's output folder, ready to upload as one tree.
            RunArtifacts.RootOverride = Path.Combine(outputFolder, "runs");
            RunArtifacts.SaveModelFile = job.execution.saveExternalModel;
            RunArtifacts.SaveImages = job.execution.saveHeatmapImages;

            // SimConfig loads lazily and, on first load, resets FloorTuning from the GUI's saved settings. Load it
            // now so that can't happen in the middle of a run and undo the job's floor efforts. Nothing here
            // writes SimConfig, so a local headless run never changes the GUI's saved configuration.
            _ = SimConfig.CellSize;

            palette = job.BuildPalette();

            string fingerprint = job.Fingerprint();
            results = new ShardResults
            {
                campaignId = job.campaignId,
                campaignName = job.campaignName,
                shardIndex = shardIndex,
                shardCount = shardCount,
                startedUtc = DateTime.UtcNow.ToString("o"),
                host = HostInfo.Current(),
                totalRuns = mine.Count,
                jobFingerprint = fingerprint,
                warnings = new List<string>(job.warnings),
            };

            // Resume: a retried node (Spot interruption, crash) keeps the runs it already finished. Only results of this
            // very job and shard are kept: anything else in the folder is refused rather than mixed in or overwritten.
            var alreadyFinished = new HashSet<int>();
            var previous = args.resume ? ShardResults.TryRead(outputFolder) : null;
            if (previous != null && previous.status != "invalid")
            {
                string other = null;
                if (previous.campaignId != job.campaignId)
                    other = $"another campaign (\"{previous.campaignId}\")";
                else if (previous.shardIndex != shardIndex || previous.shardCount != shardCount)
                    other = $"shard {previous.shardIndex + 1} of {previous.shardCount}, not shard {shardIndex + 1} of {shardCount}";
                else if (previous.jobFingerprint != fingerprint)
                    other = string.IsNullOrEmpty(previous.jobFingerprint)
                        ? "a job this build can't confirm is the same (written by an older build, or by hand)"
                        : "an earlier version of this job: its floor plans, configurations, runs or algorithms have changed since";
                if (other != null)
                {
                    RejectKeepingFolder($"The output folder {outputFolder} already holds results of {other}. " +
                                        "Nothing was changed. To replace those results, run again with -noResume; to keep them, choose another -outputPath.");
                    return;
                }

                var specs = new Dictionary<int, RunSpec>();
                foreach (var run in mine) specs[run.runIndex] = run;
                int ignored = 0;
                foreach (var outcome in previous.runs ?? new List<RunOutcome>())
                {
                    if (outcome != null && specs.TryGetValue(outcome.runIndex, out var spec) && SameRun(outcome, spec) && alreadyFinished.Add(outcome.runIndex))
                        results.runs.Add(outcome);
                    else
                        ignored++;
                }
                results.startedUtc = previous.startedUtc ?? results.startedUtc;
                Log($"Resuming: {results.runs.Count} run(s) already finished on an earlier attempt." +
                    (ignored > 0 ? $" {ignored} recorded run(s) that don't match this shard's runs were dropped and will be run again." : string.Empty));
            }
            RecountResults();

            foreach (var run in mine)
                if (!alreadyFinished.Contains(run.runIndex)) queue.Add(run);

            results.WriteTo(outputFolder);
            StartNextRun();
        }

        static bool SameRun(RunOutcome outcome, RunSpec spec) =>
            outcome.seed == spec.seed && outcome.floorPlanIndex == spec.floorPlan && outcome.configurationIndex == spec.configuration &&
            string.Equals(outcome.algorithm, spec.algorithm, StringComparison.Ordinal);

        // ---------------------------------------------------------------- output folder

        /// <summary>Held open while a job writes its output folder; deleted when it closes. Not a result: never copied.</summary>
        public const string LockFileName = ".headless.lock";

        /// <summary>
        /// Resolves and creates the output folder and takes its lock, so a second process given the same folder is refused
        /// instead of overwriting this one's results. On failure the reason is logged and the process exits with 2; nothing
        /// is written, since there is nowhere usable to write it.
        /// </summary>
        bool TryClaimOutputFolder(string campaignId)
        {
            try
            {
                outputFolder = ResolveOutputFolder(campaignId);
                if (File.Exists(outputFolder))
                    return RefuseFolder($"-outputPath {outputFolder} is a file, not a folder.");
                Directory.CreateDirectory(outputFolder);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                                       ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                return RefuseFolder($"Can't use the output folder \"{args.outputPath ?? outputFolder}\": {ex.Message}");
            }

            outputLock = TryLock(outputFolder, out string holder);
            if (outputLock == null)
                return RefuseFolder($"Another headless job{holder} is already writing to the output folder {outputFolder}. " +
                                    $"Wait for it to finish, or choose another -outputPath. (If no job is running, delete {LockFileName} in that folder.)");
            return true;
        }

        bool RefuseFolder(string message)
        {
            done = true;
            Debug.LogError($"[headless] {message}");
            outputFolder = null;
            Quit(HeadlessBootstrap.ExitInvalid);
            return false;
        }

        static FileStream TryLock(string folder, out string holder)
        {
            holder = string.Empty;
            string path = Path.Combine(folder, LockFileName);
            int self = System.Diagnostics.Process.GetCurrentProcess().Id;

            // Windows enforces FileShare.None between processes; elsewhere it may not, so a live owner's process id decides.
            if (Application.platform != RuntimePlatform.WindowsPlayer && Application.platform != RuntimePlatform.WindowsEditor &&
                Application.platform != RuntimePlatform.WindowsServer && LockOwner(path, out int owner) && owner != self && IsRunning(owner))
            {
                holder = $" (process {owner})";
                return null;
            }

            try
            {
                var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 256, FileOptions.DeleteOnClose);
                stream.SetLength(0);
                byte[] id = System.Text.Encoding.ASCII.GetBytes(self.ToString(System.Globalization.CultureInfo.InvariantCulture));
                stream.Write(id, 0, id.Length);
                stream.Flush();
                return stream;
            }
            catch (IOException)
            {
                if (LockOwner(path, out int current)) holder = $" (process {current})";
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        static bool LockOwner(string path, out int owner)
        {
            owner = 0;
            try
            {
                return File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out owner) && owner > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        static bool IsRunning(int processId)
        {
            try
            {
                using (var process = System.Diagnostics.Process.GetProcessById(processId)) return !process.HasExited;
            }
            catch (Exception)
            {
                return false;
            }
        }

        void ReleaseOutputFolder()
        {
            if (outputLock == null) return;
            string path = outputLock.Name;
            try { outputLock.Dispose(); } catch (Exception) { }
            outputLock = null;
            try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
        }

        /// <summary>True when results.json in the output folder records real runs (not a rejected job), which must not be overwritten.</summary>
        bool FolderHoldsRunResults()
        {
            var existing = outputFolder != null ? ShardResults.TryRead(outputFolder) : null;
            return existing != null && existing.status != "invalid";
        }

        // ---------------------------------------------------------------- frame loop

        void Update()
        {
            if (done) return;

            try
            {
                if (Time.realtimeSinceStartup >= nextHeartbeat)
                {
                    WriteHeartbeat("running");
                    nextHeartbeat = Time.realtimeSinceStartup + HeartbeatInterval;
                }

                if (session == null) return;

                if (sessionEnded)
                {
                    CompleteRun(null);
                    return;
                }

                float limit = job.execution.maxRealSecondsPerRun;
                if (limit > 0f && Time.realtimeSinceStartup - runStartedRealtime > limit)
                    CompleteRun($"The run took longer than the {limit.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} s wall-clock limit (execution.maxRealSecondsPerRun) and was stopped.");
            }
            catch (Exception ex)
            {
                Crash(ex);
            }
        }

        // ---------------------------------------------------------------- runs

        void StartNextRun()
        {
            while (nextInQueue < queue.Count)
            {
                if (TryStartRun(queue[nextInQueue++])) return;
            }

            FinishJob();
        }

        /// <summary>Starts one run. False when it couldn't start; its failure has been recorded.</summary>
        bool TryStartRun(RunSpec run)
        {
            currentRun = run;
            currentConfig = job.configurations[run.configuration];
            var plan = job.floorPlans[run.floorPlan];

            currentOutcome = new RunOutcome
            {
                runIndex = run.runIndex,
                floorPlanIndex = run.floorPlan,
                floorPlan = plan != null ? plan.name : null,
                configurationIndex = run.configuration,
                configuration = currentConfig.name,
                algorithm = run.algorithm,
                algorithmName = AlgorithmCatalog.NameOf(run.algorithm),
                seed = run.seed,
                slam = currentConfig.sensing.slam,
                endReason = "NotStarted",
                batteryCapacity = currentConfig.battery.capacity,
                targetMaxClean = currentConfig.simulation.targetMaxClean,
                cellSizeMeters = currentConfig.simulation.cellSizeMeters,
            };

            try
            {
                currentConfig.simulation.TryHeatmapMode(out var heatmapMode);
                currentConfig.sensing.TryCorrectionQuality(out var correctionQuality);
                var sensing = currentConfig.sensing;

                // A private copy of the floor plan, coverings resolved by name against the job's palette.
                var snapshot = LevelSnapshot.Parse(plan.ToJson(false));
                FloorPlanFiles.ResolveFloorNames(snapshot, palette);
                currentLevel = SimLauncher.BuildLevel(snapshot, palette);
                currentOutcome.floorAreaSquareMeters = currentLevel.TotalFloorArea();

                var inWalls = FloorPlanChecks.FurnitureInWalls(currentLevel);
                if (inWalls.Count > 0)
                    return FailToStart($"Furniture overlaps a wall in this floor plan, so it can't be simulated: {string.Join(", ", inWalls)}. " +
                                       "Move it clear of the walls.");

                // Same pre-run warnings the GUI shows (1.2.4, 1.2.5), the job's warnings about this floor plan, and where the
                // vacuum starts. As in the GUI, the run still goes ahead.
                currentOutcome.warnings.AddRange(RunChecks.Problems(currentLevel));
                currentOutcome.warnings.AddRange(FloorPlanChecks.StartWarnings(currentLevel));
                if (run.floorPlan < job.planWarnings.Count) currentOutcome.warnings.AddRange(job.planWarnings[run.floorPlan]);

                ApplyFloorEfforts(currentConfig);

                var settings = new RunSettings
                {
                    // The job has already resolved the name to a catalog id.
                    algorithmId = run.algorithm,
                    randomSeed = false,
                    seed = run.seed,
                    targetMaxClean = currentConfig.simulation.targetMaxClean,
                    heatmapMode = heatmapMode,
                    driveSpeed = currentConfig.vacuum.driveSpeed,
                    reverseSpeed = currentConfig.vacuum.reverseSpeed,
                    turnSpeed = currentConfig.vacuum.turnSpeed,
                    batteryCapacity = currentConfig.battery.capacity,
                    shape = currentConfig.vacuum.TryShape(out var shapeKind) ? shapeKind : VacuumShapeKind.Round,
                    cellSizeMeters = currentConfig.simulation.cellSizeMeters,
                    vacuumPower = currentConfig.vacuum.vacuumPower,
                    maxSimulatedSeconds = currentConfig.simulation.maxSimulatedSeconds,
                    slam = sensing.slam,
                    noiseScale = sensing.noiseScale,
                    lidarEnabled = sensing.lidarEnabled,
                    lidarRangeMeters = sensing.lidarRangeMeters,
                    lidarHalfAngleDegrees = sensing.lidarHalfAngleDegrees,
                    lidarRayCount = sensing.lidarRayCount,
                    floorSensorEnabled = sensing.floorSensorEnabled,
                    slamCorrectionQuality = correctionQuality,
                    slamLoopClosure = sensing.slamLoopClosure,
                    showBeliefOverlay = false,
                    logAlgorithmDecisions = currentConfig.simulation.logAlgorithmDecisions,
                };

                sessionEnded = false;
                if (!SimulationSession.TryStart(currentLevel, settings, headless: true, OnRunBegan, out session, out string error))
                {
                    session = null;
                    return FailToStart(error);
                }

                session.Finished += OnSessionFinished;
                runStartedRealtime = Time.realtimeSinceStartup;
                Log($"Run {run.runIndex}: {currentOutcome.floorPlan} / {currentConfig.name} / {currentOutcome.algorithmName} / seed {run.seed} started.");
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                CloseSession();
                return FailToStart($"Could not start the run: {ex.Message}");
            }
        }

        // Called by the session once the robot exists and before it first moves.
        void OnRunBegan(SimulationSession started)
        {
            var battery = started.Runner.Battery;
            if (battery != null)
            {
                var b = currentConfig.battery;
                battery.ConfigureDrain(b.distanceEnergyPerMeter, b.turnEnergyPerDegree, b.operatingEnergyPerSecond, b.stalledEnergyPerSecond);
            }

            recorder = new RunRecorder(new SimWorld(started), job.campaignId, currentRun.runIndex, headless: true,
                telemetryIntervalOverride: currentConfig.simulation.telemetryInterval,
                vacuumOverride: currentConfig.ToVacuumSettings(),
                jobFloorEfforts: currentConfig.floorEfforts ?? new List<SimConfig.FloorEffort>());
        }

        // The session ended the run on its own: battery empty, time cap, or the algorithm failed. The run is
        // frozen in place and its config.json/result.json/model are saved; the rest happens in Update.
        void OnSessionFinished(SimulationSession ended)
        {
            if (ended != session) return;
            recorder?.Freeze();
            sessionEnded = true;
        }

        void CompleteRun(string forcedError)
        {
            var outcome = currentOutcome;

            // The recorder reads the live grid, so it finishes before the session tears the run down.
            RunReport report = null;
            if (recorder != null)
            {
                recorder.Freeze();
                string reason = forcedError != null ? "Wall-clock limit"
                    : SimWorld.Describe(session.Result != null ? session.Result.endReason : RunEndReason.None);
                report = recorder.Finish(reason, save: false);
                recorder.WriteFiles();
                recorder.Detach();
                recorder = null;
            }

            string runFolder = session.RunFolder;
            session.Finished -= OnSessionFinished;
            session.Close(); // a run still going is ended and saved as stopped; a finished one is just torn down
            var result = session.Result;
            session = null;

            outcome.succeeded = forcedError == null && result != null && result.succeeded;
            outcome.error = forcedError ?? result?.errorMessage ?? report?.failure;
            outcome.endReason = forcedError != null ? RunEndReason.Error.ToString()
                : result != null ? result.endReason.ToString() : RunEndReason.None.ToString();

            if (result != null)
            {
                outcome.coveragePercent = result.coveragePercent;
                outcome.fullyCleanedPercent = result.fullyCleanedPercent;
                outcome.simulatedSeconds = result.simulatedSeconds;
                outcome.realSeconds = result.realSeconds;
                outcome.blockedAreaSquareMeters = result.blockedAreaSquareMeters;
                outcome.targetMaxClean = result.targetMaxClean;
            }

            if (report != null)
            {
                outcome.batteryUsed = report.batteryUsed;
                outcome.batteryEmptied = report.batteryEmptied;
                outcome.distanceMeters = report.distanceMeters;
                outcome.revisitCount = report.revisitCount;
                outcome.timeTo50 = report.timeTo50;
                outcome.timeTo75 = report.timeTo75;
                outcome.timeTo90 = report.timeTo90;
                outcome.cellSizeMeters = report.cellSize;

                for (int i = 0; i < report.roomNames.Count; i++)
                {
                    outcome.rooms.Add(new RoomOutcome
                    {
                        name = report.roomNames[i],
                        coveragePercent = At(report.roomCoverage, i),
                        areaSquareMeters = At(report.roomArea, i),
                        seconds = At(report.roomSeconds, i),
                        distanceMeters = At(report.roomDistance, i),
                        batteryUsed = At(report.roomBattery, i),
                        entries = i < report.roomVisits.Count ? report.roomVisits[i] : 0,
                    });
                }
            }

            outcome.runFolder = Relative(runFolder);
            Log($"Run {outcome.runIndex}: {outcome.endReason}, coverage {outcome.coveragePercent:0.00}%, " +
                $"{outcome.simulatedSeconds:0} s simulated in {outcome.realSeconds:0.0} s." +
                (outcome.succeeded ? string.Empty : $" FAILED: {outcome.error}"));

            ReleaseLevel();
            Record(outcome);
            StartNextRun();
        }

        bool FailToStart(string message)
        {
            currentOutcome.succeeded = false;
            currentOutcome.error = message;
            currentOutcome.endReason = "NotStarted";
            Debug.LogWarning($"[headless] Run {currentOutcome.runIndex} could not start: {message}");

            ReleaseLevel();
            Record(currentOutcome);
            return false;
        }

        void Record(RunOutcome outcome)
        {
            results.runs.Add(outcome);
            RecountResults();

            if (++sinceReport >= job.execution.reportEveryNRuns)
            {
                sinceReport = 0;
                results.WriteTo(outputFolder);
            }
        }

        void RecountResults()
        {
            results.completedRuns = results.runs.Count;
            results.failedRuns = 0;
            foreach (var r in results.runs) if (!r.succeeded) results.failedRuns++;
        }

        void ApplyFloorEfforts(RunConfiguration config)
        {
            FloorTuning.ClearAll();
            foreach (var entry in config.floorEfforts)
            {
                // FloorTuning is keyed by the covering's exact label; the job matches names without regard to case.
                for (int i = 0; i < palette.Count; i++)
                    if (string.Equals(palette.LabelOf(i), entry.floor, StringComparison.OrdinalIgnoreCase))
                        FloorTuning.SetCleaningEffort(palette.LabelOf(i), entry.effort);
            }
        }

        // ---------------------------------------------------------------- end of job

        void FinishJob()
        {
            if (done) return;
            done = true;

            results.status = "completed";
            results.finishedUtc = DateTime.UtcNow.ToString("o");
            results.WriteTo(outputFolder);
            WriteHeartbeat("completed");
            CleanUp();

            Log($"Shard finished: {results.completedRuns} run(s), {results.failedRuns} failed. Results: {Path.Combine(outputFolder, ShardResults.FileName)}");
            Quit(results.failedRuns > 0 ? HeadlessBootstrap.ExitSomeRunsFailed : HeadlessBootstrap.ExitOk);
        }

        /// <summary>Refuses the job without touching the output folder, whose results belong to another job.</summary>
        void RejectKeepingFolder(string message)
        {
            done = true;
            Debug.LogError($"[headless] {message}");
            CleanUp();
            Quit(HeadlessBootstrap.ExitInvalid);
        }

        void Reject(List<string> errors)
        {
            done = true;
            foreach (string error in errors) Debug.LogError($"[headless] Invalid job: {error}");

            // A rejected job never overwrites the results of runs that really happened.
            if (FolderHoldsRunResults())
            {
                Log($"The output folder already holds results of earlier runs; they were left as they are.");
                Quit(HeadlessBootstrap.ExitInvalid);
                return;
            }

            var invalid = new ShardResults
            {
                status = "invalid",
                errors = errors,
                startedUtc = DateTime.UtcNow.ToString("o"),
                finishedUtc = DateTime.UtcNow.ToString("o"),
                host = HostInfo.Current(),
            };
            if (job != null)
            {
                invalid.campaignId = job.campaignId;
                invalid.campaignName = job.campaignName;
            }

            try { invalid.WriteTo(outputFolder); }
            catch (Exception ex) { Debug.LogWarning($"[headless] Could not write results: {ex.Message}"); }

            Quit(HeadlessBootstrap.ExitInvalid);
        }

        void Crash(Exception ex)
        {
            Debug.LogException(ex);
            if (done) return;
            done = true;

            try
            {
                if (results != null && outputFolder != null)
                {
                    results.status = "failed";
                    results.errors.Add($"The job crashed: {ex.Message}");
                    results.finishedUtc = DateTime.UtcNow.ToString("o");
                    results.WriteTo(outputFolder);
                    WriteHeartbeat("failed");
                }
            }
            catch (Exception inner)
            {
                Debug.LogException(inner);
            }

            CleanUp();
            Quit(HeadlessBootstrap.ExitCrashed);
        }

        void CleanUp()
        {
            ReleaseOutputFolder();
            CloseSession();
            ReleaseLevel();
            FloorTuning.ClearAll();
            HeadlessJob.DestroyPalette(palette);
            palette = null;
        }

        void CloseSession()
        {
            recorder?.Detach();
            recorder = null;
            if (session == null) return;
            session.Finished -= OnSessionFinished;
            session.Close();
            session = null;
        }

        void ReleaseLevel()
        {
            if (currentLevel != null) Destroy(currentLevel);
            currentLevel = null;
        }

        void OnDestroy()
        {
            CloseSession();
            ReleaseOutputFolder();
        }

        // ---------------------------------------------------------------- helpers

        void WriteHeartbeat(string status)
        {
            if (outputFolder == null || results == null) return;
            new Heartbeat
            {
                status = status,
                currentRunIndex = session != null && currentRun != null ? currentRun.runIndex : -1,
                completedRuns = results.completedRuns,
                totalRuns = results.totalRuns,
                currentSimulatedSeconds = session != null ? session.SimulatedSeconds : 0f,
                currentCoveragePercent = session?.Runner != null ? session.Runner.CoveragePercent : 0f,
            }.WriteTo(outputFolder);
        }

        string ResolveOutputFolder(string campaignId)
        {
            if (!string.IsNullOrWhiteSpace(args.outputPath)) return Path.GetFullPath(args.outputPath);
            return Path.Combine(Application.persistentDataPath, "HeadlessJobs", string.IsNullOrEmpty(campaignId) ? "invalid" : campaignId);
        }

        string Relative(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return null;
            try { return Path.GetRelativePath(outputFolder, folder).Replace('\\', '/'); }
            catch (Exception) { return folder; }
        }

        static float At(List<float> values, int index) => index < values.Count ? values[index] : 0f;

        static void Log(string message) => Debug.Log($"[headless] {message}");

        void Quit(int code)
        {
            ReleaseOutputFolder();
            Debug.Log($"[headless] Exiting with code {code}.");

            // An algorithm thread abandoned as a zombie (one that would not stop, see AlgorithmHost) makes Mono's own
            // shutdown fail: it can't abort the thread and the process crashes, so the exit code (10, say) is lost and
            // whoever started the job sees a crash. Everything is written by now (results.json, heartbeat, the log),
            // so end the process directly with the code instead.
            int zombies = AlgorithmHost.LiveZombies;
            if (zombies > 0 && !Application.isEditor)
            {
                Debug.Log($"[headless] {zombies} abandoned algorithm thread(s) still running: ending the process directly.");
                ProcessExit.Now(code);
            }

            Application.Quit(code);
        }
    }

    /// <summary>Ends this process at once with an exit code, skipping the runtime's shutdown.</summary>
    static class ProcessExit
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool TerminateProcess(IntPtr process, uint exitCode);

        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "_exit")]
        static extern void PosixExit(int status);

        /// <summary>Returns only if the platform call isn't available; the caller then quits the normal way.</summary>
        public static void Now(int code)
        {
            try
            {
                if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsServer)
                    TerminateProcess(GetCurrentProcess(), (uint)code);
                else
                    PosixExit(code);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[headless] Could not end the process directly ({ex.GetType().Name}); quitting normally.");
            }
        }
    }
}
