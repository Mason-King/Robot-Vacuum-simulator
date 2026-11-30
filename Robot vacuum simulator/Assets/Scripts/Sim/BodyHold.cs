using UnityEngine;

namespace RobotVacuum.Sim
{
    /// <summary>
    /// Takes a <see cref="Rigidbody2D"/> out of the physics world (still, nothing can push it) and later puts it back
    /// at exactly the pose its physics left it in.
    ///
    /// Why the pose is saved: an interpolated body's Transform holds a blend of its last two physics poses, set by
    /// where the frame fell between steps (real time). When <see cref="Rigidbody2D.simulated"/> is turned back on, the
    /// body is rebuilt from that Transform, so without this a resumed run started from a pose that depended on frame
    /// timing, and two resumes of the same run went different ways. A plain pause doesn't do this (the body stays in
    /// the world), which is why only Resume after a stop broke reproducibility. The cats are held the same way:
    /// a stop lands part-way through a frame's batch of physics steps, and the rest of that batch still runs, so a
    /// cat left going would take a frame-timing-dependent number of extra steps (and drift on its velocity).
    /// </summary>
    public struct BodyHold
    {
        Rigidbody2D body;
        Vector2 position;
        float rotation;
        Vector2 velocity;
        float angularVelocity;

        /// <summary>True between <see cref="Take"/> and <see cref="Release"/>.</summary>
        public bool Holding => body != null;

        /// <summary>The pose saved by <see cref="Take"/> (tests).</summary>
        public Vector2 Position => position;
        public float Rotation => rotation;

        /// <summary>Saves the body's physics pose and velocity, stops it and takes it out of the physics world.</summary>
        public static BodyHold Take(Rigidbody2D body)
        {
            var hold = new BodyHold();
            if (body == null) return hold;

            hold.body = body;
            hold.position = body.position; // the physics pose, not the Transform's interpolated one
            hold.rotation = body.rotation;
            hold.velocity = body.linearVelocity;
            hold.angularVelocity = body.angularVelocity;
            body.linearVelocity = Vector2.zero;
            body.angularVelocity = 0f;
            body.simulated = false; // nothing else can push it while it's on display
            return hold;
        }

        /// <summary>
        /// Puts the body back in the physics world at the saved pose and velocity, so it carries on as if it had never
        /// been held. Nothing if not holding.
        /// </summary>
        public void Release()
        {
            if (body == null) return;

            body.simulated = true;            // rebuilt from the Transform (frame-timing dependent) ...
            Physics2D.SyncTransforms();       // ... and any pending Transform change flushed now, so it can't win later
            body.position = position;         // ... then set back to the exact physics pose
            body.rotation = rotation;
            body.linearVelocity = velocity;
            body.angularVelocity = angularVelocity;
            body = null;
        }
    }
}
