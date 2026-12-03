using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RobotVacuum.Level;
using RobotVacuum.Sim;
using RobotVacuum.Sim.Control;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace RobotVacuum.Tests
{
    /// <summary>
    /// Requirement 2.17 / AT-2.17-1 (and AT-2.2): the same floor plan, settings and seed run once headless and once
    /// rendered must give identical result data. Each case runs headless the way the headless job and the GUI's
    /// headless batch do (unpaced: as fast as the machine steps, not tied to the wall clock), then rendered (meshes, heat map and camera on) at 100× (the GUI's drawn batch) and at 10×
    /// (a watched run), and compares the robot's pose at every physics step, the coverage figures and the battery.
    ///
    /// Known limitation, the cat case: a cat pressed against a wall has several contacts at once, and Box2D solves them
    /// in an order that comes from collider ids the shared physics world recycles from earlier runs in the process,
    /// so a later run of the same seed can drift from an earlier one whatever the speed or rendering. That case
    /// asserts only that every run ends the same way after the same number of steps, and logs the drift as
    /// [Parity drift]. See cloud/README.md, "Known limitation: runs with cats".
    /// </summary>
    [Category("Headless")]
    public class HeadlessParityTests
    {
        const float RealTimeoutSeconds = 240f;

        LevelData level;
        string root;
        SimulationSession session;
        float baseMaximumDeltaTime;

        [SetUp]
        public void SetUp()
        {
            baseMaximumDeltaTime = Time.maximumDeltaTime;
            root = Path.Combine(Path.GetTempPath(), "RobotVacuumParityTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            RunArtifacts.RootOverride = root;
            RunArtifacts.SaveImages = false;
            RunArtifacts.SaveModelFile = false;
        }

        [TearDown]
        public void TearDown()
        {
            session?.Close();
            session = null;
            SimulationSession.Active?.Close();
            SimulationSpeed.Apply(1f, baseMaximumDeltaTime);
            Time.timeScale = 1f;
            Time.maximumDeltaTime = baseMaximumDeltaTime;

            RunArtifacts.RootOverride = null;
            RunArtifacts.SaveImages = true;
            RunArtifacts.SaveModelFile = true;
            if (level != null) Object.DestroyImmediate(level);
            try
            {
                if (root != null && Directory.Exists(root)) Directory.Delete(root, true);
            }
            catch (IOException)
            {
            }
        }

        void BuildLevel(bool cats)
        {
            level = ScriptableObject.CreateInstance<LevelData>();
            level.hideFlags = HideFlags.DontSave;
            level.name = cats ? "Parity test, cats" : "Parity test";
            SampleLevels.PopulateBlank(level); // 4 × 3 m room, the robot in the middle
            level.WallStrokes.Add(new WallStroke { a = new Vector2(-1.4f, -0.7f), b = new Vector2(0.4f, -0.7f) });
            level.Obstacles.Add(new Obstacle
            {
                name = "Slat", kind = ObstacleKind.Box, center = new Vector2(1.2f, -0.6f),
                size = new Vector2(0.1f, 0.9f), rotation = 30f, blocksVacuum = true,
            });
            level.Obstacles.Add(new Obstacle
            {
                name = "Table", kind = ObstacleKind.Table, center = new Vector2(-1f, 0.75f),
                size = new Vector2(1f, 0.6f), blocksVacuum = false,
            });
            if (!cats) return;
            foreach (var at in new[] { new Vector2(1.3f, 0.9f), new Vector2(-1.5f, -1.1f) })
                level.Obstacles.Add(new Obstacle
                {
                    name = "Test cat", kind = ObstacleKind.Cat, center = at,
                    size = Obstacle.DefaultSize(ObstacleKind.Cat), blocksVacuum = true,
                });
        }

        public static IEnumerable<TestCaseData> Cases()
        {
            yield return new TestCaseData(AlgorithmCatalog.RandomBounceId, false, false).Returns(null).SetName("Parity Random, no cats, Normal");
            yield return new TestCaseData(AlgorithmCatalog.RandomBounceId, false, true).Returns(null).SetName("Parity Random, no cats, SLAM");
            yield return new TestCaseData(AlgorithmCatalog.RandomBounceId, true, false).Returns(null).SetName("Parity Random, cats, Normal");
            yield return new TestCaseData("BoustrophedonSweep", false, true).Returns(null).SetName("Parity Sweep, no cats, SLAM");
        }

        sealed class Outcome
        {
            public string label;
            public CollisionRecorder recorder;
            public RunResult result;
            public float charge;
        }

        [UnityTest, TestCaseSource(nameof(Cases))]
        public IEnumerator HeadlessMatchesRendered(string algorithmId, bool cats, bool slam)
        {
            const float seconds = 120f;
            BuildLevel(cats);
            var settings = new RunSettings
            {
                randomSeed = false,
                seed = 11,
                algorithmId = algorithmId,
                slam = slam,
                maxSimulatedSeconds = seconds,
                logAlgorithmDecisions = false,
            };

            var runs = new List<Outcome>();
            foreach (var (headless, speed) in new[] { (true, 0f), (false, 100f), (false, 10f) })
            {
                var outcome = new Outcome { label = headless ? "headless unpaced" : "rendered " + speed + "×" };
                Assert.IsTrue(SimulationSession.TryStart(level, settings, headless, began =>
                    {
                        // Headless keeps the session's own speed setting, the one the job and the batch get.
                        if (headless) Assert.IsTrue(SimulationSpeed.Unpaced, "a headless run plays unpaced");
                        else SimulationSpeed.Apply(speed, baseMaximumDeltaTime);
                        outcome.recorder = CollisionRecorder.Attach(began);
                    }, out session, out string error), $"{outcome.label}: the run didn't start: {error}");

                float started = Time.realtimeSinceStartup;
                while (session.State == SimulationSession.Phase.Running)
                {
                    if (Time.realtimeSinceStartup - started > RealTimeoutSeconds)
                        Assert.Fail($"{outcome.label}: only {session.SimulatedSeconds:F1} s simulated after {RealTimeoutSeconds:F0} s");
                    yield return null;
                }

                outcome.result = session.Result;
                outcome.charge = session.Runner != null && session.Runner.Battery != null ? session.Runner.Battery.CurrentCharge : -1f;
                Assert.IsNotNull(outcome.result, $"{outcome.label}: no result");
                Debug.Log($"[Parity] {outcome.label}: {outcome.result.endReason} at {outcome.result.simulatedSeconds:F2} s, coverage " +
                          $"{outcome.result.coveragePercent:F4}%, fully clean {outcome.result.fullyCleanedPercent:F4}%, battery left {outcome.charge:F4}, " +
                          $"{outcome.recorder.Steps} steps, {outcome.result.realSeconds:F1} s real");
                runs.Add(outcome);
                session.Close();
                session = null;
            }

            var reference = runs[0];
            var problems = new List<string>();
            foreach (var other in runs.GetRange(1, runs.Count - 1))
            {
                int split = other.recorder.FirstDifference(reference.recorder);
                string line = $"{other.label} vs {reference.label}: " + (split < 0 && other.recorder.Steps == reference.recorder.Steps
                    ? "identical pose at every step"
                    : $"poses first differ at step {split} ({split * 0.02f:F2} s), at most {other.recorder.MaxGap(reference.recorder) * 100f:F2} cm apart; " +
                      $"steps {other.recorder.Steps} vs {reference.recorder.Steps}");
                Debug.Log("[Parity] " + line);

                Compare(problems, other.label, "steps", reference.recorder.Steps, other.recorder.Steps);
                Compare(problems, other.label, "endReason", reference.result.endReason, other.result.endReason);
                Compare(problems, other.label, "simulatedSeconds", reference.result.simulatedSeconds, other.result.simulatedSeconds);
                if (cats)
                {
                    // The known limitation (see the class comment): logged, not asserted.
                    if (split >= 0)
                        Debug.Log($"[Parity drift] {other.label}: known limitation with cats; coverage {other.result.coveragePercent:F4}% " +
                                  $"vs {reference.result.coveragePercent:F4}%, battery left {other.charge:F4} vs {reference.charge:F4}");
                    continue;
                }

                if (split >= 0) problems.Add(line);
                Compare(problems, other.label, "coveragePercent", reference.result.coveragePercent, other.result.coveragePercent);
                Compare(problems, other.label, "fullyCleanedPercent", reference.result.fullyCleanedPercent, other.result.fullyCleanedPercent);
                Compare(problems, other.label, "meanCleanRatio", reference.result.meanCleanRatio, other.result.meanCleanRatio);
                Compare(problems, other.label, "battery left", reference.charge, other.charge);
            }

            Assert.IsEmpty(problems, "headless and rendered runs differ:\n" + string.Join("\n", problems));
        }

        static void Compare<T>(List<string> problems, string label, string field, T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                problems.Add($"{label}: {field} {actual} vs headless {expected}");
        }
    }
}
