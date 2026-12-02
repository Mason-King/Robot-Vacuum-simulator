using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using RobotVacuum.LevelEditor;
using UnityEngine;

namespace RobotVacuum.Tests
{
    /// <summary>
    /// Requirement 2.8 statistics in batches, and importing cloud / headless campaign results as batches, read where vacuumctl wrote them, so
    /// Analysis shows them (2.18, 4.6). cloud/tests/test_results_in_app.py checks the vacuumctl side of the same contract.
    /// </summary>
    public class CampaignImportTests
    {
        string root;

        [SetUp]
        public void SetUp() => root = Path.Combine(Path.GetTempPath(), "campaign-import-" + Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        static RunReport Run(string algorithm, float coverage, float seconds, float battery, int seed, string failure = "") => new RunReport
        {
            algorithmId = algorithm,
            algorithmName = algorithm,
            coveragePercent = coverage,
            durationSeconds = seconds,
            batteryUsed = battery,
            seed = seed,
            timeTo90 = -1f,
            failure = failure,
        };

        // ---------------------------------------------------------------- 2.8 statistics

        [Test]
        public void Summary_SharedFixture_MatchesVacuumctl()
        {
            // The same input and numbers as cloud/tests/test_results_in_app.py: 80, 82, 84, 86.
            var s = Summary.Of(new List<double> { 80, 82, 84, 86 });
            Assert.AreEqual(83.0, s.mean, 1e-12);
            Assert.AreEqual(6.666666666666667, s.variance, 1e-12, "sample variance (n - 1)");
            Assert.AreEqual(Math.Sqrt(6.666666666666667), s.StandardDeviation, 1e-12);
            Assert.AreEqual(4.107944335877334, s.ci95, 1e-9, "t(0.975, 3) = 3.182");
            Assert.AreEqual(83.0 - 4.107944335877334, s.Low, 1e-9);
            Assert.AreEqual(83.0 + 4.107944335877334, s.High, 1e-9);
        }

        [Test]
        public void Summarise_LeavesFailedRunsOutOfTheStatistics_ButListsThem()
        {
            var runs = new List<RunReport>
            {
                Run("A", 80f, 100f, 50f, 1),
                Run("A", 90f, 110f, 60f, 2),
                Run("A", 5f, 3f, 1f, 3, failure: "Algorithm failed"),
            };
            var group = BatchStats.Summarise(runs).Single();
            Assert.AreEqual(3, group.runs.Count);
            Assert.AreEqual(2, group.succeeded.Count);
            Assert.AreEqual(1, group.failed);
            Assert.AreEqual(2, group.coverage.count);
            Assert.AreEqual(85.0, group.coverage.mean, 1e-9);
            Assert.AreEqual(105.0, group.seconds.mean, 1e-9);
            Assert.AreEqual(55.0, group.batteryUsed.mean, 1e-9);
            Assert.AreEqual(50.0, group.coverage.variance, 1e-9);
        }

        [Test]
        public void ToCsv_HasEveryRunAndTheStatisticsForCoverageTimeAndBattery()
        {
            var runs = new List<RunReport> { Run("A", 80f, 10f, 1f, 1), Run("A", 82f, 10f, 1f, 2), Run("A", 84f, 10f, 1f, 3), Run("A", 86f, 10f, 1f, 4) };
            string csv = BatchStats.ToCsv(runs);
            var lines = csv.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();
            Assert.AreEqual(4, lines.Count(l => l.StartsWith("run,")));
            var summaries = lines.Where(l => l.StartsWith("summary,")).ToList();
            Assert.AreEqual(3, summaries.Count);
            var coverage = summaries.Single(l => l.Contains(",coverage_percent,")).Split(',');
            Assert.AreEqual("4", coverage[3]);
            Assert.AreEqual(83.0, double.Parse(coverage[4], System.Globalization.CultureInfo.InvariantCulture), 1e-9);
            Assert.AreEqual(6.666666666666667, double.Parse(coverage[5], System.Globalization.CultureInfo.InvariantCulture), 1e-9);
            Assert.AreEqual(3.182, double.Parse(coverage[10], System.Globalization.CultureInfo.InvariantCulture), 1e-9);
        }

        // ---------------------------------------------------------------- import

        /// <summary>A fetched cloud campaign: two conditions, a run with full files, one without, one that failed.</summary>
        string WriteCampaign()
        {
            string folder = Path.Combine(root, "cloud-results", "camp-1");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "manifest.json"), "{ \"bucket\": \"b\", \"campaignId\": \"camp-1\" }");

            var results = new CampaignImport.ResultsFile
            {
                schemaVersion = 1,
                campaignId = "camp-1",
                campaignName = "Test campaign",
                generatedUtc = "2026-11-17T22:57:53.657543+00:00",
                runs = new List<CampaignImport.Outcome>
                {
                    new CampaignImport.Outcome { runIndex = 0, floorPlan = "Two rooms", configuration = "short", algorithm = "BoustrophedonSweep",
                        algorithmName = "Boustrophedon Sweep", seed = 1, succeeded = true, runFolder = "runs/aaa", coveragePercent = 80f,
                        simulatedSeconds = 120f, batteryUsed = 100f, endReason = "TimeCap" },
                    new CampaignImport.Outcome { runIndex = 1, floorPlan = "Two rooms", configuration = "short", algorithm = "RandomBounce",
                        algorithmName = "Random", seed = 1, succeeded = true, runFolder = "runs/bbb", coveragePercent = 60f,
                        simulatedSeconds = 120f, batteryUsed = 90f, batteryCapacity = 300f, endReason = "TimeCap" },
                    new CampaignImport.Outcome { runIndex = 2, floorPlan = "Two rooms", configuration = "slam", algorithm = "BoustrophedonSweep",
                        algorithmName = "Boustrophedon Sweep", seed = 1, succeeded = false, error = "boom", endReason = "Error" },
                },
            };
            File.WriteAllText(Path.Combine(folder, CampaignImport.ResultsFileName), JsonUtility.ToJson(results, true));

            // Run 0's files, as a node wrote them; its summary is from an older build that didn't record the algorithm id.
            string run = Path.Combine(folder, "shards", "shard-0000", "runs", "aaa");
            Directory.CreateDirectory(run);
            var summary = new RunReport { levelName = "Two rooms", coveragePercent = 80f, durationSeconds = 120f, batteryUsed = 100f,
                coverageMap = "AAAA", mapWidth = 2, mapHeight = 1, dataFolder = "/work/shard-0000/runs/aaa" };
            File.WriteAllText(Path.Combine(run, "summary.json"), JsonUtility.ToJson(summary, true));
            File.WriteAllText(Path.Combine(run, "replay.json"), "{}");
            File.WriteAllText(Path.Combine(run, "external_model.json"), "{ \"large\": true }");
            return folder;
        }

        string Batches => Path.Combine(root, "Batches");
        string History => Path.Combine(root, "history.json");

        List<RunReport> ImportedRuns() => BatchArchive.LoadAll(Batches).SelectMany(batch => batch.Reports()).ToList();

        [Test]
        public void Import_AddsEveryRun_OneBatchPerCondition()
        {
            string folder = WriteCampaign();

            var result = CampaignImport.Import(folder, Batches, History);

            CollectionAssert.IsEmpty(result.problems, string.Join("\n", result.problems));
            Assert.AreEqual(3, result.imported);
            Assert.AreEqual(1, result.failed);
            Assert.AreEqual(2, result.withoutDetails, "run 1 had no files, run 2 failed before writing any");
            CollectionAssert.AreEquivalent(new[] { "camp-1/Two rooms/short", "camp-1/Two rooms/slam" }, result.batchIds);

            var batches = BatchArchive.LoadAll(Batches);
            CollectionAssert.AreEquivalent(result.batchIds, batches.Select(b => b.batchId));
            Assert.IsEmpty(RunHistory.LoadAll(History), "batches, not single runs");

            var runs = ImportedRuns();
            Assert.AreEqual(3, runs.Count);
            var withFiles = runs.Single(r => r.trial == 0);
            Assert.AreEqual(CampaignImport.RunIdFor("camp-1", 0), withFiles.id);
            Assert.AreEqual("BoustrophedonSweep", withFiles.algorithmId, "the outcome's algorithm wins over an old summary");
            Assert.AreEqual("Boustrophedon Sweep", withFiles.algorithmName);
            Assert.AreEqual("cloud", withFiles.source);
            Assert.AreEqual("Cloud", withFiles.SourceLabel);
            Assert.AreEqual("Test campaign", withFiles.campaignName);
            Assert.AreEqual("short", withFiles.configuration);
            Assert.IsTrue(withFiles.headless);
            Assert.IsTrue(withFiles.IsImported);

            string runFolder = Path.Combine(folder, "shards", "shard-0000", "runs", "aaa");
            Assert.AreEqual(Path.GetFullPath(runFolder), withFiles.dataFolder, "the run's files are read where vacuumctl wrote them");
            Assert.IsFalse(Directory.Exists(Path.Combine(root, "Runs")), "nothing is copied into the app");
            Assert.AreEqual("AAAA", BatchArchive.LoadTrial(withFiles.dataFolder).coverageMap, "the map comes from the run's summary.json");

            var numbersOnly = runs.Single(r => r.trial == 1);
            Assert.AreEqual(60f, numbersOnly.coveragePercent);
            Assert.AreEqual(90f, numbersOnly.batteryUsed);
            Assert.IsTrue(string.IsNullOrEmpty(numbersOnly.dataFolder), "no files to point at");

            var failed = runs.Single(r => r.trial == 2);
            Assert.AreEqual("boom", failed.failure);
            Assert.AreEqual("camp-1/Two rooms/slam", failed.batchId);

            // The short condition's batch: two algorithms, statistics as for a batch run in the app.
            var shortBatch = BatchStats.Summarise(batches.Single(b => b.batchId == "camp-1/Two rooms/short").Reports());
            Assert.AreEqual(2, shortBatch.Count);
            Assert.AreEqual("BoustrophedonSweep", shortBatch[0].algorithmId, "best mean coverage first");
            var slamBatch = BatchStats.Summarise(batches.Single(b => b.batchId == "camp-1/Two rooms/slam").Reports()).Single();
            Assert.AreEqual(1, slamBatch.failed);
            Assert.AreEqual(0, slamBatch.coverage.count);
        }

        [Test]
        public void ImportingAgain_ReplacesInsteadOfDuplicating_AndClearsAnOlderImportFromTheHistory()
        {
            string folder = WriteCampaign();
            RunHistory.Add(new RunReport { id = "local-run", levelName = "Mine", finishedAt = DateTime.Now.ToString("o") }, History);
            // How older versions imported the campaign: one history entry per run.
            RunHistory.Add(new RunReport { id = CampaignImport.RunIdFor("camp-1", 0), batchId = "camp-1/Two rooms/short",
                source = "cloud", finishedAt = DateTime.Now.ToString("o") }, History);

            CampaignImport.Import(folder, Batches, History);
            CampaignImport.Import(folder, Batches, History);

            Assert.AreEqual(2, BatchArchive.LoadAll(Batches).Count);
            Assert.AreEqual(3, ImportedRuns().Count, "3 imported runs, once");
            CollectionAssert.AreEqual(new[] { "local-run" }, RunHistory.LoadAll(History).Select(r => r.id).ToArray(),
                "the local run stays; the older import of the campaign goes");
        }

        [Test]
        public void ACampaignBiggerThanTheRunHistory_ComesInWhole()
        {
            string folder = Path.Combine(root, "local-results", "big");
            Directory.CreateDirectory(folder);
            int count = RunHistory.MaxRuns + 500;
            var file = new CampaignImport.ResultsFile { schemaVersion = 1, campaignId = "big", campaignName = "Big", generatedUtc = "2026-12-01T00:00:00Z" };
            for (int i = 0; i < count; i++)
                file.runs.Add(new CampaignImport.Outcome { runIndex = i, floorPlan = i % 2 == 0 ? "A" : "B", configuration = "c",
                    algorithm = "RandomBounce", algorithmName = "Random", seed = i, succeeded = true, coveragePercent = 50f, simulatedSeconds = 60f });
            File.WriteAllText(Path.Combine(folder, CampaignImport.ResultsFileName), JsonUtility.ToJson(file));

            var result = CampaignImport.Import(folder, Batches, History);

            CollectionAssert.IsEmpty(result.problems, string.Join("\n", result.problems));
            Assert.AreEqual(count, result.imported);
            Assert.AreEqual(2, result.batchIds.Count, "one batch per floor plan");
            Assert.AreEqual(count, BatchArchive.LoadAll(Batches).Sum(b => b.trials.Count), "no run is dropped");
        }

        [Test]
        public void DeletingAnImportedBatch_LeavesTheCampaignsFilesAlone()
        {
            string folder = WriteCampaign();
            CampaignImport.Import(folder, Batches, History);
            string runFolder = Path.Combine(folder, "shards", "shard-0000", "runs", "aaa");

            BatchArchive.Delete("camp-1/Two rooms/short", Batches);

            Assert.AreEqual(1, BatchArchive.LoadAll(Batches).Count);
            Assert.IsTrue(File.Exists(Path.Combine(runFolder, "summary.json")), "the campaign folder is vacuumctl's, not the app's");
            Assert.IsTrue(File.Exists(Path.Combine(folder, CampaignImport.ResultsFileName)), "so it can be imported again");
        }

        [Test]
        public void Find_ListsCampaigns_AndKnowsWhichAreImported()
        {
            string folder = WriteCampaign();
            Directory.CreateDirectory(Path.Combine(root, "cloud-results", "not-a-campaign"));
            var roots = new[] { Path.Combine(root, "cloud-results"), Path.Combine(root, "local-results") };

            var before = CampaignImport.Find(roots, ImportedRuns());
            Assert.AreEqual(1, before.Count);
            Assert.AreEqual("Test campaign", before[0].name);
            Assert.AreEqual("cloud", before[0].source);
            Assert.AreEqual(3, before[0].runs);
            Assert.AreEqual(1, before[0].failed);
            Assert.IsFalse(before[0].imported);

            CampaignImport.Import(folder, Batches, History);
            Assert.IsTrue(CampaignImport.Find(roots, ImportedRuns())[0].imported);
        }

        [Test]
        public void ALocalHeadlessCampaign_IsLabelledHeadless()
        {
            string folder = WriteCampaign();
            File.WriteAllText(Path.Combine(folder, "manifest.json"), "{ \"campaignId\": \"camp-1\" }"); // vacuumctl local: no bucket
            CampaignImport.Import(folder, Batches, History);
            Assert.IsTrue(ImportedRuns().TrueForAll(r => r.source == "headless" && r.SourceLabel == "Headless"));
            Assert.IsTrue(BatchArchive.LoadAll(Batches).TrueForAll(b => b.Title == "Headless · Test campaign"));
        }

        [Test]
        public void AFolderWithoutResults_IsReportedNotThrown()
        {
            Directory.CreateDirectory(root);
            var result = CampaignImport.Import(root, Batches, History);
            Assert.AreEqual(0, result.imported);
            StringAssert.Contains("campaign_results.json", result.problems.Single());
        }

        [Test]
        public void ANewerResultsFormat_IsRefused()
        {
            string folder = WriteCampaign();
            string path = Path.Combine(folder, CampaignImport.ResultsFileName);
            var file = JsonUtility.FromJson<CampaignImport.ResultsFile>(File.ReadAllText(path));
            file.schemaVersion = 2;
            File.WriteAllText(path, JsonUtility.ToJson(file, true));
            var result = CampaignImport.Import(folder, Batches, History);
            Assert.AreEqual(0, result.imported);
            StringAssert.Contains("schemaVersion 2", result.problems.Single());
        }

        // ---------------------------------------------------------------- launched by vacuumctl

        [Test]
        public void ResultsLaunch_ReadsTheFolderAfterTheFlag()
        {
            string folder = Path.Combine(root, "local-results", "camp-1");
            Assert.AreEqual(Path.GetFullPath(folder), ResultsLaunch.Parse(new[] { "RobotVacuum.exe", "-openResults", folder }));
            Assert.AreEqual(Path.GetFullPath(folder), ResultsLaunch.Parse(new[] { "x", "-OPENRESULTS", folder, "-other" }));
            Assert.IsNull(ResultsLaunch.Parse(new[] { "RobotVacuum.exe" }));
            Assert.IsNull(ResultsLaunch.Parse(new[] { "RobotVacuum.exe", "-openResults" }), "no value");
            Assert.IsNull(ResultsLaunch.Parse(new[] { "RobotVacuum.exe", "-openResults", "-batchmode" }), "a flag isn't a folder");
            Assert.IsNull(ResultsLaunch.Parse(null));
        }
    }
}
