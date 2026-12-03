using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using RobotVacuum.LevelEditor;
using UnityEngine;

namespace RobotVacuum.Tests
{
    /// <summary>Moving the data folder and preferences of the app's old name ("Robot vacuum simulator") to VACSim.</summary>
    public class AppDataMigrationTests
    {
        string root, old, current;

        [SetUp]
        public void SetUp()
        {
            root = Path.Combine(Path.GetTempPath(), "vacsim-rename-" + Guid.NewGuid().ToString("N"));
            old = Path.Combine(root, AppDataMigration.OldProductName);
            current = Path.Combine(root, "VACSim");
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
        }

        [Test]
        public void EverythingMoves_AndTheOldFolderGoes()
        {
            Write(Path.Combine(old, "RunHistory.json"), "history");
            Write(Path.Combine(old, "Levels", "ranch.json"), "ranch");
            Write(Path.Combine(old, "Runs", "abc", "summary.json"), "run");

            var left = new List<string>();
            int moved = AppDataMigration.MoveContents(old, current, left);

            CollectionAssert.IsEmpty(left);
            Assert.AreEqual(3, moved, "two folders and a file, each moved whole");
            Assert.AreEqual("history", File.ReadAllText(Path.Combine(current, "RunHistory.json")));
            Assert.AreEqual("ranch", File.ReadAllText(Path.Combine(current, "Levels", "ranch.json")));
            Assert.AreEqual("run", File.ReadAllText(Path.Combine(current, "Runs", "abc", "summary.json")));
            Assert.IsFalse(Directory.Exists(old));
        }

        [Test]
        public void FoldersBothHave_AreMerged_AndNothingIsOverwritten()
        {
            Write(Path.Combine(old, "Levels", "ranch.json"), "old ranch");
            Write(Path.Combine(old, "Levels", "bungalow.json"), "bungalow");
            Write(Path.Combine(old, "Player.log"), "old log");
            Write(Path.Combine(current, "Levels", "ranch.json"), "new ranch"); // made under the new name already
            Write(Path.Combine(current, "Player.log"), "new log");             // Unity writes this before any code runs

            var left = new List<string>();
            AppDataMigration.MoveContents(old, current, left);

            CollectionAssert.IsEmpty(left);
            Assert.AreEqual("new ranch", File.ReadAllText(Path.Combine(current, "Levels", "ranch.json")));
            Assert.AreEqual("old ranch", File.ReadAllText(Path.Combine(current, "Levels", "ranch" + AppDataMigration.ConflictSuffix + ".json")));
            Assert.AreEqual("bungalow", File.ReadAllText(Path.Combine(current, "Levels", "bungalow.json")));
            Assert.AreEqual("new log", File.ReadAllText(Path.Combine(current, "Player.log")));
            Assert.AreEqual("old log", File.ReadAllText(Path.Combine(current, "Player" + AppDataMigration.ConflictSuffix + ".log")));
            Assert.IsFalse(Directory.Exists(old), "emptied, so removed");
        }

        [Test]
        public void NoOldFolder_DoesNothing()
        {
            Assert.AreEqual(0, AppDataMigration.MoveContents(old, current, new List<string>()));
            Assert.IsFalse(Directory.Exists(current));
        }

        [Test]
        public void TheSameFolder_IsLeftAlone()
        {
            Write(Path.Combine(old, "RunHistory.json"), "history");
            Assert.AreEqual(0, AppDataMigration.MoveContents(old, old + Path.DirectorySeparatorChar, new List<string>()));
            Assert.IsTrue(File.Exists(Path.Combine(old, "RunHistory.json")));
        }

        [Test]
        public void Preferences_AreCopied_WithoutReplacingNewOnes()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor) Assert.Ignore("Preferences live in the registry on Windows only.");
            string key = @"Software\RobotVacuumTests\" + Guid.NewGuid().ToString("N");
            string from = key + @"\" + AppDataMigration.OldProductName, to = key + @"\VACSim";
            try
            {
                AppDataMigration.Registry.SetBinary(from, "RobotVacuum.SimConfig_h1", Encoding.UTF8.GetBytes("{\"old\":true}\0"));
                AppDataMigration.Registry.SetBinary(from, "RobotVacuum.InterfaceSize_h2", new byte[] { 1, 2, 3, 4 });
                AppDataMigration.Registry.SetBinary(to, "RobotVacuum.InterfaceSize_h2", new byte[] { 9 }); // already set under the new name

                Assert.AreEqual(1, AppDataMigration.Registry.CopyMissingValues(from, to));
                Assert.AreEqual("{\"old\":true}\0", Encoding.UTF8.GetString(AppDataMigration.Registry.GetBinary(to, "RobotVacuum.SimConfig_h1")));
                CollectionAssert.AreEqual(new byte[] { 9 }, AppDataMigration.Registry.GetBinary(to, "RobotVacuum.InterfaceSize_h2"));
                Assert.IsNotNull(AppDataMigration.Registry.GetBinary(from, "RobotVacuum.SimConfig_h1"), "the old key is left as it was");
                Assert.AreEqual(0, AppDataMigration.Registry.CopyMissingValues(from, to), "a second copy finds nothing new");
            }
            finally
            {
                AppDataMigration.Registry.DeleteTree(@"Software\RobotVacuumTests");
            }
        }

        [Test]
        public void NoOldPreferences_CopyNothing()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor) Assert.Ignore("Preferences live in the registry on Windows only.");
            Assert.AreEqual(0, AppDataMigration.Registry.CopyMissingValues(@"Software\RobotVacuumTests\" + Guid.NewGuid().ToString("N"), @"Software\RobotVacuumTests\unused"));
        }
    }
}
