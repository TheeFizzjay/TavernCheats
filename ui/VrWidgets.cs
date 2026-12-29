using System;
using System.Collections.Generic;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace TaleVr
{
    public sealed class VrHit
    {
        public readonly RectTransform Area;
        public readonly Graphic Graphic;
        public Action Click;
        public Action<Vector2> Press;
        public Action<Vector2> Drag;
        Color idle;
        bool hovered;

        public VrHit(Graphic graphic)
        {
            Graphic = graphic;
            Area = graphic.rectTransform;
            idle = graphic.color;
        }

        public bool Active { get { return Area != null && Area.gameObject.activeInHierarchy; } }

        public void Tint(Color color)
        {
            idle = color;
            Paint();
        }

        public void Hover(bool value)
        {
            hovered = value;
            Paint();
        }

        public Vector2 Normalize(Vector3 world)
        {
            Vector3 local = Area.InverseTransformPoint(world);
            Rect bounds = Area.rect;
            return new Vector2((local.x - bounds.xMin) / bounds.width, (local.y - bounds.yMin) / bounds.height);
        }

        void Paint()
        {
            if (Graphic != null) Graphic.color = hovered ? VrTheme.Lighten(idle) : idle;
        }
    }

    public abstract class VrWidget
    {
        public string Label { get; private set; }
        public string Description { get; set; }
        public VrMenu Menu { get; private set; }
        public RectTransform Root { get; private set; }
        internal readonly List<VrHit> Hits = new List<VrHit>();

        protected VrWidget(string label)
        {
            Label = label ?? "";
        }

        public virtual float Height { get { return 68f; } }
        public virtual bool Searchable { get { return true; } }

        public virtual void Refresh() { }

        protected abstract void Build(float width);

        protected VrHit AddHit(Graphic graphic)
        {
            var hit = new VrHit(graphic);
            Hits.Add(hit);
            return hit;
        }

        protected Image Plank(float width, float labelHeight = 0f)
        {
            var plank = VrDraw.Panel(Root, 0f, 0f, width, Height, VrTheme.Oak);
            VrDraw.Label(plank.rectTransform, Label, 22f, 0f, width * 0.45f, labelHeight > 0f ? labelHeight : Height, 28f, VrTheme.Cream);
            return plank;
        }

        internal void Attach(VrMenu menu, RectTransform content, float width)
        {
            if (Root != null) throw new InvalidOperationException("Widget was already added: " + Label);
            Menu = menu;
            Root = VrDraw.Node(content, Label, 0f, 0f, width, Height);
            Build(width);
            Refresh();
        }

        internal void Detach()
        {
            if (Root != null)
            {
                Root.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(Root.gameObject);
            }
            Hits.Clear();
        }
    }

    public static class VrWidgetExtensions
    {
        public static T Hint<T>(this T widget, string text) where T : VrWidget
        {
            widget.Description = text;
            return widget;
        }
    }

    public abstract class VrValue<T> : VrWidget
    {
        T current;
        public event Action<T> Changed;

        protected VrValue(string label, T value, Action<T> changed) : base(label)
        {
            current = value;
            Changed += changed;
        }

        public T Value
        {
            get { return current; }
            set { Set(value, true); }
        }

        public void Set(T value, bool notify)
        {
            value = Limit(value);
            if (EqualityComparer<T>.Default.Equals(current, value)) return;
            current = value;
            if (Root != null) Refresh();
            var handler = Changed;
            if (notify && handler != null) VrMenu.Safe(() => handler(value));
        }

        protected virtual T Limit(T value)
        {
            return value;
        }
    }

    public sealed class VrHeader : VrWidget
    {
        public VrHeader(string text) : base(text) { }

        public override float Height { get { return 48f; } }
        public override bool Searchable { get { return false; } }

        protected override void Build(float width)
        {
            VrDraw.Label(Root, Label, 6f, 0f, width, 40f, 34f, VrTheme.Ink);
            VrDraw.Panel(Root, 0f, 42f, width, 2f, VrTheme.Iron);
        }
    }

    public sealed class VrLabel : VrWidget
    {
        TextMeshProUGUI view;
        string content;

        public VrLabel(string text) : base(text)
        {
            content = text;
        }

        public override float Height { get { return 40f; } }
        public override bool Searchable { get { return false; } }

        public string Text
        {
            get { return content; }
            set
            {
                content = value;
                if (view != null) view.text = value;
            }
        }

        protected override void Build(float width)
        {
            view = VrDraw.Label(Root, content, 6f, 0f, width - 12f, Height, 26f, VrTheme.Ink);
        }
    }

    public sealed class VrButton : VrWidget
    {
        public event Action Clicked;

        public VrButton(string label, Action clicked) : base(label)
        {
            Clicked += clicked;
        }

        protected override void Build(float width)
        {
            var plank = VrDraw.Panel(Root, 0f, 0f, width, Height, VrTheme.Oak);
            VrDraw.Label(plank.rectTransform, Label, 0f, 0f, width, Height, 30f, VrTheme.Cream, TextAlignmentOptions.Center);
            AddHit(plank).Click = () => { if (Clicked != null) Clicked(); };
        }
    }

    public sealed class VrToggle : VrValue<bool>
    {
        Image socket;
        Image knob;
        TextMeshProUGUI state;

        public VrToggle(string label, bool value, Action<bool> changed) : base(label, value, changed) { }

        protected override void Build(float width)
        {
            var plank = Plank(width);
            state = VrDraw.Label(plank.rectTransform, "", width - 214f, 0f, 70f, Height, 24f, VrTheme.Cream, TextAlignmentOptions.MidlineRight);
            socket = VrDraw.Panel(plank.rectTransform, width - 130f, 14f, 110f, 40f, VrTheme.Bark);
            knob = VrDraw.Panel(socket.rectTransform, 4f, 4f, 48f, 32f, VrTheme.Brass);
            AddHit(plank).Click = () => Value = !Value;
        }

        public override void Refresh()
        {
            VrDraw.Skin(socket, Value ? VrTex.Gold : VrTex.Metal, 110, 40);
            knob.rectTransform.anchoredPosition = new Vector2(Value ? 58f : 4f, -4f);
            state.text = Value ? "On" : "Off";
        }
    }

    public sealed class VrSlider : VrValue<float>
    {
        public readonly float Min;
        public readonly float Max;
        public readonly float Step;
        public string Format = "0.##";
        RectTransform fill;
        RectTransform knob;
        TextMeshProUGUI readout;
        float trackWidth;

        public VrSlider(string label, float min, float max, float value, Action<float> changed, float step = 0f) : base(label, Mathf.Clamp(value, min, max), changed)
        {
            Min = min;
            Max = max;
            Step = step;
        }

        public override float Height { get { return 96f; } }

        protected override float Limit(float value)
        {
            if (Step > 0f) value = Min + Mathf.Round((value - Min) / Step) * Step;
            return Mathf.Clamp(value, Min, Max);
        }

        protected override void Build(float width)
        {
            var plank = Plank(width, 52f);
            readout = VrDraw.Label(plank.rectTransform, "", width - 222f, 0f, 200f, 52f, 28f, VrTheme.Cream, TextAlignmentOptions.MidlineRight);
            trackWidth = width - 44f;
            var track = VrDraw.Panel(plank.rectTransform, 22f, 56f, trackWidth, 24f, VrTheme.Bark);
            fill = VrDraw.Panel(track.rectTransform, 0f, 0f, trackWidth, 24f, VrTheme.Brass).rectTransform;
            knob = VrDraw.Panel(track.rectTransform, 0f, -7f, 24f, 38f, VrTheme.Cream).rectTransform;
            var hit = AddHit(plank);
            hit.Press = hit.Drag = p => Value = Mathf.Lerp(Min, Max, Mathf.Clamp01((p.x * width - 22f) / trackWidth));
        }

        public override void Refresh()
        {
            float t = Mathf.InverseLerp(Min, Max, Value);
            fill.sizeDelta = new Vector2(trackWidth * t, 24f);
            knob.anchoredPosition = new Vector2(trackWidth * t - 12f, 7f);
            readout.text = Value.ToString(Format);
        }
    }

    public sealed class VrStepper : VrValue<int>
    {
        public readonly int Min;
        public readonly int Max;
        public readonly int Step;
        TextMeshProUGUI readout;

        public VrStepper(string label, int min, int max, int value, Action<int> changed, int step = 1) : base(label, Mathf.Clamp(value, min, max), changed)
        {
            Min = min;
            Max = max;
            Step = step;
        }

        protected override int Limit(int value)
        {
            return Mathf.Clamp(value, Min, Max);
        }

        protected override void Build(float width)
        {
            var plank = Plank(width);
            Arrow(plank.rectTransform, width - 232f, "-", -Step);
            readout = VrDraw.Label(plank.rectTransform, "", width - 170f, 0f, 90f, Height, 28f, VrTheme.Cream, TextAlignmentOptions.Center);
            Arrow(plank.rectTransform, width - 74f, "+", Step);
        }

        public override void Refresh()
        {
            readout.text = Value.ToString();
        }

        void Arrow(Transform parent, float x, string caption, int delta)
        {
            var key = VrDraw.Panel(parent, x, 10f, 56f, 48f, VrTheme.Walnut);
            VrDraw.Label(key.rectTransform, caption, 0f, 0f, 56f, 48f, 34f, VrTheme.Cream, TextAlignmentOptions.Center);
            AddHit(key).Click = () => Value += delta;
        }
    }

    public sealed class VrDropdown : VrValue<int>
    {
        public IList<string> Options { get; private set; }
        TextMeshProUGUI shown;

        public VrDropdown(string label, IList<string> options, int index, Action<int> changed) : base(label, index, changed)
        {
            Options = options;
        }

        public string Selected { get { return Value >= 0 && Value < Options.Count ? Options[Value] : ""; } }

        public void SetOptions(IList<string> options)
        {
            Options = options;
            Set(Mathf.Clamp(Value, 0, Mathf.Max(0, options.Count - 1)), false);
            if (Root != null) Refresh();
        }

        protected override void Build(float width)
        {
            var plank = Plank(width);
            var box = VrDraw.Panel(plank.rectTransform, width * 0.48f, 10f, width * 0.52f - 16f, 48f, VrTheme.Walnut);
            shown = VrDraw.Label(box.rectTransform, "", 16f, 0f, width * 0.52f - 80f, 48f, 26f, VrTheme.Cream);
            VrDraw.Label(box.rectTransform, "v", width * 0.52f - 56f, 0f, 30f, 48f, 28f, VrTheme.Brass, TextAlignmentOptions.Center);
            AddHit(plank).Click = () => Menu.OpenList(Options, Value, i => Value = i);
        }

        public override void Refresh()
        {
            shown.text = Selected;
        }
    }

    public sealed class VrTextField : VrValue<string>
    {
        public event Action<string> Submitted;
        TextMeshProUGUI shown;

        public VrTextField(string label, string value, Action<string> changed) : base(label, value ?? "", changed) { }

        protected override string Limit(string value)
        {
            return value ?? "";
        }

        protected override void Build(float width)
        {
            var plank = Plank(width);
            var box = VrDraw.Panel(plank.rectTransform, width * 0.48f, 10f, width * 0.52f - 16f, 48f, VrTheme.Parchment, VrSurface.Parchment);
            shown = VrDraw.Label(box.rectTransform, "", 14f, 0f, width * 0.52f - 44f, 48f, 26f, VrTheme.Ink);
            AddHit(plank).Click = () => Menu.OpenKeyboard(Value, v => Value = v, v => { if (Submitted != null) Submitted(v); });
        }

        public override void Refresh()
        {
            shown.text = Value;
        }
    }

    public sealed class VrTab
    {
        public string Name { get; private set; }
        internal readonly List<VrWidget> Widgets = new List<VrWidget>();
        internal VrHit TabHit;
        internal TextMeshProUGUI Caption;
        internal VrHeader SearchHeader;
        readonly VrMenu menu;

        internal VrTab(VrMenu menu, string name)
        {
            this.menu = menu;
            Name = name;
        }

        public T Add<T>(T widget) where T : VrWidget
        {
            menu.Attach(widget);
            Widgets.Add(widget);
            return widget;
        }

        public void Remove(VrWidget widget)
        {
            if (Widgets.Remove(widget)) menu.Release(widget);
        }

        public void Clear()
        {
            foreach (var widget in Widgets) menu.Release(widget);
            Widgets.Clear();
        }

        public VrHeader Header(string text) { return Add(new VrHeader(text)); }
        public VrLabel Label(string text) { return Add(new VrLabel(text)); }
        public VrButton Button(string label, Action clicked) { return Add(new VrButton(label, clicked)); }
        public VrToggle Toggle(string label, bool value, Action<bool> changed) { return Add(new VrToggle(label, value, changed)); }
        public VrSlider Slider(string label, float min, float max, float value, Action<float> changed, float step = 0f) { return Add(new VrSlider(label, min, max, value, changed, step)); }
        public VrStepper Stepper(string label, int min, int max, int value, Action<int> changed, int step = 1) { return Add(new VrStepper(label, min, max, value, changed, step)); }
        public VrDropdown Dropdown(string label, IList<string> options, int index, Action<int> changed) { return Add(new VrDropdown(label, options, index, changed)); }
        public VrTextField TextField(string label, string value, Action<string> changed) { return Add(new VrTextField(label, value, changed)); }
    }
}
