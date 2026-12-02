using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace RobotVacuum.LevelEditor
{
    /// <summary>The orders the Analysis page's list of runs and batches can be sorted in.</summary>
    public enum AnalysisSortOrder
    {
        Newest,
        Oldest,
        HousePlan,
        Algorithm,
        Coverage,
        RunTime,
        BatteryUsed,
        Source,
    }

    /// <summary>
    /// Sorting the Analysis list. A batch is placed by its best algorithm (the highest mean coverage, the one whose
    /// number its row shows): under that algorithm, and by that algorithm's mean coverage, time or battery. Ties, and
    /// everything within a group, go newest first.
    /// </summary>
    public static class AnalysisSort
    {
        public static readonly IReadOnlyList<AnalysisSortOrder> Orders = (AnalysisSortOrder[])Enum.GetValues(typeof(AnalysisSortOrder));

        public static string Label(AnalysisSortOrder order) => order switch
        {
            AnalysisSortOrder.Newest => "Newest first",
            AnalysisSortOrder.Oldest => "Oldest first",
            AnalysisSortOrder.HousePlan => "House plan",
            AnalysisSortOrder.Algorithm => "Algorithm",
            AnalysisSortOrder.Coverage => "Coverage (highest)",
            AnalysisSortOrder.RunTime => "Run time (shortest)",
            AnalysisSortOrder.BatteryUsed => "Battery used (least)",
            AnalysisSortOrder.Source => "Source",
            _ => order.ToString(),
        };

        /// <summary>True for the orders the list shows under a heading per group (house plan, algorithm, source).</summary>
        public static bool IsGrouped(AnalysisSortOrder order) =>
            order == AnalysisSortOrder.HousePlan || order == AnalysisSortOrder.Algorithm || order == AnalysisSortOrder.Source;

        /// <summary>What a row is sorted by, worked out once per row.</summary>
        public sealed class Key
        {
            public CompareSource source;
            public DateTime finished;
            public string plan;
            public string algorithm;
            public double coverage;
            public double seconds;
            public double battery;
            public int sourceRank;
            public string sourceLabel;

            /// <summary>The heading this row goes under for a grouped order, else null.</summary>
            public string Group(AnalysisSortOrder order) => order switch
            {
                AnalysisSortOrder.HousePlan => plan,
                AnalysisSortOrder.Algorithm => algorithm,
                AnalysisSortOrder.Source => sourceLabel,
                _ => null,
            };
        }

        // A batch's numbers come from its statistics: worked out once per loaded batch, not on every rebuild of the list.
        static readonly ConditionalWeakTable<BatchResult, Key> batchKeys = new ConditionalWeakTable<BatchResult, Key>();

        public static Key KeyOf(CompareSource source)
        {
            if (source.batch != null) return batchKeys.GetValue(source.batch, _ => Compute(source));
            return Compute(source);
        }

        static Key Compute(CompareSource source)
        {
            var key = new Key { source = source, plan = Named(source.LevelName, "Unnamed floor plan") };
            string origin;
            if (source.single != null)
            {
                var run = source.single;
                key.finished = run.FinishedAt;
                key.algorithm = run.AlgorithmName;
                key.coverage = run.coveragePercent;
                key.seconds = run.durationSeconds;
                key.battery = run.batteryUsed;
                origin = run.source;
            }
            else
            {
                var batch = source.batch;
                key.finished = batch.FinishedAt;
                var summaries = BatchStats.Summarise(batch.Reports());
                var best = summaries.Count > 0 ? summaries[0] : null;
                key.algorithm = best?.name;
                key.coverage = best != null && best.coverage.count > 0 ? best.coverage.mean : double.NaN;
                key.seconds = best != null && best.seconds.count > 0 ? best.seconds.mean : double.NaN;
                key.battery = best != null && best.batteryUsed.count > 0 ? best.batteryUsed.mean : double.NaN;
                origin = batch.source;
            }
            key.algorithm = Named(key.algorithm, "Unknown algorithm");
            (key.sourceRank, key.sourceLabel) = origin switch
            {
                "headless" => (1, "Headless"),
                "cloud" => (2, "Cloud"),
                "network" => (3, "Network"),
                _ => (0, "This computer"),
            };
            return key;
        }

        /// <summary>The rows in <paramref name="order"/>.</summary>
        public static List<Key> Sort(IEnumerable<CompareSource> sources, AnalysisSortOrder order)
        {
            var keys = new List<Key>();
            foreach (var source in sources) keys.Add(KeyOf(source));
            // List.Sort isn't stable: fall back to the id so equal rows keep one order between rebuilds.
            keys.Sort((a, b) =>
            {
                int c = Compare(a, b, order);
                if (c == 0 && order != AnalysisSortOrder.Newest && order != AnalysisSortOrder.Oldest) c = b.finished.CompareTo(a.finished);
                return c != 0 ? c : string.CompareOrdinal(a.source.Id, b.source.Id);
            });
            return keys;
        }

        static int Compare(Key a, Key b, AnalysisSortOrder order) => order switch
        {
            AnalysisSortOrder.Oldest => a.finished.CompareTo(b.finished),
            AnalysisSortOrder.HousePlan => Text(a.plan, b.plan),
            AnalysisSortOrder.Algorithm => Text(a.algorithm, b.algorithm),
            AnalysisSortOrder.Coverage => Number(a.coverage, b.coverage, descending: true),
            AnalysisSortOrder.RunTime => Number(a.seconds, b.seconds),
            AnalysisSortOrder.BatteryUsed => Number(a.battery, b.battery),
            AnalysisSortOrder.Source => a.sourceRank.CompareTo(b.sourceRank),
            _ => b.finished.CompareTo(a.finished),
        };

        // A batch whose every trial failed has no mean: it goes last whichever way the numbers run.
        static int Number(double a, double b, bool descending = false)
        {
            bool aMissing = double.IsNaN(a), bMissing = double.IsNaN(b);
            if (aMissing || bMissing) return aMissing.CompareTo(bMissing);
            return descending ? b.CompareTo(a) : a.CompareTo(b);
        }

        static int Text(string a, string b) => string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);

        static string Named(string name, string fallback) => string.IsNullOrWhiteSpace(name) ? fallback : name.Trim();
    }
}
