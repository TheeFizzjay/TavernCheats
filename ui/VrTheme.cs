using System.Collections.Generic;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace TaleVr
{
    public static class VrTheme
    {
        public static Color Walnut = Hex(0x12161C);
        public static Color Oak = Hex(0x252D37);
        public static Color Bark = Hex(0x0C0F13);
        public static Color Parchment = Hex(0x1A2028);
        public static Color Ink = Hex(0xE6EAF0);
        public static Color Cream = Hex(0xF2F4F7);
        public static Color Brass = Hex(0x6EA8FE);
        public static Color Gold = Hex(0x2F6FDB);
        public static Color GoldDark = Hex(0x1C232C);
        public static Color Moss = Hex(0x2F6FDB);
        public static Color Ember = Hex(0xB4434A);
        public static Color Iron = Hex(0x3A4452);
        public static TMP_FontAsset Font;

        public static Color Hex(int rgb)
        {
            return new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1f);
        }

        public static Color Lighten(Color c)
        {
            return new Color(Mathf.Min(1f, c.r * 1.22f + 0.04f), Mathf.Min(1f, c.g * 1.22f + 0.04f), Mathf.Min(1f, c.b * 1.22f + 0.04f), c.a);
        }
    }

    public enum VrSurface { Wood, Parchment, Disc, Solid }

    public static class VrDraw
    {
        static readonly Dictionary<string, Sprite> Cache = new Dictionary<string, Sprite>();

        public static RectTransform Node(Transform parent, string name, float x, float y, float w, float h)
        {
            var rect = new GameObject(name).AddComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(w, h);
            return rect;
        }

        public static Image Panel(Transform parent, float x, float y, float w, float h, Color color, VrSurface surface = VrSurface.Wood)
        {
            var image = Node(parent, surface.ToString(), x, y, w, h).gameObject.AddComponent<Image>();
            // Solid is deliberately sprite-less: tab buttons must not inherit
            // the generated wood grain or any other texture.
            image.sprite = surface == VrSurface.Solid ? null : Surface(surface, (int)w, (int)h);
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        public static TextMeshProUGUI Label(Transform parent, string text, float x, float y, float w, float h, float size, Color color, TextAlignmentOptions align = TextAlignmentOptions.MidlineLeft)
        {
            var label = Node(parent, "Text", x, y, w, h).gameObject.AddComponent<TextMeshProUGUI>();
            var font = FindFont();
            if (font != null) label.font = font;
            label.text = text;
            label.fontSize = size;
            label.color = color;
            label.alignment = align;
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.richText = false;
            label.raycastTarget = false;
            return label;
        }

        static TMP_FontAsset FindFont()
        {
            if (VrTheme.Font == null)
            {
                var fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
                if (fonts.Length > 0) VrTheme.Font = fonts[0];
            }
            return VrTheme.Font;
        }

        static Sprite Surface(VrSurface surface, int w, int h)
        {
            string key = surface + ":" + w + "x" + h;
            Sprite cached;
            if (Cache.TryGetValue(key, out cached) && cached != null) return cached;

            int tw = Mathf.Max(8, w / 2);
            int th = Mathf.Max(8, h / 2);
            var pixels = new Color32[tw * th];
            float radius = surface == VrSurface.Disc ? Mathf.Min(tw, th) * 0.5f : Mathf.Min(6f, Mathf.Min(tw, th) * 0.25f);

            for (int y = 0; y < th; y++)
            {
                for (int x = 0; x < tw; x++)
                {
                    float px = x + 0.5f;
                    float py = y + 0.5f;
                    float dx = Mathf.Max(radius - px, px - (tw - radius), 0f);
                    float dy = Mathf.Max(radius - py, py - (th - radius), 0f);
                    float corner = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.Clamp01(radius - corner + 0.5f);
                    float shade = 1f; // flat fill, no grain or vignette

                    byte value = (byte)(Mathf.Clamp01(shade) * 255f);
                    pixels[y * tw + x] = new Color32(value, value, value, (byte)(alpha * 255f));
                }
            }

            var texture = new Texture2D(tw, th, TextureFormat.RGBA32, false);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.SetPixels32(pixels);
            texture.Apply();
            var sprite = Sprite.Create(texture, new Rect(0f, 0f, tw, th), new Vector2(0.5f, 0.5f));
            sprite.hideFlags = HideFlags.HideAndDontSave;
            Cache[key] = sprite;
            return sprite;
        }
    }
}
