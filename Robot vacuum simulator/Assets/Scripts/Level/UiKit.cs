using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;

namespace RobotVacuum.LevelEditor
{
    public enum TooltipSide { Below, Right, Above }

    /// <summary>
    /// Small builders for the editor's UI. Buttons are plain elements with a Clickable rather than
    /// UIElements Buttons, so none of the default theme's button styling has to be undone in USS.
    /// </summary>
    public static class Ui
    {
        public static VisualElement Div(VisualElement parent, string classes = null)
        {
            var element = new VisualElement();
            AddClasses(element, classes);
            parent?.Add(element);
            return element;
        }

        public static Label Text(VisualElement parent, string text, string classes = null)
        {
            var label = new Label(text);
            AddClasses(label, classes);
            parent?.Add(label);
            return label;
        }

        public static void AddClasses(VisualElement element, string classes)
        {
            if (string.IsNullOrEmpty(classes)) return;
            foreach (string name in classes.Split(' '))
                if (name.Length > 0) element.AddToClassList(name);
        }

        public static VisualElement Button(VisualElement parent, string text, IconKind? icon, Action onClick, string classes = null)
        {
            var button = Div(parent, "le-btn");
            AddClasses(button, classes);

            if (icon.HasValue) button.Add(new IconElement(icon.Value));
            if (!string.IsNullOrEmpty(text)) Text(button, text, "le-btn__label");
            else button.AddToClassList("le-btn--icon");

            button.AddManipulator(new Clickable(() => onClick?.Invoke()));
            RepaintIconsOnInteraction(button);
            return button;
        }

        public static VisualElement IconButton(VisualElement parent, IconKind icon, string tooltip, Action onClick,
            string classes = null, TooltipSide side = TooltipSide.Below)
        {
            var button = Button(parent, null, icon, onClick, classes);
            if (!string.IsNullOrEmpty(tooltip)) Tooltip(button, tooltip, side);
            return button;
        }

        /// <summary>Toggles a class and refreshes any icons whose colour depends on it.</summary>
        public static void SetClass(VisualElement element, string className, bool enabled)
        {
            if (element.ClassListContains(className) == enabled) return;
            element.EnableInClassList(className, enabled);
            IconElement.RepaintAll(element);
        }

        public static void SetVisible(VisualElement element, bool visible) =>
            element.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;

        public static void RepaintIconsOnInteraction(VisualElement element)
        {
            element.RegisterCallback<PointerEnterEvent>(_ => IconElement.RepaintAll(element));
            element.RegisterCallback<PointerLeaveEvent>(_ => IconElement.RepaintAll(element));
            element.RegisterCallback<PointerDownEvent>(_ => IconElement.RepaintAll(element), TrickleDown.TrickleDown);
            element.RegisterCallback<PointerUpEvent>(_ => IconElement.RepaintAll(element), TrickleDown.TrickleDown);
        }

        public static void Tooltip(VisualElement target, string text, TooltipSide side = TooltipSide.Below)
        {
            target.RegisterCallback<PointerEnterEvent>(_ => OverlayLayer.Current?.ScheduleTooltip(target, text, side));
            target.RegisterCallback<PointerLeaveEvent>(_ => OverlayLayer.Current?.HideTooltip());
            target.RegisterCallback<PointerDownEvent>(_ => OverlayLayer.Current?.HideTooltip(), TrickleDown.TrickleDown);
        }

        public static VisualElement Swatch(VisualElement parent, Color color, string classes = "le-swatch")
        {
            var swatch = Div(parent, classes);
            swatch.style.backgroundColor = color;
            return swatch;
        }

        public static VisualElement Section(VisualElement parent, string title, out VisualElement body)
        {
            var section = Div(parent, "le-section");
            if (!string.IsNullOrEmpty(title)) Text(section, title, "le-section__title");
            body = Div(section, "le-section__body");
            return section;
        }

        /// <summary>
        /// A top bar with a back button and a title over a subtitle, as the start screen's pages use.
        /// Returns the bar so the caller can append buttons after its spacer.
        /// </summary>
        public static VisualElement PageHeader(VisualElement parent, string title, string backTooltip, Action onBack,
            out Label subtitle)
        {
            var header = Div(parent, "le-topbar");
            IconButton(header, IconKind.Back, backTooltip, onBack, "le-btn--ghost");

            var titles = Div(header, "le-library__title-block le-page__titles");
            Text(titles, title, "le-library__title");
            subtitle = Text(titles, string.Empty, "le-library__subtitle");

            Div(header, "le-topbar__spacer");
            return header;
        }

        /// <summary>A label-over-value read-out for the run bars. Returns the value label.</summary>
        public static Label RunStat(VisualElement parent, string label)
        {
            var stat = Div(parent, "le-run-stat");
            Text(stat, label, "le-run-stat__label");
            return Text(stat, "—", "le-run-stat__value");
        }

        public static Label Stat(VisualElement parent, string label, string value)
        {
            var tile = Div(parent, "le-stat");
            var valueLabel = Text(tile, value, "le-stat__value");
            Text(tile, label, "le-stat__label");
            return valueLabel;
        }

        public static TextField TextInput(VisualElement parent, string value, Action<string> onCommit, string classes = null)
        {
            var field = new TextField { value = value, isDelayed = true, maxLength = 64 };
            field.AddToClassList("le-input");
            AddClasses(field, classes);
            field.RegisterValueChangedCallback(evt => onCommit?.Invoke(evt.newValue));
            parent?.Add(field);
            return field;
        }

        // Everything is stored and simulated in metres; the interface shows the units chosen in
        // the configuration (SimConfig.UseFeet), imperial or metric, everywhere at once.
        public const float FeetPerMetre = VacuumSettings.MetresToFeet;

        static bool Feet => SimConfig.UseFeet;

        /// <summary>What a metre is in the chosen units (ft or m): the number box of a length or speed slider shows this.</summary>
        public static float LengthInputScale => Feet ? FeetPerMetre : 1f;

        /// <summary>What a metre is in <see cref="FormatSmallLength"/>'s units (in or cm).</summary>
        public static float SmallLengthInputScale => Feet ? FeetPerMetre * 12f : 100f;

        /// <summary>A length in metres, in the chosen units.</summary>
        public static string FormatLength(float metres) => Feet
            ? $"{metres * FeetPerMetre:0.0} ft"
            : metres >= 10f ? $"{metres:0.0} m" : $"{metres:0.00} m";

        /// <summary>A short length in metres, such as a wall's thickness: inches or centimetres.</summary>
        public static string FormatSmallLength(float metres) => Feet
            ? $"{metres * FeetPerMetre * 12f:0.0} in"
            : $"{metres * 100f:0} cm";

        /// <summary>A width × depth in metres, in the chosen units.</summary>
        public static string FormatSize(float widthMetres, float depthMetres) => Feet
            ? $"{widthMetres * FeetPerMetre:0.0} × {depthMetres * FeetPerMetre:0.0} ft"
            : $"{widthMetres:0.00} × {depthMetres:0.00} m";

        /// <summary>An area in square metres, in the chosen units.</summary>
        public static string FormatArea(float squareMetres) => Feet
            ? $"{squareMetres * FeetPerMetre * FeetPerMetre:0} ft²"
            : $"{squareMetres:0.0} m²";

        /// <summary>A point in level metres, in the chosen units.</summary>
        public static string FormatPoint(Vector2 metres) => Feet
            ? $"x {metres.x * FeetPerMetre:0.0} ft   y {metres.y * FeetPerMetre:0.0} ft"
            : $"x {metres.x:0.00} m   y {metres.y:0.00} m";

        /// <summary>A grid step in metres, in the chosen units.</summary>
        public static string FormatStep(float metres)
        {
            if (!Feet) return metres < 1f ? $"{metres * 100f:0} cm" : $"{metres:0} m";

            float feet = metres * FeetPerMetre;
            return feet < 0.99f ? $"{feet * 12f:0} in" : $"{feet:0} ft";
        }

        /// <summary>Snap steps offered in the editor, in metres, in round numbers of the chosen units.</summary>
        public static float[] SnapSteps => Feet ? ImperialSnapSteps : MetricSnapSteps;

        // 1 in, 3 in, 6 in, 1 ft, 2 ft — and 5, 10, 25, 50 cm, 1 m.
        static readonly float[] ImperialSnapSteps = { 0.0254f, 0.0762f, 0.1524f, 0.3048f, 0.6096f };
        static readonly float[] MetricSnapSteps = { 0.05f, 0.1f, 0.25f, 0.5f, 1f };

        /// <summary>Grid line spacings the canvas picks from as it zooms, in metres.</summary>
        public static float[] GridSteps => Feet ? ImperialGridSteps : MetricGridSteps;

        static readonly float[] ImperialGridSteps = { 0.0254f, 0.0762f, 0.1524f, 0.3048f, 0.6096f, 1.524f, 3.048f, 7.62f, 15.24f, 30.48f };
        static readonly float[] MetricGridSteps = { 0.05f, 0.1f, 0.25f, 0.5f, 1f, 2f, 5f, 10f, 25f, 50f };

        /// <summary>True when keyboard focus is inside a text field, so single-key shortcuts should stand down.</summary>
        public static bool IsTyping(IPanel panel)
        {
            var focused = panel?.focusController?.focusedElement as VisualElement;
            for (var element = focused; element != null; element = element.parent)
                if (element is TextField) return true;
            return false;
        }
    }

    /// <summary>A pill switch with an optional label, used for boolean settings.</summary>
    public sealed class SwitchToggle : VisualElement
    {
        readonly VisualElement track;
        bool value;

        public event Action<bool> ValueChanged;

        public SwitchToggle(string label, bool initial)
        {
            AddToClassList("le-switch-row");
            if (!string.IsNullOrEmpty(label)) Ui.Text(this, label, "le-switch-row__label");

            track = Ui.Div(this, "le-switch");
            Ui.Div(track, "le-switch__knob");

            SetValueWithoutNotify(initial);
            this.AddManipulator(new Clickable(() =>
            {
                SetValueWithoutNotify(!value);
                ValueChanged?.Invoke(value);
            }));
        }

        public bool Value => value;

        public void SetValueWithoutNotify(bool next)
        {
            value = next;
            track.EnableInClassList("le-switch--on", next);
        }
    }

    /// <summary>
    /// A flat slider with a live value read-out. Begin/End bracket a drag so the caller can record
    /// one undo step for the whole gesture instead of one per frame.
    /// </summary>
    public sealed class ValueSlider : VisualElement
    {
        readonly VisualElement track;
        readonly VisualElement fill;
        readonly VisualElement knob;
        readonly Label readout;
        readonly TextField preciseInput;
        readonly float min;
        readonly float max;
        readonly Func<float, string> format;
        float value;
        int pointerId = -1;

        float inputScale = 1f;
        float inputMax;

        public event Action DragStarted;
        public event Action<float> ValueChanged;
        public event Action DragEnded;

        /// <summary>The setting's name, used in the message when a typed value is out of range.</summary>
        public string Label { get; set; }

        /// <summary>
        /// Display units per stored unit for the number box, so it shows and takes what the read-out shows: a speed
        /// stored in m/s is typed in ft/s with <see cref="Ui.LengthInputScale"/> in imperial (1.3.5, C.3).
        /// </summary>
        public float InputScale
        {
            get => inputScale;
            set
            {
                inputScale = value > 0f ? value : 1f;
                preciseInput?.SetValueWithoutNotify(InputText(this.value));
            }
        }

        /// <summary>
        /// The largest value the number box takes, at least the slider's maximum (the default). Above the slider's
        /// range the knob sits at the end and the read-out and box show the typed value; dragging stays in range.
        /// </summary>
        public float InputMax
        {
            get => inputMax;
            set
            {
                inputMax = Mathf.Max(max, value);
                SetValueWithoutNotify(this.value);
            }
        }

        string InputText(float stored) => (stored * inputScale).ToString("0.##", CultureInfo.InvariantCulture);

        public ValueSlider(float min, float max, float initial, Func<float, string> format, bool showInput = false)
        {
            this.min = min;
            this.max = Mathf.Max(min + 1e-4f, max);
            inputMax = this.max;
            this.format = format ?? (v => v.ToString("0.00"));

            AddToClassList("le-slider");
            track = Ui.Div(this, "le-slider__track");
            Ui.Div(track, "le-slider__rail").pickingMode = PickingMode.Ignore;
            fill = Ui.Div(track, "le-slider__fill");
            fill.pickingMode = PickingMode.Ignore;
            knob = Ui.Div(track, "le-slider__knob");
            readout = Ui.Text(this, string.Empty, "le-slider__value");

            if (showInput)
            {
                preciseInput = new TextField { isDelayed = true, maxLength = 16 };
                preciseInput.AddToClassList("le-slider__input");
                preciseInput.RegisterValueChangedCallback(evt => ApplyTypedValue(evt.newValue));
                Add(preciseInput);
            }

            track.RegisterCallback<PointerDownEvent>(OnPointerDown);
            track.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            track.RegisterCallback<PointerUpEvent>(OnPointerUp);
            track.RegisterCallback<PointerCaptureOutEvent>(_ => EndDrag());

            SetValueWithoutNotify(initial);
        }

        public bool IsDragging => pointerId >= 0;

        public void SetValueWithoutNotify(float next)
        {
            value = Mathf.Clamp(next, min, inputMax);
            float t = Mathf.Clamp01((value - min) / (max - min));
            fill.style.width = Length.Percent(t * 100f);
            knob.style.left = Length.Percent(t * 100f);
            readout.text = format(value);
            preciseInput?.SetValueWithoutNotify(InputText(value));
        }

        /// <summary>The number box's text.</summary>
        internal string InputValue => preciseInput?.value;

        /// <summary>What the number box does with typed text (internal for tests).</summary>
        internal void ApplyTypedValue(string text)
        {
            if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float typed))
            {
                preciseInput.SetValueWithoutNotify(InputText(value));
                return;
            }

            float next = typed / inputScale;
            float previous = value;
            float clamped = Mathf.Clamp(next, min, inputMax);
            SetValueWithoutNotify(clamped);
            // Out of range: say so rather than change the number without a word (1.7.8, C.2). A typed value that only
            // rounds outside the range (the box shows two decimals) isn't worth a message.
            if (Mathf.Abs(clamped - next) > 1e-3f * Mathf.Max(1f, Mathf.Abs(inputMax - min)))
            {
                string name = string.IsNullOrEmpty(Label) ? "That value" : Label;
                OverlayLayer.Current?.Toast($"{name} can be {format(min)} to {format(inputMax)}, so {typed.ToString("0.##", CultureInfo.InvariantCulture)} " +
                                            $"was changed to {format(clamped)}.", durationMs: 6000);
            }
            if (!Mathf.Approximately(clamped, previous)) ValueChanged?.Invoke(clamped);
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;

            pointerId = evt.pointerId;
            track.CapturePointer(pointerId);
            DragStarted?.Invoke();
            SetFromPosition(evt.position);
            evt.StopPropagation();
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            if (pointerId != evt.pointerId || !track.HasPointerCapture(pointerId)) return;
            SetFromPosition(evt.position);
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (pointerId != evt.pointerId) return;
            SetFromPosition(evt.position);
            EndDrag();
        }

        void EndDrag()
        {
            if (pointerId < 0) return;

            int id = pointerId;
            pointerId = -1;
            if (track.HasPointerCapture(id)) track.ReleasePointer(id);
            DragEnded?.Invoke();
        }

        void SetFromPosition(Vector2 panelPosition)
        {
            float width = track.layout.width;
            if (width <= 1f) return;

            float t = Mathf.Clamp01(track.WorldToLocal(panelPosition).x / width);
            float next = Mathf.Lerp(min, max, t);
            if (Mathf.Approximately(next, value)) return;

            SetValueWithoutNotify(next);
            ValueChanged?.Invoke(value);
        }
    }

    /// <summary>A row of mutually exclusive text options.</summary>
    public sealed class Segmented : VisualElement
    {
        readonly List<VisualElement> options = new List<VisualElement>();

        public event Action<int> SelectionChanged;

        public Segmented(IReadOnlyList<string> labels, int selected)
        {
            AddToClassList("le-segmented");

            for (int i = 0; i < labels.Count; i++)
            {
                int index = i;
                var option = Ui.Div(this, "le-segmented__option");
                Ui.Text(option, labels[i], "le-segmented__label");
                option.AddManipulator(new Clickable(() =>
                {
                    SetSelectedWithoutNotify(index);
                    SelectionChanged?.Invoke(index);
                }));
                options.Add(option);
            }

            SetSelectedWithoutNotify(selected);
        }

        public void SetSelectedWithoutNotify(int selected)
        {
            for (int i = 0; i < options.Count; i++)
                options[i].EnableInClassList("le-segmented__option--selected", i == selected);
        }
    }
}
