using System;
using System.IO;
using UnityEngine;

namespace RobotVacuum.LevelEditor
{
    /// <summary>
    /// The app launched to show a headless campaign's results: <c>RobotVacuum.exe -openResults &lt;campaign folder&gt;</c>,
    /// as vacuumctl offers when a batch finishes. The start screen imports the folder and opens it in Analysis.
    /// </summary>
    public static class ResultsLaunch
    {
        public const string Flag = "-openResults";

        static bool taken;

        /// <summary>The folder this launch was asked to open, once per process (coming back to the start screen doesn't import it again).</summary>
        public static string Take()
        {
            if (taken) return null;
            taken = true;
            return Parse(Environment.GetCommandLineArgs());
        }

        /// <summary>The full path after <see cref="Flag"/>, or null when it isn't there or has no value.</summary>
        public static string Parse(string[] args)
        {
            if (args == null) return null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (!string.Equals(args[i], Flag, StringComparison.OrdinalIgnoreCase)) continue;
                string value = args[i + 1];
                if (string.IsNullOrWhiteSpace(value) || value.StartsWith("-", StringComparison.Ordinal)) return null;
                try { return Path.GetFullPath(value.Trim().Trim('"')); }
                catch (Exception) { return null; }
            }
            return null;
        }

        // Statics survive entering Play Mode when domain reload is off.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => taken = false;
    }
}
