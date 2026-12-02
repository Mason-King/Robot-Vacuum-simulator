using NUnit.Framework;
using RobotVacuum.LevelEditor;

namespace RobotVacuum.Tests
{
    /// <summary>The number box beside a slider: it uses the read-out's units (1.3.5, C.3) and says when it clamps (1.7.8, C.2).</summary>
    public class ValueSliderTests
    {
        const float Feet = 3.28084f;

        static string Speed(float metresPerSecond) => $"{metresPerSecond * Feet:0.00} ft/s";

        [Test]
        public void NumberBox_ShowsAndTakesTheReadoutsUnits()
        {
            var slider = new ValueSlider(0.05f, 2f, 0.65f, Speed, true) { InputScale = Feet };
            Assert.AreEqual("2.13", slider.InputValue, "0.65 m/s shows as 2.13 ft/s");

            float stored = -1f;
            slider.ValueChanged += v => stored = v;
            slider.ApplyTypedValue("3");

            Assert.AreEqual(3f / Feet, stored, 1e-4f, "3 typed in ft/s is stored as m/s");
            Assert.AreEqual("3", slider.InputValue);
        }

        [Test]
        public void OutOfRangeValue_IsClampedAndSaysSo()
        {
            var overlay = new OverlayLayer();
            var slider = new ValueSlider(0.1f, 4f, 1f, v => $"{v:0.0}", true) { Label = "Tile cleaning effort" };

            slider.ApplyTypedValue("9");

            Assert.AreEqual("4", slider.InputValue);
            StringAssert.Contains("Tile cleaning effort can be 0.1 to 4.0", overlay.ToastMessage);
            StringAssert.Contains("9 was changed to 4.0", overlay.ToastMessage);
        }

        [Test]
        public void InputMax_LetsTheBoxGoPastTheSlider()
        {
            var overlay = new OverlayLayer();
            var slider = new ValueSlider(1f, 100f, 10f, v => $"{v:0}", true) { InputMax = 10000f, Label = "Seeds per algorithm" };
            float stored = -1f;
            slider.ValueChanged += v => stored = v;

            slider.ApplyTypedValue("2500");
            Assert.AreEqual(2500f, stored, "a typed value above the slider's range is kept");
            Assert.AreEqual("2500", slider.InputValue);
            Assert.IsEmpty(overlay.ToastMessage);

            slider.ApplyTypedValue("20000");
            Assert.AreEqual(10000f, stored, "the box stops at InputMax");
            StringAssert.Contains("Seeds per algorithm can be 1 to 10000", overlay.ToastMessage);
        }

        [Test]
        public void InRangeValue_ChangesWithoutAMessage()
        {
            var overlay = new OverlayLayer();
            var slider = new ValueSlider(0.1f, 4f, 1f, v => $"{v:0.0}", true);

            slider.ApplyTypedValue("2.5");

            Assert.AreEqual("2.5", slider.InputValue);
            Assert.IsEmpty(overlay.ToastMessage);
        }
    }
}
