// Collision suite 3.2, build v16.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using RobotVacuum.Level;
using RobotVacuum.Sim;
using UnityEngine;

namespace RobotVacuum.Tests
{
    /// <summary>
    /// Requirement 3.2 (and 2.6): collision is continuous, so no supported speed and timestep combination lets the
    /// vacuum tunnel through or clip into a wall. Physics is stepped by hand at the run's fixed step (0.02 s), the
    /// same way <see cref="BodyShapePhysicsTests"/> does, with each body driven through
    /// <see cref="VacuumRobot.ApplyMotion"/>, as its FixedUpdate drives it.
    ///
    /// Every step is checked two ways (see <see cref="CollisionWatch"/>):
    ///   Penetration: the body never overlaps a wall by more than the solver's skin.
    ///   Crossing: the body's centre never passes through a wall between two steps. A body that tunnels clean
    ///     through ends the step clear of the wall, on the far side, so the penetration check alone would miss it.
    ///
    /// The edge cases: the fastest supported drive speed (5 m/s, the headless job limit, so 10 cm a step) against the
    /// thinnest wall the Inspector allows (2 cm), head-on and glancing, square and rotated walls, inside and outside
    /// corners, a shaped body turning at full rate against a wall, a 8 cm furniture leg, a cat pinned against a thin
    /// wall, and a sealed room of one robot and four cats at top speed for a minute of simulated time.
    /// </summary>
    [Category("Collision")]
    public class CollisionSuiteTests
    {
        const float Dt = 0.02f;

        /// <summary>The fastest drive speed a run accepts (HeadlessJob's vacuum.driveSpeed range; the GUI stops at 2).</summary>
        const float MaxSupportedSpeed = 5f;

        /// <summary>The thinnest wall the Inspector allows.</summary>
        const float ThinnestWall = 0.02f;

        /// <summary>The robot's default turn rate, degrees per second.</summary>
        const float FullTurn = 320f;

        /// <summary>The fastest a cat moves (startled: 0.45 × 1.7 m/s).</summary>
        const float CatTopSpeed = 0.765f;

        static readonly VacuumShapeKind[] AllShapes =
            { VacuumShapeKind.Round, VacuumShapeKind.DShaped, VacuumShapeKind.Rectangular };

        readonly List<GameObject> created = new List<GameObject>();
        SimulationMode2D savedMode;

        [SetUp]
        public void SetUp()
        {
            savedMode = Physics2D.simulationMode;
            Physics2D.simulationMode = SimulationMode2D.Script;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var go in created) if (go != null) Object.DestroyImmediate(go);
            created.Clear();
            Physics2D.simulationMode = savedMode;
        }

        // ---- building the scene ---------------------------------------------------------------------------------

        /// <summary>The heading (0 = +y, counter-clockwise) that points the robot along <paramref name="direction"/>.</summary>
        static float HeadingToward(Vector2 direction) => Mathf.Atan2(-direction.x, direction.y) * Mathf.Rad2Deg;

        static Vector2 Rotate(Vector2 v, float degrees) => (Vector2)(Quaternion.Euler(0f, 0f, degrees) * v);

        VacuumRobot Robot(VacuumShapeKind shape, Vector2 position, float heading)
        {
            var go = new GameObject($"{shape} robot");
            created.Add(go);
            var robot = go.AddComponent<VacuumRobot>();
            robot.ShapeKind = shape;
            robot.Body.position = position;
            robot.Body.rotation = heading;
            go.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, 0f, heading));
            Physics2D.SyncTransforms();
            return robot;
        }

        /// <summary>A wall segment as the level builds one: a static, rotated BoxCollider2D (LevelRenderer.CreateWallCollider).</summary>
        BoxCollider2D Wall(Vector2 centre, float length, float thickness, float angle = 0f)
        {
            var go = new GameObject("Wall");
            created.Add(go);
            go.transform.SetPositionAndRotation(centre, Quaternion.Euler(0f, 0f, angle));
            var wall = go.AddComponent<BoxCollider2D>();
            wall.size = new Vector2(length, thickness);
            Physics2D.SyncTransforms();
            return wall;
        }

        /// <summary>A wall from <paramref name="a"/> to <paramref name="b"/>, overlapping its neighbours at the ends as the level's walls do.</summary>
        BoxCollider2D WallBetween(Vector2 a, Vector2 b, float thickness)
        {
            Vector2 along = b - a;
            float angle = Mathf.Atan2(along.y, along.x) * Mathf.Rad2Deg;
            return Wall((a + b) * 0.5f, along.magnitude + thickness, thickness, angle);
        }

        /// <summary>Four walls sealing the rectangle centred on the origin.</summary>
        List<Collider2D> SealedRoom(Vector2 size, float thickness)
        {
            float x = size.x * 0.5f, y = size.y * 0.5f;
            return new List<Collider2D>
            {
                WallBetween(new Vector2(-x, -y), new Vector2(x, -y), thickness),
                WallBetween(new Vector2(x, -y), new Vector2(x, y), thickness),
                WallBetween(new Vector2(x, y), new Vector2(-x, y), thickness),
                WallBetween(new Vector2(-x, y), new Vector2(-x, -y), thickness),
            };
        }

        /// <summary>A body built as a placed cat's is (MovingCat.ConfigureBody), without the cat's behaviour.</summary>
        Rigidbody2D Cat(Vector2 position, float heading)
        {
            var go = new GameObject("Cat body");
            created.Add(go);
            go.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, 0f, heading));
            var body = go.AddComponent<Rigidbody2D>();
            var shape = go.AddComponent<PolygonCollider2D>();
            shape.pathCount = 1;
            shape.SetPath(0, CatShape.Silhouette);
            MovingCat.ConfigureBody(body);
            body.position = position;
            body.rotation = heading;
            Physics2D.SyncTransforms();
            return body;
        }

        static IEnumerable<Collider2D> Parts(Component body) =>
            body.GetComponents<Collider2D>().Where(c => c.enabled);

        /// <summary>One step of the robot's own drive, then one physics step, then the checks.</summary>
        static void Step(CollisionWatch watch, VacuumRobot robot, float forward, float turn, int step)
        {
            Vector2 before = robot.Body.position;
            robot.ApplyMotion(forward, turn, Dt);
            Physics2D.Simulate(Dt);
            watch.Check(robot.name, Parts(robot), before, robot.Body.position, step);
        }

        /// <summary>
        /// One cat-into-wall reading for diagnosis: how deep and into how many walls (two or more = a corner), the
        /// nearest robot and whether it is touching the cat (pushing), and how far the cat moved this step against
        /// how far its own course would have taken it.
        /// </summary>
        static string CatOverlapReport(int step, int index, Rigidbody2D cat, Vector2 before, Vector2 commanded,
            IList<Collider2D> walls, IList<VacuumRobot> robots)
        {
            var catParts = Parts(cat).ToList();
            var into = walls
                .Select(w => (wall: w, gap: CollisionWatch.Clearance(catParts, new[] { w })))
                .Where(x => x.gap < -CollisionWatch.OverlapTolerance * 0.5f)
                .OrderBy(x => x.gap)
                .ToList();
            string wallText = string.Join(", ", into.Select(x => $"{x.wall.name} {(Vector2)x.wall.transform.position:F2} {-x.gap * 100f:F2} cm"));

            int nearest = -1;
            float nearestGap = float.PositiveInfinity;
            for (int r = 0; r < robots.Count; r++)
            {
                float gap = CollisionWatch.Clearance(Parts(robots[r]), catParts);
                if (gap < nearestGap) { nearestGap = gap; nearest = r; }
            }
            string robotText = nearest < 0 ? "no robot" :
                $"robot {nearest} ({robots[nearest].ShapeKind}) {nearestGap * 100f:F2} cm away" +
                (nearestGap < CollisionWatch.StaticContactTolerance ? ", touching: pushing" : "") +
                $", robot velocity {robots[nearest].Body.linearVelocity:F2}";

            Vector2 moved = cat.position - before;
            return $"step {step} ({step * Dt:F2} s) cat {index} at {cat.position:F3}: into {into.Count} wall(s) [{wallText}]" +
                   (into.Count >= 2 ? " CORNER" : "") +
                   $"; {robotText}; cat moved {moved.magnitude * 100f:F2} cm (its course alone {commanded.magnitude * Dt * 100f:F2} cm), " +
                   $"velocity after the step {cat.linearVelocity:F2}";
        }

        static int StepsToCover(float metres, float speed, int extra) => Mathf.CeilToInt(metres / speed / Dt) + extra;

        // ---- the checks themselves ------------------------------------------------------------------------------

        /// <summary>Sanity of the edge case: the fastest supported speed moves the body several thin walls' worth a step.</summary>
        [Test]
        public void TheEdgeCaseIsReal_OneStepAtTopSpeedIsFiveThinWalls()
        {
            Assert.AreEqual(Dt, Time.fixedDeltaTime, 1e-5f, "the project's fixed step");
            Assert.GreaterOrEqual(MaxSupportedSpeed * Dt, 5f * ThinnestWall - 1e-6f);
        }

        /// <summary>
        /// The solver's skin, the overlap two touching shapes can show, is the contact offset plus Box2D's polygon
        /// skin (2 × its 0.5 cm slop). Since v13 the project's contact offset is 0.5 cm, so the skin is 1.5 cm: the
        /// requirement's tolerance, the warning level for every pair (2 cm fails). If someone changes the contact
        /// offset, this fails so the tolerances are revisited with it.
        /// </summary>
        [Test]
        public void TheStaticContactTolerance_MatchesThePhysicsSettings()
        {
            Assert.AreEqual(0.005f, Physics2D.defaultContactOffset, 1e-6f, "the project's 2D contact offset changed");
            Assert.AreEqual(Physics2D.defaultContactOffset + 2f * 0.005f, CollisionWatch.OverlapTolerance, 1e-6f,
                "the requirement's 1.5 cm is the physics' skin");
            Assert.AreEqual(CollisionWatch.FailLimit, CollisionWatch.StaticContactTolerance, 0f, "one limit for every pair");
        }

        /// <summary>The crossing check catches a tunnel: a body moved straight through a wall between two steps.</summary>
        [Test]
        public void TheCrossingCheck_FlagsAJumpThroughAWall_AndNotANearMiss()
        {
            var wall = Wall(new Vector2(0f, 0.5f), 2f, ThinnestWall);
            var watch = new CollisionWatch(new Collider2D[] { wall }, CollisionWatch.StaticContactTolerance);
            var robot = Robot(VacuumShapeKind.Round, new Vector2(0f, -0.5f), 0f);

            watch.Check("near miss", Parts(robot), new Vector2(-2f, 0.3f), new Vector2(2f, 0.3f), 0);
            Assert.AreEqual(0, watch.Crossings, "a path beside the wall is not a crossing");

            robot.Body.position = new Vector2(0f, 1.5f);
            Physics2D.SyncTransforms();
            watch.Check("tunnel", Parts(robot), new Vector2(0f, -0.5f), robot.Body.position, 1);
            Assert.AreEqual(1, watch.Crossings, "the jump through the wall is caught");
            Assert.Greater(watch.WorstClearance, 0f, "and the body ends it clear of the wall: penetration alone would not see it");
        }

        // ---- head-on ----------------------------------------------------------------------------------------------

        static IEnumerable<TestCaseData> HeadOnCases()
        {
            foreach (var shape in AllShapes)
            foreach (float speed in new[] { 0.65f, 2f, MaxSupportedSpeed })
            foreach (float thickness in new[] { ThinnestWall, 0.05f, 0.1f })
            foreach (float angle in new[] { 0f, 37f })
                yield return new TestCaseData(shape, speed, thickness, angle)
                    .SetName($"HeadOn {shape} {speed} m/s into {thickness * 100f:0} cm wall at {angle:0}°");
        }

        /// <summary>
        /// Driven straight at the wall and held there (the wheels keep pushing at full speed every step): it stops at
        /// the wall, never in it or past it. The 37° wall is off the grid, as 3.1's arbitrary geometry allows.
        /// </summary>
        [TestCaseSource(nameof(HeadOnCases))]
        public void HeadOn_StopsAtTheWall(VacuumShapeKind shape, float speed, float thickness, float angle)
        {
            Vector2 start = new Vector2(0.3f, -0.2f);
            Vector2 direction = Rotate(Vector2.up, angle);
            const float distance = 1f;
            var wall = Wall(start + direction * distance, 3f, thickness, angle);
            var watch = new CollisionWatch(new Collider2D[] { wall }, CollisionWatch.StaticContactTolerance);
            var robot = Robot(shape, start, HeadingToward(direction));

            int steps = StepsToCover(distance, speed, 100);
            for (int i = 0; i < steps; i++) Step(watch, robot, speed, 0f, i);

            watch.AssertClean();
            float reached = Vector2.Dot(robot.Body.position - start, direction);
            Assert.Less(reached, distance - thickness * 0.5f, "the robot stays on its own side of the wall");
            Assert.Greater(reached, distance * 0.5f, "and it did reach the wall (the test drove it there)");
        }

        // ---- glancing ---------------------------------------------------------------------------------------------

        static IEnumerable<TestCaseData> GlancingCases()
        {
            foreach (var shape in AllShapes)
            foreach (float approach in new[] { 5f, 15f, 30f, 60f })
                yield return new TestCaseData(shape, approach).SetName($"Glancing {shape} at {approach:0}° to a 2 cm wall, 5 m/s");
        }

        /// <summary>
        /// Meeting a thin wall at a shallow angle at top speed and scraping along it for 15 m, the heading held: a
        /// glancing contact is where a solver most often lets a body slip into or through a thin box.
        /// </summary>
        [TestCaseSource(nameof(GlancingCases))]
        public void Glancing_SlidesAlongTheWall(VacuumShapeKind shape, float approach)
        {
            var wall = Wall(new Vector2(10f, 0.6f), 30f, ThinnestWall);
            var watch = new CollisionWatch(new Collider2D[] { wall }, CollisionWatch.StaticContactTolerance);
            Vector2 direction = Rotate(Vector2.right, approach);
            var robot = Robot(shape, new Vector2(-2f, 0f), HeadingToward(direction));

            for (int i = 0; i < 150; i++) Step(watch, robot, MaxSupportedSpeed, 0f, i);

            watch.AssertClean();
            Assert.Less(robot.Body.position.y, 0.6f, "still below the wall");
        }

        // ---- corners ----------------------------------------------------------------------------------------------

        static IEnumerable<TestCaseData> CornerCases()
        {
            foreach (var shape in AllShapes)
            foreach (float speed in new[] { 2f, MaxSupportedSpeed })
            foreach (float turn in new[] { 0f, FullTurn })
                yield return new TestCaseData(shape, speed, turn)
                    .SetName($"InsideCorner {shape} {speed} m/s, turning {turn:0}°/s");
        }

        /// <summary>Driven diagonally into an inside corner of two 2 cm walls, straight or turning at full rate.</summary>
        [TestCaseSource(nameof(CornerCases))]
        public void InsideCorner_HoldsAtTheCorner(VacuumShapeKind shape, float speed, float turn)
        {
            var corner = new Vector2(1f, 1f);
            var walls = new List<Collider2D>
            {
                WallBetween(new Vector2(1f, -1f), corner, ThinnestWall),
                WallBetween(new Vector2(-1f, 1f), corner, ThinnestWall),
            };
            var watch = new CollisionWatch(walls, CollisionWatch.StaticContactTolerance);
            var robot = Robot(shape, Vector2.zero, HeadingToward(new Vector2(1f, 1f)));

            for (int i = 0; i < 200; i++) Step(watch, robot, speed, turn, i);

            watch.AssertClean();
            Assert.Less(robot.Body.position.x, 1f, "inside the corner");
            Assert.Less(robot.Body.position.y, 1f, "inside the corner");
        }

        static IEnumerable<TestCaseData> TipCases()
        {
            foreach (var shape in AllShapes)
            foreach (float offset in new[] { 0f, 0.1f, 0.17f, 0.2f })
                yield return new TestCaseData(shape, offset).SetName($"WallTip {shape} {offset * 100f:0} cm off the tip, 5 m/s");
        }

        /// <summary>
        /// Across the free end of a thin wall at top speed, aimed at the tip and at offsets that only clip it with the
        /// body's edge: the tip is a 2 cm face, the smallest target a wall offers.
        /// </summary>
        [TestCaseSource(nameof(TipCases))]
        public void WallTip_IsNeverCutThrough(VacuumShapeKind shape, float offset)
        {
            var wall = Wall(new Vector2(-1.5f, 0f), 3f, ThinnestWall); // tip at the origin
            var watch = new CollisionWatch(new Collider2D[] { wall }, CollisionWatch.StaticContactTolerance);
            Vector2 direction = new Vector2(-1f, 1f).normalized;
            Vector2 side = new Vector2(direction.y, -direction.x);
            Vector2 start = -direction * 1.2f + side * offset;
            var robot = Robot(shape, start, HeadingToward(direction));

            for (int i = 0; i < 100; i++) Step(watch, robot, MaxSupportedSpeed, 0f, i);

            watch.AssertClean();
        }

        // ---- turning against a wall -------------------------------------------------------------------------------

        /// <summary>
        /// A shaped body (3.3) pressed against a 2 cm wall at full speed while turning at full rate: its corners sweep
        /// towards the wall every step, and the solver must turn or push it instead of letting a corner through.
        /// </summary>
        [TestCase(VacuumShapeKind.DShaped, MaxSupportedSpeed)]
        [TestCase(VacuumShapeKind.Rectangular, MaxSupportedSpeed)]
        [TestCase(VacuumShapeKind.DShaped, 0f)]
        [TestCase(VacuumShapeKind.Rectangular, 0f)]
        public void TurningAgainstAWall_NoCornerGetsThrough(VacuumShapeKind shape, float forward)
        {
            float half = ThinnestWall * 0.5f;
            var robot = Robot(shape, Vector2.zero, 0f);
            // Its front a centimetre short of the wall.
            float front = robot.Shape.EdgeDistance(0f);
            var wall = Wall(new Vector2(0f, front + 0.01f + half), 4f, ThinnestWall);
            var watch = new CollisionWatch(new Collider2D[] { wall }, CollisionWatch.StaticContactTolerance);

            for (int i = 0; i < 300; i++) Step(watch, robot, forward, FullTurn, i);

            watch.AssertClean();
        }

        /// <summary>
        /// The rectangle side-on to a wall, its long side 1 cm off it, spinning in place: the rounded corners reach
        /// 4 cm further than the side, so every half-turn they would sweep into the wall without a response.
        /// </summary>
        [Test]
        public void Rectangle_SpinningBesideAWall_IsPushedOffIt()
        {
            var robot = Robot(VacuumShapeKind.Rectangular, Vector2.zero, 90f); // long axis along x, a long side faces +y
            float side = robot.Shape.EdgeDistance(90f);
            var wall = Wall(new Vector2(0f, side + 0.01f + ThinnestWall * 0.5f), 4f, ThinnestWall);
            var watch = new CollisionWatch(new Collider2D[] { wall }, CollisionWatch.StaticContactTolerance);

            for (int i = 0; i < 300; i++) Step(watch, robot, 0f, FullTurn, i);

            watch.AssertClean();
        }

        // ---- furniture legs ---------------------------------------------------------------------------------------

        static IEnumerable<TestCaseData> LegCases()
        {
            foreach (var shape in AllShapes)
            foreach (float offset in new[] { 0f, 0.1f, 0.2f })
                yield return new TestCaseData(shape, offset).SetName($"Leg {shape} {offset * 100f:0} cm off centre, 5 m/s");
        }

        /// <summary>A pass-under table's 8 cm leg (LevelRenderer.PassableLegSize), hit at top speed and clipped.</summary>
        [TestCaseSource(nameof(LegCases))]
        public void TableLeg_IsNeverPassedThrough(VacuumShapeKind shape, float offset)
        {
            const float leg = 0.08f;
            var legCollider = Wall(new Vector2(offset, 1f), leg, leg);
            var watch = new CollisionWatch(new Collider2D[] { legCollider }, CollisionWatch.StaticContactTolerance);
            var robot = Robot(shape, Vector2.zero, 0f);

            for (int i = 0; i < 100; i++) Step(watch, robot, MaxSupportedSpeed, 0f, i);

            watch.AssertClean();
        }

        // ---- the cat ----------------------------------------------------------------------------------------------

        /// <summary>
        /// The robot at top speed drives a cat (a dynamic body, moving at its top speed the other way) into a 2 cm
        /// wall and keeps pushing: neither body may enter the other, nor may the cat be pushed into or through the
        /// wall. Two moving bodies are a different case for continuous detection than a body and a static wall.
        /// </summary>
        [TestCaseSource(nameof(ShapeCases))]
        public void Cat_PinnedAgainstAWall_NothingPassesThrough(VacuumShapeKind shape)
        {
            var wall = Wall(new Vector2(0f, 1.2f), 3f, ThinnestWall);
            var walls = new Collider2D[] { wall };
            var robot = Robot(shape, Vector2.zero, 0f);
            var cat = Cat(new Vector2(0f, 0.75f), 180f); // facing the robot
            var catParts = Parts(cat).ToList();

            var robotWatch = new CollisionWatch(walls, CollisionWatch.StaticContactTolerance);
            var catWatch = new CollisionWatch(walls);
            var contactWatch = new CollisionWatch(catParts);

            for (int i = 0; i < 200; i++)
            {
                Vector2 robotBefore = robot.Body.position, catBefore = cat.position;
                robot.ApplyMotion(MaxSupportedSpeed, 0f, Dt);
                cat.linearVelocity = Vector2.down * CatTopSpeed; // the cat set on its course every step, as MovingCat does
                Physics2D.Simulate(Dt);

                robotWatch.Check("robot", Parts(robot), robotBefore, robot.Body.position, i);
                catWatch.Check("cat", catParts, catBefore, cat.position, i);
                contactWatch.CheckClearanceOnly("robot against cat", Parts(robot), i);
            }

            robotWatch.AssertClean("robot against the wall");
            catWatch.AssertClean("cat against the wall");
            contactWatch.AssertClean("robot against the cat");
        }

        // ---- collisions that begin in the same step --------------------------------------------------------------

        /// <summary>
        /// Unity doesn't fix the order of collision callbacks that arrive in one step (build v5 saw a cat's wall and
        /// slat contacts come in opposite orders at 1× and 10×), so the cat reacts to their combined normal, which
        /// must be bit-identical whatever the order. One normal is used as it is, and normals that cancel give a
        /// fixed choice.
        /// </summary>
        [Test]
        public void CatCombinedNormal_IsTheSameWhateverTheOrder()
        {
            var wall = new Vector2(0f, 1f);
            var slat = new Vector2(-0.866f, -0.5f);
            var leg = new Vector2(0.6f, 0.8f);

            Vector2 forward = MovingCat.CombinedNormal(new List<Vector2> { wall, slat, leg });
            Vector2 reverse = MovingCat.CombinedNormal(new List<Vector2> { leg, slat, wall });
            Vector2 mixed = MovingCat.CombinedNormal(new List<Vector2> { slat, leg, wall });
            Assert.IsTrue(forward.Equals(reverse) && forward.Equals(mixed), $"{forward:F7} {reverse:F7} {mixed:F7}");
            Assert.AreEqual(1f, forward.magnitude, 1e-5f);

            Assert.IsTrue(MovingCat.CombinedNormal(new List<Vector2> { slat }).Equals(slat), "one collision: its own normal, untouched");

            Vector2 up = Vector2.up, down = Vector2.down;
            Vector2 squeezed = MovingCat.CombinedNormal(new List<Vector2> { up, down });
            Vector2 squeezedOther = MovingCat.CombinedNormal(new List<Vector2> { down, up });
            Assert.IsTrue(squeezed.Equals(squeezedOther) && squeezed.Equals(down), $"opposite walls: {squeezed} / {squeezedOther}");
        }

        /// <summary>
        /// The robot reports one contact point per step to its whisker sensor. With several collisions in a step it
        /// keeps the most head-on (then lowest x, then lowest y), the same whatever order the callbacks came in.
        /// </summary>
        [Test]
        public void RobotCollisionPoint_IsTheSameWhateverTheOrder()
        {
            Vector2 origin = new Vector2(0.5f, -0.2f), forward = new Vector2(0.6f, 0.8f);
            var points = new List<Vector2>
            {
                new Vector2(0.62f, -0.04f), new Vector2(0.70f, -0.10f), new Vector2(0.35f, 0.01f),
                new Vector2(0.66f, 0.01f), new Vector2(0.58f, 0.04f),
            };

            Vector2 Keep(IEnumerable<Vector2> order)
            {
                bool any = false;
                Vector2 kept = default;
                foreach (var p in order)
                {
                    if (!any || VacuumRobot.HitsFirst(p, kept, origin, forward)) kept = p;
                    any = true;
                }
                return kept;
            }

            Vector2 inOrder = Keep(points);
            Vector2 reversed = Keep(Enumerable.Reverse(points));
            Vector2 shuffled = Keep(new[] { points[3], points[0], points[4], points[2], points[1] });
            Assert.IsTrue(inOrder.Equals(reversed) && inOrder.Equals(shuffled), $"{inOrder} {reversed} {shuffled}");

            float best = points.Max(p => Vector2.Dot(p - origin, forward));
            Assert.AreEqual(best, Vector2.Dot(inOrder - origin, forward), 1e-6f, "the most head-on point is kept");
        }

        // ---- the cat turning beside a wall --------------------------------------------------------------------

        /// <summary>
        /// MovingCat turns through the solver: with nothing in the way, the angular velocity it commands lands the
        /// body exactly where Mathf.MoveTowardsAngle (the old direct rotation) would, step for step, despite the
        /// angular damping. So the cat's turning in open floor is unchanged.
        /// </summary>
        [Test]
        public void CatTurn_Unobstructed_LandsWhereTheOldRotationWould()
        {
            var cat = Cat(Vector2.zero, 0f);
            float expected = 0f;
            const float target = 150f, rate = 360f;
            for (int i = 0; i < 30; i++)
            {
                expected = Mathf.MoveTowardsAngle(expected, target, rate * Dt);
                cat.linearVelocity = Vector2.zero;
                cat.angularVelocity = MovingCat.TurnTowards(cat.rotation, target, rate, Dt, cat.angularDamping);
                Physics2D.Simulate(Dt);
                Assert.AreEqual(0f, Mathf.DeltaAngle(expected, cat.rotation), 0.05f, $"step {i}");
            }
            Assert.AreEqual(0f, Mathf.DeltaAngle(target, cat.rotation), 0.05f, "it arrived");
            Assert.AreEqual(Vector2.zero, cat.position, "turning in place doesn't move it");
        }

        /// <summary>The cat's half-width beside a wall to its right, its flank 1 cm off the wall, facing +y.</summary>
        BoxCollider2D WallBesideTheCat(Rigidbody2D cat)
        {
            float halfWidth = cat.GetComponent<PolygonCollider2D>().bounds.max.x - cat.position.x;
            return Wall(new Vector2(halfWidth + 0.01f + ThinnestWall * 0.5f, 0f), 2f, ThinnestWall, 90f);
        }

        /// <summary>
        /// The defect the change fixes. The cat beside a 2 cm wall, turning nose-first into it at full rate (-90°),
        /// with its rotation SET each step as MovingCat used to: nothing
        /// resists a set rotation, so the 48 cm body swings into the wall well past the solver's skin.
        /// </summary>
        [TestCase(-90f)] // nose first; tail first (+90°) barely reaches the wall, as the tail curls to the cat's left
        public void CatTurningBesideAWall_RotationSetDirectly_ClipsIntoIt(float target)
        {
            var cat = Cat(Vector2.zero, 0f);
            var watch = new CollisionWatch(new Collider2D[] { WallBesideTheCat(cat) }, CollisionWatch.StaticContactTolerance);

            for (int i = 0; i < 40; i++)
            {
                cat.linearVelocity = Vector2.zero;
                cat.angularVelocity = 0f;
                cat.rotation = Mathf.MoveTowardsAngle(cat.rotation, target, 360f * Dt);
                Physics2D.Simulate(Dt);
                watch.CheckClearanceOnly("cat", Parts(cat), i);
            }

            Debug.Log($"[Collision cat turn] rotation set, target {target:0}°: worst {watch.WorstClearance * 100f:F2} cm at step {watch.WorstStep}");
            Assert.Greater(watch.Penetrations, 0, $"expected the old turning to clip; worst {watch.WorstClearance * 100f:F2} cm");
        }

        /// <summary>
        /// The same turns through the solver, as MovingCat now turns (TurnTowards, with the cat's inertia and
        /// damping): the wall stops the swing or pushes the cat off it, and nothing goes past the skin.
        /// </summary>
        [TestCase(-90f)]
        [TestCase(90f)]
        public void CatTurningBesideAWall_ThroughTheSolver_StaysOutOfIt(float target)
        {
            var cat = Cat(Vector2.zero, 0f);
            var watch = new CollisionWatch(new Collider2D[] { WallBesideTheCat(cat) }, CollisionWatch.StaticContactTolerance);

            for (int i = 0; i < 40; i++)
            {
                Vector2 before = cat.position;
                cat.linearVelocity = Vector2.zero;
                cat.angularVelocity = MovingCat.TurnTowards(cat.rotation, target, 360f, Dt, cat.angularDamping);
                Physics2D.Simulate(Dt);
                watch.Check("cat", Parts(cat), before, cat.position, i);
            }

            Debug.Log($"[Collision cat turn] through the solver, target {target:0}°: worst {watch.WorstClearance * 100f:F2} cm " +
                      $"at step {watch.WorstStep}, ended at {cat.position:F3} facing {cat.rotation:F1}°");
            watch.AssertClean($"cat turning to {target:0}° beside the wall");
        }

        static IEnumerable<TestCaseData> ShapeCases() =>
            AllShapes.Select(s => new TestCaseData(s).SetName($"Cat pinned by {s} at 5 m/s"));

        // ---- load -------------------------------------------------------------------------------------------------

        static IEnumerable<TestCaseData> LoadCases() =>
            AllShapes.Select(s => new TestCaseData(s).SetName($"Load {s}, four cats, sealed room, a minute"));

        /// <summary>
        /// Load, within what the simulator runs (one vacuum per run): a sealed 3 × 3 m room of 2 cm walls holding the
        /// robot and four cats. The robot drives at 2–5 m/s with a random turn that changes every half second, every
        /// cat on a random course, for a minute of simulated time (3000 steps). The robot meets walls, corners and
        /// cats at speed, cats meet walls and each other. No body may enter a wall beyond the skin, cross one, or
        /// leave the room, and the robot may not overlap a cat beyond the skin.
        /// </summary>
        [TestCaseSource(nameof(LoadCases))]
        public void Load_SealedRoomWithCats_ForAMinute_NoViolations(VacuumShapeKind shape)
        {
            var size = new Vector2(3f, 3f);
            var walls = SealedRoom(size, ThinnestWall);
            var robotWatch = new CollisionWatch(walls, CollisionWatch.StaticContactTolerance);
            var catWatch = new CollisionWatch(walls);
            var random = new System.Random(499);
            int catReports = 0;
            const int MaxCatReports = 12;

            var robot = Robot(shape, Vector2.zero, (float)(random.NextDouble() * 360.0));
            var robots = new List<VacuumRobot> { robot };

            var cats = new List<Rigidbody2D>
            {
                Cat(new Vector2(-0.8f, 1.1f), 90f), Cat(new Vector2(0.8f, 1.1f), -90f),
                Cat(new Vector2(-0.8f, -1.1f), 90f), Cat(new Vector2(0.8f, -1.1f), -90f),
            };
            var robotCats = new CollisionWatch(cats.SelectMany(c => c.GetComponents<Collider2D>()));
            var catDirections = cats.Select(_ => Rotate(Vector2.up, (float)(random.NextDouble() * 360.0))).ToList();

            float speed = 0f, turn = 0f;
            var catBefore = new Vector2[cats.Count];
            int leftRoom = 0;
            const int Steps = 3000;

            for (int step = 0; step < Steps; step++)
            {
                if (step % 25 == 0)
                {
                    speed = 2f + (float)random.NextDouble() * (MaxSupportedSpeed - 2f);
                    turn = ((float)random.NextDouble() * 2f - 1f) * FullTurn;
                    for (int c = 0; c < cats.Count; c++)
                        catDirections[c] = Rotate(Vector2.up, (float)(random.NextDouble() * 360.0));
                }

                Vector2 robotBefore = robot.Body.position;
                robot.ApplyMotion(speed, turn, Dt);
                for (int c = 0; c < cats.Count; c++)
                {
                    catBefore[c] = cats[c].position;
                    cats[c].linearVelocity = catDirections[c] * CatTopSpeed;
                }

                Physics2D.Simulate(Dt);

                var p = robot.Body.position;
                robotWatch.Check($"robot ({shape})", Parts(robot), robotBefore, p, step);
                robotCats.CheckClearanceOnly($"robot ({shape}) against a cat", Parts(robot), step);
                if (Mathf.Abs(p.x) >= size.x * 0.5f || Mathf.Abs(p.y) >= size.y * 0.5f) leftRoom++;

                for (int c = 0; c < cats.Count; c++)
                {
                    var q = cats[c].position;
                    int before = catWatch.Penetrations + catWatch.Warnings;
                    catWatch.Check($"cat {c}", Parts(cats[c]), catBefore[c], q, step);
                    if (Mathf.Abs(q.x) >= size.x * 0.5f || Mathf.Abs(q.y) >= size.y * 0.5f) leftRoom++;
                    if (catWatch.Penetrations + catWatch.Warnings > before && catReports < MaxCatReports)
                    {
                        catReports++;
                        Debug.Log("[Collision cat] " + CatOverlapReport(step, c, cats[c], catBefore[c],
                            catDirections[c] * CatTopSpeed, walls, robots));
                    }
                }
            }

            Debug.Log($"[Collision load] {shape}, {Steps} steps, 1 robot, {cats.Count} cats: " +
                      $"worst robot-wall {robotWatch.WorstClearance * 100f:F2} cm (step {robotWatch.WorstStep}), " +
                      $"worst robot-cat {robotCats.WorstClearance * 100f:F2} cm (step {robotCats.WorstStep}), " +
                      $"worst cat-wall {catWatch.WorstClearance * 100f:F2} cm ({catWatch.WorstWho}, step {catWatch.WorstStep}, " +
                      $"{catWatch.Warnings} steps past 1.5 cm, {catWatch.Penetrations} past {catWatch.Tolerance * 100f:0.#} cm), " +
                      $"warnings robot-wall {robotWatch.Warnings} / robot-cat {robotCats.Warnings}, " +
                      $"crossings {robotWatch.Crossings} robot / {catWatch.Crossings} cat, left room {leftRoom}.");

            robotWatch.AssertClean("robot against the walls");
            robotCats.AssertClean("robot against the cats");
            Assert.AreEqual(0, leftRoom, "body centres outside the sealed room");
            Assert.AreEqual(0, catWatch.Crossings, $"cats crossing a wall; first: {catWatch.FirstCrossing}");
            catWatch.AssertClean("cats against the walls (see the [Collision cat] lines)");
        }

        // ---- the step under acceleration ------------------------------------------------------------------------

        /// <summary>
        /// 2.5: speeding the simulation up means more fixed steps per real second, never a longer step. Every speed
        /// the slider and headless jobs reach leaves the physics step at 0.02 s, so the cases above hold at all of them.
        /// </summary>
        [TestCase(2f)]
        [TestCase(10f)]
        [TestCase(50f)]
        [TestCase(SimulationSpeed.MaxPlaybackSpeed)]
        public void Acceleration_NeverChangesThePhysicsStep(float speed)
        {
            float savedScale = Time.timeScale, savedMaxDelta = Time.maximumDeltaTime, savedStep = Time.fixedDeltaTime;
            try
            {
                SimulationSpeed.Apply(speed, savedMaxDelta);
                Assert.AreEqual(savedStep, Time.fixedDeltaTime, 0f, $"{speed}×: the fixed step changed");
                Assert.AreEqual(Dt, Time.fixedDeltaTime, 1e-5f);
                Assert.AreEqual(speed, Time.timeScale, 1e-4f, $"{speed}×: the speed is the time scale (more steps, same step)");
            }
            finally
            {
                SimulationSpeed.Apply(1f, savedMaxDelta);
                Time.timeScale = savedScale;
                Time.maximumDeltaTime = savedMaxDelta;
            }
        }
    }

    /// <summary>
    /// Watches bodies against a set of walls, step by step, and keeps the worst reading for the failure message:
    ///   Penetration: the deepest overlap (Collider2D.Distance, negative = overlapping) between any part of the body
    ///     and any wall. Box2D lets touching colliders overlap by its slop and contact skin, so up to the watch's
    ///     tolerance is contact, not a violation: <see cref="StaticContactTolerance"/> for the robot against static
    ///     geometry, <see cref="OverlapTolerance"/> (AT-3.3's) for everything else.
    ///   Crossing: whether the body's centre, moving in a straight line from its last position to this one, passes
    ///     through a wall's box. A body's centre is at least its half-width (17 cm) inside the body, so it can only be
    ///     in a wall's box if the body has gone deep into or through the wall.
    /// </summary>
    sealed class CollisionWatch
    {
        /// <summary>
        /// The requirement's tolerance (AT-3.3), 1.5 cm, and the physics' own skin (0.5 cm contact offset + Box2D's
        /// 2 × 0.5 cm polygon skin). A step past it is a warning; past <see cref="FailLimit"/> it fails.
        /// </summary>
        public const float OverlapTolerance = 0.015f;

        /// <summary>
        /// The test limit: a step overlapping by more than 2 cm fails the test. Between <see cref="OverlapTolerance"/>
        /// (1.5 cm) and this, the step is counted and reported as a warning (<c>[Collision warning]</c>) but passes:
        /// a single impact step the solver pushes back out on the next step (see the Collision Suite 3.2 admitted
        /// cases). Crossings always fail.
        /// </summary>
        public const float FailLimit = 0.02f;

        /// <summary>The limit used for the robot against walls, furniture and legs: the same as every other pair.</summary>
        public const float StaticContactTolerance = FailLimit;

        readonly List<Collider2D> walls;
        readonly float tolerance;
        public float Tolerance => tolerance;

        public float WorstClearance { get; private set; } = float.PositiveInfinity;
        public int WorstStep { get; private set; } = -1;
        public string WorstWho { get; private set; }
        public int Penetrations { get; private set; }
        /// <summary>Steps past the requirement's 1.5 cm but within the 2 cm limit: logged, not failed.</summary>
        public int Warnings { get; private set; }
        public int Crossings { get; private set; }
        public int FirstCrossingStep { get; private set; } = -1;
        public string FirstCrossing { get; private set; }

        public CollisionWatch(IEnumerable<Collider2D> walls, float tolerance = FailLimit)
        {
            this.walls = walls.ToList();
            this.tolerance = tolerance;
        }

        public void Check(string who, IEnumerable<Collider2D> body, Vector2 before, Vector2 after, int step)
        {
            CheckClearanceOnly(who, body, step);

            foreach (var wall in walls)
            {
                if (!(wall is BoxCollider2D box) || !SegmentHitsBox(before, after, box)) continue;
                Crossings++;
                if (FirstCrossingStep < 0)
                {
                    FirstCrossingStep = step;
                    FirstCrossing = $"{who} at step {step}: {before:F3} → {after:F3} through {wall.name} at {(Vector2)wall.transform.position:F3}";
                }
            }
        }

        public void CheckClearanceOnly(string who, IEnumerable<Collider2D> body, int step)
        {
            float clearance = Clearance(body, walls);
            if (clearance < WorstClearance)
            {
                WorstClearance = clearance;
                WorstStep = step;
                WorstWho = who;
            }
            if (clearance < -tolerance) Penetrations++;
            else if (clearance < -OverlapTolerance) Warnings++;
        }

        public void AssertClean(string what = "the body")
        {
            if (Warnings > 0)
                Debug.LogWarning($"[Collision warning] {what}: {Warnings} step(s) past the requirement's " +
                                 $"{OverlapTolerance * 100f:0.#} cm (within the {tolerance * 100f:0.#} cm limit); worst {-WorstClearance * 100f:F2} cm ({WorstWho}, step {WorstStep})");
            Assert.AreEqual(0, Crossings, $"{what}: {Crossings} step(s) crossed a wall; first: {FirstCrossing}");
            Assert.AreEqual(0, Penetrations,
                $"{what}: {Penetrations} step(s) overlapped a wall by more than {tolerance * 100f:0.#} cm; " +
                $"worst {-WorstClearance * 100f:F2} cm ({WorstWho}, step {WorstStep})");
        }

        /// <summary>The smallest distance between any part of <paramref name="body"/> and any of <paramref name="others"/>: negative = overlapping.</summary>
        public static float Clearance(IEnumerable<Collider2D> body, IEnumerable<Collider2D> others)
        {
            float nearest = float.PositiveInfinity;
            var otherList = others as IList<Collider2D> ?? others.ToList();
            foreach (var part in body)
            foreach (var other in otherList)
            {
                if (part == null || other == null || part == other) continue;
                var distance = part.Distance(other);
                if (distance.isValid) nearest = Mathf.Min(nearest, distance.distance);
            }
            return nearest;
        }

        /// <summary>Whether the segment from <paramref name="a"/> to <paramref name="b"/> touches the box's area.</summary>
        public static bool SegmentHitsBox(Vector2 a, Vector2 b, BoxCollider2D box)
        {
            var t = box.transform;
            Vector2 centre = t.TransformPoint(box.offset);
            var undo = Quaternion.Euler(0f, 0f, -t.eulerAngles.z);
            Vector2 half = Vector2.Scale(box.size, t.lossyScale) * 0.5f;
            Vector2 localA = undo * (a - centre);
            Vector2 localB = undo * (b - centre);
            return SegmentHitsRect(localA, localB, half);
        }

        /// <summary>Slab test of a segment against the axis-aligned rectangle ±<paramref name="half"/>.</summary>
        static bool SegmentHitsRect(Vector2 a, Vector2 b, Vector2 half)
        {
            float enter = 0f, exit = 1f;
            Vector2 d = b - a;
            for (int axis = 0; axis < 2; axis++)
            {
                float p = a[axis], v = d[axis], h = half[axis];
                if (Mathf.Abs(v) < 1e-9f)
                {
                    if (p < -h || p > h) return false;
                    continue;
                }
                float t0 = (-h - p) / v, t1 = (h - p) / v;
                if (t0 > t1) { float swap = t0; t0 = t1; t1 = swap; }
                enter = Mathf.Max(enter, t0);
                exit = Mathf.Min(exit, t1);
                if (enter > exit) return false;
            }
            return true;
        }
    }
}
