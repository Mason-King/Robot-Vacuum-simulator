using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using RobotVacuum.Headless;
using RobotVacuum.Level;
using RobotVacuum.LevelEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RobotVacuum.Tests
{
    /// <summary>The furnished house plans Import offers must be ready to run as they are.</summary>
    public class SampleHousePlanTests
    {
        static IEnumerable<TestCaseData> Plans() =>
            SampleLevels.HousePlans.Select(plan => new TestCaseData(plan.Name));

        static SampleLevels.HousePlan PlanNamed(string name) => SampleLevels.HousePlans.Single(plan => plan.Name == name);

        [Test]
        public void Catalog_HasFourDistinctPlans()
        {
            Assert.AreEqual(4, SampleLevels.HousePlans.Count);
            CollectionAssert.AllItemsAreUnique(SampleLevels.HousePlans.Select(plan => plan.Name));
            foreach (var plan in SampleLevels.HousePlans)
                Assert.IsFalse(string.IsNullOrEmpty(plan.Description), plan.Name);
        }

        [TestCaseSource(nameof(Plans))]
        public void Plan_HasNoEditorIssues(string name)
        {
            var plan = PlanNamed(name);
            string path = Path.Combine(Path.GetTempPath(), "RobotVacuumTests", System.Guid.NewGuid().ToString("N"), "plan.json");
            var session = new EditorSession(TestLevels.Snapshot(plan.Name, plan.Populate), null, path);
            try
            {
                var issues = session.Validate();
                Assert.IsEmpty(issues, string.Join("\n", issues.Select(issue => $"{issue.severity}: {issue.message}")));
            }
            finally
            {
                Object.DestroyImmediate(session.Level);
            }
        }

        [TestCaseSource(nameof(Plans))]
        public void Plan_PassesRunAndHeadlessChecks(string name)
        {
            var plan = PlanNamed(name);
            var snapshot = TestLevels.Snapshot(plan.Name, plan.Populate);
            var level = TestLevels.NewLevel(plan.Populate);
            try
            {
                Assert.IsEmpty(RunChecks.Problems(level), "GUI pre-run checks");
                Assert.IsEmpty(FloorPlanChecks.Refusals(new List<LevelSnapshot> { snapshot }), "headless refusals");
                Assert.IsEmpty(FloorPlanChecks.StartWarnings(level), "headless start warnings");
                Assert.IsFalse(LevelGeometry.HasFurnitureWallCollision(level), "furniture in a wall");
                Assert.IsFalse(LevelGeometry.HasSpawnFurnitureCollision(level), "vacuum starts in furniture");
            }
            finally
            {
                Object.DestroyImmediate(level);
            }
        }

        /// <summary>
        /// Floods a 5 cm grid from the dock over floor the vacuum's body fits on, clear of walls and of furniture
        /// it can't pass under, and checks every room is reached: no doorway is blocked by furniture.
        /// </summary>
        [TestCaseSource(nameof(Plans))]
        public void Plan_VacuumCanDriveIntoEveryRoom(string name)
        {
            var level = TestLevels.NewLevel(PlanNamed(name).Populate);
            try
            {
                const float step = 0.05f;
                float wallClearance = level.WallThickness * 0.5f + LevelGeometry.VacuumRadius;
                var walls = LevelGeometry.CollectWallSegments(level);
                var blockers = level.Obstacles.Where(o => o.blocksVacuum).Select(o => o.Corners()).ToList();

                var bounds = Poly2D.Bounds(level.Rooms.SelectMany(room => room.outline).ToList());
                int cols = Mathf.CeilToInt(bounds.width / step) + 1, rows = Mathf.CeilToInt(bounds.height / step) + 1;
                Vector2 CellCenter(int c, int r) => new Vector2(bounds.xMin + c * step, bounds.yMin + r * step);

                bool Free(Vector2 p)
                {
                    if (LevelGeometry.IsOffFloor(level, p)) return false; // a point on a shared wall line is floor too
                    foreach (var wall in walls)
                        if (Poly2D.DistanceToSegment(p, wall.a, wall.b, out _) < wallClearance) return false;
                    foreach (var corners in blockers)
                    {
                        if (Poly2D.ContainsPoint(corners, p)) return false;
                        for (int i = 0; i < corners.Count; i++)
                            if (Poly2D.DistanceToSegment(p, corners[i], corners[(i + 1) % corners.Count], out _) < LevelGeometry.VacuumRadius)
                                return false;
                    }
                    return true;
                }

                var start = new Vector2Int(Mathf.RoundToInt((level.RobotSpawn.x - bounds.xMin) / step),
                    Mathf.RoundToInt((level.RobotSpawn.y - bounds.yMin) / step));
                Assert.IsTrue(Free(CellCenter(start.x, start.y)), "the vacuum's dock has room for its body");

                var seen = new bool[cols, rows];
                var queue = new Queue<Vector2Int>();
                var reachedRooms = new HashSet<int>();
                seen[start.x, start.y] = true;
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    var cell = queue.Dequeue();
                    int room = level.RoomIndexAt(CellCenter(cell.x, cell.y));
                    if (room >= 0) reachedRooms.Add(room);
                    foreach (var offset in new[] { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down })
                    {
                        var next = cell + offset;
                        if (next.x < 0 || next.y < 0 || next.x >= cols || next.y >= rows || seen[next.x, next.y]) continue;
                        seen[next.x, next.y] = true;
                        if (Free(CellCenter(next.x, next.y))) queue.Enqueue(next);
                    }
                }

                var missed = Enumerable.Range(0, level.Rooms.Count).Where(i => !reachedRooms.Contains(i)).Select(i => level.Rooms[i].name);
                CollectionAssert.IsEmpty(missed, "rooms the vacuum can't drive into");
            }
            finally
            {
                Object.DestroyImmediate(level);
            }
        }
    }
}
