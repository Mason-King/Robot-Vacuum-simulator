using NUnit.Framework;
using RobotVacuum.Sim;
using RobotVacuum.Sim.Control;
using RobotVacuum.Sim.Sensors;
using UnityEngine;

namespace RobotVacuum.Tests
{
    /// <summary>
    /// Normal mode works out its own pose: exact wheel odometry and floor tracking (<see cref="OdometrySensor.MeasureExact"/>)
    /// integrated by <see cref="MovementBrain.ExactStep"/>. The truth reaches the pose only through those readings,
    /// and the result must match it to float rounding, sideways pushes included.
    /// </summary>
    public class NormalPoseTests
    {
        const float PositionTolerance = 1e-4f; // 0.1 mm
        const float HeadingTolerance = 1e-3f;  // degrees

        /// <summary>Follows a true path step by step the way the brain does; returns the believed pose at the end.</summary>
        static RobotPose Follow(RobotPose start, System.Func<int, RobotPose> truthAt, int steps, out RobotPose truthAtEnd)
        {
            var odometry = new OdometrySensor();
            odometry.Reset(start.position, start.heading);
            var believed = MovementBrain.ExactPose.From(start);
            truthAtEnd = start;
            for (int i = 1; i <= steps; i++)
            {
                truthAtEnd = truthAt(i);
                odometry.MeasureExact(truthAtEnd.position, truthAtEnd.heading, out double forward, out double sideways, out double turn);
                believed = MovementBrain.ExactStep(believed, forward, sideways, turn);
            }
            return believed.ToPose();
        }

        static void AssertSame(RobotPose expected, RobotPose actual)
        {
            Assert.Less(Vector2.Distance(expected.position, actual.position), PositionTolerance,
                $"position: expected {expected.position:F5}, got {actual.position:F5}");
            Assert.Less(Mathf.Abs(Mathf.DeltaAngle(expected.heading, actual.heading)), HeadingTolerance,
                $"heading: expected {expected.heading:F4}, got {actual.heading:F4}");
        }

        [Test]
        public void MeasureExact_SplitsMotionIntoForwardSidewaysAndTurn()
        {
            var odometry = new OdometrySensor();
            odometry.Reset(Vector2.zero, 0f); // facing +y

            // 0.1 m forward (+y) and 0.02 m to the robot's left (-x), no turn.
            odometry.MeasureExact(new Vector2(-0.02f, 0.1f), 0f, out double forward, out double sideways, out double turn);

            Assert.AreEqual(0.1, forward, 1e-6);
            Assert.AreEqual(0.02, sideways, 1e-6, "left is positive");
            Assert.AreEqual(0.0, turn, 1e-9);
        }

        [Test]
        public void StraightDriving_IsExact()
        {
            var start = new RobotPose(new Vector2(1f, 2f), 30f);
            var end = Follow(start, i => new RobotPose(start.position + start.Forward * (0.013f * i), 30f), 500, out var truth);
            AssertSame(truth, end);
        }

        [Test]
        public void TurningOnTheSpot_IsExact()
        {
            var start = new RobotPose(Vector2.zero, 170f);
            var end = Follow(start, i => new RobotPose(Vector2.zero, Mathf.DeltaAngle(0f, 170f + 6.4f * i)), 300, out var truth);
            AssertSame(truth, end);
        }

        [Test]
        public void ASidewaysPush_IsTrackedToo()
        {
            // Sliding along a wall: the body faces +y but is pushed toward +x. The wheels alone would miss all of it.
            var start = new RobotPose(Vector2.zero, 0f);
            var end = Follow(start, i => new RobotPose(new Vector2(0.004f * i, 0.002f * i), 0f), 250, out var truth);

            AssertSame(truth, end);
            Assert.Greater(truth.position.x, 0.9f, "the push really moved it a metre sideways");
        }

        [Test]
        public void ALongMixedPath_StaysExact()
        {
            // An hour at 50 steps a second: curving, reversing, pushed sideways, through the ±180° wrap.
            var start = new RobotPose(new Vector2(-3f, 4f), -90f);
            var end = Follow(start, MixedPath, 180000, out var truth);

            AssertSame(truth, end);
        }

        [Test]
        public void TwoHoursOfDriving_StaysUnderATenthOfAMillimetre()
        {
            // Manor's two-hour run drifted 1 cm with the pose summed in floats; summed in double it must not.
            // Heading stored unwrapped, as Rigidbody2D.rotation can be (it is not kept within ±180°).
            var start = new RobotPose(new Vector2(-3f, 4f), -90f);
            var end = Follow(start, i =>
            {
                var pose = MixedPath(i);
                return new RobotPose(pose.position, pose.heading + 360f * (i / 20000));
            }, 365000, out var truth);

            AssertSame(truth, end);
        }

        [Test]
        public void WrapDegrees_KeepsAnglesInRange()
        {
            Assert.AreEqual(180.0, OdometrySensor.WrapDegrees(180.0), 1e-12);
            Assert.AreEqual(180.0, OdometrySensor.WrapDegrees(-180.0), 1e-12);
            Assert.AreEqual(-170.0, OdometrySensor.WrapDegrees(190.0), 1e-12);
            Assert.AreEqual(10.0, OdometrySensor.WrapDegrees(730.0), 1e-12);
            Assert.AreEqual(-10.0, OdometrySensor.WrapDegrees(-730.0), 1e-12);
        }

        /// <summary>A long path with curves, reversing, sideways motion and heading crossing ±180° many times.</summary>
        static RobotPose MixedPath(int i)
        {
            float t = i * 0.02f;
            var position = new Vector2(-3f + 2f * Mathf.Sin(t * 0.05f) + 0.3f * Mathf.Sin(t * 1.7f),
                                       4f + 1.5f * Mathf.Cos(t * 0.031f) + 0.2f * Mathf.Cos(t * 2.3f));
            float heading = Mathf.DeltaAngle(0f, -90f + 40f * t + 25f * Mathf.Sin(t * 0.9f));
            return new RobotPose(position, heading);
        }
    }
}
