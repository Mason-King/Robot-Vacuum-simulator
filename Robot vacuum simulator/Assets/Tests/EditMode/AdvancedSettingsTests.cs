using System.Collections.Generic;
using NUnit.Framework;
using RobotVacuum.AlgorithmApi;
using RobotVacuum.Level;
using RobotVacuum.LevelEditor;
using RobotVacuum.Sim;
using RobotVacuum.Sim.Control;
using RobotVacuum.Sim.Sensors;
using RobotVacuumSim.EnvironmentModel;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RobotVacuum.Tests
{
    /// <summary>
    /// The Configuration screen's Advanced settings (and the Vacuum panel's cleaning values): their defaults are the
    /// program's constants, every value outside its range is clamped (below the minimum, above the maximum, not a
    /// number), and each one reaches the part of the robot that uses it. The runs themselves, at every edge of every
    /// setting, are in the PlayMode tests (AdvancedSettingsRunTests).
    /// </summary>
    public class AdvancedSettingsTests
    {
        static IEnumerable<NumberSetting> AllNumbers()
        {
            foreach (var number in AdvancedSettings.Numbers) yield return number;
            foreach (var number in AdvancedSettings.VacuumNumbers) yield return number;
        }

        /// <summary>A value below the setting's minimum (half of it, or one less when the minimum is 0).</summary>
        public static float BelowMin(NumberSetting setting) => setting.Min > 0f ? setting.Min * 0.5f : setting.Min - 1f;

        /// <summary>A value above the setting's maximum.</summary>
        public static float AboveMax(NumberSetting setting) => setting.Max * 2f + 1f;

        static RunSettings Fresh(bool slam = false) => new RunSettings { randomSeed = false, seed = 1, slam = slam };

        [Test]
        public void Defaults_AreTheConstants()
        {
            var settings = new RunSettings();
            foreach (var number in AllNumbers())
                Assert.AreEqual(number.Default, number.Get(settings), 1e-6f, number.Id);
            foreach (var toggle in AdvancedSettings.Switches)
                Assert.AreEqual(toggle.Default, toggle.Get(settings), toggle.Id);

            Assert.AreEqual(ControllerConstants.LidarScanRateHz, AdvancedSettings.LidarScanRate.Default);
            Assert.AreEqual(SensorNoiseProfile.LidarRangeSigmaMeters, AdvancedSettings.LidarRangeError.Default);
            Assert.AreEqual(SensorNoiseProfile.LidarRangeSigmaFraction, AdvancedSettings.LidarRangeErrorFraction.Default);
            Assert.AreEqual(SensorNoiseProfile.LidarBearingSigmaDegrees, AdvancedSettings.LidarBearingError.Default);
            Assert.AreEqual(SensorNoiseProfile.LidarMissChanceAtOneMeter, AdvancedSettings.LidarMissNear.Default);
            Assert.AreEqual(SensorNoiseProfile.LidarMissChancePerMeter, AdvancedSettings.LidarMissPerMeter.Default);
            Assert.AreEqual(SensorNoiseProfile.OdometryDistanceSigmaFraction, AdvancedSettings.OdometryDistanceError.Default);
            Assert.AreEqual(SensorNoiseProfile.OdometryHeadingSigmaFraction, AdvancedSettings.OdometryHeadingError.Default);
            Assert.AreEqual(ControllerConstants.HomeReserveFactor, AdvancedSettings.HomeReserve.Default);
            Assert.AreEqual(ControllerConstants.BlockedTimeoutSeconds, AdvancedSettings.BlockedTimeout.Default);
            Assert.AreEqual(ControllerConstants.BoxedInMaxHoldSeconds, AdvancedSettings.BlockageHold.Default);
            Assert.AreEqual(ControllerConstants.ClearanceMarginMeters, AdvancedSettings.ClearanceMargin.Default);
            Assert.AreEqual(GlobalSlamConstants.MaxSearchDistanceMeters, AdvancedSettings.LoopSearchDistance.Default);
            Assert.AreEqual(GlobalSlamConstants.MinScore, AdvancedSettings.LoopMinScore.Default);
            Assert.AreEqual(HeatmapDefaults.TargetMaxClean, AdvancedSettings.TargetMaxClean.Default);
            Assert.AreEqual(2f, AdvancedSettings.OverCoverageTargetScalar.Default);
            Assert.AreEqual(HeatmapDefaults.BaseVacuumPower, AdvancedSettings.VacuumPower.Default);
        }

        [Test]
        public void Defaults_GiveTheSameControllerSettingsAsBefore()
        {
            var from = ControllerSettings.From(Fresh().Resolved());
            var standard = ControllerSettings.Default;

            Assert.AreEqual(standard.lidarScanRateHz, from.lidarScanRateHz);
            Assert.AreEqual(standard.noise, from.noise);
            Assert.AreEqual(standard.homeReserveFactor, from.homeReserveFactor);
            Assert.AreEqual(standard.blockedTimeoutSeconds, from.blockedTimeoutSeconds);
            Assert.AreEqual(standard.blockageMaxHoldSeconds, from.blockageMaxHoldSeconds);
            Assert.AreEqual(standard.clearanceMarginMeters, from.clearanceMarginMeters);
            Assert.AreEqual(standard.loopClosureSearchMeters, from.loopClosureSearchMeters);
            Assert.AreEqual(standard.loopClosureMinScore, from.loopClosureMinScore);
            Assert.AreEqual(SensorNoise.Default, from.noise);
        }

        [Test]
        public void Ranges_HoldTheirDefaults()
        {
            foreach (var number in AllNumbers())
            {
                Assert.Less(number.Min, number.Max, number.Id);
                Assert.That(number.Default, Is.InRange(number.Min, number.Max), number.Id);
            }
        }

        [Test]
        public void Clamp_BelowMinAboveMaxAndNotANumber()
        {
            foreach (var number in AllNumbers())
            {
                Assert.AreEqual(number.Min, number.Clamp(BelowMin(number)), number.Id);
                Assert.AreEqual(number.Max, number.Clamp(AboveMax(number)), number.Id);
                Assert.AreEqual(number.Max, number.Clamp(float.PositiveInfinity), number.Id);
                Assert.AreEqual(number.Min, number.Clamp(float.NegativeInfinity), number.Id);
                Assert.AreEqual(number.Default, number.Clamp(float.NaN), number.Id);
            }
            Assert.AreEqual(12f, AdvancedSettings.LidarRays.Clamp(12.4f), "rays are whole");
        }

        [Test]
        public void Resolved_ClampsEveryAdvancedNumber_BelowMinAndAboveMax()
        {
            foreach (var number in AdvancedSettings.Numbers)
            {
                foreach (float value in new[] { BelowMin(number), AboveMax(number), number.Min, number.Max })
                {
                    var settings = Fresh(slam: true); // the noise scale is held to its range only in a SLAM run
                    number.Set(settings, value);
                    float resolved = number.Get(settings.Resolved());
                    Assert.AreEqual(number.ClampFor(settings, value), resolved, 1e-5f, $"{number.Id} = {value}");
                }
            }
        }

        [Test]
        public void Resolved_NotANumber_IsTheDefault()
        {
            foreach (var number in AdvancedSettings.Numbers)
            {
                var settings = Fresh(slam: true);
                number.Set(settings, float.NaN);
                float resolved = number.Get(settings.Resolved());
                Assert.IsFalse(float.IsNaN(resolved), number.Id);
                if (number != AdvancedSettings.LidarRays) Assert.AreEqual(number.Default, resolved, 1e-5f, number.Id);
            }
        }

        [Test]
        public void Resolved_CleaningValues_UnsetIsTheDefault_AndTheBatchLimitsHold()
        {
            var settings = Fresh();
            settings.targetMaxClean = -3f;
            settings.vacuumPower = 0f;
            var resolved = settings.Resolved();
            Assert.AreEqual(HeatmapDefaults.TargetMaxClean, resolved.targetMaxClean);
            Assert.AreEqual(HeatmapDefaults.BaseVacuumPower, resolved.vacuumPower);

            settings.targetMaxClean = 1e9f;
            settings.vacuumPower = float.PositiveInfinity;
            resolved = settings.Resolved();
            Assert.AreEqual(RunSettings.MaxTargetMaxClean, resolved.targetMaxClean);
            Assert.AreEqual(RunSettings.MaxVacuumPower, resolved.vacuumPower);
        }

        [Test]
        public void Resolved_OvercoverageScalarDefaultsAndClampsToAtLeastOne()
        {
            Assert.AreEqual(2f, new RunSettings { randomSeed = false }.Resolved().overCoverageTargetScalar);
            Assert.AreEqual(1f, new RunSettings { randomSeed = false, overCoverageTargetScalar = -4f }.Resolved().overCoverageTargetScalar);
            Assert.AreEqual(1f, new RunSettings { randomSeed = false, overCoverageTargetScalar = 0.5f }.Resolved().overCoverageTargetScalar);
            Assert.AreEqual(2000f, new RunSettings { randomSeed = false, overCoverageTargetScalar = 2000f }.Resolved().overCoverageTargetScalar);
            Assert.AreEqual(float.MaxValue, new RunSettings { randomSeed = false, overCoverageTargetScalar = float.PositiveInfinity }.Resolved().overCoverageTargetScalar);
        }

        [Test]
        public void Resolved_SlamKeepsTheLidarOn()
        {
            var settings = Fresh(slam: true);
            settings.lidarEnabled = false;
            Assert.IsTrue(settings.Resolved().lidarEnabled);

            settings.slam = false;
            Assert.IsFalse(settings.Resolved().lidarEnabled, "Normal may turn the lidar off");
        }

        [Test]
        public void Slam_LidarHalfAngleAndRange_HaveAHigherMinimum()
        {
            foreach (bool slam in new[] { false, true })
            {
                var settings = Fresh(slam);
                settings.lidarHalfAngleDegrees = 0f;
                settings.lidarRangeMeters = 0.2f;
                var resolved = settings.Resolved();

                Assert.AreEqual(slam ? RunSettings.SlamMinLidarHalfAngleDegrees : 0f, resolved.lidarHalfAngleDegrees, $"half-angle, slam {slam}");
                Assert.AreEqual(slam ? RunSettings.SlamMinLidarRangeMeters : 0.2f, resolved.lidarRangeMeters, 1e-6f, $"range, slam {slam}");
                Assert.AreEqual(slam ? 15f : 0f, AdvancedSettings.LidarHalfAngle.MinFor(settings), $"slam {slam}");
                Assert.AreEqual(slam ? 15f : 0f, AdvancedSettings.LidarHalfAngle.ClampFor(settings, -5f), $"slam {slam}");
            }

            // Values above the SLAM minimum are left alone; the other numbers have no SLAM minimum.
            var wide = Fresh(slam: true);
            wide.lidarHalfAngleDegrees = 40f;
            wide.lidarRangeMeters = 3f;
            Assert.AreEqual(40f, wide.Resolved().lidarHalfAngleDegrees);
            Assert.AreEqual(3f, wide.Resolved().lidarRangeMeters);
            Assert.AreEqual(AdvancedSettings.LidarRays.Min, AdvancedSettings.LidarRays.MinFor(wide));
        }

        [Test]
        public void Slam_RaiseToMin_LiftsOnlyWhatIsTooLow()
        {
            var settings = Fresh(slam: true);
            settings.lidarHalfAngleDegrees = 5f;
            settings.lidarRangeMeters = 2f;

            Assert.IsTrue(AdvancedSettings.LidarHalfAngle.RaiseToMin(settings));
            Assert.IsFalse(AdvancedSettings.LidarRange.RaiseToMin(settings));
            Assert.AreEqual(15f, settings.lidarHalfAngleDegrees);
            Assert.AreEqual(2f, settings.lidarRangeMeters);

            settings.slam = false;
            settings.lidarHalfAngleDegrees = 0f;
            Assert.IsFalse(AdvancedSettings.LidarHalfAngle.RaiseToMin(settings), "Normal may have no rays");
        }

        [Test]
        public void ControllerSettings_CarriesEveryNewValue()
        {
            var settings = Fresh(slam: true);
            settings.lidarScanRateHz = 7.5f;
            settings.lidarRangeErrorMeters = 0.02f;
            settings.lidarRangeErrorFraction = 0.03f;
            settings.lidarBearingErrorDegrees = 1.5f;
            settings.lidarMissChanceAtOneMeter = 0.04f;
            settings.lidarMissChancePerMeter = 0.05f;
            settings.odometryDistanceErrorFraction = 0.06f;
            settings.odometryHeadingErrorFraction = 0.007f;
            settings.homeReserveFactor = 2f;
            settings.blockedTimeoutSeconds = 4.5f;
            settings.blockageMaxHoldSeconds = 60f;
            settings.clearanceMarginMeters = 0.05f;
            settings.loopClosureSearchMeters = 4f;
            settings.loopClosureMinScore = 0.7f;

            var controller = ControllerSettings.From(settings.Resolved());

            Assert.AreEqual(7.5f, controller.lidarScanRateHz);
            Assert.AreEqual(0.02f, controller.noise.lidarRangeSigmaMeters);
            Assert.AreEqual(0.03f, controller.noise.lidarRangeSigmaFraction);
            Assert.AreEqual(1.5f, controller.noise.lidarBearingSigmaDegrees);
            Assert.AreEqual(0.04f, controller.noise.lidarMissChanceAtOneMeter);
            Assert.AreEqual(0.05f, controller.noise.lidarMissChancePerMeter);
            Assert.AreEqual(0.06f, controller.noise.odometryDistanceSigmaFraction);
            Assert.AreEqual(0.007f, controller.noise.odometryHeadingSigmaFraction);
            Assert.AreEqual(2f, controller.homeReserveFactor);
            Assert.AreEqual(4.5f, controller.blockedTimeoutSeconds);
            Assert.AreEqual(60f, controller.blockageMaxHoldSeconds);
            Assert.AreEqual(0.05f, controller.clearanceMarginMeters);
            Assert.AreEqual(4f, controller.loopClosureSearchMeters);
            Assert.AreEqual(0.7f, controller.loopClosureMinScore);
        }

        [Test]
        public void ConfigJson_RoundTripsEveryValue()
        {
            var settings = Fresh(slam: true);
            int i = 0;
            foreach (var number in AllNumbers())
            {
                // A value inside the range, different from the default.
                float t = 0.25f + 0.05f * (i++ % 10);
                number.Set(settings, number.Clamp(Mathf.Lerp(number.Min, number.Max, t)));
            }
            settings.floorSensorEnabled = false;
            settings.slamLoopClosure = false;
            settings.logAlgorithmDecisions = false;
            settings.slamCorrectionQuality = PoseCorrectionQuality.Reliable;

            var back = JsonUtility.FromJson<RunSettings>(JsonUtility.ToJson(settings));

            foreach (var number in AllNumbers())
                Assert.AreEqual(number.Get(settings), number.Get(back), 1e-5f, number.Id);
            foreach (var toggle in AdvancedSettings.Switches)
                Assert.AreEqual(toggle.Get(settings), toggle.Get(back), toggle.Id);
            Assert.AreEqual(PoseCorrectionQuality.Reliable, back.slamCorrectionQuality);
        }

        [Test]
        public void ConfigJson_FromBeforeTheSettingsExisted_ReadsTheDefaults()
        {
            // A config.json written before these settings existed has none of their fields.
            var back = JsonUtility.FromJson<RunSettings>("{\"algorithmId\":\"RandomBounce\",\"slam\":true,\"noiseScale\":2.0}");
            foreach (var number in AdvancedSettings.Numbers)
                if (number != AdvancedSettings.NoiseScale)
                    Assert.AreEqual(number.Default, number.Get(back), 1e-6f, number.Id);
            Assert.AreEqual(2f, back.noiseScale);

            var data = SimConfig.Data.Parse("{\"runSettings\":{\"slam\":true}}");
            foreach (var number in AdvancedSettings.Numbers)
                if (number != AdvancedSettings.NoiseScale)
                    Assert.AreEqual(number.Default, number.Get(data.runSettings), 1e-6f, number.Id);
        }

        [Test]
        public void ResetAll_PutsEveryAdvancedSettingBack_AndLeavesTheRest()
        {
            var settings = Fresh(slam: false);
            foreach (var number in AdvancedSettings.Numbers) number.Set(settings, number.Max);
            foreach (var toggle in AdvancedSettings.Switches) toggle.Set(settings, !toggle.Default);
            settings.slamCorrectionQuality = PoseCorrectionQuality.Performance;
            settings.targetMaxClean = 7f;
            settings.algorithmId = "BoustrophedonSweep";
            Assert.IsFalse(AdvancedSettings.AllDefault(settings));

            AdvancedSettings.ResetAll(settings);

            Assert.IsTrue(AdvancedSettings.AllDefault(settings));
            Assert.AreEqual(7f, settings.targetMaxClean, "the Vacuum panel's values are not Advanced");
            Assert.AreEqual("BoustrophedonSweep", settings.algorithmId);
            Assert.IsFalse(settings.slam);
        }

        [Test]
        public void ScanRateWarning_OnlyOutsideTheTestedRange_TheSameWithOrWithoutSlam()
        {
            var normal = Fresh(slam: false);
            var slam = Fresh(slam: true);

            foreach (var settings in new[] { normal, slam })
            {
                Assert.IsNull(AdvancedSettings.ScanRateWarning(settings, 10f));
                Assert.IsNull(AdvancedSettings.ScanRateWarning(settings, 7.5f), "inside the tested range (no SLAM-only note any more)");
                Assert.IsNull(AdvancedSettings.ScanRateWarning(settings, 5f), "the edges are inside");
                Assert.IsNull(AdvancedSettings.ScanRateWarning(settings, 20f));
                StringAssert.Contains("slower", AdvancedSettings.ScanRateWarning(settings, 25f));
                StringAssert.Contains("seen less often", AdvancedSettings.ScanRateWarning(settings, 2f));
            }
        }

        [Test]
        public void Lidar_ScanRateIsHeldToOneToFiftyHertz()
        {
            Assert.AreEqual(LidarSensor.MinScanRateHz, LidarSensor.ClampScanRate(0f));
            Assert.AreEqual(LidarSensor.MaxScanRateHz, LidarSensor.ClampScanRate(500f));
            Assert.AreEqual(LidarSensor.DefaultScanRateHz, LidarSensor.ClampScanRate(float.NaN));
            Assert.AreEqual(15f, new LidarSensor(true, 8f, 180f, 360, 0.05f, 15f, SensorNoise.Default).ScanRateHz);
            Assert.AreEqual(LidarSensor.DefaultScanRateHz, new LidarSensor(true, 8f, 180f, 360, 0.05f).ScanRateHz);
        }

        [Test]
        public void Odometry_UsesTheRunsNoise()
        {
            var exact = new SensorNoise(); // every error 0
            var odometry = new OdometrySensor();
            odometry.Reset(Vector2.zero, 0f);
            odometry.Measure(new Vector2(0f, 0.2f), 10f, 1f, slam: true, 1f, exact, new RandomProvider(5u), out float forward, out float turn);
            Assert.AreEqual(0.2f, forward, 1e-3f);
            Assert.AreEqual(10f, turn, 1e-4f);

            // The same step with the default noise is not exact (seed 5).
            var noisy = new OdometrySensor();
            noisy.Reset(Vector2.zero, 0f);
            noisy.Measure(new Vector2(0f, 0.2f), 10f, 1f, slam: true, 1f, SensorNoise.Default, new RandomProvider(5u), out float noisyForward, out _);
            Assert.AreNotEqual(forward, noisyForward);
        }

        [Test]
        public void Odometry_DefaultNoiseOverload_MatchesTheOldOne()
        {
            var a = new OdometrySensor();
            var b = new OdometrySensor();
            a.Reset(Vector2.zero, 0f);
            b.Reset(Vector2.zero, 0f);
            var ra = new RandomProvider(9u);
            var rb = new RandomProvider(9u);
            for (int i = 1; i <= 50; i++)
            {
                var p = new Vector2(0.01f * i, 0.02f * i);
                a.Measure(p, i * 0.5f, 0.8f, slam: true, 1.5f, ra, out float fa, out float ta);
                b.Measure(p, i * 0.5f, 0.8f, slam: true, 1.5f, SensorNoise.Default, rb, out float fb, out float tb);
                Assert.AreEqual(fa, fb);
                Assert.AreEqual(ta, tb);
            }
        }

        [Test]
        public void Driver_BlockedTimeout_IsTheRunsSetting()
        {
            var level = TestLevels.NewLevel(SampleLevels.PopulateBlank);
            try
            {
                var writer = new InternalModelWriter(new InternalModelGrid(Vector2.zero, 0.05f));
                var view = new InternalModelView(writer);
                NormalPreload.Run(writer, level, null);

                foreach (float timeout in new[] { 1f, 6f })
                {
                    var driver = new WaypointDriver { BlockedTimeoutSeconds = timeout };
                    var stuck = new RobotPose(Vector2.zero, 0f);
                    driver.SetGoal(new Vector2(0f, 1f), stuck, 0f, view);

                    float t = 0f;
                    while (t <= timeout + 0.1f && driver.Status == GoalStatus.InProgress)
                    {
                        t += 0.02f;
                        driver.Step(new DriveInput(stuck, t, 0.02f, false, 0f, view, 0.17f, 0.65f, 0.35f, 320f), out _, out _);
                    }

                    Assert.AreEqual(GoalStatus.Blocked, driver.Status, $"timeout {timeout}");
                    Assert.Greater(t, timeout - 0.05f, $"timeout {timeout}");
                }
            }
            finally
            {
                Object.DestroyImmediate(level);
            }
        }

        [Test]
        public void SubmapMatcher_MinScore_DefaultsToTheConstant()
        {
            Assert.AreEqual(GlobalSlamConstants.MinScore, new SubmapMatcher().MinScore);
        }

        [Test]
        public void Typing_ParsesNumbersWithOrWithoutAUnit()
        {
            Assert.IsTrue(NumberSettingRow.TryParse("12", out double a)); Assert.AreEqual(12.0, a);
            Assert.IsTrue(NumberSettingRow.TryParse(" 1.5 ", out double b)); Assert.AreEqual(1.5, b);
            Assert.IsTrue(NumberSettingRow.TryParse("12 Hz", out double c)); Assert.AreEqual(12.0, c);
            Assert.IsTrue(NumberSettingRow.TryParse("2.5%", out double d)); Assert.AreEqual(2.5, d);
            Assert.IsTrue(NumberSettingRow.TryParse("-3", out double e)); Assert.AreEqual(-3.0, e);
            Assert.IsTrue(NumberSettingRow.TryParse("1e2", out double f)); Assert.AreEqual(100.0, f);
            Assert.IsFalse(NumberSettingRow.TryParse("", out _));
            Assert.IsFalse(NumberSettingRow.TryParse("abc", out _));
        }

        [Test]
        public void Units_TypedValuesComeBackAsStored()
        {
            foreach (SettingUnit unit in System.Enum.GetValues(typeof(SettingUnit)))
            foreach (float stored in new[] { 0f, 0.0114f, 0.5f, 2.5f, 8f })
                Assert.AreEqual(stored, NumberSettingRow.FromDisplay(unit, NumberSettingRow.ToDisplay(unit, stored)), 1e-5f, $"{unit} {stored}");

            Assert.AreEqual(1.14f, NumberSettingRow.ToDisplay(SettingUnit.Percent, 0.0114f), 1e-5f);
        }
    }
}
