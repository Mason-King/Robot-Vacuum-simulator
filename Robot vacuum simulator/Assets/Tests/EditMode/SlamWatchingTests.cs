using System.Collections.Generic;
using NUnit.Framework;
using RobotVacuum.AlgorithmApi;
using RobotVacuum.Sim.Control;
using RobotVacuumSim.EnvironmentModel;
using UnityEngine;
using S = RobotVacuum.Sim.Control.LocalSlamConstants;

namespace RobotVacuum.Tests
{
    /// <summary>
    /// SLAM and a blocker that leaves (a cat): the floor under the robot's body is entered into the submaps as free,
    /// and while the robot holds still watching, scans are added up to 5 a second without starting extra submaps.
    /// </summary>
    public class SlamWatchingTests
    {
        const float Cell = 0.05f;

        [Test]
        public void SetFreeDisc_FreesTheCellsInsideTheDisc_AndNothingElse()
        {
            var grid = new ProbabilityGrid(Vector2.zero, Cell);
            var inside = new Vector2(0.025f, 0.025f);   // cell (0, 0), the disc's centre
            var edge = new Vector2(0.075f, 0.025f);     // cell (0, 1): centre 5 cm out
            var outside = new Vector2(0.175f, 0.025f);  // cell (0, 3): centre 15 cm out
            grid.SetCertain(inside, null);
            grid.SetCertain(edge, null);
            grid.SetCertain(outside, null);

            var changed = new List<long>();
            grid.SetFreeDisc(inside, 0.06f, changed);

            Assert.AreEqual(S.MinProbability, grid.Probability(0, 0), 1e-6f, "the centre cell");
            Assert.AreEqual(S.MinProbability, grid.Probability(0, 1), 1e-6f, "a cell whose centre is inside");
            Assert.AreEqual(S.MaxProbability, grid.Probability(0, 3), 1e-6f, "a cell outside is left alone");
            Assert.Contains(CellIndex.Pack(0, 0), changed);
            Assert.Contains(CellIndex.Pack(0, 1), changed);
            Assert.IsFalse(changed.Contains(CellIndex.Pack(0, 3)));

            changed.Clear();
            grid.SetFreeDisc(inside, 0.06f, changed);
            Assert.AreEqual(0, changed.Count, "already free: nothing changes, nothing listed");
        }

        [Test]
        public void SetFreeDisc_WithNoRadius_DoesNothing()
        {
            var grid = new ProbabilityGrid(Vector2.zero, Cell);
            grid.SetCertain(new Vector2(0.025f, 0.025f), null);
            var changed = new List<long>();
            grid.SetFreeDisc(new Vector2(0.025f, 0.025f), 0f, changed);
            grid.SetFreeDisc(new Vector2(0.025f, 0.025f), -0.1f, changed);
            Assert.AreEqual(S.MaxProbability, grid.Probability(0, 0), 1e-6f);
            Assert.AreEqual(0, changed.Count);
        }

        [Test]
        public void MarkFootprintFree_ClearsABlockerUnderTheRobot_InTheActiveSubmaps_AndListsIt()
        {
            var world = SlamWorld.Apartment();
            var dock = new Vector2(-2f, -1f);
            var slam = new LocalSlam(dock, Cell, PoseCorrectionQuality.Balanced, 1f);
            var pose = new RobotPose(dock, 0f);
            slam.Begin(pose);
            slam.Track(world.Scan(pose, null), pose, 0f);

            // A blocker was mapped where the robot now stands (a cat that has left).
            var blocker = dock + new Vector2(0.03f, 0.02f);
            slam.MarkCertain(blocker);
            Assert.IsTrue(slam.ActiveSubmaps[0].grid.TryCell(blocker, out int row, out int col));
            Assert.AreEqual(S.MaxProbability, slam.Probability(row, col), 1e-6f, "setup: blocked");

            slam.Track(world.Scan(pose, null), pose, 0.1f); // clears this step's changed list (still: no insert)
            slam.MarkFootprintFree(pose, 0.068f);

            foreach (var submap in slam.ActiveSubmaps)
                Assert.AreEqual(S.MinProbability, submap.grid.Probability(row, col), 1e-6f, $"submap {submap.index}");
            Assert.Contains(CellIndex.Pack(row, col), (System.Collections.ICollection)slam.ChangedCells,
                "listed, so the Internal Model takes it this step");
        }

        [Test]
        public void Watching_AddsAScanAtMostFiveTimesASecond_WhileStill()
        {
            var world = SlamWorld.Apartment();
            var dock = new Vector2(-2f, -1f);
            var slam = new LocalSlam(dock, Cell, PoseCorrectionQuality.Balanced, 1f);
            var pose = new RobotPose(dock, 0f);
            slam.Begin(pose);
            slam.Track(world.Scan(pose, null), pose, 0f); // the first scan
            slam.Watching = true;

            // 8 scans a second (times exact in binary) for 2 s, standing still: every other scan passes the 0.2 s filter.
            for (int k = 1; k <= 16; k++) slam.Track(world.Scan(pose, null), pose, 0.125f * k);

            Assert.AreEqual(1 + 8, slam.ScansInserted, "the first, then every 0.25 s to 2 s");
            Assert.AreEqual(8, slam.WatchingInserts);
            Assert.LessOrEqual(slam.WatchingInserts, Mathf.CeilToInt(2f / S.WatchingInsertSeconds), "never more than 5 a second");

            slam.Watching = false;
            int before = slam.ScansInserted;
            for (int k = 17; k <= 32; k++) slam.Track(world.Scan(pose, null), pose, 0.125f * k);
            Assert.AreEqual(before, slam.ScansInserted, "not watching: back to one scan per 5 s");
        }

        [Test]
        public void Watching_ScansFromTheSameSpot_DoNotCountTowardsTheSubmap_ButMovingDoes()
        {
            var world = SlamWorld.Apartment();
            var dock = new Vector2(-2f, -1f);
            var slam = new LocalSlam(dock, Cell, PoseCorrectionQuality.Balanced, 1f);
            var pose = new RobotPose(dock, 0f);
            slam.Begin(pose);
            slam.Track(world.Scan(pose, null), pose, 0f);
            int counted = slam.ActiveSubmaps[0].grid.ScanCount;

            slam.Watching = true;
            for (int k = 1; k <= 80; k++) slam.Track(world.Scan(pose, null), pose, 0.125f * k); // 10 s still
            Assert.Greater(slam.WatchingInserts, 20, "scans were added");
            Assert.AreEqual(counted, slam.ActiveSubmaps[0].grid.ScanCount, "but none counted: the robot never moved");
            Assert.AreEqual(1, slam.Submaps.Count, "no extra submaps");

            // Turning while watching (shoved by the cat, say) is new information: those scans count.
            for (int k = 1; k <= 5; k++)
            {
                var turned = new RobotPose(dock, 2f * k);
                slam.Track(world.Scan(turned, null), turned, 10f + 0.125f * k);
            }
            Assert.AreEqual(counted + 5, slam.ActiveSubmaps[0].grid.ScanCount, "each 2° turn counts");
        }
    }
}
