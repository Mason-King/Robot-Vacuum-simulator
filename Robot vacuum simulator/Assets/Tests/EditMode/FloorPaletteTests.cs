using NUnit.Framework;
using RobotVacuum.Level;
using UnityEditor;
using UnityEngine;

namespace RobotVacuum.Tests
{
    /// <summary>
    /// The GUI runs on Assets/Levels/DefaultFloorPalette.asset; a headless job with no floorTypes runs on
    /// FloorPalette.CreateDefault(). Rooms store only an index into the palette, so the two must agree slot for slot
    /// or the same plan cleans (and drains the battery) differently in the GUI and on the CLI (2.17).
    /// </summary>
    public class FloorPaletteTests
    {
        const string AssetPath = "Assets/Levels/DefaultFloorPalette.asset";

        [Test]
        public void GuiPaletteAsset_MatchesTheBuiltInDefaultSlotForSlot()
        {
            FloorPalette asset = AssetDatabase.LoadAssetAtPath<FloorPalette>(AssetPath);
            Assert.IsNotNull(asset, $"{AssetPath} is missing");

            FloorPalette stock = FloorPalette.CreateDefault();
            try
            {
                // Laminate is the built-in list's extra last entry; the asset's extra entries (Threshold, Wall, ...)
                // come after the shared ones too.
                const int shared = 5;
                Assert.GreaterOrEqual(asset.Count, shared);
                Assert.GreaterOrEqual(stock.Count, shared);

                for (int i = 0; i < shared; i++)
                {
                    FloorType a = asset.Get(i), b = stock.Get(i);
                    string slot = $"slot {i} ({b.Label})";
                    Assert.AreEqual(b.Label, a.Label, slot);
                    Assert.AreEqual(b.speedMultiplier, a.speedMultiplier, 1e-5f, slot + " speed");
                    Assert.AreEqual(b.energyCostMultiplier, a.energyCostMultiplier, 1e-5f, slot + " energy cost");
                    Assert.AreEqual(b.cleaningEffort, a.cleaningEffort, 1e-5f, slot + " cleaning effort");
                    Assert.AreEqual(b.soilingRate, a.soilingRate, 1e-5f, slot + " soiling");
                    Assert.AreEqual(b.stepHeight, a.stepHeight, 1e-5f, slot + " step height");
                }
            }
            finally
            {
                foreach (FloorType floor in stock.Entries) Object.DestroyImmediate(floor);
                Object.DestroyImmediate(stock);
            }
        }
    }
}
