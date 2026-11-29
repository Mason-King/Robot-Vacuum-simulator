using System.Collections;
using NUnit.Framework;
using RobotVacuum.Sim;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace RobotVacuum.Tests
{
    /// <summary>
    /// A run held at a stop and then resumed must carry on from the exact pose its physics left it in, whatever the
    /// interpolated Transform showed while it was held (that depends on frame timing, so resumed runs diverged).
    /// </summary>
    public class BodyHoldTests
    {
        static readonly Vector2 PhysicsPose = new Vector2(1.234567f, -2.345678f);
        const float PhysicsRotation = -92.12345f;

        // Where an interpolated Transform could sit: a little behind the physics pose.
        static readonly Vector3 BlendedPosition = new Vector3(1.2301f, -2.3412f, 0f);
        static readonly Quaternion BlendedRotation = Quaternion.Euler(0f, 0f, -91.5f);

        GameObject robot;

        [TearDown]
        public void TearDown()
        {
            if (robot != null) Object.Destroy(robot);
        }

        IEnumerator MakeBody()
        {
            robot = new GameObject("BodyHold test robot");
            var body = robot.AddComponent<Rigidbody2D>();
            body.gravityScale = 0f;
            body.interpolation = RigidbodyInterpolation2D.Interpolate;
            robot.AddComponent<CircleCollider2D>().radius = 0.17f;
            body.position = PhysicsPose;
            body.rotation = PhysicsRotation;
            yield return new WaitForFixedUpdate();
            Assert.AreEqual(PhysicsPose, body.position, "setup: the body should be at its pose");
        }

        /// <summary>
        /// The cause: with no hold, re-enabling the body takes the Transform's pose. If this ever fails (Unity keeps the
        /// physics pose itself), BodyHold is no longer needed, but it does no harm.
        /// </summary>
        [UnityTest]
        public IEnumerator ReenablingWithoutAHold_TakesTheTransformsPose()
        {
            yield return MakeBody();
            var body = robot.GetComponent<Rigidbody2D>();

            body.simulated = false;
            robot.transform.SetPositionAndRotation(BlendedPosition, BlendedRotation);
            yield return null;
            body.simulated = true;

            Assert.AreNotEqual(PhysicsPose, body.position,
                "Unity kept the physics pose by itself: the frame-timing cause is not this (BodyHold is then harmless)");
        }

        [UnityTest]
        public IEnumerator Release_PutsTheBodyBackAtItsExactPhysicsPose()
        {
            yield return MakeBody();
            var body = robot.GetComponent<Rigidbody2D>();

            var hold = BodyHold.Take(body);
            Assert.IsTrue(hold.Holding);
            Assert.IsFalse(body.simulated, "held: out of the physics world");
            Assert.AreEqual(PhysicsPose, hold.Position);
            Assert.AreEqual(PhysicsRotation, hold.Rotation);

            // While held, the Transform shows some other (interpolated) pose, and frames go by.
            robot.transform.SetPositionAndRotation(BlendedPosition, BlendedRotation);
            yield return null;
            yield return null;

            hold.Release();
            Assert.IsFalse(hold.Holding);
            Assert.IsTrue(body.simulated);
            Assert.AreEqual(PhysicsPose, body.position, "released at once: the saved position, exactly");
            Assert.AreEqual(PhysicsRotation, body.rotation, "released at once: the saved rotation, exactly");

            // And it stays there through the next physics steps (still, no gravity), not pulled back to the Transform.
            yield return new WaitForFixedUpdate();
            yield return new WaitForFixedUpdate();
            Assert.AreEqual(PhysicsPose, body.position, "after physics steps: still the saved position");
            Assert.AreEqual(PhysicsRotation, body.rotation, "after physics steps: still the saved rotation");
            Assert.AreEqual(Vector2.zero, body.linearVelocity);
            Assert.AreEqual(0f, body.angularVelocity);
        }

        [Test]
        public void ReleaseWithoutTake_DoesNothing()
        {
            var hold = default(BodyHold);
            Assert.IsFalse(hold.Holding);
            Assert.DoesNotThrow(() => hold.Release());
        }
    }
}
