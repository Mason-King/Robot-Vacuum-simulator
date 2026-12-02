using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using RobotVacuum.Level;
using RobotVacuum.LevelEditor;
using RobotVacuumSim.EnvironmentModel;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RobotVacuum.Tests
{
    public class ObstacleTests
    {
        [Test]
        public void Contains_RespectsRotation()
        {
            var obstacle = new Obstacle { center = Vector2.zero, size = new Vector2(2f, 0.4f), rotation = 90f };

            Assert.IsTrue(obstacle.Contains(new Vector2(0f, 0.9f)));
            Assert.IsFalse(obstacle.Contains(new Vector2(0.9f, 0f)));
        }

        [Test]
        public void Presets_LetTheVacuumUnderTablesBedsAndChairsOnly()
        {
            Assert.IsFalse(Obstacle.DefaultBlocks(ObstacleKind.Table));
            Assert.IsFalse(Obstacle.DefaultBlocks(ObstacleKind.Bed));
            Assert.IsFalse(Obstacle.DefaultBlocks(ObstacleKind.Chair));
            Assert.IsFalse(Obstacle.DefaultBlocks(ObstacleKind.Cat));
            Assert.IsTrue(Obstacle.DefaultBlocks(ObstacleKind.Sofa));
            Assert.IsTrue(Obstacle.DefaultBlocks(ObstacleKind.Cabinet));
            Assert.IsTrue(Obstacle.DefaultBlocks(ObstacleKind.Box));
            Assert.IsTrue(Obstacle.DefaultBlocks(ObstacleKind.Stairs));
        }

        [Test]
        public void Stairs_ArePlaceableBlockingObstacleWithStaircaseFootprint()
        {
            Assert.AreEqual("Stairs", Obstacle.DefaultName(ObstacleKind.Stairs));
            Assert.AreEqual(new Vector2(0.75f, 1.5f), Obstacle.DefaultSize(ObstacleKind.Stairs));
            Assert.IsTrue(Enum.IsDefined(typeof(ObstacleKind), ObstacleKind.Stairs));
        }

        [Test]
        public void Counter_IsPlaceableBlockingFurnitureWithKitchenCounterDimensions()
        {
            Assert.AreEqual("Counter", Obstacle.DefaultName(ObstacleKind.Counter));
            Assert.AreEqual(new Vector2(1.8f, 0.6f), Obstacle.DefaultSize(ObstacleKind.Counter));
            Assert.IsTrue(Obstacle.DefaultBlocks(ObstacleKind.Counter));
            Assert.IsTrue(Enum.IsDefined(typeof(ObstacleKind), ObstacleKind.Counter));
        }

        [Test]
        public void Clone_IsIndependent()
        {
            var original = new Obstacle { name = "Desk", center = Vector2.one };

            var copy = original.Clone();
            copy.name = "Other";
            copy.center = Vector2.zero;

            Assert.AreEqual("Desk", original.name);
            Assert.AreEqual(Vector2.one, original.center);
        }
    }

    public class LevelFurnitureTests
    {
        LevelData level;

        [SetUp]
        public void SetUp() => level = TestLevels.NewLevel(SampleLevels.PopulateBlank); // 4 × 3 m room

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(level);

        [Test]
        public void LegacyStairsIdIsMigratedWithoutChangingCounterIds()
        {
            var stairs = new Obstacle { name = "Stairs", kind = (ObstacleKind)7 };
            var counter = new Obstacle { name = "Counter", kind = (ObstacleKind)7 };
            level.Obstacles.Add(stairs);
            level.Obstacles.Add(counter);

            level.OnAfterDeserialize();

            Assert.AreEqual(ObstacleKind.Stairs, stairs.kind);
            Assert.AreEqual(ObstacleKind.Counter, counter.kind);
        }

        [Test]
        public void ObstacleIndexAt_PicksTheTopMost()
        {
            level.Obstacles.Add(new Obstacle { center = Vector2.zero, size = Vector2.one });
            level.Obstacles.Add(new Obstacle { center = new Vector2(0.4f, 0f), size = Vector2.one });

            Assert.AreEqual(1, level.ObstacleIndexAt(new Vector2(0.2f, 0f)));
            Assert.AreEqual(0, level.ObstacleIndexAt(new Vector2(-0.4f, 0f)));
            Assert.AreEqual(-1, level.ObstacleIndexAt(new Vector2(1.5f, 1f)));
        }

        [Test]
        public void IsBlocked_IgnoresFurnitureTheVacuumPassesUnder()
        {
            level.Obstacles.Add(new Obstacle { center = Vector2.zero, size = Vector2.one, blocksVacuum = false });
            Assert.IsFalse(level.IsBlocked(Vector2.zero));

            level.Obstacles[0].blocksVacuum = true;
            Assert.IsTrue(level.IsBlocked(Vector2.zero));
        }

        [Test]
        public void FootprintOverlapsWall_DetectsWallThicknessAndAllowsDoorways()
        {
            var footprint = LevelData.RectangleOutline(new Vector2(1.82f, 0f), new Vector2(0.4f, 0.4f));

            Assert.IsTrue(LevelGeometry.FootprintOverlapsWall(level, footprint));

            level.Doorways.Add(new Doorway { center = new Vector2(2f, 0f), width = 1f });
            Assert.IsFalse(LevelGeometry.FootprintOverlapsWall(level, footprint));
        }

        [Test]
        public void Renderer_CreatesFourLegCollidersForPassUnderFurniture()
        {
            level.Obstacles.Add(new Obstacle
            {
                center = Vector2.zero, size = new Vector2(1.4f, 0.8f), rotation = 30f, blocksVacuum = false,
            });
            var host = new GameObject("Level");
            try
            {
                var renderer = host.AddComponent<LevelRenderer>();
                renderer.Level = level;

                var colliderRoot = host.transform.Find("Generated/ObstacleColliders");
                Assert.IsNotNull(colliderRoot);
                var legs = colliderRoot.GetComponentsInChildren<BoxCollider2D>();

                Assert.AreEqual(4, legs.Length);
                foreach (var leg in legs)
                {
                    Assert.AreEqual(new Vector2(0.08f, 0.08f), leg.size);
                    Assert.IsTrue(leg.OverlapPoint(leg.bounds.center));
                    Assert.IsFalse(leg.OverlapPoint(Vector2.zero));
                }
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void Snapshot_RoundTripsFurniture()
        {
            level.Obstacles.Add(new Obstacle
            {
                name = "Couch", kind = ObstacleKind.Sofa, center = new Vector2(1f, -0.5f),
                size = new Vector2(2f, 0.9f), rotation = 30f, blocksVacuum = true,
            });

            var snapshot = LevelSnapshot.Parse(LevelSnapshot.Serialize(level, "Flat"));
            var copy = snapshot.obstacles.Single();

            Assert.AreEqual("Couch", copy.name);
            Assert.AreEqual(ObstacleKind.Sofa, copy.kind);
            TestLevels.AssertNear(new Vector2(1f, -0.5f), copy.center);
            TestLevels.AssertNear(new Vector2(2f, 0.9f), copy.size);
            Assert.AreEqual(30f, copy.rotation, 1e-4f);
            Assert.IsTrue(copy.blocksVacuum);

            var other = TestLevels.NewLevel();
            try
            {
                snapshot.ApplyTo(other);
                Assert.AreEqual(1, other.Obstacles.Count);
            }
            finally
            {
                Object.DestroyImmediate(other);
            }
        }

        [Test]
        public void Snapshot_RoundTripsPlacedCatAsPassable()
        {
            level.Obstacles.Add(new Obstacle
            {
                name = "Miso", kind = ObstacleKind.Cat, center = new Vector2(0.6f, 0.3f),
                size = Obstacle.DefaultSize(ObstacleKind.Cat), blocksVacuum = true,
            });

            var snapshot = LevelSnapshot.Parse(LevelSnapshot.Serialize(level, "Flat"));
            var cat = snapshot.obstacles.Single();

            Assert.AreEqual("Miso", cat.name);
            Assert.AreEqual(ObstacleKind.Cat, cat.kind);
            TestLevels.AssertNear(new Vector2(0.6f, 0.3f), cat.center);
            Assert.IsFalse(cat.blocksVacuum);
        }

        [Test]
        public void Parse_LevelSavedBeforeFurniture_HasNone()
        {
            var snapshot = LevelSnapshot.Parse("{\"name\":\"Old\",\"rooms\":[]}");

            Assert.IsNotNull(snapshot.obstacles);
            Assert.IsEmpty(snapshot.obstacles);
        }

        [Test]
        public void Parse_RepairsTinyOrUnnamedFurniture()
        {
            var snapshot = LevelSnapshot.Parse("{\"obstacles\":[{\"name\":\"\",\"kind\":1,\"size\":{\"x\":0,\"y\":-1}}]}");
            var obstacle = snapshot.obstacles.Single();

            Assert.AreEqual("Bed", obstacle.name);
            Assert.AreEqual(Obstacle.MinSize, obstacle.size.x, 1e-6f);
            Assert.AreEqual(Obstacle.MinSize, obstacle.size.y, 1e-6f);
        }

        [Test]
        public void ModelGrid_ExcludesOnlyCellsUnderBlockingFurniture()
        {
            level.Obstacles.Add(new Obstacle { center = new Vector2(-1f, 0f), size = Vector2.one, blocksVacuum = true });
            level.Obstacles.Add(new Obstacle { center = new Vector2(1f, 0f), size = Vector2.one, blocksVacuum = false });

            var grid = new ExternalModelGrid(level, null, 0.1f);
            grid.PopulateFromLevelObject();

            int excluded = 0;
            for (int row = 0; row < grid.Rows; row++)
            {
                for (int col = 0; col < grid.Cols; col++)
                {
                    if (!grid.GetCell(row, col).isNonCleanable) continue;

                    excluded++;
                    Assert.IsTrue(level.IsBlocked(grid.GridIndexToWorldCenter(row, col)));
                }
            }

            Assert.AreEqual(100, excluded, 12, "a 1 × 1 m footprint at 10 cm cells");
        }
    }

    public class EditorSessionFurnitureTests
    {
        EditorSession session;

        [SetUp]
        public void SetUp()
        {
            string path = Path.Combine(Path.GetTempPath(), "RobotVacuumTests", Guid.NewGuid().ToString("N"), "plan.json");
            session = new EditorSession(TestLevels.Snapshot("Plan", SampleLevels.PopulateBlank), null, path);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(session.Level);
            session = null;
        }

        [Test]
        public void AddObstacle_UsesTheKindsDefaults_AndSelectsIt()
        {
            session.ObstacleKind = ObstacleKind.Table;

            session.AddObstacle(new Vector2(0.5f, 0.2f), new Vector2(1.4f, 0.8f));

            var table = session.SelectedObstacleData;
            Assert.IsNotNull(table);
            Assert.AreEqual("Table", table.name);
            Assert.AreEqual(ObstacleKind.Table, table.kind);
            Assert.IsFalse(table.blocksVacuum);
            TestLevels.AssertNear(new Vector2(0.5f, 0.2f), table.center);
            Assert.AreEqual(-1, session.SelectedRoom);
            Assert.AreEqual("Add Table", session.UndoLabel);

            session.AddObstacle(Vector2.zero, Vector2.one);
            Assert.AreEqual("Table 2", session.SelectedObstacleData.name);
        }

        [Test]
        public void AddObstacle_ClampsTinySizes_AndWrapsRotation()
        {
            session.AddObstacle(Vector2.zero, new Vector2(0f, 0.01f), -90f);

            var obstacle = session.GetObstacle(0);
            TestLevels.AssertNear(Vector2.one * Obstacle.MinSize, obstacle.size);
            Assert.AreEqual(270f, obstacle.rotation, 1e-4f);
        }

        [Test]
        public void StairsCanBePlacedAndMovedFlushAgainstAWall()
        {
            session.Level.WallStrokes.Add(new WallStroke
            {
                a = new Vector2(0f, -1f),
                b = new Vector2(0f, 1f),
            });
            session.ObstacleKind = ObstacleKind.Stairs;
            Vector2 size = Obstacle.DefaultSize(ObstacleKind.Stairs);

            session.AddObstacle(new Vector2(-0.5f, 0f), size);

            var stairs = session.GetObstacle(0);
            Assert.IsNotNull(stairs);
            Assert.AreEqual(-0.07f, stairs.Bounds.xMax, 1e-4f,
                "The stairs' outer edge stays just outside the wall's outside face.");
            Assert.IsFalse(LevelGeometry.FootprintOverlapsWall(session.Level, stairs.Corners()));

            session.MoveObstacleLive(0, Vector2.zero);

            Assert.AreEqual(-0.07f, stairs.Bounds.xMax, 1e-4f,
                "Moving the stairs onto the wall line keeps them flat and clear on their original side.");
        }

        [Test]
        public void StairsRotateToLayFlushAlongHorizontalWall()
        {
            session.Level.WallStrokes.Add(new WallStroke
            {
                a = new Vector2(-1f, 0f),
                b = new Vector2(1f, 0f),
            });
            session.ObstacleKind = ObstacleKind.Stairs;

            session.AddObstacle(Vector2.zero, Obstacle.DefaultSize(ObstacleKind.Stairs));

            var stairs = session.GetObstacle(0);
            Assert.IsNotNull(stairs);
            Assert.AreEqual(270f, stairs.rotation, 1e-4f);
            Assert.AreEqual(-0.07f, stairs.Bounds.yMax, 1e-4f,
                "The stairs align their long side with the wall and keep a small clearance from its outside face.");
            Assert.IsFalse(LevelGeometry.FootprintOverlapsWall(session.Level, stairs.Corners()));
        }

        [Test]
        public void MoveObstacleLive_AllowsFurnitureToPassThroughAWall()
        {
            session.Level.WallStrokes.Add(new WallStroke
            {
                a = new Vector2(0f, -1f),
                b = new Vector2(0f, 1f),
            });
            session.AddObstacle(new Vector2(-1f, 0f), new Vector2(0.5f, 0.5f));

            session.MoveObstacleLive(0, new Vector2(1f, 0f));

            Assert.AreEqual(new Vector2(1f, 0f), session.GetObstacle(0).center);
        }

        [Test]
        public void AddObstacle_RejectsFurnitureOverAWall()
        {
            session.Level.WallStrokes.Add(new WallStroke
            {
                a = new Vector2(0f, -1f),
                b = new Vector2(0f, 1f),
            });
            session.AddObstacle(Vector2.zero, new Vector2(0.5f, 0.5f));

            Assert.IsNull(session.GetObstacle(0));
        }

        [Test]
        public void FurniturePlacementAndMovementSnapFlushToWall()
        {
            session.Level.WallStrokes.Add(new WallStroke
            {
                a = new Vector2(0f, -1f),
                b = new Vector2(0f, 1f),
            });

            session.AddObstacle(new Vector2(-0.25f, 0f), new Vector2(0.5f, 0.5f));
            var obstacle = session.GetObstacle(0);

            Assert.IsNotNull(obstacle);
            Assert.AreEqual(-0.31f, obstacle.center.x, 1e-4f,
                "Placement near a wall snaps the furniture edge to the outside wall face.");
            Assert.IsFalse(LevelGeometry.FootprintOverlapsWall(session.Level, obstacle.Corners()));

            session.MoveObstacleLive(0, Vector2.zero);

            Assert.AreEqual(-0.31f, obstacle.center.x, 1e-4f,
                "A drag landing on the wall centerline keeps the furniture on its original side and flush.");
        }

        [Test]
        public void CounterPlacementAlignsLongSideAndFitsFlushAgainstWall()
        {
            session.Level.WallStrokes.Add(new WallStroke
            {
                a = new Vector2(0f, -1f),
                b = new Vector2(0f, 1f),
            });
            session.ObstacleKind = ObstacleKind.Counter;

            session.AddObstacle(Vector2.zero, Obstacle.DefaultSize(ObstacleKind.Counter));

            var counter = session.GetObstacle(0);
            Assert.IsNotNull(counter);
            Assert.AreEqual(90f, counter.rotation, 1e-4f,
                "The long side aligns with the vertical wall.");
            Assert.AreEqual(-0.36f, counter.center.x, 1e-4f,
                "The counter back edge touches the outside face of the wall.");
            Assert.IsFalse(LevelGeometry.FootprintOverlapsWall(session.Level, counter.Corners()));
        }

        [Test]
        public void CounterCanBeMovedFlushAgainstWall()
        {
            session.Level.WallStrokes.Add(new WallStroke
            {
                a = new Vector2(0f, -1f),
                b = new Vector2(0f, 1f),
            });
            session.ObstacleKind = ObstacleKind.Counter;
            session.AddObstacle(new Vector2(-1f, 0f), Obstacle.DefaultSize(ObstacleKind.Counter));

            session.MoveObstacleLive(0, Vector2.zero);

            var counter = session.GetObstacle(0);
            Assert.AreEqual(90f, counter.rotation, 1e-4f);
            Assert.AreEqual(-0.36f, counter.center.x, 1e-4f);
            Assert.IsFalse(LevelGeometry.FootprintOverlapsWall(session.Level, counter.Corners()));
        }

        [Test]
        public void FurnitureCanTouchWallButCannotBeMovedOrResizedIntoIt()
        {
            session.Level.WallStrokes.Add(new WallStroke
            {
                a = new Vector2(0f, -1f),
                b = new Vector2(0f, 1f),
            });
            const float wallEdge = -0.06f;
            var size = new Vector2(0.88f, 0.5f);
            session.AddObstacle(new Vector2(wallEdge - size.x * 0.5f, 0f), size);

            var obstacle = session.GetObstacle(0);
            Assert.IsNotNull(obstacle);
            Assert.IsFalse(LevelGeometry.FootprintOverlapsWall(session.Level, obstacle.Corners()),
                "The furniture edge exactly touches the outside edge of the wall.");

            Vector2 originalCenter = obstacle.center;
            session.MoveObstacleLive(0, originalCenter + new Vector2(0.02f, 0f));
            Assert.AreEqual(originalCenter, obstacle.center, "Moving into the wall is rejected.");

            session.SetObstacleSizeLive(0, new Vector2(0.9f, obstacle.size.y));
            TestLevels.AssertNear(size, obstacle.size);
        }

        [Test]
        public void RotatingFurnitureIntoWallIsRejected()
        {
            session.Level.WallStrokes.Add(new WallStroke
            {
                a = new Vector2(0f, -1f),
                b = new Vector2(0f, 1f),
            });
            session.AddObstacle(new Vector2(-0.25f, 0f), new Vector2(0.3f, 0.6f));
            var obstacle = session.GetObstacle(0);
            Assert.IsNotNull(obstacle);

            session.SetObstacleRotationLive(0, 90f);

            Assert.AreEqual(0f, obstacle.rotation, 1e-4f);
        }

        [Test]
        public void FurnitureCannotBePlacedOverWall()
        {
            session.Level.WallStrokes.Add(new WallStroke
            {
                a = new Vector2(0f, -1f),
                b = new Vector2(0f, 1f),
            });

            session.AddObstacle(new Vector2(-0.05f, 0f), new Vector2(0.5f, 0.5f));

            Assert.IsEmpty(session.Level.Obstacles);
        }

        [Test]
        public void SelectingARoom_DeselectsFurniture_AndViceVersa()
        {
            session.AddObstacle(Vector2.zero, Vector2.one);

            session.SelectRoom(0);
            Assert.AreEqual(-1, session.SelectedObstacle);

            session.SelectObstacle(0);
            Assert.AreEqual(-1, session.SelectedRoom);
            Assert.IsTrue(session.HasSelection);
        }

        [Test]
        public void SetObstacleBlocks_IsUndoable_AndIgnoresNoOps()
        {
            session.ObstacleKind = ObstacleKind.Sofa;
            session.AddObstacle(Vector2.zero, Vector2.one);

            session.SetObstacleBlocks(0, false);
            Assert.IsFalse(session.GetObstacle(0).blocksVacuum);
            Assert.AreEqual("Let Vacuum Pass", session.UndoLabel);

            session.Undo();
            Assert.IsTrue(session.GetObstacle(0).blocksVacuum);

            session.SetObstacleBlocks(0, true); // already blocks: a no-op, so nothing new to undo
            Assert.AreEqual("Add Sofa", session.UndoLabel);
        }

        [Test]
        public void SetObstacleKind_TakesOnPassability_AndRenamesOnlyDefaultNames()
        {
            session.ObstacleKind = ObstacleKind.Sofa;
            session.AddObstacle(Vector2.zero, Vector2.one);

            session.SetObstacleKind(0, ObstacleKind.Table);

            var obstacle = session.GetObstacle(0);
            Assert.AreEqual("Table", obstacle.name);
            Assert.AreEqual(ObstacleKind.Table, obstacle.kind);
            Assert.IsFalse(obstacle.blocksVacuum);
            Assert.AreEqual(ObstacleKind.Table, session.ObstacleKind, "the next piece placed is a table too");

            session.RenameObstacle(0, "Dining table");
            session.SetObstacleKind(0, ObstacleKind.Cabinet);
            Assert.AreEqual("Dining table", session.GetObstacle(0).name);
        }

        [Test]
        public void DeleteSelection_RemovesTheSelectedFurniture()
        {
            session.AddObstacle(Vector2.zero, Vector2.one);

            session.DeleteSelection();

            Assert.IsEmpty(session.Level.Obstacles);
            Assert.IsFalse(session.HasSelection);

            session.Undo();
            Assert.AreEqual(1, session.Level.Obstacles.Count);
        }

        [Test]
        public void DuplicateObstacle_PlacesACopyBesideTheOriginal()
        {
            session.AddObstacle(Vector2.zero, new Vector2(1f, 0.5f));
            session.RenameObstacle(0, "Desk");

            session.DuplicateObstacle(0);

            var copy = session.GetObstacle(1);
            Assert.AreEqual("Desk copy", copy.name);
            TestLevels.AssertNear(new Vector2(1.2f, 0f), copy.center);
            Assert.AreEqual(1, session.SelectedObstacle);
        }

        [Test]
        public void LiveResizeAndRotate_ClampAndUndoAsOneStep()
        {
            session.AddObstacle(Vector2.zero, Vector2.one);

            // 2 m long: turned upright in the 4 × 3 m room it still clears the walls (a turn into a wall is refused).
            session.Checkpoint("Resize Furniture");
            session.SetObstacleSizeLive(0, new Vector2(2f, 0f));
            session.SetObstacleRotationLive(0, 450f);
            session.Commit();

            TestLevels.AssertNear(new Vector2(2f, Obstacle.MinSize), session.GetObstacle(0).size);
            Assert.AreEqual(90f, session.GetObstacle(0).rotation, 1e-4f);

            session.Undo();
            TestLevels.AssertNear(Vector2.one, session.GetObstacle(0).size);
        }

        [Test]
        public void Validate_WarnsAboutFurnitureOutsideRooms_AndBlocksAVacuumStartingInsideIt()
        {
            session.ObstacleKind = ObstacleKind.Sofa;
            session.AddObstacle(new Vector2(20f, 20f), Vector2.one);
            session.ObstacleKind = ObstacleKind.Cabinet;
            session.AddObstacle(Vector2.zero, Vector2.one);

            var issues = session.Validate();

            CollectionAssert.Contains(issues.Select(i => i.message).ToList(), "Sofa isn't inside any room.");
            var critical = issues.Single(i => i.severity == IssueSeverity.Critical);
            StringAssert.Contains("vacuum starts inside Cabinet", critical.message);
            StringAssert.Contains("before starting a simulation", critical.message);
        }

        [Test]
        public void Validate_VacuumBodyOverlappingFurnitureEdge_IsCritical()
        {
            session.ObstacleKind = ObstacleKind.Cabinet;
            // The spawn point is just outside the cabinet, but the vacuum's body still reaches into it.
            session.AddObstacle(new Vector2(0.5f + LevelGeometry.VacuumRadius * 0.5f, 0f), Vector2.one);

            Assert.IsTrue(session.Validate().Exists(i => i.severity == IssueSeverity.Critical));
        }

        [Test]
        public void Validate_FurnitureClearOfTheVacuumBody_IsNotCritical()
        {
            session.ObstacleKind = ObstacleKind.Cabinet;
            session.AddObstacle(new Vector2(0.5f + LevelGeometry.VacuumRadius + 0.05f, 0f), Vector2.one);

            Assert.IsFalse(session.Validate().Exists(i => i.severity == IssueSeverity.Critical));
            Assert.IsFalse(LevelGeometry.HasSpawnFurnitureCollision(session.Level));
        }

        [Test]
        public void Validate_PassableFurnitureOverTheStart_IsFine()
        {
            session.ObstacleKind = ObstacleKind.Table;
            session.AddObstacle(Vector2.zero, Vector2.one);

            Assert.IsEmpty(session.Validate());
        }

        [Test]
        public void Validate_FurnitureOverlappingWallIsCriticalAndExplainsSimulationBlock()
        {
            session.Level.WallStrokes.Add(new WallStroke
            {
                a = new Vector2(0f, -1f),
                b = new Vector2(0f, 1f),
            });
            session.Level.RobotSpawn = new Vector2(1f, 0f); // keep the vacuum clear so only the wall overlap is critical
            // The editor refuses to place furniture into a wall, so the overlap arrives as an imported or older plan
            // would bring it: straight into the level.
            session.Level.Obstacles.Add(new Obstacle
            {
                name = "Cabinet", kind = ObstacleKind.Cabinet, center = Vector2.zero,
                size = new Vector2(0.5f, 0.5f), blocksVacuum = true,
            });

            var issue = session.Validate().Single(i => i.severity == IssueSeverity.Critical);

            StringAssert.Contains("Critical", issue.message);
            StringAssert.Contains("overlaps a wall", issue.message);
            StringAssert.Contains("before starting a simulation", issue.message);
        }

        [Test]
        public void SnapToGridStep_IgnoresRoomCorners()
        {
            session.SnapIncrement = 1f;

            TestLevels.AssertNear(new Vector2(2f, 1f), session.SnapToGridStep(new Vector2(1.95f, 1.45f)));
        }
    }
}
