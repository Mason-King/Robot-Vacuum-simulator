using System;
using UnityEngine;

namespace RobotVacuum.Sim
{
    /// <summary>
    /// Everything a caller can choose about one run, before it starts. Any value left unset uses its
    /// default: for numbers, zero or less means "unset", since none of these can meaningfully be zero.
    /// The seed is the exception (zero is a valid seed), so it has its own <see cref="randomSeed"/> switch.
    ///
    /// The same type is used by every caller -- the PlayScene test driver, the Setup screen, and the
    /// headless job -- so a run is described the same way no matter what started it. It holds no UI and
    /// no references to scene objects, only plain values, so it serializes straight into config.json.
    /// </summary>
    [Serializable]
    public class RunSettings
    {
        [Header("Run")]
        [Tooltip("The movement algorithm: a built-in, or one from the Algorithms folder (Rescan picks up new files). Saved in config.json by id: a built-in's id (RandomBounce, BoustrophedonSweep, ...) or a plugin's namespace + class. Empty = Random.")]
        [AlgorithmId]
        public string algorithmId = "";

        [Tooltip("On: a fresh random seed every run. Off: use Seed below. Either way, the seed actually used is saved in the run's config.json, so the run can be repeated.")]
        public bool randomSeed = true;

        [Tooltip("Used when Random Seed is off. The same level, settings and seed give the same run.")]
        public int seed;

        [Tooltip("target_max_clean: the cleanliness each cell is aiming for. Fixed for the whole run. 0 = default (HeatmapDefaults.TargetMaxClean).")]
        public float targetMaxClean;

        [Tooltip("Top of the OverCoverage heatmap range, as a multiple of target cleanliness (Cleanliness stops at the target). Minimum 1.0; default 2.0.")]
        public float overCoverageTargetScalar = HeatmapDefaults.OverCoverageTargetScalar;

        [Tooltip("Which heatmap view the run starts in. It can still be switched during the run.")]
        public HeatmapMode heatmapMode = HeatmapMode.FloorCleanliness;

        [Header("Vacuum")]
        [Tooltip("Forward speed in m/s. 0 = the robot's own default.")]
        public float driveSpeed;

        [Tooltip("Reverse speed in m/s. 0 = the robot's own default.")]
        public float reverseSpeed;

        [Tooltip("Turn speed in degrees per second. 0 = the robot's own default.")]
        public float turnSpeed;

        [Tooltip("Battery capacity in work units. 0 = the battery's own default.")]
        public float batteryCapacity;

        [Tooltip("The body's outline (3.3): Round (the original disc, the default), D-shaped or Rectangular. Fixed for the run.")]
        public VacuumShapeKind shape = VacuumShapeKind.Round;

        [Header("Sensing")]
        [Tooltip("SLAM on: the robot starts with no map, its sensors and odometry are noisy, and it must build its map and track its own position. SLAM off (Normal): the map is preloaded and readings are exact.")]
        public bool slam;

        [Tooltip("How noisy the sensors are in a SLAM run: 0 = perfect, 1 = a realistic budget robot, higher = worse (max 10). Used ONLY when SLAM is on; a Normal run never reads it. Unlike most settings here, 0 is a real value, not 'default'.")]
        public float noiseScale = 1f;

        [Tooltip("Lidar on/off. Off = the robot senses by whisker only.")]
        public bool lidarEnabled = true;

        [Tooltip("Lidar maximum range in metres. 0 = default (8 m). Never below 0.2 m.")]
        public float lidarRangeMeters;

        [Tooltip("Lidar view half-angle in degrees, measured from straight ahead and spread equally to both sides: 180 = full circle, 0 = no rays (whisker only). Clamped to 0–180. Unlike most settings here, 0 is a real value.")]
        public float lidarHalfAngleDegrees = 180f;

        [Tooltip("Number of lidar rays, 8–360, used exactly as set. One ray always points straight ahead. Lower it if 360 is too slow; a warning appears if the rays are packed closer than the grid can use.")]
        public int lidarRayCount = 360;

        [Tooltip("The vacuum resistance (floor) sensor on/off: it reads how hard the floor under the robot is to clean. Off in a SLAM run = the robot assumes every floor cleans normally.")]
        public bool floorSensorEnabled = true;

        [Tooltip("Lidar scans per simulated second, held to 1–50 Hz (at most one per physics step). Tested 5–20 Hz; below 5 Hz SLAM drifts more on large floors.")]
        public float lidarScanRateHz = Control.ControllerConstants.LidarScanRateHz;

        [Header("Sensor noise (SLAM only; each × the noise scale)")]
        [Tooltip("Lidar range error that doesn't depend on distance: standard deviation, metres, at noise scale 1.")]
        public float lidarRangeErrorMeters = Sensors.SensorNoiseProfile.LidarRangeSigmaMeters;

        [Tooltip("Lidar range error proportional to distance: standard deviation as a fraction of the range (0.01 = 1%), at noise scale 1.")]
        public float lidarRangeErrorFraction = Sensors.SensorNoiseProfile.LidarRangeSigmaFraction;

        [Tooltip("Lidar beam direction error: standard deviation, degrees, at noise scale 1.")]
        public float lidarBearingErrorDegrees = Sensors.SensorNoiseProfile.LidarBearingSigmaDegrees;

        [Tooltip("Chance a lidar ray misses a hit at 1 m or closer (0.01 = 1%), at noise scale 1.")]
        public float lidarMissChanceAtOneMeter = Sensors.SensorNoiseProfile.LidarMissChanceAtOneMeter;

        [Tooltip("Extra lidar miss chance per metre beyond 1 m, at noise scale 1.")]
        public float lidarMissChancePerMeter = Sensors.SensorNoiseProfile.LidarMissChancePerMeter;

        [Tooltip("Odometry distance error: standard deviation as a fraction of the distance, over 1 m, at noise scale 1.")]
        public float odometryDistanceErrorFraction = Sensors.SensorNoiseProfile.OdometryDistanceSigmaFraction;

        [Tooltip("Odometry heading error: standard deviation as a fraction of the angle, over one full turn, at noise scale 1.")]
        public float odometryHeadingErrorFraction = Sensors.SensorNoiseProfile.OdometryHeadingSigmaFraction;

        [Header("Navigation")]
        [Tooltip("Head home when the charge is down to this many times the trip home's cost (plus a fixed extra). 1–3.")]
        public float homeReserveFactor = Control.ControllerConstants.HomeReserveFactor;

        [Tooltip("A waypoint counts as blocked after this long without progress, sim seconds. 0.5–30.")]
        public float blockedTimeoutSeconds = Control.ControllerConstants.BlockedTimeoutSeconds;

        [Tooltip("One blockage episode holds the robot still for at most this long in all before giving up, sim seconds. 0–1800.")]
        public float blockageMaxHoldSeconds = Control.ControllerConstants.BoxedInMaxHoldSeconds;

        [Tooltip("Planned paths keep the body this far beyond its own size from anything believed impassable, metres. 0–0.15.")]
        public float clearanceMarginMeters = Control.ControllerConstants.ClearanceMarginMeters;

        [Header("Debug")]
        [Tooltip("Draws what the robot believes (its Internal Model, believed position and current waypoint) over the floor. Graphics runs only. Can also be switched during a run on the 'Belief Overlay (debug)' object.")]
        public bool showBeliefOverlay;

        [Tooltip("Writes the cleaning algorithm's decisions to the Console (what it chose, which room, where, how far), warns when a planned path crosses a wall SLAM has only shaded in, and reports what is left below the target when the algorithm finishes.")]
        public bool logAlgorithmDecisions = true;

        [Header("Advanced")]
        [Tooltip("SLAM only: how many lidar returns each scan match uses. Performance = every 3rd, least CPU; Balanced = every 2nd, the default; Reliable = every return, most CPU.")]
        public Control.PoseCorrectionQuality slamCorrectionQuality = Control.PoseCorrectionQuality.Balanced;

        [Tooltip("SLAM only: loop closure. When the robot comes back somewhere it has been, it recognises the place and corrects the drift built up since, across its whole path and map. On by default; switch off to see pose correction alone.")]
        public bool slamLoopClosure = true;

        [Tooltip("SLAM only: loop closure searches finished submaps whose scans were taken within this distance, metres. 0.5–10.")]
        public float loopClosureSearchMeters = Control.GlobalSlamConstants.MaxSearchDistanceMeters;

        [Tooltip("SLAM only: a loop closure match is accepted only at this score or better. 0.3–0.95.")]
        public float loopClosureMinScore = Control.GlobalSlamConstants.MinScore;

        [Tooltip("Grid cell edge length in metres, shared by both models. 0 = default (SimDefaults.CellSizeMeters, 2 inches).")]
        public float cellSizeMeters;

        [Tooltip("Cleanliness gained per second of dwell on a floor with a cleaning effort of 1. 0 = default (HeatmapDefaults.BaseVacuumPower).")]
        public float vacuumPower;

        [Tooltip("The run's time limit in simulated seconds: reaching it stops the run (TimeLimit). 0 = no limit of its own; the program's 24 h safety cap (SimDefaults.MaxSimulatedSeconds, TimeCap) still applies. Never above that cap.")]
        public float maxSimulatedSeconds;

        /// <summary>The highest noise scale allowed.</summary>
        public const float MaxNoiseScale = 10f;

        /// <summary>
        /// SLAM needs a lidar it can build a map with: with SLAM on, the view half-angle and the range never go below
        /// these (a half-angle of 0 is no lidar at all; 0.2 m sees about 3 cm past the body). Eric, 2026-11-28.
        /// </summary>
        public const float SlamMinLidarHalfAngleDegrees = 15f;
        public const float SlamMinLidarRangeMeters = 1f;

        /// <summary>The longest lidar range allowed, metres (the batch jobs' limit too).</summary>
        public const float MaxLidarRangeMeters = 50f;

        /// <summary>The highest target cleanliness and vacuum power a run takes (the batch jobs' limits).</summary>
        public const float MaxTargetMaxClean = 1000f;
        public const float MaxVacuumPower = 100f;

        /// <summary>A copy of every value as it is (no defaults filled in).</summary>
        public RunSettings Copy() => (RunSettings)MemberwiseClone();

        /// <summary>True for a number the caller actually set.</summary>
        public static bool IsSet(float value) => value > 0f;

        /// <summary>
        /// A copy with every unset run value replaced by its default and a random seed turned into the
        /// concrete seed it will use. This is what gets saved in config.json, so the saved settings can
        /// rebuild the same run exactly. The four vacuum values stay as they are here, because their
        /// defaults live on the robot components; <see cref="RecordVacuumFrom"/> fills them in after the
        /// robot is built.
        /// </summary>
        public RunSettings Resolved()
        {
            var resolved = (RunSettings)MemberwiseClone();

            if (resolved.randomSeed)
            {
                resolved.seed = NewRandomSeed();
                resolved.randomSeed = false;
            }

            // The algorithm: always recorded by id. None chosen = the default (Random).
            resolved.algorithmId = Control.AlgorithmCatalog.OrDefault(resolved.algorithmId);

            if (!IsSet(resolved.targetMaxClean)) resolved.targetMaxClean = HeatmapDefaults.TargetMaxClean;
            resolved.targetMaxClean = Mathf.Min(resolved.targetMaxClean, MaxTargetMaxClean);
            float overCoverageScalar = float.IsNaN(resolved.overCoverageTargetScalar) ||
                resolved.overCoverageTargetScalar == 0f
                    ? HeatmapDefaults.OverCoverageTargetScalar
                    : resolved.overCoverageTargetScalar;
            resolved.overCoverageTargetScalar = AdvancedSettings.OverCoverageTargetScalar.Clamp(overCoverageScalar);
            if (!IsSet(resolved.cellSizeMeters)) resolved.cellSizeMeters = SimDefaults.CellSizeMeters;
            if (!IsSet(resolved.vacuumPower)) resolved.vacuumPower = HeatmapDefaults.BaseVacuumPower;
            resolved.vacuumPower = Mathf.Min(resolved.vacuumPower, MaxVacuumPower);
            // The run's own limit: unset means none (only the program's 24 h safety cap, which the session applies itself).
            resolved.maxSimulatedSeconds = IsSet(resolved.maxSimulatedSeconds)
                ? Mathf.Min(resolved.maxSimulatedSeconds, SimDefaults.MaxSimulatedSeconds)
                : 0f;

            // Sensing. The noise scale is touched ONLY when SLAM is on (clamped to 0–MaxNoiseScale). In a Normal
            // run it is neither read nor changed: it is recorded exactly as set, and nothing uses it.
            if (resolved.slam)
                resolved.noiseScale = float.IsNaN(resolved.noiseScale) ? 1f : Mathf.Clamp(resolved.noiseScale, 0f, MaxNoiseScale);
            if (!IsSet(resolved.lidarRangeMeters)) resolved.lidarRangeMeters = Sensors.LidarSensor.DefaultRangeMeters;
            resolved.lidarRangeMeters = Mathf.Clamp(resolved.lidarRangeMeters, Sensors.LidarSensor.MinRangeMeters, MaxLidarRangeMeters);
            resolved.lidarHalfAngleDegrees = Sensors.LidarRayLayout.ClampHalfAngle(resolved.lidarHalfAngleDegrees);
            resolved.lidarRayCount = Sensors.LidarRayLayout.ClampCount(resolved.lidarRayCount);

            // SLAM builds its map from the lidar: it is always on in a SLAM run, and sees at least so wide and so far.
            if (resolved.slam)
            {
                resolved.lidarEnabled = true;
                resolved.lidarHalfAngleDegrees = Mathf.Max(resolved.lidarHalfAngleDegrees, SlamMinLidarHalfAngleDegrees);
                resolved.lidarRangeMeters = Mathf.Max(resolved.lidarRangeMeters, SlamMinLidarRangeMeters);
            }

            // The Advanced numbers added later: each held to its range (not a number = its default).
            AdvancedSettings.ClampNew(resolved);

            return resolved;
        }

        /// <summary>Applies only the vacuum values that were set; anything unset keeps the robot's default.</summary>
        public void ApplyVacuumTo(VacuumRobot robot, Battery battery)
        {
            if (robot != null)
            {
                if (IsSet(driveSpeed)) robot.SetDriveSpeedMetersPerSecond(driveSpeed);
                if (IsSet(reverseSpeed)) robot.SetReverseSpeedMetersPerSecond(reverseSpeed);
                if (IsSet(turnSpeed)) robot.SetTurnSpeedDegreesPerSecond(turnSpeed);
            }

            // Setting a capacity recharges the battery, which is fine here: this runs before the run starts.
            if (battery != null && IsSet(batteryCapacity)) battery.SetCapacity(batteryCapacity);
        }

        /// <summary>
        /// Copies the values the robot actually ended up with into these settings, so config.json records
        /// real numbers rather than "default".
        /// </summary>
        public void RecordVacuumFrom(VacuumRobot robot, Battery battery)
        {
            if (robot != null)
            {
                driveSpeed = robot.DriveSpeedMetersPerSecond;
                reverseSpeed = robot.ReverseSpeedMetersPerSecond;
                turnSpeed = robot.TurnSpeedDegreesPerSecond;
                shape = robot.ShapeKind;
            }

            if (battery != null) batteryCapacity = battery.Capacity;
        }

        // Non-negative, so it reads naturally in config.json. Guid supplies the randomness; the clock is not
        // used, so two runs started in the same tick still get different seeds.
        static int NewRandomSeed() => Guid.NewGuid().GetHashCode() & int.MaxValue;
    }
}
