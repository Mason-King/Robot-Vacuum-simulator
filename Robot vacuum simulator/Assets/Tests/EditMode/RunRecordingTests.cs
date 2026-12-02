using System.Collections.Generic;
using NUnit.Framework;
using RobotVacuum.Level;
using RobotVacuum.LevelEditor;
using RobotVacuum.Sim;
using RobotVacuum.Sim.Control;
using UnityEngine;

namespace RobotVacuum.Tests
{
    /// <summary>
    /// What a run records about itself: the configuration it started with (2.16), not the desktop app's current one,
    /// and its battery as a share of the capacity at each moment (2.10).
    /// </summary>
    public class RunRecordingTests
    {
        const string ConfigPrefsKey = "RobotVacuum.SimConfig";

        string savedConfig;
        bool hadConfig;

        [SetUp]
        public void SetUp()
        {
            hadConfig = PlayerPrefs.HasKey(ConfigPrefsKey);
            savedConfig = PlayerPrefs.GetString(ConfigPrefsKey, null);
            PlayerPrefs.DeleteKey(ConfigPrefsKey);
            SimConfig.ResetForTests();
        }

        [TearDown]
        public void TearDown()
        {
            if (hadConfig) PlayerPrefs.SetString(ConfigPrefsKey, savedConfig);
            else PlayerPrefs.DeleteKey(ConfigPrefsKey);
            SimConfig.ResetForTests();
        }

        [Test]
        public void AJobsRun_RecordsTheJobsSettings_NotTheDesktopApps()
        {
            Assume.That(AlgorithmCatalog.Entries.Count, Is.GreaterThanOrEqualTo(2));
            string desktopAlgorithm = AlgorithmCatalog.Entries[1].Id, jobAlgorithm = AlgorithmCatalog.Entries[0].Id;
            SimConfig.RunSettings.algorithmId = desktopAlgorithm;
            SimConfig.Vacuum.batteryCapacity = 900f;
            SimConfig.SetCleaningEffort("Tile", 3f);

            var started = new RunSettings { algorithmId = jobAlgorithm, seed = 42, cellSizeMeters = 0.05f, maxSimulatedSeconds = 600f };
            var jobVacuum = new VacuumSettings { driveSpeed = 0.5f, reverseSpeed = 0.3f, turnSpeed = 200f, batteryCapacity = 250f };
            var jobEfforts = new List<SimConfig.FloorEffort> { new SimConfig.FloorEffort { floor = "Low Carpet", effort = 1.5f } };

            var recorded = SimConfig.Data.Parse(SimConfig.DescribeRun(started, 42, 1f, jobVacuum, jobEfforts, fromJob: true));

            Assert.AreEqual(jobAlgorithm, recorded.runSettings.algorithmId);
            Assert.AreEqual(42, recorded.seed);
            Assert.IsFalse(recorded.randomSeed);
            Assert.AreEqual(250f, recorded.vacuum.batteryCapacity);
            Assert.AreEqual(0.5f, recorded.vacuum.driveSpeed);
            Assert.AreEqual(0.05f, recorded.cellSize, 1e-6f);
            Assert.IsTrue(recorded.runLimitEnabled);
            Assert.AreEqual(600f, recorded.runLimitSeconds);
            Assert.AreEqual(1f, recorded.telemetryInterval);
            Assert.AreEqual(1, recorded.floorEfforts.Count);
            Assert.AreEqual("Low Carpet", recorded.floorEfforts[0].floor);
        }

        [Test]
        public void ADesktopRun_RecordsItsOwnAlgorithmAndVacuum_OverTheSavedConfiguration()
        {
            Assume.That(AlgorithmCatalog.Entries.Count, Is.GreaterThanOrEqualTo(2));
            SimConfig.RunSettings.algorithmId = AlgorithmCatalog.Entries[0].Id;
            SimConfig.SetCleaningEffort("Tile", 3f);
            var started = SimConfig.ToRunSettings(AlgorithmCatalog.Entries[1].Id, fixedSeed: 7); // a batch trial's algorithm
            var runVacuum = VacuumSettings.CopyOf(SimConfig.Vacuum);
            runVacuum.batteryCapacity = 120f;

            var recorded = SimConfig.Data.Parse(SimConfig.DescribeRun(started, 7, 0f, runVacuum));

            Assert.AreEqual(AlgorithmCatalog.Entries[1].Id, recorded.runSettings.algorithmId);
            Assert.AreEqual(120f, recorded.vacuum.batteryCapacity);
            Assert.AreEqual(7, recorded.seed);
            Assert.AreEqual(3f, recorded.floorEfforts.Find(e => e.floor == "Tile").effort, "the saved floor efforts it ran with");
        }

        [Test]
        public void ARunsVacuumCopy_LeavesTheSavedConfigurationAlone()
        {
            float saved = SimConfig.Vacuum.batteryCapacity;
            var runVacuum = VacuumSettings.CopyOf(SimConfig.Vacuum);

            runVacuum.batteryCapacity = saved + 500f;
            runVacuum.driveSpeed = 1.9f;

            Assert.AreEqual(saved, SimConfig.Vacuum.batteryCapacity);
            Assert.AreNotEqual(1.9f, SimConfig.Vacuum.driveSpeed);
        }

        [Test]
        public void BatteryChart_UsesTheCapacityAtEachSample()
        {
            var run = new RunReport { vacuum = new VacuumSettings { batteryCapacity = 600f } };
            var replay = new RunReplay
            {
                battery = new List<float> { 300f, 150f, 600f, 300f },
                batteryCapacity = new List<float> { 300f, 300f, 600f, 600f }, // the capacity was doubled mid-run
            };

            CollectionAssert.AreEqual(new[] { 100f, 50f, 100f, 50f }, CoverageChart.BatteryPercent(run, replay));
        }

        [Test]
        public void BatteryChart_ForAnOlderReplay_UsesTheRunsCapacity()
        {
            var run = new RunReport { vacuum = new VacuumSettings { batteryCapacity = 200f } };
            var replay = new RunReplay { battery = new List<float> { 200f, 100f } };

            CollectionAssert.AreEqual(new[] { 100f, 50f }, CoverageChart.BatteryPercent(run, replay));
        }
    }
}
