using UnityEngine;

namespace RobotVacuum.Sim.Sensors
{
    /// <summary>
    /// The lidar: a ring of rays in one horizontal plane that report the distance to the nearest geometry
    /// (walls, furniture, the cat). It does not see floor type, and as a horizontal scanner it cannot see
    /// drops (that is the cliff sensor's job).
    ///
    /// Scans at a fixed rate (the run's scan rate, <see cref="DefaultScanRateHz"/> by default), not every physics step: a full 360-ray scan is the
    /// controller's main CPU cost once the readings are turned into beliefs.
    ///
    /// Noise (SLAM on only), sizes from the run's <see cref="SensorNoise"/> (defaults in <see cref="SensorNoiseProfile"/>),
    /// all × the noise scale:
    ///   * the physical beam wanders off its nominal direction (bearing jitter), but the reading keeps the
    ///     NOMINAL bearing: the robot believes it pointed where it meant to, which is what makes the sideways
    ///     error grow with distance;
    ///   * the measured range gets an error with a fixed part plus a part proportional to the distance;
    ///   * a hit can be missed outright, more often the farther away it is (by absolute distance).
    /// </summary>
    public sealed class LidarSensor : IRobotSensor
    {
        /// <summary>The default scans per simulated second (the run's Lidar scan rate setting). Set in ControllerConstants.</summary>
        public const float DefaultScanRateHz = Control.ControllerConstants.LidarScanRateHz;

        /// <summary>The scan rate the run setting is held to, Hz: at most one scan per physics step (50 Hz).</summary>
        public const float MinScanRateHz = 1f;
        public const float MaxScanRateHz = 50f;

        /// <summary>
        /// The tested range, Hz: outside it an information note shows (nothing is blocked). Scan-rate survey
        /// (2026-11-29, Basic Apartment, one seed, 1–50 Hz, SLAM and Normal): SLAM drift stayed 8–15 cm worst at every
        /// rate with no trend, coverage held (SLAM 79–83%, Normal 85–87%), and the cost grew with the rate (46× real
        /// time at 10 Hz, 15× at 50 Hz, 91× at 1 Hz). Between scans odometry carries the pose; the scans correct it.
        /// Large floor (Manor, Crawl, quality 2, full run): 1 Hz matched 10 Hz for the first 6,000 s, then ran about
        /// 1.7× worse (worst 0.89 m against 0.52 m) but stayed bounded; 4,772 loop links against 29,162; 63× real time
        /// against 22×.
        /// </summary>
        public const float RecommendedMinScanRateHz = 5f;
        public const float RecommendedMaxScanRateHz = 20f;

        /// <summary>The shortest range the lidar can be set to, metres.</summary>
        public const float MinRangeMeters = 0.2f;

        public const float DefaultRangeMeters = 8f;

        readonly float range;
        readonly float[] bearings;
        readonly int rayCount;
        readonly float scanRate;
        readonly float scanInterval;
        readonly SensorNoise noise;
        readonly RaycastHit2D[] hits = new RaycastHit2D[8];
        float nextScanTime;

        /// <param name="enabled">The lidar on/off setting.</param>
        /// <param name="rangeMeters">Maximum range; 0 or less = the default (8 m); never below <see cref="MinRangeMeters"/>.</param>
        /// <param name="halfAngleDegrees">View half-angle, 0–180 (180 = full circle, 0 = no rays).</param>
        /// <param name="requestedRayCount">Ray count; used exactly after clamping to 8–360.</param>
        /// <param name="cellSizeMeters">The grid cell size, only for the overlap warning.</param>
        public LidarSensor(bool enabled, float rangeMeters, float halfAngleDegrees, int requestedRayCount, float cellSizeMeters)
            : this(enabled, rangeMeters, halfAngleDegrees, requestedRayCount, cellSizeMeters, DefaultScanRateHz, SensorNoise.Default)
        {
        }

        /// <param name="scanRateHz">Scans per simulated second, held to <see cref="MinScanRateHz"/>–<see cref="MaxScanRateHz"/>
        /// (not a number = the default).</param>
        /// <param name="noise">The run's error sizes at noise scale 1 (SLAM only).</param>
        public LidarSensor(bool enabled, float rangeMeters, float halfAngleDegrees, int requestedRayCount, float cellSizeMeters,
            float scanRateHz, SensorNoise noise)
        {
            scanRate = ClampScanRate(scanRateHz);
            scanInterval = 1f / scanRate;
            this.noise = noise;
            range = rangeMeters > 0f ? Mathf.Max(MinRangeMeters, rangeMeters) : DefaultRangeMeters;

            float[] layout = null;
            rayCount = LidarRayLayout.Compute(requestedRayCount, halfAngleDegrees, ref layout);
            bearings = layout ?? new float[0];

            // Half-angle 0 means whisker-only: the lidar is effectively off, without errors downstream.
            Enabled = enabled && rayCount > 0;

            if (Enabled)
            {
                string warning = LidarRayLayout.OverlapWarning(requestedRayCount, halfAngleDegrees, cellSizeMeters, range);
                if (warning != null) Debug.LogWarning(warning);
            }
        }

        /// <summary>The scan rate a run uses for <paramref name="hz"/>: held to <see cref="MinScanRateHz"/>–<see cref="MaxScanRateHz"/>.</summary>
        public static float ClampScanRate(float hz) =>
            float.IsNaN(hz) ? DefaultScanRateHz : Mathf.Clamp(hz, MinScanRateHz, MaxScanRateHz);

        /// <summary>Scans per simulated second.</summary>
        public float ScanRateHz => scanRate;

        public bool Enabled { get; }
        public float Range => range;
        public int RayCount => Enabled ? rayCount : 0;

        public void Sense(in SensorContext context, SensorFrame frame)
        {
            if (!Enabled || context.simTime < nextScanTime) return;

            // Schedule from the previous scan time, not "now", so the rate holds steady regardless of step size.
            float interval = scanInterval;
            nextScanTime = nextScanTime <= 0f ? context.simTime + interval : nextScanTime + interval;
            if (nextScanTime <= context.simTime) nextScanTime = context.simTime + interval; // never fall behind into a burst

            frame.hasLidarScan = true;
            frame.lidarRange = range;
            Scans++;
            selfCollider = null; // learned again each scan (see CastRay)
            System.Array.Clear(others, 0, otherCount);
            otherCount = 0;

            var filter = ContactFilter2D.noFilter;
            filter.useTriggers = false;

            for (int i = 0; i < rayCount; i++)
            {
                float nominal = bearings[i];

                // Where the beam physically goes. Only SLAM perturbs it.
                float beamBearing = context.slam ? nominal + context.Noise(noise.lidarBearingSigmaDegrees) : nominal;

                float trueRange = CastRay(context, beamBearing, filter);
                bool hit = trueRange < range;
                float measured = trueRange;

                if (context.slam && hit)
                {
                    float missChance = noise.lidarMissChanceAtOneMeter +
                                       noise.lidarMissChancePerMeter * Mathf.Max(0f, trueRange - 1f);
                    missChance = Mathf.Min(SensorNoiseProfile.LidarMissChanceCap, missChance * context.noiseScale);

                    if (context.Chance(missChance))
                    {
                        hit = false;
                        measured = range;
                    }
                    else
                    {
                        float sigma = noise.lidarRangeSigmaMeters + noise.lidarRangeSigmaFraction * trueRange;
                        measured = Mathf.Clamp(trueRange + context.Noise(sigma), 0f, range);
                    }
                }

                frame.lidarRays.Add(new LidarRay { bearing = nominal, range = measured, hit = hit });
            }
        }

        /// <summary>Distance from the robot's centre to the nearest non-self, non-trigger collider along the bearing; <see cref="range"/> if none.</summary>
        float CastRay(in SensorContext context, float bearing, ContactFilter2D filter)
        {
            Vector2 direction = context.WorldDirection(bearing);
            bool timed = LagLog.Enabled;
            long started = timed ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            int count = Physics2D.Raycast(context.truePosition, direction, filter, hits, range);
            if (timed) RaycastMs += (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            Rays++;
            HitsReturned += count;

            // The nearest hit that isn't the robot. A hit no nearer than the best so far is skipped before asking
            // Unity about its collider (each of those questions is a call into the engine), so the answer is the same
            // as checking every hit, and since Unity returns hits nearest first, everything after the first wall is
            // skipped. The ray starts inside the robot's own collider, so nearly every ray's first hit is the robot:
            // once a scan has seen which collider that is, it is recognised without asking for its rigidbody again.
            float nearest = range;
            for (int i = 0; i < count; i++)
            {
                var hit = hits[i];
                if (hit.distance >= nearest) continue;
                var collider = hit.collider;
                if (collider == null) continue;
                if (selfCollider is object && ReferenceEquals(collider, selfCollider)) continue;
                if (!IsOther(collider))
                {
                    if (context.self != null && collider.attachedRigidbody == context.self)
                    {
                        selfCollider = collider;
                        continue;
                    }
                    if (otherCount < others.Length) others[otherCount++] = collider;
                }
                nearest = hit.distance;
            }
            return nearest;
        }

        Collider2D selfCollider; // the robot's collider, as this scan has met it

        // Colliders this scan has already found not to be the robot (walls, furniture, a cat): the same few are hit
        // by most of the 360 rays, so each is checked once a scan instead of once a ray. Cleared every scan.
        readonly Collider2D[] others = new Collider2D[32];
        int otherCount;

        bool IsOther(Collider2D collider)
        {
            for (int i = 0; i < otherCount; i++)
                if (ReferenceEquals(others[i], collider)) return true;
            return false;
        }

        /// <summary>Diagnostics (the lag log): scans, rays cast, hits Unity returned, and real ms inside Physics2D.Raycast.</summary>
        public int Scans { get; private set; }
        public long Rays { get; private set; }
        public long HitsReturned { get; private set; }
        public double RaycastMs { get; private set; }
    }
}
