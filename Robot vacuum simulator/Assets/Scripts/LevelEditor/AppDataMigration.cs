using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace RobotVacuum.LevelEditor
{
    /// <summary>
    /// The app was called "Robot vacuum simulator" before it was VACSim. Unity names the data folder
    /// (AppData\LocalLow\DefaultCompany\&lt;name&gt;) and the saved preferences (the registry key
    /// Software\DefaultCompany\&lt;name&gt;) after the product name, so on the first start under the new name this moves the
    /// old folder's contents into the new one and copies the old preferences across. Nothing is deleted: a file the new
    /// folder already has (Unity's own Player.log, say) is moved in beside it with "(from Robot vacuum simulator)" in its
    /// name, and the old registry key is left as it was.
    /// </summary>
    public static class AppDataMigration
    {
        public const string OldProductName = "Robot vacuum simulator";
        public const string ConflictSuffix = " (from " + OldProductName + ")";

        // Set in the new preferences once the old ones are copied, so they're copied once.
        const string PrefsCopiedKey = "RobotVacuum.PrefsCopiedFromOldName";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void MigrateOnStart()
        {
            if (Application.productName == OldProductName) return;
            try
            {
                string current = Application.persistentDataPath;
                string old = Path.Combine(Path.GetDirectoryName(current) ?? string.Empty, OldProductName);
                var left = new List<string>();
                int moved = MoveContents(old, current, left);
                if (moved > 0 || left.Count > 0)
                    Debug.Log($"VACSim: moved {moved} item(s) from '{old}' to '{current}'." +
                              (left.Count > 0 ? $" Could not move {left.Count}: {string.Join(", ", left)}" : string.Empty));
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"VACSim: could not move the old data folder: {exception.Message}");
            }

            CopyOldPreferences();
        }

        /// <summary>
        /// Moves everything in <paramref name="from"/> into <paramref name="to"/>, merging folders both have. A file
        /// <paramref name="to"/> already has is moved in under a new name (<see cref="ConflictSuffix"/>), never
        /// overwritten. <paramref name="from"/> is removed once empty. Returns how many files and folders moved; what
        /// couldn't be moved (in use by another program, say) is listed in <paramref name="left"/> and stays put.
        /// </summary>
        public static int MoveContents(string from, string to, List<string> left)
        {
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || !Directory.Exists(from)) return 0;
            if (string.Equals(Path.GetFullPath(from).TrimEnd('\\', '/'), Path.GetFullPath(to).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                return 0;

            Directory.CreateDirectory(to);
            int moved = 0;
            foreach (string folder in Directory.GetDirectories(from))
            {
                string target = Path.Combine(to, Path.GetFileName(folder));
                try
                {
                    if (Directory.Exists(target)) moved += MoveContents(folder, target, left);
                    else
                    {
                        if (File.Exists(target)) target = FreeName(target);
                        Directory.Move(folder, target);
                        moved++;
                    }
                }
                catch (Exception exception)
                {
                    left.Add($"{folder} ({exception.Message})");
                }
            }

            foreach (string file in Directory.GetFiles(from))
            {
                string target = Path.Combine(to, Path.GetFileName(file));
                try
                {
                    if (File.Exists(target) || Directory.Exists(target)) target = FreeName(target);
                    File.Move(file, target);
                    moved++;
                }
                catch (Exception exception)
                {
                    left.Add($"{file} ({exception.Message})");
                }
            }

            try
            {
                if (Directory.GetFileSystemEntries(from).Length == 0) Directory.Delete(from);
            }
            catch (Exception) { }
            return moved;
        }

        // "Player.log" -> "Player (from Robot vacuum simulator).log", then " 2", " 3"... until the name is free.
        static string FreeName(string path)
        {
            string folder = Path.GetDirectoryName(path) ?? string.Empty;
            string name = Path.GetFileNameWithoutExtension(path), extension = Path.GetExtension(path);
            for (int i = 1; ; i++)
            {
                string candidate = Path.Combine(folder, name + ConflictSuffix + (i > 1 ? $" {i}" : string.Empty) + extension);
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }
        }

        // ---------------------------------------------------------------- preferences (Windows registry)

        static void CopyOldPreferences()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            try
            {
                if (PlayerPrefs.GetInt(PrefsCopiedKey, 0) == 1) return;
                string company = Application.companyName;
#if UNITY_EDITOR
                string root = $@"Software\Unity\UnityEditor\{company}\";
#else
                string root = $@"Software\{company}\";
#endif
                int copied = Registry.CopyMissingValues(root + OldProductName, root + Application.productName);
                PlayerPrefs.SetInt(PrefsCopiedKey, 1);
                PlayerPrefs.Save();
                if (copied > 0) Debug.Log($"VACSim: copied {copied} saved preference(s) from {OldProductName}.");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"VACSim: could not copy the old preferences: {exception.Message}");
            }
#endif
        }

        /// <summary>The few registry calls the preference copy needs (the .NET Standard profile has no Microsoft.Win32.Registry).</summary>
        public static class Registry
        {
            static readonly UIntPtr CurrentUser = new UIntPtr(0x80000001u);
            const int KeyRead = 0x20019, KeyWrite = 0x20006;
            const int Success = 0, NoMoreItems = 259, MoreData = 234;

            /// <summary>
            /// Copies every value under HKEY_CURRENT_USER\<paramref name="fromSubKey"/> that
            /// HKEY_CURRENT_USER\<paramref name="toSubKey"/> doesn't have yet (creating it if needed), as is. Returns how
            /// many were copied; 0 when the old key doesn't exist.
            /// </summary>
            public static int CopyMissingValues(string fromSubKey, string toSubKey)
            {
                if (RegOpenKeyExW(CurrentUser, fromSubKey, 0, KeyRead, out var from) != Success) return 0;
                try
                {
                    int status = RegCreateKeyExW(CurrentUser, toSubKey, 0, null, 0, KeyRead | KeyWrite, IntPtr.Zero, out var to, out _);
                    if (status != Success) throw new IOException($"can't open {toSubKey} (error {status})");
                    try
                    {
                        int copied = 0;
                        var name = new StringBuilder(16384);
                        var data = new byte[64 * 1024];
                        for (int index = 0; ; )
                        {
                            int nameLength = name.Capacity, dataLength = data.Length;
                            status = RegEnumValueW(from, index, name, ref nameLength, IntPtr.Zero, out int type, data, ref dataLength);
                            if (status == NoMoreItems) break;
                            if (status == MoreData)
                            {
                                data = new byte[Math.Max(dataLength, data.Length * 2)];
                                continue; // the same value again, with room for it
                            }
                            if (status != Success) throw new IOException($"can't read {fromSubKey} (error {status})");
                            index++;

                            string valueName = name.ToString(0, nameLength);
                            int existingLength = 0;
                            if (RegQueryValueExW(to, valueName, IntPtr.Zero, out _, null, ref existingLength) == Success) continue;
                            if (RegSetValueExW(to, valueName, 0, type, data, dataLength) == Success) copied++;
                        }
                        return copied;
                    }
                    finally { RegCloseKey(to); }
                }
                finally { RegCloseKey(from); }
            }

            /// <summary>Removes HKEY_CURRENT_USER\<paramref name="subKey"/> and everything under it (for tests).</summary>
            public static void DeleteTree(string subKey) => RegDeleteTreeW(CurrentUser, subKey);

            /// <summary>Writes a string value as raw bytes (for tests).</summary>
            public static void SetBinary(string subKey, string valueName, byte[] value)
            {
                if (RegCreateKeyExW(CurrentUser, subKey, 0, null, 0, KeyWrite, IntPtr.Zero, out var key, out _) != Success) return;
                try { RegSetValueExW(key, valueName, 0, 3, value, value.Length); } // REG_BINARY
                finally { RegCloseKey(key); }
            }

            /// <summary>A value's raw bytes, or null when it isn't there (for tests).</summary>
            public static byte[] GetBinary(string subKey, string valueName)
            {
                if (RegOpenKeyExW(CurrentUser, subKey, 0, KeyRead, out var key) != Success) return null;
                try
                {
                    int length = 0;
                    if (RegQueryValueExW(key, valueName, IntPtr.Zero, out _, null, ref length) != Success) return null;
                    var data = new byte[length];
                    return RegQueryValueExW(key, valueName, IntPtr.Zero, out _, data, ref length) == Success ? data : null;
                }
                finally { RegCloseKey(key); }
            }

            [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
            static extern int RegOpenKeyExW(UIntPtr key, string subKey, int options, int access, out UIntPtr result);

            [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
            static extern int RegCreateKeyExW(UIntPtr key, string subKey, int reserved, string keyClass, int options, int access,
                                              IntPtr security, out UIntPtr result, out int disposition);

            [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
            static extern int RegEnumValueW(UIntPtr key, int index, StringBuilder name, ref int nameLength, IntPtr reserved,
                                            out int type, byte[] data, ref int dataLength);

            [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
            static extern int RegQueryValueExW(UIntPtr key, string name, IntPtr reserved, out int type, byte[] data, ref int dataLength);

            [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
            static extern int RegSetValueExW(UIntPtr key, string name, int reserved, int type, byte[] data, int dataLength);

            [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
            static extern int RegDeleteTreeW(UIntPtr key, string subKey);

            [DllImport("advapi32.dll")]
            static extern int RegCloseKey(UIntPtr key);
        }
    }
}
