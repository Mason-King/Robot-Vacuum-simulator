using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using RobotVacuum.Level;
using RobotVacuum.Sim;
using RobotVacuum.Sim.Control;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace RobotVacuum.Tests
{
    /// <summary>
    /// Every Advanced setting, and the Vacuum panel's cleaning values, must not crash the simulator at any value:
    /// each is set (straight into the run settings, bypassing the screen's clamping) to its minimum, its maximum, its
    /// default, a value below the minimum and one above the maximum, and a short headless run is played on a small
    /// room with a cat and a small battery (so the robot also heads home within the run). A run passes when the
    /// simulation threw nothing, no fault was recorded, nothing was logged as an error, the robot's believed position
    /// stayed a real number, and simulated time moved. Lidar and Navigation settings run in both Normal and SLAM;
    /// Sensor noise and SLAM settings in SLAM only.
    /// </summary>
    [Category("Stress")]
    public class AdvancedSettingsRunTests
    {
        const float RunSeconds = 40f;          // simulated
        const float RealTimeoutSeconds = 90f;  // wall clock, per run
        const float SmallBattery = 20f;        // work units: about 15 m of driving, so homing happens in the run

        LevelData level;
        string root;
        SimulationSession session;

        [SetUp]
        public void SetUp()
        {
            level = ScriptableObject.CreateInstance<LevelData>();
            level.hideFlags = HideFlags.DontSave;
            level.name = "Advanced settings test";
            SampleLevels.PopulateBlank(level); // 4 × 3 m room, the robot in the middle
            level.Obstacles.Add(new Obstacle
            {
                name = "Test cat",
                kind = ObstacleKind.Cat,
                center = new Vector2(1.2f, 0.7f),
                size = Obstacle.DefaultSize(ObstacleKind.Cat),
                blocksVacuum = true,
            });

            root = Path.Combine(Path.GetTempPath(), "RobotVacuumAdvancedSettingsTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            RunArtifacts.RootOverride = root;
            RunArtifacts.SaveImages = false;
            RunArtifacts.SaveModelFile = false;
        }

        [TearDown]
        public void TearDown()
        {
            session?.Close();
            session = null;
            SimulationSession.Active?.Close();
            RunArtifacts.RootOverride = null;
            RunArtifacts.SaveImages = true;
            RunArtifacts.SaveModelFile = true;
            if (level != null) Object.DestroyImmediate(level);
            try
            {
                if (root != null && Directory.Exists(root)) Directory.Delete(root, true);
            }
            catch (IOException)
            {
                // A file still open is left for the OS to clear; it doesn't affect the result.
            }
        }

        // ---- the cases ------------------------------------------------------------------------------------------

        static IEnumerable<NumberSetting> AllNumbers() => AdvancedSettings.Numbers.Concat(AdvancedSettings.VacuumNumbers);

        static bool SlamOnly(NumberSetting number) =>
            number.Group == AdvancedSettings.NoiseGroup || number.Group == AdvancedSettings.SlamGroup;

        static float BelowMin(NumberSetting setting) => setting.Min > 0f ? setting.Min * 0.5f : setting.Min - 1f;
        static float AboveMax(NumberSetting setting) => setting.Max * 2f + 1f;

        public static IEnumerable<TestCaseData> NumberCases()
        {
            foreach (var number in AllNumbers())
            {
                var values = new (string label, float value)[]
                {
                    ("min", number.Min),
                    ("max", number.Max),
                    ("default", number.Default),
                    ("below min", BelowMin(number)),
                    ("above max", AboveMax(number)),
                };
                foreach (bool slam in SlamOnly(number) ? new[] { true } : new[] { false, true })
                foreach (var (label, value) in values)
                    yield return new TestCaseData(number.Id, value, slam).Returns(null) // [UnityTest] cases must expect null
                        .SetName($"{number.Id} {label} {value.ToString(System.Globalization.CultureInfo.InvariantCulture)} ({(slam ? "SLAM" : "Normal")})");
            }
        }

        public static IEnumerable<TestCaseData> SwitchCases()
        {
            foreach (var toggle in AdvancedSettings.Switches)
            foreach (bool slam in new[] { false, true })
            foreach (bool value in new[] { false, true })
                yield return new TestCaseData(toggle.Id, value, slam).Returns(null)
                    .SetName($"{toggle.Id} {(value ? "on" : "off")} ({(slam ? "SLAM" : "Normal")})");
        }

        public static IEnumerable<TestCaseData> QualityCases()
        {
            foreach (PoseCorrectionQuality quality in Enum.GetValues(typeof(PoseCorrectionQuality)))
                yield return new TestCaseData(quality).Returns(null).SetName($"slamCorrectionQuality {quality} (SLAM)");
        }

        // ---- the tests --------------------------------------------------------------------------------------------

        [UnityTest, TestCaseSource(nameof(NumberCases))]
        public IEnumerator Number_RunDoesNotCrash(string id, float value, bool slam)
        {
            var number = AllNumbers().First(n => n.Id == id);
            var settings = Settings(slam);
            number.Set(settings, value);
            yield return Run(settings, $"{id} = {value}");
        }

        [UnityTest, TestCaseSource(nameof(SwitchCases))]
        public IEnumerator Switch_RunDoesNotCrash(string id, bool value, bool slam)
        {
            var toggle = AdvancedSettings.Switches.First(s => s.Id == id);
            var settings = Settings(slam);
            toggle.Set(settings, value);
            yield return Run(settings, $"{id} = {value}");
        }

        [UnityTest, TestCaseSource(nameof(QualityCases))]
        public IEnumerator CorrectionQuality_RunDoesNotCrash(PoseCorrectionQuality quality)
        {
            var settings = Settings(slam: true);
            settings.slamCorrectionQuality = quality;
            yield return Run(settings, $"slamCorrectionQuality = {quality}");
        }

        /// <summary>Every Advanced number at its maximum at once, then every one at its minimum, in SLAM.</summary>
        [UnityTest]
        public IEnumerator AllAtTheirLimits_RunsDoNotCrash()
        {
            foreach (bool high in new[] { true, false })
            {
                var settings = Settings(slam: true);
                foreach (var number in AllNumbers()) number.Set(settings, high ? number.Max : number.Min);
                yield return Run(settings, high ? "every number at its maximum" : "every number at its minimum");
                session?.Close();
                session = null;
            }
        }

        // ---- running --------------------------------------------------------------------------------------------

        static RunSettings Settings(bool slam) => new RunSettings
        {
            randomSeed = false,
            seed = 7,
            slam = slam,
            algorithmId = slam ? AlgorithmCatalog.Entries.First(e => e.SupportsSlam).Id : AlgorithmCatalog.RandomBounceId,
            batteryCapacity = SmallBattery,
            maxSimulatedSeconds = RunSeconds,
            logAlgorithmDecisions = false,
        };

        IEnumerator Run(RunSettings settings, string what)
        {
            Assert.IsTrue(SimulationSession.TryStart(level, settings, headless: true, out session, out string error),
                $"{what}: the run didn't start: {error}");

            var brain = session.Runner != null ? session.Runner.Brain : null;
            Assert.IsNotNull(brain, $"{what}: no controller");

            float started = Time.realtimeSinceStartup;
            while (session.State == SimulationSession.Phase.Running && session.SimulatedSeconds < RunSeconds)
            {
                if (Time.realtimeSinceStartup - started > RealTimeoutSeconds)
                    Assert.Fail($"{what}: only {session.SimulatedSeconds:F1} of {RunSeconds:F0} simulated seconds after {RealTimeoutSeconds:F0} s");
                yield return null;
            }

            Assert.IsNull(brain.SimException, $"{what}: the simulation threw: {brain.SimException}");
            var fault = session.LastFault;
            Assert.IsNull(fault, fault == null ? null : $"{what}: fault {fault.kind} in {fault.call}: {fault.message}");
            Assert.Greater(session.SimulatedSeconds, 1f, $"{what}: simulated time didn't move");

            var pose = brain.BelievedPose;
            Assert.IsFalse(float.IsNaN(pose.position.x) || float.IsNaN(pose.position.y) || float.IsNaN(pose.heading) ||
                           float.IsInfinity(pose.position.x) || float.IsInfinity(pose.position.y),
                $"{what}: believed pose {pose.position} {pose.heading}");
            if (session.Settings != null)
                Assert.IsTrue(session.Settings.lidarEnabled || !session.Settings.slam, $"{what}: SLAM ran with the lidar off");

            session.Close();
            session = null;
        }
    }
}
