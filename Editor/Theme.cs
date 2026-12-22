using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace QuestKit
{
    public static class Theme
    {
        public static readonly Color Back = Hex(0x17181a), Panel = Hex(0x1f2123), Field = Hex(0x2a2c2f);
        public static readonly Color Line = Hex(0x45484c), LineLit = Hex(0x8a8d90);
        public static readonly Color Dim = Hex(0x9fa2a5), Text = Hex(0xdcdcda), Bright = Hex(0xf6f6f3), Accent = Hex(0xf7e92b);

        public static GUIStyle panel, tab, primary, prompt;
        public static int version;

        static readonly FieldInfo Current = typeof(EditorStyles).GetField("s_Current", BindingFlags.NonPublic | BindingFlags.Static);
        static readonly FieldInfo Cached = typeof(EditorStyles).GetField("s_CachedStyles", BindingFlags.NonPublic | BindingFlags.Static);
        static readonly List<Object> made = new List<Object>();
        static object themed, before;
        static GUISkin skin, skinBefore;
        static Font font;
        static Texture2D grid, hazard;
        static bool active;

        static Color Hex(int v) { return new Color32((byte)(v >> 16), (byte)(v >> 8), (byte)v, 255); }

        public static void Begin(Rect window)
        {
            if (active) End();
            if (panel == null || panel.normal.background == null || skin == null) Make();
            skinBefore = GUI.skin;
            before = Current != null ? Current.GetValue(null) : null;
            active = true;
            GUI.skin = skin;
            if (themed != null) Current.SetValue(null, themed);
            if (Event.current.type != EventType.Repaint) return;
            var all = new Rect(0, 0, window.width, window.height);
            EditorGUI.DrawRect(all, Back);
            GUI.DrawTextureWithTexCoords(all, grid, new Rect(0, 0, all.width / 32f, all.height / 32f));
        }

        public static void End()
        {
            if (!active) return;
            active = false;
            GUI.skin = skinBefore;
            if (before != null) Current.SetValue(null, before);
        }

        public static void Hazard(Rect r)
        {
            if (Event.current.type == EventType.Repaint) GUI.DrawTextureWithTexCoords(r, hazard, new Rect(0, 0, r.width / 10f, r.height / 5f));
        }

        public static void Frame(Rect r, Color c)
        {
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1), c);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1, r.width, 1), c);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 1, r.height), c);
            EditorGUI.DrawRect(new Rect(r.xMax - 1, r.y, 1, r.height), c);
        }

        static void Make()
        {
            Clear();
            AssemblyReloadEvents.beforeAssemblyReload -= Clear;
            AssemblyReloadEvents.beforeAssemblyReload += Clear;

            font = Keep(Font.CreateDynamicFontFromOSFont(new[] { "Bahnschrift", "DIN Alternate", "Roboto", "Segoe UI", "Helvetica Neue", "Arial" }, 12));
            grid = Tex(32, 32, (x, y) => new Color(1, 1, 1, (x == 16 && Mathf.Abs(y - 16) < 3) || (y == 16 && Mathf.Abs(x - 16) < 3) ? 0.07f : 0f));
            hazard = Tex(10, 5, (x, y) => (x + y) % 10 < 5 ? Accent : Color.clear);
            grid.wrapMode = hazard.wrapMode = TextureWrapMode.Repeat;

            Texture2D field = Box(Field, Line), fieldLit = Box(Field, LineLit), cut = Cut(Field, Line), cutLit = Cut(Field, LineLit), fill = Cut(Accent, Accent), fillLit = Cut(Hex(0xfff79a), Hex(0xfff79a));
            var box = Box(Panel, Line);

            skin = Keep(Object.Instantiate(EditorGUIUtility.GetBuiltinSkin(EditorSkin.Scene)));
            skin.font = font;
            foreach (var s in new[] { skin.label, skin.textField, skin.textArea, skin.toggle, skin.button, skin.FindStyle("ControlLabel") }) Letters(s, Text);
            Button(skin.button, cut, cutLit, fill);
            Paint(skin.textField, field, fieldLit);
            Bar(skin.verticalScrollbar, skin.verticalScrollbarThumb, true);
            Bar(skin.horizontalScrollbar, skin.horizontalScrollbarThumb, false);

            themed = Styles();
            var old = Current != null ? Current.GetValue(null) : null;
            try
            {
                if (themed != null)
                {
                    Current.SetValue(null, themed);
                    foreach (var s in new[] { EditorStyles.miniLabel, EditorStyles.centeredGreyMiniLabel }) Letters(s, Dim);
                    foreach (var s in new[] { EditorStyles.boldLabel, EditorStyles.miniBoldLabel }) Letters(s, Bright);
                    EditorStyles.miniLabel.fontSize = 10;
                    foreach (var s in new[] { EditorStyles.miniButton, EditorStyles.miniButtonLeft, EditorStyles.miniButtonMid, EditorStyles.miniButtonRight }) Button(s, field, fieldLit, Box(Accent, Accent));
                    foreach (var s in new[] { EditorStyles.textField, EditorStyles.numberField, EditorStyles.objectField }) Paint(s, field, fieldLit);
                    Paint(EditorStyles.helpBox, box, box);
                    Letters(EditorStyles.helpBox, Text);
                    EditorStyles.helpBox.fontSize = 10;
                    EditorStyles.helpBox.padding = new RectOffset(6, 6, 4, 4);

                    var pop = EditorStyles.popup;
                    Paint(pop, Drop(Line), Drop(LineLit));
                    pop.border = new RectOffset(2, 16, 0, 0);
                    pop.padding = new RectOffset(5, 16, 1, 1);
                    pop.fixedHeight = 18;

                    var t = EditorStyles.toggle;
                    Paint(t, Check(Line, false), Check(LineLit, false));
                    t.onNormal.background = t.onFocused.background = t.onActive.background = Check(LineLit, true);
                    t.onHover.background = Check(Accent, true);
                    t.border = new RectOffset(15, 0, 15, 0);

                    var f = EditorStyles.foldout;
                    Paint(f, Arrow(false, Dim), Arrow(false, Bright));
                    f.onNormal.background = f.onFocused.background = f.onActive.background = Arrow(true, Dim);
                    f.onHover.background = Arrow(true, Bright);
                    f.border = new RectOffset(15, 0, 15, 0);
                }
            }
            finally { if (themed != null) Current.SetValue(null, old); }

            panel = new GUIStyle { border = new RectOffset(8, 8, 8, 8), padding = new RectOffset(9, 9, 7, 8), margin = new RectOffset(4, 4, 2, 4) };
            panel.normal.background = Corners(Panel, Line, LineLit);
            tab = new GUIStyle(skin.button) { name = "questkit-tab", padding = new RectOffset(2, 2, 2, 2), margin = new RectOffset(2, 2, 2, 2), clipping = TextClipping.Clip };
            primary = new GUIStyle(skin.button);
            Paint(primary, fill, fillLit);
            primary.border = new RectOffset(2, 8, 2, 8);
            Letters(primary, Color.black);
            prompt = new GUIStyle(skin.label) { alignment = TextAnchor.MiddleLeft, richText = true };
            version++;
        }

        static void Clear()
        {
            End();
            foreach (var o in made) if (o != null) Object.DestroyImmediate(o);
            made.Clear();
            themed = null;
        }

        static object Styles()
        {
            if (Current == null) return null;
            var sets = Cached != null ? Cached.GetValue(null) as System.Array : null;
            var from = (sets != null && sets.Length > 1 ? sets.GetValue(1) : null) ?? Current.GetValue(null);
            if (from == null) return null;
            var copy = typeof(object).GetMethod("MemberwiseClone", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(from, null);
            foreach (var f in typeof(EditorStyles).GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance))
            {
                if (f.FieldType != typeof(GUIStyle)) continue;
                var s = f.GetValue(from) as GUIStyle;
                if (s == null) continue;
                s = new GUIStyle(s);
                Letters(s, Text);
                f.SetValue(copy, s);
            }
            return copy;
        }

        static IEnumerable<GUIStyleState> States(GUIStyle s)
        {
            return new[] { s.normal, s.hover, s.active, s.focused, s.onNormal, s.onHover, s.onActive, s.onFocused };
        }

        static void Letters(GUIStyle s, Color c)
        {
            if (s == null) return;
            s.font = font;
            s.fontStyle = FontStyle.Normal;
            foreach (var st in States(s)) st.textColor = c;
        }

        static void Paint(GUIStyle s, Texture2D normal, Texture2D lit)
        {
            foreach (var st in States(s)) { st.background = normal; st.scaledBackgrounds = new Texture2D[0]; }
            s.hover.background = s.active.background = s.focused.background = s.onHover.background = s.onFocused.background = lit;
            s.border = new RectOffset(2, 2, 2, 2);
        }

        static void Button(GUIStyle s, Texture2D normal, Texture2D lit, Texture2D on)
        {
            Letters(s, Text);
            Paint(s, normal, lit);
            if (normal.width > 6) s.border = new RectOffset(2, 8, 2, 8);
            s.hover.textColor = Bright;
            s.alignment = TextAnchor.MiddleCenter;
            s.padding = new RectOffset(4, 4, 1, 2);
            s.clipping = TextClipping.Overflow;
            s.fixedHeight = 0;
            foreach (var st in new[] { s.active, s.onNormal, s.onHover, s.onActive, s.onFocused }) { st.background = on; st.textColor = Color.black; }
        }

        static void Bar(GUIStyle track, GUIStyle thumb, bool vertical)
        {
            Paint(track, Box(Back, Back), Box(Back, Back));
            Paint(thumb, Box(Line, Back), Box(LineLit, Back));
            if (vertical) track.fixedWidth = thumb.fixedWidth = 10; else track.fixedHeight = thumb.fixedHeight = 10;
        }

        static Texture2D Box(Color fill, Color line)
        {
            return Tex(6, 6, (x, y) => x == 0 || y == 0 || x == 5 || y == 5 ? line : fill);
        }

        static Texture2D Cut(Color fill, Color line)
        {
            return Tex(20, 20, (x, y) =>
            {
                int d = (19 - x) + y;
                if (d < 6) return Color.clear;
                return d == 6 || x == 0 || y == 0 || x == 19 || y == 19 ? line : fill;
            });
        }

        static Texture2D Corners(Color fill, Color line, Color mark)
        {
            return Tex(24, 24, (x, y) =>
            {
                if (x != 0 && y != 0 && x != 23 && y != 23) return fill;
                return (x < 6 || x > 17) && (y < 6 || y > 17) ? mark : line;
            });
        }

        static Texture2D Drop(Color line)
        {
            return Tex(24, 18, (x, y) =>
            {
                if (x == 0 || y == 0 || x == 23 || y == 17) return line;
                int d = y - 7;
                return d >= 0 && d < 4 && Mathf.Abs(x - 15) <= d ? Accent : Field;
            });
        }

        static Texture2D Check(Color line, bool on)
        {
            return Tex(16, 16, (x, y) =>
            {
                int cx = x - 1, cy = y - 1;
                if (cx < 0 || cy < 0 || cx > 12 || cy > 12) return Color.clear;
                if (cx == 0 || cy == 0 || cx == 12 || cy == 12) return line;
                return on && cx > 2 && cy > 2 && cx < 10 && cy < 10 ? Accent : Field;
            });
        }

        static Texture2D Arrow(bool open, Color c)
        {
            return Tex(16, 16, (x, y) =>
            {
                int a = open ? y - 5 : 8 - x, b = open ? x - 6 : y - 7;
                return a >= 0 && a < 5 && Mathf.Abs(b) <= a ? c : Color.clear;
            });
        }

        static Texture2D Tex(int w, int h, System.Func<int, int, Color> f)
        {
            var t = Keep(new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp });
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) t.SetPixel(x, y, f(x, y));
            t.Apply();
            return t;
        }

        static T Keep<T>(T o) where T : Object
        {
            o.hideFlags = HideFlags.HideAndDontSave;
            made.Add(o);
            return o;
        }
    }
}
