using System;
using System.Collections.Generic;
using UnityEngine;
using RobotVacuum.Sim.Control;
using RobotVacuum.Sim.Sensors;

namespace RobotVacuum.Sim
{
    /// <summary>How a setting's number is shown and typed. Values are always stored in SI units (metres, seconds, fractions).</summary>
    public enum SettingUnit
    {
        /// <summary>A plain number.</summary>
        Plain,
        /// <summary>Metres, shown in m or ft.</summary>
        Length,
        /// <summary>Metres, shown in cm or in.</summary>
        ShortLength,
        /// <summary>A fraction, shown as a percentage (0.01 = 1 %).</summary>
        Percent,
        Degrees,
        Seconds,
        Hertz,
        /// <summary>A whole count (rays).</summary>
        Count,
        /// <summary>A multiplier (×).</summary>
        Times,
    }

    /// <summary>
    /// One number in the run settings that the Configuration screen shows with a typed field and a "set to default"
    /// button: where it lives in <see cref="RunSettings"/>, its allowed range and its default. A value outside the range
    /// is clamped to it, both when typed and when a run starts (<see cref="RunSettings.Resolved"/>).
    /// </summary>
    public sealed class NumberSetting
    {
        /// <summary>The <see cref="RunSettings"/> field's name (also its name in config.json).</summary>
        public string Id;
        public string Group;
        public string Label;
        public string Tooltip;
        /// <summary>Shown after the unit, e.g. "per m" or "of a turn".</summary>
        public string UnitNote;
        public SettingUnit Unit;
        public float Min;
        public float Max;
        public float Default;
        public bool WholeNumber;

        /// <summary>A sensor error size: the run uses it × the noise scale, which the field notes beside it.</summary>
        public bool ScaledByNoise;

        /// <summary>The value the run uses (an unset "0 = default" value reads as the default).</summary>
        public Func<RunSettings, float> Get;
        public Action<RunSettings, float> Set;

        /// <summary>Optional: a higher minimum while SLAM is on (SLAM needs a lidar it can map with).</summary>
        public float? SlamMin;

        /// <summary>Optional: a caution to show for a value that is allowed but not recommended, or null.</summary>
        public Func<RunSettings, float, string> Warning;

        /// <summary>The value held to the range; not a number = the default; whole numbers rounded.</summary>
        public float Clamp(float value)
        {
            if (float.IsNaN(value)) return Default;
            value = Mathf.Clamp(value, Min, Max);
            return WholeNumber ? Mathf.Round(value) : value;
        }

        /// <summary>The lowest value allowed for these settings: <see cref="SlamMin"/> while SLAM is on, else <see cref="Min"/>.</summary>
        public float MinFor(RunSettings settings) =>
            settings != null && settings.slam && SlamMin.HasValue ? Mathf.Max(Min, SlamMin.Value) : Min;

        /// <summary>As <see cref="Clamp"/>, with the SLAM minimum when SLAM is on.</summary>
        public float ClampFor(RunSettings settings, float value)
        {
            float clamped = Clamp(value);
            return Mathf.Max(clamped, MinFor(settings));
        }

        /// <summary>Raises the value to the SLAM minimum if SLAM is on and it is below it. True if it changed.</summary>
        public bool RaiseToMin(RunSettings settings)
        {
            float value = Get(settings), min = MinFor(settings);
            if (value >= min) return false;
            Set(settings, min);
            return true;
        }

        public void Reset(RunSettings settings) => Set(settings, Default);
    }

    /// <summary>One on/off run setting with a "set to default" button.</summary>
    public sealed class SwitchSetting
    {
        public string Id;
        public string Group;
        public string Label;
        public string Tooltip;
        public bool Default;
        public Func<RunSettings, bool> Get;
        public Action<RunSettings, bool> Set;

        public void Reset(RunSettings settings) => Set(settings, Default);
    }

    /// <summary>
    /// The Configuration screen's Advanced settings, by group, and the two cleaning numbers the Vacuum panel shows.
    /// The defaults are the program's constants (<see cref="ControllerConstants"/>, <see cref="SensorNoiseProfile"/>,
    /// <see cref="GlobalSlamConstants"/>, <see cref="HeatmapDefaults"/>), which stay as they are.
    /// </summary>
    public static class AdvancedSettings
    {
        public const string LidarGroup = "Lidar";
        public const string FloorSensorGroup = "Floor sensor";
        public const string NoiseGroup = "Sensor noise";
        public const string NavigationGroup = "Navigation";
        public const string SlamGroup = "SLAM";
        public const string DiagnosticsGroup = "Diagnostics";

        /// <summary>The groups in the order the screen shows them.</summary>
        public static readonly string[] Groups =
            { LidarGroup, FloorSensorGroup, NoiseGroup, NavigationGroup, SlamGroup, DiagnosticsGroup };

        /// <summary>A line under the group's title, or null.</summary>
        public static string GroupNote(string group)
        {
            switch (group)
            {
                case NoiseGroup:
                    return "Applies only when SLAM is on: a Normal run reads exact sensors. Each error below is the size at a noise scale of 1; the run uses it × the noise scale.";
                case SlamGroup:
                    return "Applies only when SLAM is on.";
                default:
                    return null;
            }
        }

        public static readonly SwitchSetting LidarEnabled = new SwitchSetting
        {
            Id = nameof(RunSettings.lidarEnabled), Group = LidarGroup, Label = "Lidar",
            Tooltip = "Off: the robot senses by whisker only, so it finds the cat and anything not on its map only by bumping into it. SLAM needs the lidar: while SLAM is on, this stays on.",
            Default = true, Get = s => s.lidarEnabled, Set = (s, v) => s.lidarEnabled = v,
        };

        public static readonly SwitchSetting FloorSensorEnabled = new SwitchSetting
        {
            Id = nameof(RunSettings.floorSensorEnabled), Group = FloorSensorGroup, Label = "Floor sensor",
            Tooltip = "The vacuum resistance sensor: it reads how hard the floor under the robot is to clean. Off in a SLAM run, the robot assumes every floor cleans normally. A Normal run's preloaded map already holds each floor's effort. (It is not the floor tracker the robot works out its position with.)",
            Default = true, Get = s => s.floorSensorEnabled, Set = (s, v) => s.floorSensorEnabled = v,
        };

        public static readonly SwitchSetting LoopClosure = new SwitchSetting
        {
            Id = nameof(RunSettings.slamLoopClosure), Group = SlamGroup, Label = "Loop closure",
            Tooltip = "When the robot comes back somewhere it has been, it recognises the place and corrects the drift built up since, across its whole path and map. Off: pose correction alone.",
            Default = true, Get = s => s.slamLoopClosure, Set = (s, v) => s.slamLoopClosure = v,
        };

        public static readonly SwitchSetting LogDecisions = new SwitchSetting
        {
            Id = nameof(RunSettings.logAlgorithmDecisions), Group = DiagnosticsGroup, Label = "Log algorithm decisions",
            Tooltip = "Writes the cleaning algorithm's decisions to the Console and the run's console log (what it chose, which room, where, how far), warns when a planned path crosses a wall SLAM has only shaded in, and reports what is left below the target when the algorithm finishes.",
            Default = true, Get = s => s.logAlgorithmDecisions, Set = (s, v) => s.logAlgorithmDecisions = v,
        };

        public static readonly NumberSetting LidarRange = new NumberSetting
        {
            Id = nameof(RunSettings.lidarRangeMeters), Group = LidarGroup, Label = "Range", Unit = SettingUnit.Length,
            Tooltip = "The farthest the lidar sees. With SLAM on, at least 1 m (SLAM maps with the lidar).",
            SlamMin = RunSettings.SlamMinLidarRangeMeters,
            Min = LidarSensor.MinRangeMeters, Max = RunSettings.MaxLidarRangeMeters, Default = LidarSensor.DefaultRangeMeters,
            Get = s => RunSettings.IsSet(s.lidarRangeMeters) ? s.lidarRangeMeters : LidarSensor.DefaultRangeMeters,
            Set = (s, v) => s.lidarRangeMeters = v,
        };

        public static readonly NumberSetting LidarHalfAngle = new NumberSetting
        {
            Id = nameof(RunSettings.lidarHalfAngleDegrees), Group = LidarGroup, Label = "View half-angle", Unit = SettingUnit.Degrees,
            Tooltip = "Measured from straight ahead, to each side: 180° = a full circle, 0° = no rays (whisker only). With SLAM on, at least 15° (SLAM maps with the lidar).",
            SlamMin = RunSettings.SlamMinLidarHalfAngleDegrees,
            Min = 0f, Max = 180f, Default = 180f,
            Get = s => s.lidarHalfAngleDegrees, Set = (s, v) => s.lidarHalfAngleDegrees = v,
        };

        public static readonly NumberSetting LidarRays = new NumberSetting
        {
            Id = nameof(RunSettings.lidarRayCount), Group = LidarGroup, Label = "Rays", Unit = SettingUnit.Count, WholeNumber = true,
            Tooltip = "Rays per scan, spread evenly over the view; one always points straight ahead. Fewer rays cost less time.",
            Min = LidarRayLayout.MinRays, Max = LidarRayLayout.MaxRays, Default = LidarRayLayout.MaxRays,
            Get = s => s.lidarRayCount, Set = (s, v) => s.lidarRayCount = Mathf.RoundToInt(v),
        };

        public static readonly NumberSetting LidarScanRate = new NumberSetting
        {
            Id = nameof(RunSettings.lidarScanRateHz), Group = LidarGroup, Label = "Scan rate", Unit = SettingUnit.Hertz,
            Tooltip = "Scans per simulated second. The lidar is most of the sensing time, which grows with the rate. " +
                      $"Tested {LidarSensor.RecommendedMinScanRateHz:0}–{LidarSensor.RecommendedMaxScanRateHz:0} Hz; below it SLAM drifts more on large floors, above it runs are slower. At most one scan per physics step ({LidarSensor.MaxScanRateHz:0} Hz).",
            Min = LidarSensor.MinScanRateHz, Max = LidarSensor.MaxScanRateHz, Default = LidarSensor.DefaultScanRateHz,
            Get = s => s.lidarScanRateHz, Set = (s, v) => s.lidarScanRateHz = v,
            Warning = ScanRateWarning,
        };

        /// <summary>An information note for a scan rate outside the tested range, or null. Notes only: nothing is blocked.</summary>
        public static string ScanRateWarning(RunSettings settings, float hz)
        {
            if (hz > LidarSensor.RecommendedMaxScanRateHz)
                return $"Above {LidarSensor.RecommendedMaxScanRateHz:0} Hz the run is slower (each scan costs time), with no accuracy gain seen in testing.";
            if (hz < LidarSensor.RecommendedMinScanRateHz)
                return $"Below {LidarSensor.RecommendedMinScanRateHz:0} Hz obstacles (a cat, moved furniture) are seen less often, and SLAM corrects itself less often: " +
                       "on a large floor, 1 Hz drift ran about 1.7× higher than at 10 Hz, though it stayed bounded.";
            return null;
        }

        public static readonly NumberSetting NoiseScale = new NumberSetting
        {
            Id = nameof(RunSettings.noiseScale), Group = NoiseGroup, Label = "Noise scale", Unit = SettingUnit.Times,
            Tooltip = "Multiplies every sensor error below: 0 = perfect readings, 1 = a realistic budget robot, 2 = twice as bad. It also sets SLAM's free-space margin. Batch jobs set this one number.",
            Min = 0f, Max = RunSettings.MaxNoiseScale, Default = 1f,
            Get = s => s.noiseScale, Set = (s, v) => s.noiseScale = v,
        };

        public static readonly NumberSetting LidarRangeError = new NumberSetting
        {
            Id = nameof(RunSettings.lidarRangeErrorMeters), Group = NoiseGroup, Label = "Lidar range error (fixed)", Unit = SettingUnit.ShortLength,
            Tooltip = "Standard deviation of each range reading's error, the part that doesn't depend on distance.",
            Min = 0f, Max = 0.1f, Default = SensorNoiseProfile.LidarRangeSigmaMeters, ScaledByNoise = true,
            Get = s => s.lidarRangeErrorMeters, Set = (s, v) => s.lidarRangeErrorMeters = v,
        };

        public static readonly NumberSetting LidarRangeErrorFraction = new NumberSetting
        {
            Id = nameof(RunSettings.lidarRangeErrorFraction), Group = NoiseGroup, Label = "Lidar range error (with distance)", Unit = SettingUnit.Percent,
            UnitNote = "of the range",
            Tooltip = "Standard deviation of the part of the range error that grows with distance, as a share of the distance.",
            Min = 0f, Max = 0.1f, Default = SensorNoiseProfile.LidarRangeSigmaFraction, ScaledByNoise = true,
            Get = s => s.lidarRangeErrorFraction, Set = (s, v) => s.lidarRangeErrorFraction = v,
        };

        public static readonly NumberSetting LidarBearingError = new NumberSetting
        {
            Id = nameof(RunSettings.lidarBearingErrorDegrees), Group = NoiseGroup, Label = "Lidar bearing jitter", Unit = SettingUnit.Degrees,
            Tooltip = "Standard deviation of how far each beam wanders off its nominal direction. The robot believes it pointed where it meant to, so the sideways error grows with distance.",
            Min = 0f, Max = 5f, Default = SensorNoiseProfile.LidarBearingSigmaDegrees, ScaledByNoise = true,
            Get = s => s.lidarBearingErrorDegrees, Set = (s, v) => s.lidarBearingErrorDegrees = v,
        };

        public static readonly NumberSetting LidarMissNear = new NumberSetting
        {
            Id = nameof(RunSettings.lidarMissChanceAtOneMeter), Group = NoiseGroup, Label = "Missed returns (1 m or closer)", Unit = SettingUnit.Percent,
            Tooltip = $"Chance a ray that should hit something returns nothing, at 1 m or closer. Never more than {SensorNoiseProfile.LidarMissChanceCap * 100f:0} % in all.",
            Min = 0f, Max = 0.5f, Default = SensorNoiseProfile.LidarMissChanceAtOneMeter, ScaledByNoise = true,
            Get = s => s.lidarMissChanceAtOneMeter, Set = (s, v) => s.lidarMissChanceAtOneMeter = v,
        };

        public static readonly NumberSetting LidarMissPerMeter = new NumberSetting
        {
            Id = nameof(RunSettings.lidarMissChancePerMeter), Group = NoiseGroup, Label = "Missed returns (extra per metre)", Unit = SettingUnit.Percent,
            UnitNote = "per m beyond 1 m",
            Tooltip = $"Extra chance of a missed return for every metre beyond 1 m (by distance, not by share of the range). Never more than {SensorNoiseProfile.LidarMissChanceCap * 100f:0} % in all.",
            Min = 0f, Max = 0.1f, Default = SensorNoiseProfile.LidarMissChancePerMeter, ScaledByNoise = true,
            Get = s => s.lidarMissChancePerMeter, Set = (s, v) => s.lidarMissChancePerMeter = v,
        };

        public static readonly NumberSetting OdometryDistanceError = new NumberSetting
        {
            Id = nameof(RunSettings.odometryDistanceErrorFraction), Group = NoiseGroup, Label = "Odometry distance error", Unit = SettingUnit.Percent,
            UnitNote = "over 1 m",
            Tooltip = "Standard deviation of the wheels' distance error over 1 m driven. It builds up as a random walk (with the square root of the distance) and grows on carpet, where the wheels slip.",
            Min = 0f, Max = 0.2f, Default = SensorNoiseProfile.OdometryDistanceSigmaFraction, ScaledByNoise = true,
            Get = s => s.odometryDistanceErrorFraction, Set = (s, v) => s.odometryDistanceErrorFraction = v,
        };

        public static readonly NumberSetting OdometryHeadingError = new NumberSetting
        {
            Id = nameof(RunSettings.odometryHeadingErrorFraction), Group = NoiseGroup, Label = "Odometry heading error", Unit = SettingUnit.Percent,
            UnitNote = "of a full turn",
            Tooltip = "Standard deviation of the heading error over one full turn (0.3 % ≈ 1.1°, a robot with a gyro). It builds up as a random walk.",
            Min = 0f, Max = 0.05f, Default = SensorNoiseProfile.OdometryHeadingSigmaFraction, ScaledByNoise = true,
            Get = s => s.odometryHeadingErrorFraction, Set = (s, v) => s.odometryHeadingErrorFraction = v,
        };

        public static readonly NumberSetting HomeReserve = new NumberSetting
        {
            Id = nameof(RunSettings.homeReserveFactor), Group = NavigationGroup, Label = "Battery reserve factor", Unit = SettingUnit.Times,
            Tooltip = $"The robot heads home when its charge is down to this many times the trip home's cost (plus {ControllerConstants.HomeReserveExtra:0} units). Lower cleans longer but risks running out on the way.",
            Min = 1f, Max = 3f, Default = ControllerConstants.HomeReserveFactor,
            Get = s => s.homeReserveFactor, Set = (s, v) => s.homeReserveFactor = v,
        };

        public static readonly NumberSetting BlockedTimeout = new NumberSetting
        {
            Id = nameof(RunSettings.blockedTimeoutSeconds), Group = NavigationGroup, Label = "Blocked timeout", Unit = SettingUnit.Seconds,
            Tooltip = "A waypoint counts as blocked when the robot has made no progress toward it for this long; it then backs off and tries another way.",
            Min = 0.5f, Max = 30f, Default = ControllerConstants.BlockedTimeoutSeconds,
            Get = s => s.blockedTimeoutSeconds, Set = (s, v) => s.blockedTimeoutSeconds = v,
        };

        public static readonly NumberSetting BlockageHold = new NumberSetting
        {
            Id = nameof(RunSettings.blockageMaxHoldSeconds), Group = NavigationGroup, Label = "Maximum blockage hold", Unit = SettingUnit.Seconds,
            Tooltip = "Cut off by something in the way (the cat), the robot holds still and watches for at most this long in all before giving up: at the finish it goes home; on the way home the run ends where it is. 0 = give up at once.",
            Min = 0f, Max = 1800f, Default = ControllerConstants.BoxedInMaxHoldSeconds,
            Get = s => s.blockageMaxHoldSeconds, Set = (s, v) => s.blockageMaxHoldSeconds = v,
        };

        public static readonly NumberSetting ClearanceMargin = new NumberSetting
        {
            Id = nameof(RunSettings.clearanceMarginMeters), Group = NavigationGroup, Label = "Wall clearance margin", Unit = SettingUnit.ShortLength,
            Tooltip = "Planned paths keep the body this far, beyond its own size, from anything believed impassable. Larger is safer but can close narrow gaps.",
            Min = 0f, Max = 0.15f, Default = ControllerConstants.ClearanceMarginMeters,
            Get = s => s.clearanceMarginMeters, Set = (s, v) => s.clearanceMarginMeters = v,
        };

        public static readonly NumberSetting LoopSearchDistance = new NumberSetting
        {
            Id = nameof(RunSettings.loopClosureSearchMeters), Group = SlamGroup, Label = "Loop closure search distance", Unit = SettingUnit.Length,
            Tooltip = "Loop closure tries to recognise finished parts of the map whose scans were taken within this distance of the robot. Farther finds more loops but costs more time.",
            Min = 0.5f, Max = 10f, Default = GlobalSlamConstants.MaxSearchDistanceMeters,
            Get = s => s.loopClosureSearchMeters, Set = (s, v) => s.loopClosureSearchMeters = v,
        };

        public static readonly NumberSetting LoopMinScore = new NumberSetting
        {
            Id = nameof(RunSettings.loopClosureMinScore), Group = SlamGroup, Label = "Loop closure minimum score", Unit = SettingUnit.Plain,
            Tooltip = "A loop closure match is accepted only if the scan fits that part of the map at least this well (0–1). Lower accepts more matches, and more wrong ones.",
            Min = 0.3f, Max = 0.95f, Default = GlobalSlamConstants.MinScore,
            Get = s => s.loopClosureMinScore, Set = (s, v) => s.loopClosureMinScore = v,
        };

        /// <summary>Vacuum panel: the cleanliness each cell is aiming for.</summary>
        public static readonly NumberSetting TargetMaxClean = new NumberSetting
        {
            Id = nameof(RunSettings.targetMaxClean), Group = null, Label = "Target cleanliness", Unit = SettingUnit.Plain,
            Tooltip = "target_max_clean: the cleanliness each cell is aiming for, fixed for the run. The heatmap's scale tops out here.",
            Min = 0.1f, Max = 20f, Default = HeatmapDefaults.TargetMaxClean,
            Get = s => RunSettings.IsSet(s.targetMaxClean) ? s.targetMaxClean : HeatmapDefaults.TargetMaxClean,
            Set = (s, v) => s.targetMaxClean = v,
        };

        /// <summary>Vacuum panel: the maximum cleanliness represented by the heatmap.</summary>
        public static readonly NumberSetting OverCoverageTargetScalar = new NumberSetting
        {
            Id = nameof(RunSettings.overCoverageTargetScalar), Group = null, Label = "Overcoverage target scalar", Unit = SettingUnit.Times,
            Tooltip = "The maximum value shown in the OverCoverage heatmap mode, as a multiple of target cleanliness (Cleanliness stops at the target). Must be at least 1.",
            Min = 1f, Max = float.MaxValue, Default = HeatmapDefaults.OverCoverageTargetScalar,
            Get = s => float.IsNaN(s.overCoverageTargetScalar) || s.overCoverageTargetScalar == 0f
                ? HeatmapDefaults.OverCoverageTargetScalar
                : Mathf.Max(1f, s.overCoverageTargetScalar),
            Set = (s, v) => s.overCoverageTargetScalar = v,
        };

        /// <summary>Vacuum panel: cleanliness gained per second on an effort-1 floor.</summary>
        public static readonly NumberSetting VacuumPower = new NumberSetting
        {
            Id = nameof(RunSettings.vacuumPower), Group = null, Label = "Vacuum power", Unit = SettingUnit.Plain,
            UnitNote = "per second on a normal floor",
            Tooltip = "Cleanliness gained per second of dwell on a floor with a cleaning effort of 1 (harder floors clean slower).",
            Min = 0.05f, Max = 10f, Default = HeatmapDefaults.BaseVacuumPower,
            Get = s => RunSettings.IsSet(s.vacuumPower) ? s.vacuumPower : HeatmapDefaults.BaseVacuumPower,
            Set = (s, v) => s.vacuumPower = v,
        };

        /// <summary>Every Advanced number, in screen order.</summary>
        public static readonly IReadOnlyList<NumberSetting> Numbers = new[]
        {
            LidarRange, LidarHalfAngle, LidarRays, LidarScanRate,
            NoiseScale, LidarRangeError, LidarRangeErrorFraction, LidarBearingError, LidarMissNear, LidarMissPerMeter,
            OdometryDistanceError, OdometryHeadingError,
            HomeReserve, BlockedTimeout, BlockageHold, ClearanceMargin,
            LoopSearchDistance, LoopMinScore,
        };

        /// <summary>Every Advanced switch, in screen order.</summary>
        public static readonly IReadOnlyList<SwitchSetting> Switches = new[] { LidarEnabled, FloorSensorEnabled, LoopClosure, LogDecisions };

        /// <summary>The Vacuum panel's cleaning target, heatmap range and power.</summary>
        public static readonly IReadOnlyList<NumberSetting> VacuumNumbers = new[] { TargetMaxClean, OverCoverageTargetScalar, VacuumPower };

        public const PoseCorrectionQuality DefaultCorrectionQuality = PoseCorrectionQuality.Balanced;

        /// <summary>Every Advanced setting back to its default (the SLAM switch, the algorithm and the Vacuum panel are not Advanced).</summary>
        public static void ResetAll(RunSettings settings)
        {
            if (settings == null) return;
            foreach (var number in Numbers) number.Reset(settings);
            foreach (var toggle in Switches) toggle.Reset(settings);
            settings.slamCorrectionQuality = DefaultCorrectionQuality;
            foreach (var number in Numbers) number.RaiseToMin(settings); // the defaults are above SLAM's minimums anyway
            if (settings.slam) settings.lidarEnabled = true; // SLAM needs it (the default is on anyway)
        }

        /// <summary>True if every Advanced setting is at its default.</summary>
        public static bool AllDefault(RunSettings settings)
        {
            foreach (var number in Numbers)
                if (!Mathf.Approximately(number.Get(settings), number.Default)) return false;
            foreach (var toggle in Switches)
                if (toggle.Get(settings) != toggle.Default) return false;
            return settings.slamCorrectionQuality == DefaultCorrectionQuality;
        }

        /// <summary>Clamps the settings that are only ever held to their range (the new ones; older ones keep their own rules in Resolved).</summary>
        internal static void ClampNew(RunSettings settings)
        {
            foreach (var number in new[]
                     {
                         LidarScanRate, LidarRangeError, LidarRangeErrorFraction, LidarBearingError, LidarMissNear, LidarMissPerMeter,
                         OdometryDistanceError, OdometryHeadingError, HomeReserve, BlockedTimeout, BlockageHold, ClearanceMargin,
                         LoopSearchDistance, LoopMinScore,
                     })
                number.Set(settings, number.Clamp(number.Get(settings)));
        }
    }
}
