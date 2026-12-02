using System;
using System.Globalization;
using RobotVacuum.Network;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace RobotVacuum.Headless
{
    /// <summary>
    /// The headless entry hook (SDD 2.1, 2.5; requirement 2.17). Launched normally, the executable boots the
    /// GUI and this does nothing. Launched with <c>-configPath &lt;job.json&gt;</c> it switches the process into a
    /// headless job: the GUI scene is switched off before any of its Start methods run, a
    /// <see cref="HeadlessJobRunner"/> runs the job's simulations, writes the results, and the process exits.
    ///
    /// Command line:
    /// <code>
    ///   RobotVacuum -batchmode -nographics -configPath job.json [-outputPath dir]
    ///               [-shardIndex i] [-shardCount n] [-validateOnly] [-noResume] [-logFile -]
    /// </code>
    /// -shardIndex falls back to AWS_BATCH_JOB_ARRAY_INDEX, -shardCount to VACUUM_SHARD_COUNT and then the job
    /// file's execution.shardCount. A Linux Dedicated Server build is always batchmode with no graphics device,
    /// so it qualifies without the two flags.
    ///
    /// Exit codes: 0 every run succeeded, 10 the job finished but some runs failed (see results.json),
    /// 2 the job file or arguments were rejected, 1 the job crashed.
    ///
    /// Worker mode (requirement 3.9) instead of a job: <c>-batchmode -nographics -worker [-workerPort 47815]
    /// [-workerProcesses N] [-workerPairMinutes M]</c> listens for paired PCs and runs their jobs as headless child
    /// processes of this same executable (<see cref="WorkerHost"/>).
    /// </summary>
    public static class HeadlessBootstrap
    {
        public const int ExitOk = 0;
        public const int ExitCrashed = 1;
        public const int ExitInvalid = 2;
        public const int ExitSomeRunsFailed = 10;

        /// <summary>True when this process was launched as a headless job or a worker. GUI code can check it to stay out of the way.</summary>
        public static bool IsHeadlessJob { get; private set; }

        /// <summary>True when this process was launched as a network worker (-worker).</summary>
        public static bool IsWorker { get; private set; }

        public static HeadlessArgs Args { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Boot()
        {
            var args = HeadlessArgs.Parse(Environment.GetCommandLineArgs());
            if (!args.configPathGiven && !args.worker) return; // a normal GUI launch

            IsHeadlessJob = true;
            IsWorker = args.worker;
            Args = args;

            // Keep the log readable in CloudWatch: stack traces only for real problems.
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);

            SceneManager.sceneLoaded += OnFirstSceneLoaded;
        }

        // Runs after the boot scene's Awake/OnEnable but before any Start, which is where the GUI builds itself.
        static void OnFirstSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            SceneManager.sceneLoaded -= OnFirstSceneLoaded;
            foreach (var root in scene.GetRootGameObjects()) root.SetActive(false);

            if (!IsHeadlessProcess())
            {
                // SDD 2.1: refuse -configPath without -batchmode -nographics, so a job can never quietly run
                // with rendering on and be mistaken for a headless result.
                Debug.LogError("[headless] -configPath or -worker was given without -batchmode -nographics. Refusing to start. " +
                               "Launch as: <exe> -batchmode -nographics -configPath <job.json>, or <exe> -batchmode -nographics -worker");
                Application.Quit(ExitInvalid);
                return;
            }

            if (Args.worker && Args.configPathGiven)
            {
                Debug.LogError("[headless] -worker and -configPath can't be used together: a worker receives its jobs over the network.");
                Application.Quit(ExitInvalid);
                return;
            }

            if (Args.worker && Args.errors.Count > 0)
            {
                foreach (string error in Args.errors) Debug.LogError($"[headless] {error}");
                Application.Quit(ExitInvalid);
                return;
            }

            if (Args.worker)
            {
                var workerHost = new GameObject("Network Worker");
                UnityEngine.Object.DontDestroyOnLoad(workerHost);
                workerHost.AddComponent<WorkerHost>().Begin(Args);
                return;
            }

            var host = new GameObject("Headless Job");
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.AddComponent<HeadlessJobRunner>().Begin(Args);
        }

        static bool IsHeadlessProcess()
        {
            if (!Application.isBatchMode) return false;
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return true;
            foreach (string arg in Environment.GetCommandLineArgs())
                if (string.Equals(arg, "-nographics", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // Statics survive entering Play Mode when domain reload is off.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            SceneManager.sceneLoaded -= OnFirstSceneLoaded;
            IsHeadlessJob = false;
            IsWorker = false;
            Args = null;
        }
    }

    /// <summary>The headless job's command-line arguments.</summary>
    public sealed class HeadlessArgs
    {
        public string configPath;

        /// <summary>-configPath was on the command line, even without a usable path after it: still a headless job (refused).</summary>
        public bool configPathGiven;

        public string outputPath;
        public int shardIndex = -1;
        public int shardCount;
        public bool validateOnly;
        public bool resume = true;

        public bool worker;
        public int workerPort;
        public int workerProcesses;
        public int workerPairMinutes = -1; // -1: open pairing for 10 minutes when started by hand, not when started from Settings
        public int workerParentPid;

        /// <summary>
        /// Our own flags given a missing or unusable value (-shardIndex abc, -shardCount -1). A job or worker with any of
        /// these is refused (exit 2) rather than run with the flag ignored, which would make every shard run every run.
        /// </summary>
        public readonly System.Collections.Generic.List<string> errors = new System.Collections.Generic.List<string>();

        public static HeadlessArgs Parse(string[] argv)
        {
            var args = new HeadlessArgs();
            for (int i = 0; i < argv.Length; i++)
            {
                string flag = argv[i];
                string value = i + 1 < argv.Length ? argv[i + 1] : null;

                if (Is(flag, "-configPath")) { args.configPathGiven = true; args.configPath = Text(args, flag, value, ref i) ?? args.configPath; }
                else if (Is(flag, "-outputPath")) args.outputPath = Text(args, flag, value, ref i) ?? args.outputPath;
                else if (Is(flag, "-shardIndex")) args.shardIndex = Whole(args, flag, value, 0, 9999, args.shardIndex, ref i);
                else if (Is(flag, "-shardCount")) args.shardCount = Whole(args, flag, value, 1, 10000, args.shardCount, ref i);
                else if (Is(flag, "-validateOnly")) args.validateOnly = true;
                else if (Is(flag, "-noResume")) args.resume = false;
                else if (Is(flag, "-worker")) args.worker = true;
                else if (Is(flag, "-workerPort")) args.workerPort = Whole(args, flag, value, 1, 65535, args.workerPort, ref i);
                else if (Is(flag, "-workerProcesses")) args.workerProcesses = Whole(args, flag, value, 1, 256, args.workerProcesses, ref i);
                else if (Is(flag, "-workerPairMinutes")) args.workerPairMinutes = Whole(args, flag, value, 0, 100000, args.workerPairMinutes, ref i);
                else if (Is(flag, "-workerParentPid")) args.workerParentPid = Whole(args, flag, value, 1, int.MaxValue, args.workerParentPid, ref i);
            }

            if (args.shardIndex < 0 && TryInt(Environment.GetEnvironmentVariable("AWS_BATCH_JOB_ARRAY_INDEX"), out int envIndex) && envIndex >= 0)
                args.shardIndex = envIndex;
            if (args.shardCount <= 0 && TryInt(Environment.GetEnvironmentVariable("VACUUM_SHARD_COUNT"), out int envCount) && envCount > 0)
                args.shardCount = envCount;

            return args;
        }

        static string Text(HeadlessArgs args, string flag, string value, ref int i)
        {
            if (string.IsNullOrWhiteSpace(value) || (value.StartsWith("-") && value.Length > 1 && char.IsLetter(value[1])))
            {
                args.errors.Add($"{flag} needs a path after it.");
                return null;
            }
            i++;
            return value;
        }

        static int Whole(HeadlessArgs args, string flag, string value, int min, int max, int fallback, ref int i)
        {
            if (!TryInt(value, out int number))
            {
                args.errors.Add(value == null || (value.StartsWith("-") && !TryInt(value, out _))
                    ? $"{flag} needs a whole number after it."
                    : $"{flag} \"{value}\" is not a whole number.");
                if (value != null && !value.StartsWith("-")) i++;
                return fallback;
            }
            i++;
            if (number < min || number > max)
            {
                args.errors.Add($"{flag} {number} is outside {min}-{max}.");
                return fallback;
            }
            return number;
        }

        static bool Is(string arg, string flag) => string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase);

        static bool TryInt(string text, out int value) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}
