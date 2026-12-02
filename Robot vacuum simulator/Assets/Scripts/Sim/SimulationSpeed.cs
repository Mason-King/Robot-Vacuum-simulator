using UnityEngine;

namespace RobotVacuum.Sim
{
    /// <summary>
    /// Simulation speed. <see cref="Apply"/> sets the requested multiplier. A frame budget then keeps the app usable
    /// when the simulation can't keep up: each frame runs only as many physics steps as fit in about
    /// <see cref="FrameBudgetSeconds"/> of real time, so a slow simulation runs slower than requested instead of
    /// freezing the UI. The physics step itself never changes, so a run's results are the same at any speed.
    /// Headless runs use <see cref="ApplyUnpaced"/> instead, which is not tied to the wall clock at all.
    /// </summary>
    public static class SimulationSpeed
    {
        public const float MaxPlaybackSpeed = 100f;

        /// <summary>Real time a frame may spend on physics steps (all FixedUpdates and the physics after them); the governor sizes each frame's step count to fit it.</summary>
        public const float FrameBudgetSeconds = 0.05f;

        /// <summary>The speed last requested through <see cref="Apply"/>.</summary>
        public static float Requested { get; private set; } = 1f;

        /// <summary>Simulated seconds per real second, measured (smoothed). Below <see cref="Requested"/> when the simulation can't keep up.</summary>
        public static float Actual => SpeedGovernor.Actual;

        /// <summary>The most simulated time one frame may catch up, as <see cref="Apply"/> set it; the budget works below this.</summary>
        internal static float Ceiling { get; private set; } = 0.333f;

        public static float ClampPlaybackSpeed(float multiplier) =>
            Mathf.Clamp(multiplier, 0.01f, MaxPlaybackSpeed);

        public static void Apply(float multiplier, float baseMaximumDeltaTime)
        {
            float speed = ClampPlaybackSpeed(multiplier);
            StopUnpaced();
            Requested = speed;
            Ceiling = Mathf.Max(Time.fixedDeltaTime, baseMaximumDeltaTime * Mathf.Max(1f, speed));
            SpeedGovernor.Ensure();

            // Above 1× with the governor running (play mode), start from its current allowance rather than the full
            // ceiling, and from the time scale it can sustain (see SpeedGovernor): a speed change must not let the next
            // frame catch up thousands of steps. Without it (edit mode, tests) the time scale is the speed and the cap
            // the ceiling, as before.
            bool governed = speed > 1f && SpeedGovernor.Running;
            float scale = governed ? SpeedGovernor.SustainableScale(speed) : speed;
            Time.timeScale = scale;

            // Time.maximumDeltaTime is REAL time (Unity multiplies it by the time scale), so simulated time is divided by
            // the time scale.
            float simulated = governed ? Mathf.Min(Ceiling, SpeedGovernor.AllowedSeconds) : Ceiling;
            Time.maximumDeltaTime = simulated / Mathf.Max(1f, scale);
            if (governed) SpeedGovernor.NoteScale(Time.timeScale, Time.maximumDeltaTime); // read back: what Unity holds
        }

        /// <summary>True while a run plays unpaced (see <see cref="ApplyUnpaced"/>).</summary>
        public static bool Unpaced { get; private set; }

        /// <summary>
        /// Headless speed: as fast as the machine can step, not tied to the wall clock. Unity caps the time scale at
        /// 100, so instead each frame is told it lasted a fixed amount of simulated time (Time.captureDeltaTime) and
        /// the next frame starts as soon as the last one ends. The governor sizes that amount to the frame budget, the
        /// same way it sizes the cap at the other speeds. The physics step and the order of every FixedUpdate stay the
        /// same, only how many steps share a frame changes, so a run's results are the same as at any other speed.
        /// Without the governor (edit mode) there are no frames to size, so this is <see cref="Apply"/> at
        /// <see cref="MaxPlaybackSpeed"/>. <see cref="Apply"/> and <see cref="StopUnpaced"/> end it.
        /// </summary>
        public static void ApplyUnpaced(float baseMaximumDeltaTime)
        {
            SpeedGovernor.Ensure();
            if (!SpeedGovernor.Running)
            {
                Apply(MaxPlaybackSpeed, baseMaximumDeltaTime);
                return;
            }

            Requested = MaxPlaybackSpeed;
            Ceiling = Mathf.Max(Time.fixedDeltaTime, baseMaximumDeltaTime * MaxPlaybackSpeed);
            if (!Unpaced)
            {
                realFrame = Time.frameCount;
                realStamp = Time.realtimeSinceStartupAsDouble;
                realDelta = Time.unscaledDeltaTime;
            }
            Unpaced = true;
            Time.timeScale = 1f;
            SpeedGovernor.ApplyUnpacedFrame();
        }

        /// <summary>Ends <see cref="ApplyUnpaced"/>: frames follow the wall clock again. The caller restores the time scale and cap.</summary>
        public static void StopUnpaced()
        {
            if (!Unpaced) return;
            Unpaced = false;
            Time.captureDeltaTime = 0f;
        }

        static int realFrame = -1;
        static double realStamp, realDelta;

        /// <summary>
        /// Real seconds between frames. Time.unscaledDeltaTime normally; while <see cref="Unpaced"/>, Unity reports the
        /// captured (simulated) frame length there, so this reads the real clock instead, once per frame.
        /// </summary>
        public static float RealDeltaTime
        {
            get
            {
                if (!Unpaced) return Time.unscaledDeltaTime;
                int frame = Time.frameCount;
                if (frame != realFrame)
                {
                    double now = Time.realtimeSinceStartupAsDouble;
                    realDelta = now - realStamp;
                    realStamp = now;
                    realFrame = frame;
                }
                return (float)realDelta;
            }
        }
    }
}
