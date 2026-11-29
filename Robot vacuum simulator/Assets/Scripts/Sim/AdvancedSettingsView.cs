using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using RobotVacuum.LevelEditor;

namespace RobotVacuum.Sim.Control
{
    /// <summary>
    /// One typed setting row: label, a box to type the value in, its unit, and a "set to default" button; under it, the
    /// value the run really uses when it is a sensor error (× the noise scale), and any caution. A typed value outside
    /// the allowed range is clamped to it, with a toast saying so. Read-only rows (during a run) show the run's value
    /// and have no default button.
    /// </summary>
    public sealed class NumberSettingRow : VisualElement
    {
        readonly NumberSetting setting;
        readonly RunSettings settings;
        readonly TextField field;
        readonly Label unit, note, warning;
        readonly VisualElement reset;
        readonly Action<string> toast;
        readonly Action changed;

        public NumberSettingRow(NumberSetting setting, RunSettings settings, bool editable, Action<string> toast, Action changed)
        {
            this.setting = setting;
            this.settings = settings;
            this.toast = toast;
            this.changed = changed;
            AddToClassList("le-setting");

            var row = Ui.Div(this, "le-setting-row");
            var label = Ui.Text(row, setting.Label, "le-setting-row__label");
            if (!string.IsNullOrEmpty(setting.Tooltip)) Ui.Tooltip(label, setting.Tooltip);

            field = Ui.TextInput(row, Format(setting.Get(settings)), Commit, "le-setting-row__input");
            field.maxLength = 16;
            field.SetEnabled(editable);
            if (!string.IsNullOrEmpty(setting.Tooltip)) Ui.Tooltip(field, setting.Tooltip);

            unit = Ui.Text(row, UnitText(setting), "le-setting-row__unit");

            reset = Ui.IconButton(row, IconKind.Undo, $"Set to default ({Format(setting.Default)}{Suffix(setting)})", () =>
            {
                setting.Reset(settings);
                Refresh();
                changed?.Invoke();
            }, "le-btn--ghost le-btn--small le-setting-row__reset");
            Ui.SetVisible(reset, editable);

            note = Ui.Text(this, string.Empty, "le-setting-note");
            warning = Ui.Text(this, string.Empty, "le-setting-warning");
            Refresh();
        }

        public NumberSetting Setting => setting;

        /// <summary>Shows the stored value again (after a reset, a unit change or another setting changed).</summary>
        public void Refresh()
        {
            float value = setting.Get(settings);
            field.SetValueWithoutNotify(Format(value));
            unit.text = UnitText(setting);
            reset.EnableInClassList("le-setting-row__reset--default", Mathf.Approximately(value, setting.Default));

            string noteText = null;
            if (setting.ScaledByNoise)
            {
                float scale = settings.noiseScale;
                noteText = $"= {Format(value * scale)}{Suffix(setting)} at noise ×{scale.ToString("0.##", CultureInfo.InvariantCulture)}";
            }
            note.text = noteText ?? string.Empty;
            Ui.SetVisible(note, noteText != null);

            string caution = setting.Warning?.Invoke(settings, value);
            warning.text = caution ?? string.Empty;
            Ui.SetVisible(warning, caution != null);
        }

        void Commit(string text)
        {
            float current = setting.Get(settings);
            if (!TryParse(text, out double typed) || double.IsInfinity(typed))
            {
                toast?.Invoke($"{setting.Label}: “{text}” isn't a number; it stays {Format(current)}{Suffix(setting)}.");
                Refresh();
                return;
            }

            float value = FromDisplay(setting.Unit, (float)typed);
            float clamped = setting.ClampFor(settings, value);
            float min = setting.MinFor(settings);
            bool slamMin = min > setting.Min;
            if (value < min || value > setting.Max)
                toast?.Invoke($"{setting.Label}: {Format(value)}{Suffix(setting)} is {(value < min ? (slamMin ? "below the minimum with SLAM on" : "below the minimum") : "above the maximum")}; " +
                              $"set to {Format(clamped)}{Suffix(setting)} (allowed {Format(min)}–{Format(setting.Max)}{Suffix(setting)}).");

            setting.Set(settings, clamped);
            Refresh();
            changed?.Invoke();
        }

        // ---- units ----------------------------------------------------------------------------------------------

        static bool Feet => SimConfig.UseFeet;

        /// <summary>A stored value as it is shown and typed in the setting's unit.</summary>
        public static float ToDisplay(SettingUnit unit, float value)
        {
            switch (unit)
            {
                case SettingUnit.Length: return Feet ? value * VacuumSettings.MetresToFeet : value;
                case SettingUnit.ShortLength: return Feet ? value * VacuumSettings.MetresToFeet * 12f : value * 100f;
                case SettingUnit.Percent: return value * 100f;
                default: return value;
            }
        }

        /// <summary>A typed value back to the stored unit (metres, fractions).</summary>
        public static float FromDisplay(SettingUnit unit, float shown)
        {
            switch (unit)
            {
                case SettingUnit.Length: return Feet ? shown / VacuumSettings.MetresToFeet : shown;
                case SettingUnit.ShortLength: return Feet ? shown / (VacuumSettings.MetresToFeet * 12f) : shown / 100f;
                case SettingUnit.Percent: return shown / 100f;
                default: return shown;
            }
        }

        public static string UnitSymbol(SettingUnit unit)
        {
            switch (unit)
            {
                case SettingUnit.Length: return Feet ? "ft" : "m";
                case SettingUnit.ShortLength: return Feet ? "in" : "cm";
                case SettingUnit.Percent: return "%";
                case SettingUnit.Degrees: return "°";
                case SettingUnit.Seconds: return "s";
                case SettingUnit.Hertz: return "Hz";
                case SettingUnit.Times: return "×";
                default: return string.Empty;
            }
        }

        static string UnitText(NumberSetting setting)
        {
            string symbol = UnitSymbol(setting.Unit);
            return string.IsNullOrEmpty(setting.UnitNote) ? symbol : $"{symbol} {setting.UnitNote}".Trim();
        }

        static string Suffix(NumberSetting setting)
        {
            string symbol = UnitSymbol(setting.Unit);
            if (string.IsNullOrEmpty(symbol)) return string.Empty;
            return setting.Unit == SettingUnit.Percent || setting.Unit == SettingUnit.Degrees ? symbol : $" {symbol}";
        }

        string Format(float stored) => Format(setting, stored);

        /// <summary>A stored value in the setting's display unit, without the unit.</summary>
        public static string Format(NumberSetting setting, float stored)
        {
            float shown = ToDisplay(setting.Unit, stored);
            if (setting.WholeNumber) return Mathf.RoundToInt(shown).ToString(CultureInfo.InvariantCulture);
            return shown.ToString("0.####", CultureInfo.InvariantCulture);
        }

        /// <summary>A typed number: invariant (1.5) or the computer's own format (1,5); a unit typed after it is ignored.</summary>
        public static bool TryParse(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string trimmed = text.Trim();
            int end = trimmed.Length;
            while (end > 0 && !char.IsDigit(trimmed[end - 1]) && trimmed[end - 1] != '.') end--;
            trimmed = trimmed.Substring(0, end).Trim();
            if (trimmed.Length == 0) return false;
            return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                   || double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
        }
    }

    /// <summary>
    /// The Advanced settings: a "Reset all to defaults" button, then one fold-out per group (Lidar, Floor sensor,
    /// Sensor noise, Navigation, SLAM, Diagnostics). Before a run every setting can be changed; during one they show
    /// the run's values, locked. While SLAM is on, the Lidar switch is locked on. Turning the lidar or the floor sensor
    /// off asks first.
    /// </summary>
    public sealed class AdvancedSettingsView : VisualElement
    {
        // Which groups are open, kept while the program runs so a rebuild (a unit change, undo) keeps them open.
        static readonly HashSet<string> openGroups = new HashSet<string>();

        readonly RunSettings settings;
        readonly bool editable;
        readonly Action<string> toast;
        readonly Action changed;
        readonly List<NumberSettingRow> rows = new List<NumberSettingRow>();
        readonly List<Action> refreshers = new List<Action>();

        public AdvancedSettingsView(RunSettings settings, bool editable, Action<string> toast, Action changed)
        {
            this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
            this.editable = editable;
            this.toast = toast;
            this.changed = changed;
            AddToClassList("le-advanced");

            if (editable)
            {
                var resetAll = Ui.Button(this, "Reset all Advanced settings to defaults", IconKind.Undo, () =>
                {
                    AdvancedSettings.ResetAll(settings);
                    RefreshAll();
                    changed?.Invoke();
                    toast?.Invoke("Advanced settings set to their defaults.");
                }, "le-btn--ghost le-advanced__reset-all");
                Ui.Tooltip(resetAll, "Every setting under Advanced back to its default. SLAM, the algorithm and the other panels are left as they are.");
            }
            else
            {
                Ui.Text(this, "The run's settings. They can be changed before a run, on the Configuration screen.", "le-empty-hint le-advanced__locked-hint");
            }

            foreach (string group in AdvancedSettings.Groups) BuildGroup(group);
            RefreshAll();
        }

        /// <summary>Call after the SLAM switch changed: SLAM locks the lidar on, and the scan rate's caution depends on it.</summary>
        public void SlamChanged()
        {
            var raised = new List<string>();
            if (settings.slam && !settings.lidarEnabled)
            {
                settings.lidarEnabled = true;
                raised.Add("the lidar is on");
            }
            foreach (var number in AdvancedSettings.Numbers)
                if (number.RaiseToMin(settings))
                {
                    string symbol = NumberSettingRow.UnitSymbol(number.Unit);
                    string unit = symbol == "°" || symbol == "%" ? symbol : " " + symbol;
                    raised.Add($"the {number.Label.ToLowerInvariant()} is {NumberSettingRow.Format(number, number.Get(settings))}{unit}");
                }
            if (raised.Count > 0) toast?.Invoke($"SLAM maps with the lidar, so {string.Join(" and ", raised)}.");
            RefreshAll();
        }

        void BuildGroup(string group)
        {
            var foldout = new Foldout
            {
                text = group == AdvancedSettings.NoiseGroup ? "Sensor noise (SLAM only)" : group,
                value = openGroups.Contains(group),
            };
            foldout.AddToClassList("le-advanced__group");
            foldout.RegisterValueChangedCallback(evt =>
            {
                if (evt.target != foldout) return; // a toggle inside the group
                if (evt.newValue) openGroups.Add(group);
                else openGroups.Remove(group);
            });
            Add(foldout);

            string groupNote = AdvancedSettings.GroupNote(group);
            if (groupNote != null) Ui.Text(foldout, groupNote, "le-empty-hint le-advanced__group-note");

            foreach (var toggle in AdvancedSettings.Switches.Where(s => s.Group == group)) AddSwitch(foldout, toggle);
            if (group == AdvancedSettings.SlamGroup) AddCorrectionQuality(foldout);
            foreach (var number in AdvancedSettings.Numbers.Where(n => n.Group == group))
            {
                var row = new NumberSettingRow(number, settings, editable, toast, () =>
                {
                    RefreshAll(); // the noise scale changes every error's note
                    changed?.Invoke();
                });
                rows.Add(row);
                foldout.Add(row);
            }
        }

        void AddSwitch(VisualElement parent, SwitchSetting setting)
        {
            var row = Ui.Div(parent, "le-setting-row le-setting-row--switch");
            var toggle = new Toggle(setting.Label) { value = setting.Get(settings) };
            toggle.AddToClassList("le-setting-row__switch");
            if (!string.IsNullOrEmpty(setting.Tooltip)) Ui.Tooltip(toggle, setting.Tooltip);
            row.Add(toggle);

            var reset = Ui.IconButton(row, IconKind.Undo, $"Set to default ({(setting.Default ? "on" : "off")})", () =>
            {
                Apply(setting, setting.Default, toggle);
            }, "le-btn--ghost le-btn--small le-setting-row__reset");
            Ui.SetVisible(reset, editable);

            toggle.RegisterValueChangedCallback(evt =>
            {
                if (evt.target != toggle) return;
                if (!evt.newValue && (setting == AdvancedSettings.LidarEnabled || setting == AdvancedSettings.FloorSensorEnabled))
                {
                    toggle.SetValueWithoutNotify(true); // until confirmed
                    ConfirmOff(setting, () => Apply(setting, false, toggle));
                    return;
                }
                Apply(setting, evt.newValue, toggle);
            });

            refreshers.Add(() =>
            {
                toggle.SetValueWithoutNotify(setting.Get(settings));
                bool lockedOn = setting == AdvancedSettings.LidarEnabled && settings.slam;
                toggle.SetEnabled(editable && !lockedOn);
                reset.SetEnabled(!lockedOn);
                reset.EnableInClassList("le-setting-row__reset--default", setting.Get(settings) == setting.Default);
            });
        }

        void Apply(SwitchSetting setting, bool value, Toggle toggle)
        {
            if (setting == AdvancedSettings.LidarEnabled && settings.slam) value = true; // SLAM needs the lidar
            setting.Set(settings, value);
            toggle.SetValueWithoutNotify(value);
            RefreshAll();
            changed?.Invoke();
        }

        /// <summary>A warning before turning the lidar or the floor sensor off; the change goes ahead if confirmed.</summary>
        static void ConfirmOff(SwitchSetting setting, Action turnOff)
        {
            bool lidar = setting == AdvancedSettings.LidarEnabled;
            string title = lidar ? "Turn the lidar off?" : "Turn the floor sensor off?";
            string message = lidar
                ? "With the lidar off the robot senses by whisker only: it finds the cat, and anything not on its preloaded map, only by bumping into it. Turning SLAM on turns the lidar back on, since SLAM builds its map with it."
                : "With the floor sensor off the robot can't feel how hard the floor under it is to clean. A SLAM run then assumes every floor cleans normally; a Normal run keeps the efforts from its preloaded map.";

            var overlay = OverlayLayer.Current;
            if (overlay == null)
            {
                turnOff();
                return;
            }
            overlay.ShowDialog(title, message, (Action)null,
                new DialogButton("Keep it on", ButtonStyle.Ghost, null),
                new DialogButton("Turn it off", ButtonStyle.Primary, turnOff));
        }

        void AddCorrectionQuality(VisualElement parent)
        {
            var qualities = Enum.GetValues(typeof(PoseCorrectionQuality)).Cast<PoseCorrectionQuality>().ToList();
            var row = Ui.Div(parent, "le-setting-row le-setting-row--choice");
            var dropdown = new DropdownField("Correction quality", qualities.Select(q => q.ToString()).ToList(),
                Mathf.Max(0, qualities.IndexOf(settings.slamCorrectionQuality)));
            dropdown.AddToClassList("le-setting-row__choice");
            dropdown.SetEnabled(editable);
            Ui.Tooltip(dropdown, "How many lidar returns each scan match uses. Performance = every 3rd, least CPU; Balanced = every 2nd, the default; Reliable = every return, most CPU.");
            row.Add(dropdown);
            dropdown.RegisterValueChangedCallback(_ =>
            {
                int index = dropdown.index;
                if (index < 0 || index >= qualities.Count) return;
                settings.slamCorrectionQuality = qualities[index];
                RefreshAll();
                changed?.Invoke();
            });

            var reset = Ui.IconButton(row, IconKind.Undo, $"Set to default ({AdvancedSettings.DefaultCorrectionQuality})", () =>
            {
                settings.slamCorrectionQuality = AdvancedSettings.DefaultCorrectionQuality;
                RefreshAll();
                changed?.Invoke();
            }, "le-btn--ghost le-btn--small le-setting-row__reset");
            Ui.SetVisible(reset, editable);

            refreshers.Add(() =>
            {
                dropdown.SetValueWithoutNotify(settings.slamCorrectionQuality.ToString());
                reset.EnableInClassList("le-setting-row__reset--default", settings.slamCorrectionQuality == AdvancedSettings.DefaultCorrectionQuality);
            });
        }

        void RefreshAll()
        {
            foreach (var refresh in refreshers) refresh();
            foreach (var row in rows) row.Refresh();
        }
    }
}
