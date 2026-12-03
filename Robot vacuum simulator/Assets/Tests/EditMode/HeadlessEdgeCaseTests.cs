using System.Linq;
using NUnit.Framework;
using RobotVacuum.Headless;

namespace RobotVacuum.Tests
{
    /// <summary>
    /// Hostile and broken job files (the edge-case review of the headless CLI): misspelled fields, wrong types, nulls,
    /// impossible floor plans, bad seeds and bad command lines are refused with a message, never run on defaults.
    /// </summary>
    public class HeadlessEdgeCaseTests
    {
        const string Box = @"{ ""name"": ""Box"", ""floor"": ""Hardwood"",
            ""outline"": [ {""x"":0,""y"":0}, {""x"":4,""y"":0}, {""x"":4,""y"":3}, {""x"":0,""y"":3} ] }";

        static string Job(string extra = "", string rooms = Box, string plan = "") => @"{
            ""schemaVersion"": 1,
            ""campaignName"": ""edge"",
            ""floorPlans"": [ { ""name"": ""Plan"", ""rooms"": [ " + rooms + @" ], ""robotSpawn"": {""x"":1,""y"":1}" + plan + @" } ],
            ""sweep"": { ""algorithms"": [""RandomBounce""], ""seedStart"": 1, ""seedCount"": 2 }"
            + extra + "}";

        static string[] Refused(string json)
        {
            var job = HeadlessJob.Parse(json, out var errors);
            Assert.IsNull(job, "the job should have been refused");
            Assert.IsNotEmpty(errors);
            return errors.ToArray();
        }

        static HeadlessJob Accepted(string json)
        {
            var job = HeadlessJob.Parse(json, out var errors);
            Assert.IsNotNull(job, string.Join("\n", errors));
            return job;
        }

        static void AnyContains(string[] errors, params string[] parts) =>
            Assert.IsTrue(errors.Any(e => parts.All(e.Contains)), $"no error mentions {string.Join(" + ", parts)}:\n{string.Join("\n", errors)}");

        // ---------------------------------------------------------------- fields and types

        [Test]
        public void MisspelledField_IsRefusedWithAHint()
        {
            AnyContains(Refused(Job(@", ""configuraton"": [ {} ]")), "configuraton", "unknown field", "\"configurations\"");
            AnyContains(Refused(Job(@", ""CampaignId"": ""x""")), "CampaignId", "case-sensitive");
            AnyContains(Refused(Job(@", ""configurations"": [ { ""sensing"": { ""slamm"": true } } ]")), "configurations[0].sensing.slamm", "\"slam\"");
        }

        [Test]
        public void UnderscoreFields_AreNotes()
        {
            Accepted(Job(@", ""_comment"": ""for the reader"", ""configurations"": [ { ""_why"": ""baseline"" } ]"));
        }

        [Test]
        public void WrongTypes_AreRefused()
        {
            AnyContains(Refused(Job(@", ""configurations"": [ { ""sensing"": { ""slam"": ""yes"" } } ]")), "sensing.slam", "true or false");
            AnyContains(Refused(Job(@", ""configurations"": [ { ""sensing"": { ""lidarRayCount"": 10.5 } } ]")), "lidarRayCount", "whole number");
            AnyContains(Refused(Job(@", ""configurations"": [ { ""simulation"": { ""maxSimulatedSeconds"": ""20"" } } ]")), "maxSimulatedSeconds", "a number");
            AnyContains(Refused(Job(@", ""execution"": { ""shardCount"": 3000000000 } ")), "shardCount", "outside");
            AnyContains(Refused(Job().Replace(@"""floorPlans"": [", @"""floorPlans"": ""plans"", ""x_"": [")), "floorPlans", "list");
        }

        [Test]
        public void Nulls_AreRefused()
        {
            AnyContains(Refused(Job(@", ""configurations"": [ null ]")), "configurations[0]", "null");
            AnyContains(Refused(Job(@", ""execution"": null")), "execution", "null");
            AnyContains(Refused(Job(rooms: Box + ", null")), "rooms[1]", "null");
            AnyContains(Refused(Job(rooms: Box.Replace(@"{""x"":0,""y"":3}", @"{""x"":0,""y"":3}, null"))), "outline[4]", "null");
            Accepted(Job(@", ""description"": null"));
        }

        [Test]
        public void DuplicateField_IsRefused()
        {
            AnyContains(Refused(Job(@", ""campaignId"": ""a"", ""campaignId"": ""b""")), "campaignId", "twice");
        }

        [Test]
        public void SyntaxErrors_GiveALineAndColumn()
        {
            AnyContains(Refused("{\n  \"schemaVersion\": 1,\n}"), "line 3", "comma");
            AnyContains(Refused("{ // note\n }"), "comments");
            AnyContains(Refused(Job(@", ""configurations"": [ { ""vacuum"": { ""driveSpeed"": NaN } } ]")), "NaN");
            AnyContains(Refused("[1, 2]"), "one JSON object");
            AnyContains(Refused("{} trailing"), "after the end");
            AnyContains(Refused(new string('[', 5000)), "levels deep");
        }

        [Test]
        public void UnknownFurnitureKind_IsRefused()
        {
            string sofa = @", ""obstacles"": [ { ""name"": ""Thing"", ""kind"": 99, ""center"": {""x"":3,""y"":2}, ""size"": {""x"":0.5,""y"":0.5} } ]";
            AnyContains(Refused(Job(plan: sofa)), "kind", "99", "Sofa");
        }

        [Test]
        public void ToJsonOutput_StillReads()
        {
            // The GUI sends worker jobs made by ToJson: everything JsonUtility writes must pass the strict reading.
            var job = Accepted(Job());
            Accepted(job.ToJson());
        }

        // ---------------------------------------------------------------- seeds

        [Test]
        public void BadSeedCounts_AreRefused()
        {
            AnyContains(Refused(Job().Replace(@"""seedCount"": 2", @"""seedCount"": 0")), "seedCount");
            AnyContains(Refused(Job().Replace(@"""seedCount"": 2", @"""seedCount"": -3")), "seedCount");
            AnyContains(Refused(Job().Replace(@"""seedStart"": 1", @"""seedStart"": 2147483647")), "largest seed");
            Assert.AreEqual(2, Accepted(Job().Replace(@"""seedCount"": 2", @"""seedCount"": 0, ""seeds"": [4, 9]")).runs.Count,
                "explicit seeds make seedCount irrelevant");
        }

        // ---------------------------------------------------------------- floor plans

        [Test]
        public void ImpossibleFloorPlans_AreRefused()
        {
            AnyContains(Refused(Job(rooms: @"{ ""name"": ""Bow"", ""outline"": [ {""x"":0,""y"":0}, {""x"":4,""y"":3}, {""x"":4,""y"":0}, {""x"":0,""y"":3} ] }")),
                "Bow", "crosses");
            AnyContains(Refused(Job(rooms: @"{ ""name"": ""Line"", ""outline"": [ {""x"":0,""y"":0}, {""x"":1,""y"":0}, {""x"":2,""y"":0} ] }")),
                "Line", "no area");
            AnyContains(Refused(Job(rooms: Box + @", { ""name"": ""Stub"", ""outline"": [ {""x"":0,""y"":0}, {""x"":1,""y"":0} ] }")),
                "Stub", "at least 3");
            AnyContains(Refused(Job(plan: @", ""wallThickness"": -1")), "wallThickness");
            AnyContains(Refused(Job(plan: @", ""wallThickness"": 0")), "wallThickness");
            AnyContains(Refused(Job(plan: @", ""doorways"": [ { ""roomA"": 0, ""roomB"": -5, ""center"": {""x"":4,""y"":1}, ""width"": 0.9 } ]")),
                "roomB", "-5");
            AnyContains(Refused(Job(plan: @", ""doorways"": [ { ""roomA"": 0, ""roomB"": -1, ""center"": {""x"":4,""y"":1}, ""width"": -2 } ]")),
                "width");
            AnyContains(Refused(Job(plan: @", ""obstacles"": [ { ""name"": ""Neg"", ""kind"": 5, ""center"": {""x"":2,""y"":1}, ""size"": {""x"":-2,""y"":1} } ]")),
                "Neg", "size");
            AnyContains(Refused(Job(rooms: Box.Replace(@"{""x"":4,""y"":0}", @"{""x"":40000,""y"":0}"))), "too far");
        }

        [Test]
        public void RepeatedCorners_AreStillAccepted()
        {
            Accepted(Job(rooms: Box.Replace(@"{""x"":0,""y"":0},", @"{""x"":0,""y"":0}, {""x"":0,""y"":0}, {""x"":0,""y"":0},")));
        }

        [Test]
        public void OddFloorPlans_RunWithWarnings()
        {
            var overlapping = Accepted(Job(rooms: Box + ", " + Box.Replace("\"Box\"", "\"Copy\"")));
            Assert.IsTrue(overlapping.warnings.Any(w => w.Contains("overlap")), string.Join("\n", overlapping.warnings));
            Assert.AreEqual(overlapping.warnings.Count, overlapping.planWarnings[0].Count);

            var tiny = Accepted(Job(rooms: Box + @", { ""name"": ""Closet"", ""outline"": [ {""x"":10,""y"":10}, {""x"":10.05,""y"":10}, {""x"":10.05,""y"":10.05}, {""x"":10,""y"":10.05} ] }"));
            Assert.IsTrue(tiny.warnings.Any(w => w.Contains("Closet") && w.Contains("smaller than the vacuum")), string.Join("\n", tiny.warnings));

            var huge = Accepted(Job(rooms: @"{ ""name"": ""Hall"", ""outline"": [ {""x"":0,""y"":0}, {""x"":500,""y"":0}, {""x"":500,""y"":500}, {""x"":0,""y"":500} ] }"));
            Assert.IsTrue(huge.warnings.Any(w => w.Contains("million grid cells")), string.Join("\n", huge.warnings));

            Assert.IsEmpty(Accepted(Job()).warnings, "an ordinary plan has no warnings");
        }

        // ---------------------------------------------------------------- resume fingerprint

        [Test]
        public void Fingerprint_FollowsWhatDecidesResults()
        {
            string baseline = Job(@", ""campaignId"": ""fp""");
            string fingerprint = Accepted(baseline).Fingerprint();
            Assert.AreEqual(fingerprint, Accepted(baseline).Fingerprint(), "same file, same fingerprint");
            Assert.AreEqual(fingerprint, Accepted(baseline.Replace(@"""campaignName"": ""edge""", @"""campaignName"": ""renamed""")).Fingerprint(),
                "a new name doesn't change the results");
            Assert.AreNotEqual(fingerprint, Accepted(Job(@", ""campaignId"": ""fp"", ""configurations"": [ { ""vacuum"": { ""driveSpeed"": 2 } } ]")).Fingerprint());
            Assert.AreNotEqual(fingerprint, Accepted(baseline.Replace(@"""seedCount"": 2", @"""seedCount"": 3")).Fingerprint());
        }

        // ---------------------------------------------------------------- command line

        [Test]
        public void BadCommandLineValues_AreErrors()
        {
            Assert.IsNotEmpty(HeadlessArgs.Parse(new[] { "app", "-configPath", "j.json", "-shardIndex", "abc" }).errors);
            Assert.IsNotEmpty(HeadlessArgs.Parse(new[] { "app", "-configPath", "j.json", "-shardIndex", "-3" }).errors);
            Assert.IsNotEmpty(HeadlessArgs.Parse(new[] { "app", "-configPath", "j.json", "-shardCount", "-1" }).errors);
            Assert.IsNotEmpty(HeadlessArgs.Parse(new[] { "app", "-configPath", "j.json", "-shardCount" }).errors);
            var noPath = HeadlessArgs.Parse(new[] { "app", "-configPath", "-logFile", "x" });
            Assert.IsNotEmpty(noPath.errors);
            Assert.IsTrue(noPath.configPathGiven, "a -configPath with no path is still a (refused) headless job, not a GUI launch");
            Assert.IsFalse(HeadlessArgs.Parse(new[] { "app" }).configPathGiven);

            var good = HeadlessArgs.Parse(new[] { "app", "-configPath", "j.json", "-shardIndex", "0", "-shardCount", "4", "-logFile", "-" });
            Assert.IsEmpty(good.errors);
            Assert.AreEqual(4, good.shardCount);
        }
    }
}
