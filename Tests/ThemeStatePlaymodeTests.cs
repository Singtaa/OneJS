using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace OneJS.Tests {
    /// <summary>
    /// OneJS's runtime theme imports Unity's default theme and restyles its
    /// controls over it, but Unity's default theme styles their states (hover,
    /// active, focus, checked, disabled) and a slider's thumb with rules more
    /// specific than the theme's. Unity 6.3 to 6.6 compare specificity before
    /// anything else, so those rules won: a hovered button turned Unity's
    /// light grey, a focused field's label teal, and a slider's thumb was
    /// Unity's bar. Unity 6.7 ranks a theme's own rules above the built-in
    /// theme it imports, so there the theme showed as written.
    ///
    /// Each case puts one control in one state and asserts one resolved value
    /// is the one the theme declares, so the theme reads the same on every
    /// version. Pseudo states are set directly (the panel would set them from
    /// pointer and focus events), across the control's whole subtree, and
    /// transitions are zeroed so nothing is read mid-fade.
    /// </summary>
    public class ThemeStatePlaymodeTests {
        const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly PropertyInfo PseudoStatesProperty = typeof(VisualElement).GetProperty("pseudoStates", Instance);

        GameObject _go;
        PanelSettings _panelSettings;
        VisualElement _root;

        [UnitySetUp]
        public IEnumerator SetUp() {
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _panelSettings.themeStyleSheet = ControlAlignmentFixture.OneJSRuntimeTheme();
            _panelSettings.scaleMode = PanelScaleMode.ConstantPixelSize;
            _go = new GameObject("ThemeStateHost");
            var doc = _go.AddComponent<UIDocument>();
            doc.panelSettings = _panelSettings;
            yield return null;
            _root = doc.rootVisualElement;
        }

        [UnityTearDown]
        public IEnumerator TearDown() {
            UnityEngine.Object.Destroy(_go);
            UnityEngine.Object.Destroy(_panelSettings);
            yield return null;
        }

        static Color Rgb(int r, int g, int b, float a = 1f) => new Color(r / 255f, g / 255f, b / 255f, a);

        static readonly Color Accent = Rgb(77, 144, 254);
        static readonly Color LabelText = Rgb(220, 220, 220);

        [Flags]
        public enum State { None = 0, Hover = 1, Active = 2, Focus = 4, Disabled = 8 }

        public class Case {
            public string Name;
            public Func<VisualElement> Make;
            public State State;
            public Func<VisualElement, VisualElement> Part;
            public Func<IResolvedStyle, object> Read;
            public object Expected;
            public override string ToString() => Name;
        }

        static VisualElement Self(VisualElement e) => e;
        static Func<VisualElement, VisualElement> ByClass(string ussClass) => e => e.Q(className: ussClass);
        static VisualElement FieldLabel(VisualElement e) => e.Q(className: "unity-base-field__label");

        static Slider MidSlider(SliderDirection direction = SliderDirection.Horizontal) {
            var slider = new Slider(0, 1, direction) { value = 0.5f };
            if (direction == SliderDirection.Vertical) slider.style.height = 120;
            return slider;
        }

        static ScrollView OverflowingScrollView() {
            var view = new ScrollView(ScrollViewMode.Vertical) { verticalScrollerVisibility = ScrollerVisibility.AlwaysVisible };
            view.style.height = 100;
            var content = new VisualElement();
            content.style.height = 400;
            view.Add(content);
            return view;
        }

        static ListView ThreeRowList() {
            var items = new List<string> { "one", "two", "three" };
            var list = new ListView(items, 20, () => new Label(), (e, i) => ((Label)e).text = items[i]);
            list.style.height = 80;
            return list;
        }

        const string PopupInput = "unity-base-popup-field__input";
        static VisualElement Dropdown() => new DropdownField("label", new List<string> { "a", "b" }, 0);
        static readonly string Dragger = BaseSlider<float>.draggerUssClassName;
        static VisualElement VerticalScrollerThumb(VisualElement e) => ((ScrollView)e).verticalScroller.slider.Q(className: Dragger);
        static readonly string Tracker = BaseSlider<float>.trackerUssClassName;

        public static IEnumerable<Case> Cases() {
            yield return new Case { Name = "Button hover: background", Make = () => new Button { text = "button" }, State = State.Hover,
                Part = Self, Read = s => s.backgroundColor, Expected = Rgb(75, 75, 75) };
            yield return new Case { Name = "Button hover: border", Make = () => new Button { text = "button" }, State = State.Hover,
                Part = Self, Read = s => s.borderTopColor, Expected = Rgb(80, 80, 80) };
            yield return new Case { Name = "Button pressed: background", Make = () => new Button { text = "button" }, State = State.Hover | State.Active,
                Part = Self, Read = s => s.backgroundColor, Expected = Rgb(50, 50, 50) };
            yield return new Case { Name = "Button focus: border", Make = () => new Button { text = "button" }, State = State.Focus,
                Part = Self, Read = s => s.borderTopColor, Expected = Accent };

            yield return new Case { Name = "TextField hover: input border", Make = () => new TextField { value = "text" }, State = State.Hover,
                Part = ByClass(TextField.inputUssClassName), Read = s => s.borderTopColor, Expected = Rgb(100, 100, 100) };
            yield return new Case { Name = "TextField focus: input border", Make = () => new TextField { value = "text" }, State = State.Focus,
                Part = ByClass(TextField.inputUssClassName), Read = s => s.borderTopColor, Expected = Accent };
            yield return new Case { Name = "TextField focus: label", Make = () => new TextField("label") { value = "text" }, State = State.Focus,
                Part = FieldLabel, Read = s => s.color, Expected = LabelText };
            yield return new Case { Name = "IntegerField focus: label", Make = () => new IntegerField("label"), State = State.Focus,
                Part = FieldLabel, Read = s => s.color, Expected = LabelText };
            yield return new Case { Name = "Label focus: text", Make = () => new Label("label") { focusable = true }, State = State.Focus,
                Part = Self, Read = s => s.color, Expected = LabelText };

            yield return new Case { Name = "Toggle hover: box border", Make = () => new Toggle { text = "toggle" }, State = State.Hover,
                Part = ByClass(Toggle.checkmarkUssClassName), Read = s => s.borderTopColor, Expected = Rgb(100, 100, 100) };
            yield return new Case { Name = "Toggle pressed: box border", Make = () => new Toggle { text = "toggle" }, State = State.Hover | State.Active,
                Part = ByClass(Toggle.checkmarkUssClassName), Read = s => s.borderTopColor, Expected = Rgb(100, 100, 100) };
            yield return new Case { Name = "Toggle checked hover: box border", Make = () => new Toggle { text = "toggle", value = true }, State = State.Hover,
                Part = ByClass(Toggle.checkmarkUssClassName), Read = s => s.borderTopColor, Expected = Accent };
            yield return new Case { Name = "Toggle focus: box border", Make = () => new Toggle { text = "toggle" }, State = State.Focus,
                Part = ByClass(Toggle.checkmarkUssClassName), Read = s => s.borderTopColor, Expected = Accent };
            yield return new Case { Name = "Toggle focus: label", Make = () => new Toggle("label"), State = State.Focus,
                Part = FieldLabel, Read = s => s.color, Expected = LabelText };
            yield return new Case { Name = "Toggle disabled: box", Make = () => new Toggle { text = "toggle" }, State = State.Disabled,
                Part = ByClass(Toggle.checkmarkUssClassName), Read = s => s.backgroundColor, Expected = Rgb(35, 35, 35) };

            yield return new Case { Name = "Toggle disabled: box border", Make = () => new Toggle { text = "toggle" }, State = State.Disabled,
                Part = ByClass(Toggle.checkmarkUssClassName), Read = s => s.borderTopColor, Expected = Rgb(70, 70, 70) };

            yield return new Case { Name = "DropdownField: input background", Make = Dropdown, State = State.None,
                Part = ByClass(PopupInput), Read = s => s.backgroundColor, Expected = Rgb(42, 42, 42) };
            yield return new Case { Name = "DropdownField: input border", Make = Dropdown, State = State.None,
                Part = ByClass(PopupInput), Read = s => s.borderTopColor, Expected = Rgb(60, 60, 60) };
            yield return new Case { Name = "DropdownField hover: input", Make = Dropdown, State = State.Hover,
                Part = ByClass(PopupInput), Read = s => s.backgroundColor, Expected = Rgb(48, 48, 48) };
            yield return new Case { Name = "DropdownField focus: input border", Make = Dropdown, State = State.Focus,
                Part = ByClass(PopupInput), Read = s => s.borderTopColor, Expected = Accent };
            yield return new Case { Name = "DropdownField disabled: input", Make = Dropdown, State = State.Disabled,
                Part = ByClass(PopupInput), Read = s => s.backgroundColor, Expected = Rgb(35, 35, 35) };
            yield return new Case { Name = "DropdownField: arrow tint", Make = Dropdown, State = State.None,
                Part = ByClass("unity-base-popup-field__arrow"), Read = s => s.unityBackgroundImageTintColor, Expected = LabelText };

            yield return new Case { Name = "ProgressBar: background", Make = () => new ProgressBar { value = 40, title = "progress" }, State = State.None,
                Part = ByClass(AbstractProgressBar.backgroundUssClassName), Read = s => s.backgroundColor, Expected = Rgb(42, 42, 42) };
            yield return new Case { Name = "ProgressBar: fill", Make = () => new ProgressBar { value = 40, title = "progress" }, State = State.None,
                Part = ByClass(AbstractProgressBar.progressUssClassName), Read = s => s.backgroundColor, Expected = Accent };

            yield return new Case { Name = "Foldout: arrow has no box", Make = () => new Foldout { text = "foldout" }, State = State.None,
                Part = ByClass(Toggle.checkmarkUssClassName), Read = s => s.backgroundColor.a, Expected = 0f };
            yield return new Case { Name = "Foldout: arrow has no border", Make = () => new Foldout { text = "foldout" }, State = State.None,
                Part = ByClass(Toggle.checkmarkUssClassName), Read = s => s.borderTopWidth, Expected = 0f };
            yield return new Case { Name = "Foldout: arrow size", Make = () => new Foldout { text = "foldout" }, State = State.None,
                Part = ByClass(Toggle.checkmarkUssClassName), Read = s => s.width, Expected = 22f };
            yield return new Case { Name = "Foldout: arrow tint", Make = () => new Foldout { text = "foldout" }, State = State.None,
                Part = ByClass(Toggle.checkmarkUssClassName), Read = s => s.unityBackgroundImageTintColor, Expected = LabelText };
            yield return new Case { Name = "Foldout disabled: arrow has no box", Make = () => new Foldout { text = "foldout" }, State = State.Disabled,
                Part = ByClass(Toggle.checkmarkUssClassName), Read = s => s.backgroundColor.a, Expected = 0f };

            yield return new Case { Name = "Slider: thumb width", Make = () => MidSlider(), State = State.None,
                Part = ByClass(Dragger), Read = s => s.width, Expected = 16f };
            yield return new Case { Name = "Slider: thumb colour", Make = () => MidSlider(), State = State.None,
                Part = ByClass(Dragger), Read = s => s.backgroundColor, Expected = Rgb(180, 180, 180) };
            yield return new Case { Name = "Slider: thumb border", Make = () => MidSlider(), State = State.None,
                Part = ByClass(Dragger), Read = s => s.borderTopWidth, Expected = 0f };
            yield return new Case { Name = "Slider: track colour", Make = () => MidSlider(), State = State.None,
                Part = ByClass(Tracker), Read = s => s.backgroundColor, Expected = Rgb(60, 60, 60) };
            yield return new Case { Name = "Slider hover: track colour", Make = () => MidSlider(), State = State.Hover,
                Part = ByClass(Tracker), Read = s => s.backgroundColor, Expected = Rgb(60, 60, 60) };
            yield return new Case { Name = "Vertical slider: thumb height", Make = () => MidSlider(SliderDirection.Vertical), State = State.None,
                Part = ByClass(Dragger), Read = s => s.height, Expected = 16f };

            yield return new Case { Name = "Scroller hover: thumb colour", Make = OverflowingScrollView, State = State.Hover,
                Part = VerticalScrollerThumb, Read = s => s.backgroundColor, Expected = Rgb(100, 100, 100) };
            yield return new Case { Name = "Scroller: thumb border", Make = OverflowingScrollView, State = State.None,
                Part = VerticalScrollerThumb, Read = s => s.borderTopWidth, Expected = 0f };

            yield return new Case { Name = "ListView hover: row", Make = ThreeRowList, State = State.Hover,
                Part = ByClass(BaseVerticalCollectionView.itemUssClassName), Read = s => s.backgroundColor, Expected = Rgb(55, 55, 55) };
            yield return new Case { Name = "ListView focus: row text", Make = ThreeRowList, State = State.Focus,
                Part = ByClass(BaseVerticalCollectionView.itemUssClassName), Read = s => s.color, Expected = LabelText };

            foreach (var c in FieldFamilyCases()) yield return c;
        }

        const string TextInput = "unity-base-text-field__input";

        // Every UI Toolkit field an app can register: each draws its input
        // (the first one, for a composite) as the theme's field, at rest and
        // in each state.
        static IEnumerable<(string name, Func<VisualElement> make, string input)> Fields() {
            yield return ("IntegerField", () => new IntegerField("label"), TextInput);
            yield return ("LongField", () => new LongField("label"), TextInput);
            yield return ("UnsignedIntegerField", () => new UnsignedIntegerField("label"), TextInput);
            yield return ("UnsignedLongField", () => new UnsignedLongField("label"), TextInput);
            yield return ("FloatField", () => new FloatField("label"), TextInput);
            yield return ("DoubleField", () => new DoubleField("label"), TextInput);
            yield return ("Hash128Field", () => new Hash128Field("label"), TextInput);
            yield return ("Vector2Field", () => new Vector2Field("label"), TextInput);
            yield return ("Vector3Field", () => new Vector3Field("label"), TextInput);
            yield return ("Vector4Field", () => new Vector4Field("label"), TextInput);
            yield return ("Vector2IntField", () => new Vector2IntField("label"), TextInput);
            yield return ("Vector3IntField", () => new Vector3IntField("label"), TextInput);
            yield return ("RectField", () => new RectField("label"), TextInput);
            yield return ("RectIntField", () => new RectIntField("label"), TextInput);
            yield return ("BoundsField", () => new BoundsField("label"), TextInput);
            yield return ("BoundsIntField", () => new BoundsIntField("label"), TextInput);
            yield return ("EnumField", () => new EnumField("label", SliderDirection.Horizontal), "unity-enum-field__input");
            yield return ("PopupField", () => new PopupField<string>("label", new List<string> { "a", "b" }, 0), PopupInput);
        }

        static IEnumerable<Case> FieldFamilyCases() {
            foreach (var (name, make, input) in Fields()) {
                yield return new Case { Name = $"{name}: input background", Make = make, State = State.None,
                    Part = ByClass(input), Read = s => s.backgroundColor, Expected = Rgb(42, 42, 42) };
                yield return new Case { Name = $"{name}: input border", Make = make, State = State.None,
                    Part = ByClass(input), Read = s => s.borderTopColor, Expected = Rgb(60, 60, 60) };
                yield return new Case { Name = $"{name}: input text", Make = make, State = State.None,
                    Part = ByClass(input), Read = s => s.color, Expected = Rgb(230, 230, 230) };
                yield return new Case { Name = $"{name} hover: input border", Make = make, State = State.Hover,
                    Part = ByClass(input), Read = s => s.borderTopColor, Expected = Rgb(100, 100, 100) };
                yield return new Case { Name = $"{name} focus: input border", Make = make, State = State.Focus,
                    Part = ByClass(input), Read = s => s.borderTopColor, Expected = Accent };
                yield return new Case { Name = $"{name} disabled: input background", Make = make, State = State.Disabled,
                    Part = ByClass(input), Read = s => s.backgroundColor, Expected = Rgb(35, 35, 35) };
            }
        }

        static void NoTransitions(VisualElement control) {
            foreach (var e in control.Query<VisualElement>().ToList()) {
                e.style.transitionDuration = new List<TimeValue> { new TimeValue(0) };
            }
        }

        [UnityTest]
        public IEnumerator ResolvesToTheTheme([ValueSource(nameof(Cases))] Case c) {
            if (PseudoStatesProperty == null) Assert.Inconclusive("VisualElement.pseudoStates is not there to set states with");
            var control = c.Make();
            control.style.width = 240;
            NoTransitions(control);
            _root.Add(control);
            yield return null;
            // Controls such as ScrollView build parts after their first layout.
            NoTransitions(control);
            if ((c.State & State.Disabled) != 0) control.SetEnabled(false);
            var flags = new List<string>();
            if ((c.State & State.Hover) != 0) flags.Add("Hover");
            if ((c.State & State.Active) != 0) flags.Add("Active");
            if ((c.State & State.Focus) != 0) flags.Add("Focus");
            if (flags.Count > 0) {
                var enumType = PseudoStatesProperty.PropertyType;
                int add = flags.Sum(f => Convert.ToInt32(Enum.Parse(enumType, f)));
                foreach (var e in control.Query<VisualElement>().ToList()) {
                    int current = Convert.ToInt32(PseudoStatesProperty.GetValue(e));
                    PseudoStatesProperty.SetValue(e, Enum.ToObject(enumType, current | add));
                }
            }
            yield return null;
            yield return null;

            var part = c.Part(control);
            Assert.IsNotNull(part, $"{c.Name}: the part is missing");
            var actual = c.Read(part.resolvedStyle);
            _root.Remove(control);
            if (c.Expected is Color expected) {
                var got = (Color)actual;
                Assert.That(Mathf.Abs(got.r - expected.r) < 0.01f && Mathf.Abs(got.g - expected.g) < 0.01f
                    && Mathf.Abs(got.b - expected.b) < 0.01f && Mathf.Abs(got.a - expected.a) < 0.01f,
                    $"{c.Name}: resolved {got}, the theme declares {expected}");
            } else {
                Assert.AreEqual((float)c.Expected, (float)actual, 0.5f, $"{c.Name}: resolved {actual}, the theme declares {c.Expected}");
            }
        }

        [UnityTest]
        public IEnumerator VerticalSlider_TrackRunsItsLength_AndThumbIsCentredOnIt() {
            var slider = MidSlider(SliderDirection.Vertical);
            _root.Add(slider);
            yield return null;
            yield return null;
            var track = slider.Q(className: Tracker).worldBound;
            var thumb = slider.Q(className: Dragger).worldBound;
            var box = slider.worldBound;
            _root.Remove(slider);
            if (!(track.height > 0)) Assert.Ignore("The slider has no layout: this runner does not lay panels out");
            Assert.Greater(track.height, box.height / 2f, $"the track {track} does not run along the slider {box}");
            Assert.AreEqual(track.center.x, thumb.center.x, 1f, $"thumb {thumb} is off its track {track}");
        }
    }
}
