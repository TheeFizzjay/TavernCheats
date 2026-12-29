using System;
using System.Collections.Generic;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;

namespace TaleVr
{
    public sealed class VrMenu
    {
        const float Width = 960f;
        const float Height = 680f;
        const float PageX = 236f;
        const float PageY = 108f;
        const float PageW = 700f;
        const float PageH = 500f;
        const float ViewW = 636f;
        const float ViewH = 468f;
        const float Gap = 10f;
        const float UnitSize = 0.0008f;
        const int ListSlots = 7;
        static readonly string[] KeyRows = { "1234567890", "qwertyuiop", "asdfghjkl-", "zxcvbnm_.," };

        public readonly VrPointer Pointer = new VrPointer();
        public Camera HeadOverride;
        public float Distance = 0.75f;
        public float Scale = 1f;
        public bool IsOpen { get; private set; }
        public bool IsPointerOver { get; private set; }

        readonly List<VrTab> tabs = new List<VrTab>();
        readonly List<VrHit> chrome = new List<VrHit>();
        readonly List<VrHit> keys = new List<VrHit>();
        readonly List<VrHit> listHits = new List<VrHit>();
        readonly List<TextMeshProUGUI> listLabels = new List<TextMeshProUGUI>();
        readonly List<TextMeshProUGUI> keyCaps = new List<TextMeshProUGUI>();

        RectTransform root, panel, rail, view, content, thumb, popup, keyboard, toast, dot;
        Canvas canvas;
        TextMeshProUGUI searchText, emptyText, footer, preview, toastText;
        VrTab current;
        VrHit hover, held;
        string query = "", typed = "", hint;
        float scroll, contentHeight, toastUntil, nextListStep;
        bool dirty, shift, grabbing;
        Vector3 anchorPosition, grabPosition;
        Quaternion anchorRotation = Quaternion.identity, grabRotation;
        IList<string> options;
        Action<int> listPicked;
        Action<string> textChanged, textSubmitted;
        int listOffset, listSelected;

        public VrMenu(string title)
        {
            var go = new GameObject("TaleVr Menu");
            UnityEngine.Object.DontDestroyOnLoad(go);
            root = go.AddComponent<RectTransform>();
            canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 100;
            root.sizeDelta = new Vector2(Width, Height);
            BuildFrame(title);
            BuildList();
            BuildKeyboard();
            BuildOverlays();
            canvas.enabled = false;
        }

        Camera Head { get { return HeadOverride != null ? HeadOverride : Camera.main; } }
        Transform Origin { get { var head = Head; return head != null ? head.transform.parent : null; } }
        float MaxScroll { get { return Mathf.Max(0f, contentHeight - ViewH); } }

        public static void Safe(Action action)
        {
            if (action == null) return;
            try { action(); }
            catch (Exception e) { Debug.Log("TaleVr: " + e); }
        }

        public VrTab Tab(string name)
        {
            var existing = tabs.Find(t => t.Name == name);
            if (existing != null) return existing;

            var tab = new VrTab(this, name);
            var plank = VrDraw.Panel(rail, 0f, 0f, 200f, 60f, VrTheme.GoldDark, VrSurface.Solid);
            tab.Caption = VrDraw.Label(plank.rectTransform, name, 8f, 0f, 184f, 60f, 28f, VrTheme.Cream, TextAlignmentOptions.Center);
            tab.TabHit = Chrome(plank);
            tab.TabHit.Click = () => Select(tab);
            tab.SearchHeader = new VrHeader(name);
            Attach(tab.SearchHeader);
            tabs.Add(tab);
            if (current == null) current = tab;
            ArrangeTabs();
            return tab;
        }

        public void Select(VrTab tab)
        {
            current = tab;
            CloseKeyboard();
            CloseList();
            SetQuery("");
        }

        public void Select(string name)
        {
            Select(Tab(name));
        }

        public void Open()
        {
            IsOpen = true;
            canvas.enabled = true;
            Recenter();
        }

        public void Close()
        {
            IsOpen = false;
            canvas.enabled = false;
            CloseKeyboard();
            CloseList();
            ResetPointer();
        }

        public void ToggleOpen()
        {
            if (IsOpen) Close();
            else Open();
        }

        public void Recenter()
        {
            var head = Head;
            if (head == null) return;
            Vector3 forward = Vector3.ProjectOnPlane(head.transform.forward, Vector3.up).normalized;
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
            Place(head.transform.position + forward * Distance + Vector3.down * 0.08f, Quaternion.LookRotation(forward));
            root.localScale = Vector3.one * (UnitSize * Scale);
        }

        public bool IsAlive { get { return root != null && canvas != null; } }

        // True when an open menu has been left behind, e.g. by a teleport.
        public bool IsLost
        {
            get { var head = Head; return head != null && Vector3.Distance(head.transform.position, root.position) > 2f; }
        }

        public void Toast(string message, float seconds = 2.5f)
        {
            toastText.text = message;
            toast.gameObject.SetActive(true);
            toastUntil = Time.unscaledTime + seconds;
        }

        public void OpenList(IList<string> items, int selected, Action<int> picked)
        {
            CloseKeyboard();
            options = items;
            listPicked = picked;
            listSelected = selected;
            listOffset = Mathf.Clamp(selected - ListSlots / 2, 0, Mathf.Max(0, items.Count - ListSlots));
            popup.gameObject.SetActive(true);
            PaintList();
        }

        public void CloseList()
        {
            popup.gameObject.SetActive(false);
            listPicked = null;
        }

        public void OpenKeyboard(string initial, Action<string> changed, Action<string> submitted)
        {
            CloseList();
            typed = initial ?? "";
            textChanged = changed;
            textSubmitted = submitted;
            keyboard.gameObject.SetActive(true);
            preview.text = typed + "|";
        }

        public void CloseKeyboard()
        {
            keyboard.gameObject.SetActive(false);
            textChanged = null;
            textSubmitted = null;
        }

        public void Tick()
        {
            if (root == null) return;
            Pointer.Poll(Origin);
            if (Pointer.Get(Pointer.ToggleHand).ToggleDown) ToggleOpen();
            if (!IsOpen) return;

            if (!grabbing) Follow();
            if (dirty) Layout();
            HandlePointer();
            ApplyScroll();
            if (toast.gameObject.activeSelf && Time.unscaledTime > toastUntil) toast.gameObject.SetActive(false);
        }

        public void Destroy()
        {
            Pointer.Dispose();
            if (root != null) UnityEngine.Object.Destroy(root.gameObject);
            root = null;
        }

        internal void Attach(VrWidget widget)
        {
            widget.Attach(this, content, ViewW);
            dirty = true;
        }

        internal void Release(VrWidget widget)
        {
            widget.Detach();
            dirty = true;
        }

        void BuildFrame(string title)
        {
            // Stacked slices behind the frame give the menu a solid side.
            for (int i = 7; i >= 1; i--)
            {
                var slice = VrDraw.Panel(root, -18f, -18f, Width + 36f, Height + 36f, VrTheme.GoldDark);
                slice.color = new Color(0.4f, 0.4f, 0.42f);
                VrDraw.Depth(slice, i * 4f);
            }
            // Iron border behind the frame, with a rivet in each corner.
            VrDraw.Panel(root, -18f, -18f, Width + 36f, Height + 36f, VrTheme.GoldDark).color = Color.white;
            panel = VrDraw.Panel(root, 0f, 0f, Width, Height, VrTheme.Walnut).rectTransform;
            foreach (var corner in new[] { new Vector2(-14f, -14f), new Vector2(Width + 2f, -14f), new Vector2(-14f, Height + 2f), new Vector2(Width + 2f, Height + 2f) })
                VrDraw.Panel(panel, corner.x, corner.y, 12f, 12f, new Color(0.62f, 0.64f, 0.67f), VrSurface.Disc);
            VrDraw.Panel(panel, 20f, 12f, 208f, 80f, VrTheme.Parchment, VrSurface.Parchment);
            VrDraw.Picture(panel, VrTex.Logo, 32f, 20f, 184f, 64f);
            VrDraw.Picture(panel, VrTex.Badge, Width - 66f, Height - 66f, 54f, 56f);

            var search = VrDraw.Panel(panel, 396f, 24f, 380f, 56f, VrTheme.Parchment, VrSurface.Parchment);
            searchText = VrDraw.Label(search.rectTransform, "Search", 18f, 0f, 344f, 56f, 28f, VrTheme.Ink);
            Chrome(search).Click = () => OpenKeyboard(query, SetQuery, null);

            Header(786f, 90f, "Clear", VrTheme.Oak, () => { CloseKeyboard(); SetQuery(""); });
            Header(884f, 52f, "X", VrTheme.Ember, Close);

            VrDraw.Panel(panel, PageX, PageY, PageW, PageH, VrTheme.Parchment, VrSurface.Parchment);
            view = VrDraw.Node(panel, "View", PageX + 18f, PageY + 16f, ViewW, ViewH);
            view.gameObject.AddComponent<RectMask2D>();
            content = VrDraw.Node(view, "Content", 0f, 0f, ViewW, ViewH);

            var track = VrDraw.Panel(panel, PageX + PageW - 34f, PageY + 16f, 22f, ViewH, VrTheme.Walnut);
            thumb = VrDraw.Panel(track.rectTransform, 0f, 0f, 22f, ViewH, VrTheme.Brass).rectTransform;
            var bar = Chrome(track);
            bar.Press = bar.Drag = p => scroll = (1f - p.y) * MaxScroll;

            emptyText = VrDraw.Label(panel, "No matches. Try a shorter word.", PageX, PageY + 200f, PageW, 40f, 28f, VrTheme.Ink, TextAlignmentOptions.Center);
            emptyText.gameObject.SetActive(false);
            footer = VrDraw.Label(panel, "", PageX, 620f, PageW - 40f, 40f, 22f, VrTheme.Cream);
            rail = VrDraw.Node(panel, "Tabs", 20f, PageY, 200f, 550f);
        }

        void Header(float x, float w, string caption, Color color, Action click)
        {
            var key = VrDraw.Panel(panel, x, 24f, w, 56f, color);
            VrDraw.Label(key.rectTransform, caption, 0f, 0f, w, 56f, 26f, VrTheme.Cream, TextAlignmentOptions.Center);
            Chrome(key).Click = click;
        }

        VrHit Chrome(Graphic graphic)
        {
            var hit = new VrHit(graphic);
            chrome.Add(hit);
            return hit;
        }

        VrHit Key(Transform parent, List<VrHit> group, float x, float y, float w, float h, string caption, Color color, out TextMeshProUGUI text)
        {
            var plank = VrDraw.Panel(parent, x, y, w, h, color);
            text = VrDraw.Label(plank.rectTransform, caption, 8f, 0f, w - 16f, h, 28f, VrTheme.Cream, TextAlignmentOptions.Center);
            var hit = new VrHit(plank);
            group.Add(hit);
            return hit;
        }

        void BuildList()
        {
            popup = VrDraw.Panel(root, 250f, 108f, 460f, ListSlots * 62f + 90f, VrTheme.Bark).rectTransform;
            TextMeshProUGUI text;
            for (int i = 0; i < ListSlots; i++)
            {
                int slot = i;
                Key(popup, listHits, 14f, 14f + i * 62f, 432f, 54f, "", VrTheme.Oak, out text).Click = () => PickList(slot);
                listLabels.Add(text);
            }
            float y = 14f + ListSlots * 62f;
            Key(popup, listHits, 14f, y, 100f, 60f, "Up", VrTheme.Walnut, out text).Click = () => ScrollList(-1);
            Key(popup, listHits, 124f, y, 100f, 60f, "Down", VrTheme.Walnut, out text).Click = () => ScrollList(1);
            Key(popup, listHits, 300f, y, 146f, 60f, "Cancel", VrTheme.Ember, out text).Click = CloseList;
            popup.gameObject.SetActive(false);
        }

        void BuildKeyboard()
        {
            var board = VrDraw.Panel(root, 40f, Height + 16f, 880f, 430f, VrTheme.Walnut);
            VrDraw.Skin(board, VrTex.Brick, 880, 430);
            keyboard = board.rectTransform;
            keyboard.localRotation = Quaternion.Euler(30f, 0f, 0f);
            var box = VrDraw.Panel(keyboard, 20f, 14f, 840f, 56f, VrTheme.Parchment, VrSurface.Parchment);
            preview = VrDraw.Label(box.rectTransform, "", 16f, 0f, 808f, 56f, 30f, VrTheme.Ink);

            TextMeshProUGUI text;
            for (int row = 0; row < KeyRows.Length; row++)
            {
                for (int col = 0; col < KeyRows[row].Length; col++)
                {
                    string letter = KeyRows[row][col].ToString();
                    Key(keyboard, keys, 20f + col * 84f, 84f + row * 68f, 78f, 60f, letter, VrTheme.Oak, out text).Press = p => Type(letter);
                    keyCaps.Add(text);
                }
            }
            Key(keyboard, keys, 20f, 356f, 150f, 60f, "Shift", VrTheme.Bark, out text).Press = p => ToggleShift();
            Key(keyboard, keys, 176f, 356f, 360f, 60f, "Space", VrTheme.Oak, out text).Press = p => Type(" ");
            Key(keyboard, keys, 542f, 356f, 150f, 60f, "Delete", VrTheme.Ember, out text).Press = p => { if (typed.Length > 0) Edit(typed.Substring(0, typed.Length - 1)); };
            Key(keyboard, keys, 698f, 356f, 162f, 60f, "Done", VrTheme.Moss, out text).Click = Submit;
            keyboard.gameObject.SetActive(false);
        }

        void BuildOverlays()
        {
            var note = VrDraw.Panel(root, 230f, -76f, 500f, 60f, VrTheme.Parchment, VrSurface.Parchment);
            toast = note.rectTransform;
            toastText = VrDraw.Label(toast, "", 16f, 0f, 468f, 60f, 28f, VrTheme.Ink, TextAlignmentOptions.Center);
            toast.gameObject.SetActive(false);
            dot = VrDraw.Panel(root, 0f, 0f, 16f, 16f, VrTheme.Cream, VrSurface.Disc).rectTransform;
            dot.pivot = new Vector2(0.5f, 0.5f);
            dot.gameObject.SetActive(false);
        }

        void SetQuery(string value)
        {
            query = value ?? "";
            searchText.text = query.Length == 0 ? "Search" : query;
            scroll = 0f;
            dirty = true;
            ArrangeTabs();
        }

        void ArrangeTabs()
        {
            if (tabs.Count == 0) return;
            float step = Mathf.Min(70f, 550f / tabs.Count);
            for (int i = 0; i < tabs.Count; i++)
            {
                var tab = tabs[i];
                bool selected = tab == current && query.Length == 0;
                tab.TabHit.Area.anchoredPosition = new Vector2(0f, -i * step);
                tab.TabHit.Area.sizeDelta = new Vector2(200f, step - 8f);
                tab.Caption.rectTransform.sizeDelta = new Vector2(184f, step - 8f);
                VrDraw.Skin((Image)tab.TabHit.Graphic, selected ? VrTex.Gold : VrTex.Metal, 200, (int)(step - 8f));
                tab.TabHit.Tint(VrDraw.Rest);
                tab.Caption.color = selected ? VrTheme.Ink : VrTheme.Cream;
            }
        }

        void Layout()
        {
            dirty = false;
            bool searching = query.Length > 0;
            float y = 0f;
            foreach (var tab in tabs)
            {
                bool headed = false;
                foreach (var widget in tab.Widgets)
                {
                    bool show = searching ? widget.Searchable && widget.Label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 : tab == current;
                    widget.Root.gameObject.SetActive(show);
                    if (!show) continue;
                    if (searching && !headed)
                    {
                        y = Stack(tab.SearchHeader, y);
                        headed = true;
                    }
                    y = Stack(widget, y);
                }
                if (!headed) tab.SearchHeader.Root.gameObject.SetActive(false);
            }
            contentHeight = y;
            emptyText.gameObject.SetActive(searching && y <= 0f);
        }

        float Stack(VrWidget widget, float y)
        {
            widget.Root.gameObject.SetActive(true);
            widget.Root.anchoredPosition = new Vector2(0f, -y);
            return y + widget.Height + Gap;
        }

        void ApplyScroll()
        {
            scroll = Mathf.Clamp(scroll, 0f, MaxScroll);
            content.anchoredPosition = new Vector2(0f, scroll);
            float size = MaxScroll <= 0f ? ViewH : Mathf.Max(50f, ViewH * ViewH / contentHeight);
            thumb.sizeDelta = new Vector2(22f, size);
            thumb.anchoredPosition = new Vector2(0f, MaxScroll <= 0f ? 0f : -(ViewH - size) * scroll / MaxScroll);
        }

        void Place(Vector3 position, Quaternion rotation)
        {
            var origin = Origin;
            root.SetPositionAndRotation(position, rotation);
            anchorPosition = origin != null ? origin.InverseTransformPoint(position) : position;
            anchorRotation = origin != null ? Quaternion.Inverse(origin.rotation) * rotation : rotation;
        }

        void Follow()
        {
            var origin = Origin;
            if (origin != null) root.SetPositionAndRotation(origin.TransformPoint(anchorPosition), origin.rotation * anchorRotation);
            else root.SetPositionAndRotation(anchorPosition, anchorRotation);
            root.localScale = Vector3.one * (UnitSize * Scale);
        }

        bool Over(VrHand hand, out Vector3 point, out RectTransform surface)
        {
            if (hand.Tracked)
            {
                float distance;
                foreach (var candidate in new[] { popup, keyboard, panel })
                {
                    if (!candidate.gameObject.activeSelf || !VrPointer.Raycast(candidate, hand.Ray, out point, out distance)) continue;
                    surface = candidate;
                    return true;
                }
            }
            point = Vector3.zero;
            surface = null;
            return false;
        }

        static VrHit First(List<VrHit> hits, Ray ray)
        {
            Vector3 point;
            float distance;
            for (int i = hits.Count - 1; i >= 0; i--)
                if (hits[i].Active && VrPointer.Raycast(hits[i].Area, ray, out point, out distance)) return hits[i];
            return null;
        }

        VrHit Find(Ray ray, RectTransform surface)
        {
            hint = null;
            if (surface == popup) return First(listHits, ray);
            if (popup.gameObject.activeSelf) return null;
            if (surface == keyboard) return First(keys, ray);

            var hit = First(chrome, ray);
            if (hit != null) return hit;

            Vector3 point;
            float distance;
            if (!VrPointer.Raycast(view, ray, out point, out distance)) return null;
            foreach (var tab in tabs)
            {
                foreach (var widget in tab.Widgets)
                {
                    if (!widget.Root.gameObject.activeSelf) continue;
                    hit = First(widget.Hits, ray);
                    if (hit == null) continue;
                    hint = widget.Description;
                    return hit;
                }
            }
            return null;
        }

        void HandlePointer()
        {
            Vector3 point;
            RectTransform surface;
            XRNode otherNode = Pointer.ActiveHand == XRNode.RightHand ? XRNode.LeftHand : XRNode.RightHand;
            var other = Pointer.Get(otherNode);
            if (held == null && !grabbing && other.TriggerDown && Over(other, out point, out surface)) Pointer.ActiveHand = otherNode;

            var hand = Pointer.Active;
            if (grabbing)
            {
                if (hand.Grip && hand.Tracked)
                {
                    var aim = Quaternion.LookRotation(hand.Ray.direction);
                    Place(hand.Ray.origin + aim * grabPosition, aim * grabRotation);
                }
                else grabbing = false;
                Pointer.Beam(false, Vector3.zero, Vector3.zero);
                dot.gameObject.SetActive(false);
                return;
            }

            bool over = Over(hand, out point, out surface);
            IsPointerOver = over || held != null;

            if (held != null)
            {
                Vector3 at;
                float distance;
                bool inside = VrPointer.Raycast(held.Area, hand.Ray, out at, out distance);
                var active = held;
                if (hand.Trigger)
                {
                    if (distance > 0f && active.Drag != null) Safe(() => active.Drag(active.Normalize(at)));
                }
                else
                {
                    held = null;
                    if (inside && active.Active && active.Click != null)
                    {
                        VrPointer.Haptic(hand.Node, 0.5f, 0.03f);
                        Safe(active.Click);
                    }
                }
            }

            if (!IsOpen) return;

            var target = held ?? (over ? Find(hand.Ray, surface) : null);
            if (target != hover)
            {
                if (hover != null) hover.Hover(false);
                hover = target;
                if (hover != null)
                {
                    hover.Hover(true);
                    VrPointer.Haptic(hand.Node, 0.12f, 0.01f);
                }
            }
            footer.text = target != null ? hint ?? "" : "";

            if (hand.TriggerDown && over)
            {
                if (popup.gameObject.activeSelf && surface != popup) CloseList();
                else if (target != null)
                {
                    held = target;
                    if (target.Press != null)
                    {
                        var at = target.Normalize(point);
                        VrPointer.Haptic(hand.Node, 0.35f, 0.02f);
                        Safe(() => target.Press(at));
                    }
                }
            }

            if (hand.GripDown && over && held == null)
            {
                var aim = Quaternion.LookRotation(hand.Ray.direction);
                grabPosition = Quaternion.Inverse(aim) * (root.position - hand.Ray.origin);
                grabRotation = Quaternion.Inverse(aim) * root.rotation;
                grabbing = true;
            }

            if (over && Mathf.Abs(hand.Stick.y) > 0.25f)
            {
                if (!popup.gameObject.activeSelf) scroll -= hand.Stick.y * 700f * Time.unscaledDeltaTime;
                else if (Time.unscaledTime > nextListStep)
                {
                    ScrollList(hand.Stick.y > 0f ? -1 : 1);
                    nextListStep = Time.unscaledTime + 0.18f;
                }
            }

            if (!IsOpen) return;

            Pointer.Beam(over, hand.Ray.origin, point);
            dot.gameObject.SetActive(over);
            if (!over) return;
            dot.position = point - surface.forward * 0.002f;
            dot.rotation = surface.rotation;
        }

        void ResetPointer()
        {
            if (hover != null) hover.Hover(false);
            hover = null;
            held = null;
            grabbing = false;
            IsPointerOver = false;
            Pointer.Beam(false, Vector3.zero, Vector3.zero);
            dot.gameObject.SetActive(false);
        }

        void PaintList()
        {
            for (int i = 0; i < ListSlots; i++)
            {
                int index = listOffset + i;
                bool used = index < options.Count;
                listHits[i].Area.gameObject.SetActive(used);
                if (!used) continue;
                listLabels[i].text = options[index];
                VrDraw.Skin((Image)listHits[i].Graphic, index == listSelected ? VrTex.Gold : VrTex.Wood, 432, 54);
                listHits[i].Tint(VrDraw.Rest);
            }
        }

        void ScrollList(int step)
        {
            listOffset = Mathf.Clamp(listOffset + step, 0, Mathf.Max(0, options.Count - ListSlots));
            PaintList();
        }

        void PickList(int slot)
        {
            int index = listOffset + slot;
            var picked = listPicked;
            CloseList();
            if (picked != null) picked(index);
        }

        void Type(string letter)
        {
            if (typed.Length < 64) Edit(typed + (shift ? letter.ToUpperInvariant() : letter));
        }

        void Edit(string value)
        {
            typed = value;
            preview.text = typed + "|";
            var changed = textChanged;
            if (changed != null) Safe(() => changed(value));
        }

        void ToggleShift()
        {
            shift = !shift;
            foreach (var cap in keyCaps) cap.text = shift ? cap.text.ToUpperInvariant() : cap.text.ToLowerInvariant();
        }

        void Submit()
        {
            var submitted = textSubmitted;
            var value = typed;
            CloseKeyboard();
            if (submitted != null) Safe(() => submitted(value));
        }
    }
}
