using RobotVacuum.Sim;
using UnityEngine;

namespace RobotVacuum.LevelEditor
{
    /// <summary>
    /// The vacuum's tunable drive and battery settings. <see cref="SimConfig"/> keeps one of these so
    /// changes carry over from run to run and session to session, even though every run builds a fresh robot.
    /// </summary>
    [System.Serializable]
    public sealed class VacuumSettings
    {
        public const float MetresToFeet = 3.28084f;

        public float driveSpeed;
        public float reverseSpeed;
        public float turnSpeed;
        public float batteryCapacity;
        public bool useFeet;

        /// <summary>The body's outline (3.3). Chosen before a run: <see cref="ApplyTo"/> leaves a running robot's shape alone.</summary>
        public VacuumShapeKind shape;

        /// <summary>The values a freshly built robot and battery start with.</summary>
        public static VacuumSettings Defaults() => new VacuumSettings
        {
            driveSpeed = 0.65f,
            reverseSpeed = 0.35f,
            turnSpeed = 320f,
            batteryCapacity = 300f,
            useFeet = true,
            shape = VacuumShapeKind.Round,
        };

        /// <summary>A separate copy, for changing without touching the original.</summary>
        public static VacuumSettings CopyOf(VacuumSettings settings) => settings != null ? (VacuumSettings)settings.MemberwiseClone() : Defaults();

        /// <summary>Reads the settings a robot currently has.</summary>
        public static VacuumSettings From(VacuumRobot robot, Battery battery) => new VacuumSettings
        {
            driveSpeed = robot.DriveSpeedMetersPerSecond,
            reverseSpeed = robot.ReverseSpeedMetersPerSecond,
            turnSpeed = robot.TurnSpeedDegreesPerSecond,
            batteryCapacity = battery != null ? battery.Capacity : 0f,
            shape = robot.ShapeKind,
        };

        /// <summary>
        /// Pushes every setting onto a robot. Setting a different battery life recharges the battery,
        /// so an unchanged life is left alone rather than topping the battery up. The shape is not pushed: this also
        /// runs mid-run (the simulator's Settings menu), and a body can't change shape under way. It is set when
        /// the run is built (<see cref="Sim.SimulationRunner.Options.shape"/>).
        /// </summary>
        public void ApplyTo(VacuumRobot robot, Battery battery)
        {
            robot.SetDriveSpeedMetersPerSecond(driveSpeed);
            robot.SetReverseSpeedMetersPerSecond(reverseSpeed);
            robot.SetTurnSpeedDegreesPerSecond(turnSpeed);

            if (battery != null && !Mathf.Approximately(battery.Capacity, batteryCapacity))
                battery.SetCapacity(batteryCapacity);
        }

        public string FormatSpeed(float metresPerSecond) =>
            useFeet ? $"{metresPerSecond * MetresToFeet:0.00} ft/s" : $"{metresPerSecond:0.00} m/s";

        public static string FormatDuration(float seconds)
        {
            var span = System.TimeSpan.FromSeconds(Mathf.Max(0f, seconds));
            return $"{(int)span.TotalMinutes:00}:{span.Seconds:00}";
        }

        public static string FormatBattery(float currentCharge, float capacity)
        {
            if (currentCharge <= 0f) return "Empty";

            float percent = capacity > 0f ? currentCharge / capacity * 100f : 0f;
            return $"{percent:0}% · {currentCharge:0} units";
        }

        public static bool IsBatteryLow(float currentCharge, float capacity) =>
            capacity > 0f && currentCharge <= capacity * 0.2f;

        public static string FormatCapacity(float capacity) => $"{capacity:0} units";
    }
}
