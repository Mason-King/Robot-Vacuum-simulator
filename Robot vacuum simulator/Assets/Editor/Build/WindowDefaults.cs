using UnityEditor;
using UnityEditor.Build;
using UnityEditor.EngineDiagnostics;
using UnityEngine;

namespace RobotVacuum.EditorTools
{
    /// <summary>
    /// Keeps the Windows client's player settings at "VACSim, with its icon, opening in a resizable window with no Unity
    /// splash screen, sending nothing to Unity" (it must start and run on a PC with no network), whoever builds it and
    /// however (the Robot Vacuum > Build > Windows menu, Build Profiles, or CI). Applied when the editor loads and before every
    /// Windows build; see also Scripts/Display/AppWindow.cs, which handles a PC that remembers full screen.
    /// </summary>
    [InitializeOnLoad]
    public static class WindowDefaults
    {
        public const int Width = 1600;
        public const int Height = 900;

        /// <summary>The window title and taskbar name. Unity also names the data folder after it (see AppDataMigration).</summary>
        public const string ProductName = "VACSim";

        /// <summary>The app icon: the taskbar, the window's title bar and the .exe.</summary>
        public const string IconPath = "Assets/Branding/VACSimIcon.png";

        static WindowDefaults() => EditorApplication.delayCall += Apply;

        public static void Apply()
        {
            bool changed = false;
            if (PlayerSettings.fullScreenMode != FullScreenMode.Windowed) { PlayerSettings.fullScreenMode = FullScreenMode.Windowed; changed = true; }
            if (!PlayerSettings.resizableWindow) { PlayerSettings.resizableWindow = true; changed = true; }
            if (PlayerSettings.defaultIsNativeResolution) { PlayerSettings.defaultIsNativeResolution = false; changed = true; }
            if (PlayerSettings.defaultScreenWidth != Width) { PlayerSettings.defaultScreenWidth = Width; changed = true; }
            if (PlayerSettings.defaultScreenHeight != Height) { PlayerSettings.defaultScreenHeight = Height; changed = true; }
            if (!PlayerSettings.allowFullscreenSwitch) { PlayerSettings.allowFullscreenSwitch = true; changed = true; }
            // No "Made with Unity" screen at start (allowed on every Unity 6 licence).
            if (PlayerSettings.SplashScreen.show) { PlayerSettings.SplashScreen.show = false; changed = true; }
            if (PlayerSettings.SplashScreen.showUnityLogo) { PlayerSettings.SplashScreen.showUnityLogo = false; changed = true; }
            if (PlayerSettings.productName != ProductName) { PlayerSettings.productName = ProductName; changed = true; }
            changed |= ApplyIcon();
            changed |= ApplyNothingSent();
            if (changed)
            {
                AssetDatabase.SaveAssets();
                Debug.Log($"[WindowDefaults] Player settings set to {ProductName} with its icon, in a resizable {Width}x{Height} window with no splash screen.");
            }
        }

        /// <summary>
        /// Nothing goes to Unity's servers: no hardware statistics and no engine diagnostics (Unity Analytics, crash
        /// reporting and the other cloud services are off in UnityConnectSettings). The app works the same offline.
        /// </summary>
        static bool ApplyNothingSent()
        {
            bool changed = false;
            if (EngineDiagnosticsSettings.enabled) { EngineDiagnosticsSettings.enabled = false; changed = true; }
            var settings = new SerializedObject(Unsupported.GetSerializedAssetInterfaceSingleton("PlayerSettings"));
            var hardwareStatistics = settings.FindProperty("submitAnalytics");
            if (hardwareStatistics != null && hardwareStatistics.boolValue)
            {
                hardwareStatistics.boolValue = false;
                settings.ApplyModifiedPropertiesWithoutUndo();
                changed = true;
            }
            return changed;
        }

        /// <summary>The default icon (every platform and size) is <see cref="IconPath"/>, imported uncompressed so it stays sharp.</summary>
        static bool ApplyIcon()
        {
            bool changed = false;
            if (AssetImporter.GetAtPath(IconPath) is TextureImporter importer &&
                (importer.textureCompression != TextureImporterCompression.Uncompressed || importer.mipmapEnabled ||
                 !importer.alphaIsTransparency || importer.maxTextureSize < 2048 || importer.npotScale != TextureImporterNPOTScale.None))
            {
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.mipmapEnabled = false;
                importer.alphaIsTransparency = true;
                importer.maxTextureSize = 2048;
                importer.npotScale = TextureImporterNPOTScale.None;
                importer.SaveAndReimport();
                changed = true;
            }

            var icon = AssetDatabase.LoadAssetAtPath<Texture2D>(IconPath);
            if (icon == null)
            {
                Debug.LogWarning($"[WindowDefaults] The app icon {IconPath} is missing; the build keeps Unity's default icon.");
                return changed;
            }
            var icons = PlayerSettings.GetIcons(NamedBuildTarget.Unknown, IconKind.Any);
            if (icons.Length != 1 || icons[0] != icon)
            {
                PlayerSettings.SetIcons(NamedBuildTarget.Unknown, new[] { icon }, IconKind.Any);
                changed = true;
            }
            return changed;
        }
    }
}
