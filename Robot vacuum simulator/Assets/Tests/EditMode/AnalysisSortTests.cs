using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using RobotVacuum.LevelEditor;

namespace RobotVacuum.Tests
{
    /// <summary>The Analysis page's "Sort by" orders for its list of single runs and batches.</summary>
    public class AnalysisSortTests
    {
        static readonly DateTime Start = new DateTime(2026, 12, 1, 9, 0, 0);

        static RunReport Run(string id, string plan, string algorithm, float coverage, float seconds, float battery, int hoursAfter,
                             string source = "", string failure = "") => new RunReport
        {
            id = id,
            levelName = plan,
            algorithmId = algorithm,
            algorithmName = algorithm,
            coveragePercent = coverage,
            durationSeconds = seconds,
            batteryUsed = battery,
            finishedAt = Start.AddHours(hoursAfter).ToString("o"),
            source = source,
            failure = failure,
            timeTo90 = -1f,
        };

        /// <summary>A batch on <paramref name="plan"/>: Sheep covers 90% in 500 s with 200 battery; Random 40% in 100 s with 50.</summary>
        static BatchResult Batch(string id, string plan, int hoursAfter, string source = "")
        {
            var trials = new List<RunReport>();
            for (int seed = 1; seed <= 2; seed++)
            {
                var sheep = Run($"{id}-s{seed}", plan, "Sheep", 90f, 500f, 200f, hoursAfter, source);
                var random = Run($"{id}-r{seed}", plan, "Random", 40f, 100f, 50f, hoursAfter, source);
                sheep.seed = random.seed = seed;
                trials.Add(sheep);
                trials.Add(random);
            }
            return BatchArchive.Build(id, trials);
        }

        List<CompareSource> sources;

        [SetUp]
        public void SetUp()
        {
            sources = new List<CompareSource>
            {
                CompareSource.Of(Run("a", "Ranch house", "Mouse", 70f, 300f, 120f, 1)),
                CompareSource.Of(Run("b", "Craftsman bungalow", "Boustrophedon Sweep", 80f, 200f, 150f, 3, "cloud")),
                CompareSource.Of(Batch("batch", "Modern farmhouse", 2, "headless")),
                CompareSource.Of(Run("c", "craftsman bungalow", "Random", 30f, 50f, 10f, 4)),
            };
        }

        string[] Ids(AnalysisSortOrder order) => AnalysisSort.Sort(sources, order).Select(k => k.source.Id).ToArray();

        [Test]
        public void Newest_IsTheDefault_AndOldestIsItsReverse()
        {
            Assert.AreEqual(AnalysisSortOrder.Newest, AnalysisSort.Orders[0]);
            CollectionAssert.AreEqual(new[] { "c", "b", "batch", "a" }, Ids(AnalysisSortOrder.Newest));
            CollectionAssert.AreEqual(new[] { "a", "batch", "b", "c" }, Ids(AnalysisSortOrder.Oldest));
        }

        [Test]
        public void HousePlan_IsAlphabetical_IgnoringCase_NewestFirstWithinAPlan()
        {
            CollectionAssert.AreEqual(new[] { "c", "b", "batch", "a" }, Ids(AnalysisSortOrder.HousePlan));
            var keys = AnalysisSort.Sort(sources, AnalysisSortOrder.HousePlan);
            CollectionAssert.AreEqual(new[] { "craftsman bungalow", "Craftsman bungalow", "Modern farmhouse", "Ranch house" },
                keys.Select(k => k.Group(AnalysisSortOrder.HousePlan)).ToArray());
        }

        [Test]
        public void Algorithm_FilesABatchUnderItsBestAlgorithm()
        {
            var keys = AnalysisSort.Sort(sources, AnalysisSortOrder.Algorithm);
            CollectionAssert.AreEqual(new[] { "b", "a", "c", "batch" }, keys.Select(k => k.source.Id).ToArray());
            Assert.AreEqual("Sheep", keys.Single(k => k.source.Id == "batch").Group(AnalysisSortOrder.Algorithm),
                "Sheep has the batch's best mean coverage (90% against Random's 40%)");
        }

        [Test]
        public void Coverage_IsHighestFirst_UsingABatchsBestMean()
        {
            CollectionAssert.AreEqual(new[] { "batch", "b", "a", "c" }, Ids(AnalysisSortOrder.Coverage));
        }

        [Test]
        public void RunTimeAndBattery_AreLeastFirst_UsingTheBestAlgorithmsMeans()
        {
            // The batch's best algorithm (Sheep) took 500 s and 200 battery, not Random's 100 s and 50.
            CollectionAssert.AreEqual(new[] { "c", "b", "a", "batch" }, Ids(AnalysisSortOrder.RunTime));
            CollectionAssert.AreEqual(new[] { "c", "a", "b", "batch" }, Ids(AnalysisSortOrder.BatteryUsed));
        }

        [Test]
        public void Source_PutsThisComputersRunsFirst_ThenHeadlessCloudAndNetwork()
        {
            sources.Add(CompareSource.Of(Run("n", "Ranch house", "Mouse", 50f, 10f, 10f, 9, "network")));
            var keys = AnalysisSort.Sort(sources, AnalysisSortOrder.Source);
            CollectionAssert.AreEqual(new[] { "c", "a", "batch", "b", "n" }, keys.Select(k => k.source.Id).ToArray());
            CollectionAssert.AreEqual(new[] { "This computer", "This computer", "Headless", "Cloud", "Network" },
                keys.Select(k => k.Group(AnalysisSortOrder.Source)).ToArray());
        }

        [Test]
        public void ABatchWhereEveryRunFailed_GoesLastByNumbers()
        {
            var failed = BatchArchive.Build("failed", new List<RunReport>
            {
                Run("f1", "Ranch house", "Mouse", 0f, 5f, 1f, 8, failure: "boom"),
                Run("f2", "Ranch house", "Mouse", 0f, 5f, 1f, 8, failure: "boom"),
            });
            sources.Add(CompareSource.Of(failed));
            foreach (var order in new[] { AnalysisSortOrder.Coverage, AnalysisSortOrder.RunTime, AnalysisSortOrder.BatteryUsed })
                Assert.AreEqual("failed", Ids(order).Last(), order.ToString());
        }

        [Test]
        public void OnlyHousePlanAlgorithmAndSource_HaveHeadings()
        {
            var grouped = AnalysisSort.Orders.Where(AnalysisSort.IsGrouped).ToArray();
            CollectionAssert.AreEquivalent(new[] { AnalysisSortOrder.HousePlan, AnalysisSortOrder.Algorithm, AnalysisSortOrder.Source }, grouped);
            var key = AnalysisSort.KeyOf(sources[0]);
            foreach (var order in AnalysisSort.Orders)
                Assert.AreEqual(AnalysisSort.IsGrouped(order), key.Group(order) != null, order.ToString());
        }

        [Test]
        public void EveryOrderHasALabel()
        {
            var labels = AnalysisSort.Orders.Select(AnalysisSort.Label).ToList();
            Assert.AreEqual(8, labels.Count);
            Assert.AreEqual(labels.Count, labels.Distinct().Count());
            Assert.IsFalse(labels.Any(string.IsNullOrWhiteSpace));
        }
    }
}
