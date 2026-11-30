using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RobotVacuum.LevelEditor;
using RobotVacuum.Sim;

namespace RobotVacuum.Tests
{
    /// <summary>
    /// Batch trials live in batch files (<see cref="BatchArchive"/>), not the run history, so everything the
    /// statistical report (<see cref="ComparativeReport"/>) reads has to survive the round trip through a file.
    /// </summary>
    public class BatchArchiveReportTests
    {
        string folder;

        [SetUp]
        public void SetUp()
        {
            folder = Path.Combine(Path.GetTempPath(), "rv-batch-report-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        static RunReport Trial(string batchId, string algorithm, int seed, float coverage) => new RunReport
        {
            id = $"{batchId}-{algorithm}-{seed}",
            batchId = batchId,
            levelName = "Flat",
            finishedAt = new DateTime(2026, 11, 29, 12, 0, 0).ToString("o"),
            vacuum = new VacuumSettings(),
            algorithmId = algorithm,
            algorithmName = algorithm,
            seed = seed,
            coveragePercent = coverage,
            durationSeconds = 600f,
            distanceMeters = 200f,
            batteryUsed = 100f,
            floorArea = 40f,
            revisitCount = 50,
            conditionsRecorded = true,
            slam = true,
            noiseScale = 1.5f,
            lidarEnabled = true,
            lidarRangeMeters = 6f,
            lidarHalfAngleDegrees = 90f,
            lidarRayCount = 180,
            floorSensorEnabled = false,
        };

        [Test]
        public void Trial_KeepsReportFields_ThroughSaveAndLoad()
        {
            var failed = Trial("b1", "Sweep", 3, 41f);
            failed.failure = "Step took too long";
            failed.failureKind = "Timeout";
            failed.algorithmSwitches.Add(new RunAlgorithmSwitch { simSeconds = 12f, fromId = "Sweep", fromName = "Sweep", toId = "Random", toName = "Random" });
            failed.parameterEvents.Add(new ParameterEvent { time = 20f, parameter = "Drive speed", from = "0.3", to = "0.5" });

            BatchArchive.Save(BatchArchive.Build("b1", new List<RunReport> { failed, Trial("b1", "Random", 3, 60f) }), folder);
            var loaded = BatchArchive.LoadAll(folder);

            Assert.AreEqual(1, loaded.Count);
            Assert.AreEqual(2, loaded[0].version);
            var run = loaded[0].Reports().Find(r => r.seed == 3 && r.algorithmId == "Sweep");
            Assert.IsNotNull(run);
            Assert.AreEqual("Timeout", run.failureKind);
            Assert.AreEqual("Step took too long", run.failure);
            Assert.IsTrue(run.conditionsRecorded);
            Assert.IsTrue(run.slam);
            Assert.AreEqual(1.5f, run.noiseScale);
            Assert.IsTrue(run.lidarEnabled);
            Assert.AreEqual(6f, run.lidarRangeMeters);
            Assert.AreEqual(90f, run.lidarHalfAngleDegrees);
            Assert.AreEqual(180, run.lidarRayCount);
            Assert.IsFalse(run.floorSensorEnabled);
            Assert.AreEqual(1, run.algorithmSwitches.Count);
            Assert.AreEqual("Random", run.algorithmSwitches[0].toId);
            Assert.AreEqual(12f, run.algorithmSwitches[0].simSeconds);
            Assert.AreEqual(1, run.parameterEvents.Count);
            Assert.AreEqual("Drive speed", run.parameterEvents[0].parameter);
            Assert.AreEqual(ReportConditions.SensingLabel(failed), ReportConditions.SensingLabel(run));
        }

        [Test]
        public void BatchReports_GiveAPairwiseComparison_InTheRecordedCondition()
        {
            var random = new Random(7);
            var trials = new List<RunReport>();
            for (int seed = 1; seed <= 8; seed++)
            {
                trials.Add(Trial("b2", "Sweep", seed, 90f + (float)random.NextDouble() * 5f));
                trials.Add(Trial("b2", "Random", seed, 55f + (float)random.NextDouble() * 5f));
            }
            BatchArchive.Save(BatchArchive.Build("b2", trials), folder);
            var batch = BatchArchive.LoadAll(folder)[0];

            var report = ComparativeReport.Build(batch.Reports(), ComparativeReport.BatchOptions(batch.levelName));

            Assert.AreEqual(1, report.conditions.Count, "every trial ran in the same condition");
            var section = report.conditions[0];
            StringAssert.DoesNotContain("sensing not recorded", section.label);
            StringAssert.Contains("SLAM", section.label);
            var comparison = section.For(ReportMetrics.Coverage);
            Assert.AreEqual(1, comparison.pairs.Count);
            Assert.IsTrue(comparison.pairs[0].paired, "trials share seeds");
            Assert.IsTrue(comparison.pairs[0].Significant);
            Assert.AreEqual("Sweep", comparison.pairs[0].better.name);
        }

        [Test]
        public void FullReport_CountsBatchTrialsOnce()
        {
            BatchArchive.Save(BatchArchive.Build("b3", new List<RunReport> { Trial("b3", "Sweep", 1, 90f), Trial("b3", "Random", 1, 60f) }), folder);
            var batches = BatchArchive.LoadAll(folder);
            var single = Trial(null, "Sweep", 9, 80f);
            single.id = "single";
            var leftover = Trial("b3", "Sweep", 1, 90f); // still in the history until the next load moves it

            var all = AnalysisView.AllRecordedRuns(new List<RunReport> { single, leftover }, batches);

            Assert.AreEqual(3, all.Count);
            Assert.AreEqual(1, all.FindAll(r => r.id == "single").Count);
        }
    }
}
