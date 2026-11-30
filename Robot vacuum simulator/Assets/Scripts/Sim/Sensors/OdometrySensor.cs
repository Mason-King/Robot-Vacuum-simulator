using UnityEngine;

namespace RobotVacuum.Sim.Sensors
{
    /// <summary>
    /// Wheel odometry: how far the robot drove along its own axis, and how far it turned, since the last physics
    /// step (<see cref="Measure"/>, SLAM). In Normal mode the robot's sensors are perfect and it also has an optical
    /// floor tracker, which measures sideways motion too (<see cref="MeasureExact"/>); the robot works out its pose
    /// from these readings alone.
    ///
    /// What the wheels can and can't feel:
    ///   * driving forward or back along the body's axis: measured;
    ///   * turning: measured;
    ///   * being pushed sideways (by the cat, or sliding along a wall): NOT measured -- wheels don't turn for it.
    ///
    /// Noise (SLAM only, × the noise scale), sizes in <see cref="SensorNoiseProfile"/>: a random walk on distance
    /// (worse on carpet: × 1 / floor ease, i.e. slip) and on heading. Draws come from the run's own Odometry stream,
    /// so switching another sensor on or off doesn't change the odometry's errors.
    /// </summary>
    public sealed class OdometrySensor
    {
        Vector2 lastPosition;
        float lastHeading;
        double exactX, exactY, exactHeading; // the same last pose, in double, for MeasureExact
        bool hasSample;

        /// <summary>Starts measuring from this (true) pose; call when the run starts.</summary>
        public void Reset(Vector2 truePosition, float trueHeading)
        {
            lastPosition = truePosition;
            lastHeading = trueHeading;
            exactX = truePosition.x;
            exactY = truePosition.y;
            exactHeading = trueHeading;
            hasSample = true;
        }

        /// <summary>
        /// Normal mode: the exact motion since the last call, as wheel odometry plus an optical floor tracker measure
        /// it. <paramref name="forwardMeters"/> is along the body's axis and <paramref name="sidewaysMeters"/> across it
        /// (positive = to the robot's left), both taken halfway through the turn; <paramref name="turnDegrees"/> is
        /// counter-clockwise positive. No noise and no random draws.
        ///
        /// Worked out in double precision: the difference of two nearby floats is exact, and splitting it into
        /// forward/sideways and back loses only about 1e-16, so a pose summed from these readings (in double) stays
        /// within about a micrometre of the truth over any run length.
        /// </summary>
        public void MeasureExact(Vector2 truePosition, float trueHeading,
            out double forwardMeters, out double sidewaysMeters, out double turnDegrees)
        {
            if (!hasSample) Reset(truePosition, trueHeading);

            double dx = (double)truePosition.x - exactX;
            double dy = (double)truePosition.y - exactY;
            turnDegrees = WrapDegrees((double)trueHeading - exactHeading);

            double radians = (exactHeading + turnDegrees * 0.5) * (System.Math.PI / 180.0);
            double ax = -System.Math.Sin(radians), ay = System.Math.Cos(radians); // forward axis (0° = +y)
            forwardMeters = dx * ax + dy * ay;
            sidewaysMeters = -dx * ay + dy * ax;                                  // left = (-ay, ax)

            exactX = truePosition.x;
            exactY = truePosition.y;
            exactHeading = trueHeading;
            lastPosition = truePosition;
            lastHeading = trueHeading;
        }

        /// <summary>An angle in degrees, wrapped to (-180, 180].</summary>
        public static double WrapDegrees(double degrees)
        {
            degrees %= 360.0;
            if (degrees > 180.0) degrees -= 360.0;
            else if (degrees <= -180.0) degrees += 360.0;
            return degrees;
        }

        /// <summary>
        /// SLAM: the motion since the last call, as the wheels feel it. <paramref name="forwardMeters"/> is along the body's axis (negative =
        /// reversing); <paramref name="turnDegrees"/> is counter-clockwise positive.
        /// </summary>
        /// <param name="floorEase">The ease of the floor really under the robot (its speed multiplier), for slip.</param>
        public void Measure(Vector2 truePosition, float trueHeading, float floorEase, bool slam, float noiseScale,
            RandomProvider random, out float forwardMeters, out float turnDegrees) =>
            Measure(truePosition, trueHeading, floorEase, slam, noiseScale, SensorNoise.Default, random, out forwardMeters, out turnDegrees);

        /// <param name="noise">The run's error sizes at noise scale 1 (only the odometry ones are read).</param>
        public void Measure(Vector2 truePosition, float trueHeading, float floorEase, bool slam, float noiseScale,
            in SensorNoise noise, RandomProvider random, out float forwardMeters, out float turnDegrees)
        {
            if (!hasSample) Reset(truePosition, trueHeading);

            Vector2 moved = truePosition - lastPosition;
            turnDegrees = Mathf.DeltaAngle(lastHeading, trueHeading);

            // Only motion along the body's axis turns the wheels; the axis is taken halfway through the turn.
            forwardMeters = Vector2.Dot(moved, SensorContext.HeadingToDirection(lastHeading + turnDegrees * 0.5f));

            lastPosition = truePosition;
            lastHeading = trueHeading;

            if (!slam || random == null) return;

            float slip = Mathf.Min(SensorNoiseProfile.OdometryMaxSlipFactor, 1f / Mathf.Max(0.0001f, floorEase));

            float distanceSigma = noise.odometryDistanceSigmaFraction * noiseScale * slip *
                                  Mathf.Sqrt(Mathf.Abs(forwardMeters) * SensorNoiseProfile.OdometryDistanceReferenceMeters);
            float headingSigma = noise.odometryHeadingSigmaFraction * noiseScale *
                                 Mathf.Sqrt(Mathf.Abs(turnDegrees) * SensorNoiseProfile.OdometryHeadingReferenceDegrees);

            // Always two draws each, even when a sigma is 0, so the stream stays in step however the robot moved.
            forwardMeters += (float)random.NextGaussian(RandomProvider.Subsystem.Odometry, 0.0, distanceSigma);
            turnDegrees += (float)random.NextGaussian(RandomProvider.Subsystem.Odometry, 0.0, headingSigma);
        }
    }
}
