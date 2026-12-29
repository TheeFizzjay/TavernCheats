using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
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
        public static Color Ink = Hex(0x33200F);
        public static Color Cream = Hex(0xFFF1D0);
        public static Color Brass = Hex(0xE0B43C);
        public static Color Gold = Hex(0xE0B43C);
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

        // Textured surfaces rest slightly dim so hover can brighten them.
        public static readonly Color Rest = new Color(0.88f, 0.88f, 0.88f, 1f);

        public static Image Panel(Transform parent, float x, float y, float w, float h, Color color, VrSurface surface = VrSurface.Wood)
        {
            var image = Node(parent, surface.ToString(), x, y, w, h).gameObject.AddComponent<Image>();
            image.raycastTarget = false;
            VrTex tex = surface == VrSurface.Disc ? VrTex.None : TextureFor(color);
            if (tex == VrTex.None)
            {
                image.sprite = Surface(VrTex.None, surface, (int)w, (int)h);
                image.color = color;
            }
            else
            {
                Skin(image, tex, (int)w, (int)h);
                image.color = Same(color, VrTheme.Ember) ? new Color(1f, 0.55f, 0.5f, 1f) : Rest;
            }
            // Lift buttons and tabs off the page so they have real depth in VR.
            if (Same(color, VrTheme.Oak) || Same(color, VrTheme.GoldDark)) Depth(image, -6f);
            return image;
        }

        public static void Depth(Image image, float z)
        {
            Vector3 position = image.rectTransform.localPosition;
            position.z = z;
            image.rectTransform.localPosition = position;
        }

        public static void Skin(Image image, VrTex tex, int w, int h)
        {
            image.sprite = Surface(tex, VrSurface.Wood, w, h);
        }

        public static Image Picture(Transform parent, VrTex tex, float x, float y, float w, float h)
        {
            var image = Node(parent, tex.ToString(), x, y, w, h).gameObject.AddComponent<Image>();
            int[] size = VrAssets.Size(tex);
            image.sprite = MakeSprite(Pixels(tex), size[0], size[1]);
            image.preserveAspect = true;
            image.raycastTarget = false;
            return image;
        }

        static bool Same(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) < 0.01f;
        }

        static VrTex TextureFor(Color c)
        {
            if (Same(c, VrTheme.Walnut)) return VrTex.Frame;
            if (Same(c, VrTheme.Oak) || Same(c, VrTheme.Ember)) return VrTex.Wood;
            if (Same(c, VrTheme.Parchment) || Same(c, VrTheme.Cream)) return VrTex.Stone;
            if (Same(c, VrTheme.Bark) || Same(c, VrTheme.GoldDark)) return VrTex.Metal;
            if (Same(c, VrTheme.Brass) || Same(c, VrTheme.Moss)) return VrTex.Gold;
            if (Same(c, VrTheme.Iron)) return VrTex.Trim;
            return VrTex.None;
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

        static readonly Dictionary<VrTex, Color32[]> Textures = new Dictionary<VrTex, Color32[]>();

        static Color32[] Pixels(VrTex tex)
        {
            Color32[] cached;
            if (Textures.TryGetValue(tex, out cached)) return cached;
            var raw = new MemoryStream();
            using (var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(VrAssets.Data(tex))), CompressionMode.Decompress))
                zip.CopyTo(raw);
            byte[] bytes = raw.ToArray();
            var pixels = new Color32[bytes.Length / 4];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(bytes[i * 4], bytes[i * 4 + 1], bytes[i * 4 + 2], bytes[i * 4 + 3]);
            Textures[tex] = pixels;
            return pixels;
        }

        static Sprite MakeSprite(Color32[] pixels, int w, int h)
        {
            var texture = new Texture2D(w, h, TextureFormat.RGBA32, true);
            texture.filterMode = FilterMode.Trilinear;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.SetPixels32(pixels);
            texture.Apply();
            var sprite = Sprite.Create(texture, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f));
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }

        static Color Sample(Color32[] source, int w, int h, float x, float y)
        {
            int x0 = (int)x, y0 = (int)y;
            float fx = x - x0, fy = y - y0;
            int left = x0 % w, right = (x0 + 1) % w;
            int low = (y0 % h) * w, high = ((y0 + 1) % h) * w;
            Color a = Color.Lerp(source[low + left], source[low + right], fx);
            Color b = Color.Lerp(source[high + left], source[high + right], fx);
            return Color.Lerp(a, b, fy);
        }

        // A rounded, bevelled panel filled by tiling one of the textures.
        static Sprite Surface(VrTex tex, VrSurface surface, int w, int h)
        {
            string key = tex + ":" + surface + ":" + w + "x" + h;
            Sprite cached;
            if (Cache.TryGetValue(key, out cached) && cached != null) return cached;

            // Built at full size so curves and outlines stay smooth in the headset.
            int tw = Mathf.Max(8, w);
            int th = Mathf.Max(8, h);
            var pixels = new Color32[tw * th];
            Color32[] source = tex == VrTex.None ? null : Pixels(tex);
            int[] size = VrAssets.Size(tex);
            float small = Mathf.Min(tw, th);
            // Short pieces (toggles, sliders) become pills; larger ones get soft corners.
            float radius = surface == VrSurface.Disc || small <= 40f ? small * 0.5f : Mathf.Min(14f, small * 0.3f);

            for (int y = 0; y < th; y++)
            {
                for (int x = 0; x < tw; x++)
                {
                    float px = x + 0.5f;
                    float py = y + 0.5f;
                    float qx = Mathf.Abs(px - tw * 0.5f) - (tw * 0.5f - radius);
                    float qy = Mathf.Abs(py - th * 0.5f) - (th * 0.5f - radius);
                    float outX = Mathf.Max(qx, 0f);
                    float outY = Mathf.Max(qy, 0f);
                    // Distance inside the rounded edge.
                    float inside = radius - Mathf.Sqrt(outX * outX + outY * outY) - Mathf.Min(Mathf.Max(qx, qy), 0f);
                    byte alpha = (byte)(Mathf.Clamp01(inside) * 255f);
                    var color = new Color32(255, 255, 255, alpha);
                    if (source != null)
                    {
                        Color s = Sample(source, size[0], size[1], x * 0.5f, y * 0.5f);
                        float t = Mathf.Clamp01(inside / 4f);
                        float shade = Mathf.Lerp(0.6f, 1f, t * t * (3f - 2f * t));
                        // A thick dark lip below and a light edge above read as depth.
                        float lip = Mathf.Min(9f, th * 0.14f);
                        if (py < lip) shade *= 0.55f;
                        else if (th - py > 2f && th - py < 6f) shade *= 1.22f;
                        color = new Color32((byte)(Mathf.Clamp01(s.r * shade) * 255f), (byte)(Mathf.Clamp01(s.g * shade) * 255f),
                            (byte)(Mathf.Clamp01(s.b * shade) * 255f), alpha);
                    }
                    pixels[y * tw + x] = color;
                }
            }

            var sprite = MakeSprite(pixels, tw, th);
            Cache[key] = sprite;
            return sprite;
        }
    }
}
