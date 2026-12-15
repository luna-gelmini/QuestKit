using System.IO;
using UnityEditor;
using UnityEngine;

namespace QuestKit
{
    // Carries lilToon features over to Toon Standard: matcap, rim light and normal maps map to
    // their Toon Standard versions, and extra main texture layers (decals, overlays) are baked into
    // the base texture.
    public static class LilLooks
    {
        // A locked Poiyomi shader compiles unanimated properties into constants, so HasProperty is
        // false for them. Their values are still saved on the material.
        public static float SavedFloat(Material m, string name, float fallback)
        {
            if (m.HasProperty(name)) return m.GetFloat(name);
            var floats = new SerializedObject(m).FindProperty("m_SavedProperties.m_Floats");
            if (floats != null)
                for (int i = 0; i < floats.arraySize; i++)
                {
                    var e = floats.GetArrayElementAtIndex(i);
                    if (e.FindPropertyRelative("first").stringValue == name) return e.FindPropertyRelative("second").floatValue;
                }
            return fallback;
        }

        public static bool On(Material m, string toggle)
        {
            return SavedFloat(m, toggle, 0f) > 0.5f;
        }

        public static void Apply(Material lil, Material q)
        {
            if (lil.shader.name.ToLowerInvariant().Contains("poiyomi")) { ApplyPoiyomi(lil, q); return; }
            if (On(lil, "_UseMatCap") && lil.GetTexture("_MatCapTex") != null)
            {
                q.SetTexture("_Matcap", lil.GetTexture("_MatCapTex"));
                var tint = lil.HasProperty("_MatCapColor") ? lil.GetColor("_MatCapColor") : Color.white;
                float blend = lil.HasProperty("_MatCapBlend") ? lil.GetFloat("_MatCapBlend") : 1f;
                q.SetFloat("_MatcapStrength", Mathf.Clamp01(blend * tint.a));
                int mode = lil.HasProperty("_MatCapBlendMode") ? (int)lil.GetFloat("_MatCapBlendMode") : 1;
                q.SetFloat("_MatcapType", mode == 3 ? 1 : 0);
                if (lil.HasProperty("_MatCapBlendMask") && lil.GetTexture("_MatCapBlendMask") != null)
                    q.SetTexture("_MatcapMask", lil.GetTexture("_MatCapBlendMask"));
                q.EnableKeyword("USE_MATCAP");
            }

            if (On(lil, "_UseRim"))
            {
                var rim = lil.HasProperty("_RimColor") ? lil.GetColor("_RimColor") : Color.white;
                q.SetColor("_RimColor", new Color(rim.r, rim.g, rim.b, 1));
                q.SetFloat("_RimIntensity", Mathf.Clamp01(rim.a));
                if (lil.HasProperty("_RimBorder")) q.SetFloat("_RimRange", Mathf.Clamp01(1f - lil.GetFloat("_RimBorder")));
                if (lil.HasProperty("_RimBlur")) q.SetFloat("_RimSharpness", Mathf.Clamp01(1f - lil.GetFloat("_RimBlur")));
                q.EnableKeyword("USE_RIMLIGHT");
            }

            if (On(lil, "_UseBumpMap") && lil.GetTexture("_BumpMap") != null)
            {
                q.SetTexture("_BumpMap", lil.GetTexture("_BumpMap"));
                if (lil.HasProperty("_BumpScale")) q.SetFloat("_BumpScale", lil.GetFloat("_BumpScale"));
                q.EnableKeyword("USE_NORMAL_MAPS");
            }
        }

        // Poiyomi: the stronger of its first two matcaps carries over. Normal maps only when the
        // material is lit (Flat lighting ignores them, and each one costs download size).
        static void ApplyPoiyomi(Material p, Material q)
        {
            string best = null;
            float bestStrength = 0f;
            // Poiyomi's mixed matcap scales with the surface colour (it stays matte on black cloth);
            // Toon Standard's additive matcap doesn't, so that part is weighted by the albedo.
            float albedo = Albedo(p);
            foreach (var suf in new[] { "", "2" })
            {
                if (!On(p, "_Matcap" + suf + "Enable") || !p.HasProperty("_Matcap" + suf) || p.GetTexture("_Matcap" + suf) == null) continue;
                float intensity = p.HasProperty("_Matcap" + suf + "Intensity") ? p.GetFloat("_Matcap" + suf + "Intensity") : 1f;
                float add = Get(p, "_Matcap" + suf + "Add"), mixed = Get(p, "_Matcap" + suf + "Mixed"), replace = Get(p, "_Matcap" + suf + "Replace");
                float multiply = Get(p, "_Matcap" + suf + "Multiply");
                float strength = Mathf.Clamp01(intensity * (add + replace + multiply + mixed * albedo));
                if (strength > bestStrength) { bestStrength = strength; best = suf; }
            }
            if (best != null && bestStrength > 0.02f)
            {
                q.SetTexture("_Matcap", p.GetTexture("_Matcap" + best));
                q.SetFloat("_MatcapStrength", bestStrength);
                q.SetFloat("_MatcapType", Get(p, "_Matcap" + best + "Multiply") > 0.5f ? 1 : 0);
                var mask = p.HasProperty("_Matcap" + best + "Mask") ? p.GetTexture("_Matcap" + best + "Mask") : null;
                if (mask != null) q.SetTexture("_MatcapMask", mask);
                q.EnableKeyword("USE_MATCAP");
            }
            if (!p.IsKeywordEnabled("_LIGHTINGMODE_FLAT") && p.HasProperty("_BumpMap") && p.GetTexture("_BumpMap") != null)
            {
                q.SetTexture("_BumpMap", p.GetTexture("_BumpMap"));
                if (p.HasProperty("_BumpScale")) q.SetFloat("_BumpScale", p.GetFloat("_BumpScale"));
                q.EnableKeyword("USE_NORMAL_MAPS");
            }
        }

        static float Albedo(Material m)
        {
            var c = m.HasProperty("_Color") ? m.GetColor("_Color") : Color.white;
            var tex = m.HasProperty("_MainTex") ? m.GetTexture("_MainTex") : null;
            float lum = 1f;
            if (tex != null)
            {
                int w, h;
                var px = TextureUtil.Read(tex, 32, out w, out h);
                double sum = 0;
                foreach (var x in px) sum += x.grayscale;
                lum = (float)(sum / Mathf.Max(1, px.Length));
            }
            return lum * c.grayscale;
        }

        static float Get(Material m, string prop)
        {
            return m.HasProperty(prop) ? m.GetFloat(prop) : 0f;
        }

        // Look settings the atlas must keep apart: materials in one atlas share one Quest material.
        public static string LookKey(Material m)
        {
            var q = new Material(Shader.Find("VRChat/Mobile/Toon Standard"));
            try
            {
                Apply(m, q);
                var mc = q.IsKeywordEnabled("USE_MATCAP") ? q.GetTexture("_Matcap") : null;
                return (mc != null ? mc.name + ":" + q.GetFloat("_MatcapStrength").ToString("0.00") + ":" + q.GetFloat("_MatcapType") : "-")
                    + "|" + (q.IsKeywordEnabled("USE_RIMLIGHT") ? "rim" : "-") + "|" + (q.IsKeywordEnabled("USE_NORMAL_MAPS") ? "bump" : "-");
            }
            finally { Object.DestroyImmediate(q); }
        }

        // Returns a new texture with lilToon's 2nd and 3rd main layers composited on top, or null
        // when there is nothing that can be baked (no layers, or layers that use their own UVs).
        // tintBaked: Poiyomi tints the main texture before its decals, so with decals the material
        // colour is baked in too and the Quest material must use white.
        public static Texture BakeLayers(Material m, Texture main, string folder, int size)
        {
            bool tintBaked;
            return BakeLayers(m, main, folder, size, out tintBaked);
        }

        public static Texture BakeLayers(Material m, Texture main, string folder, int size, out bool tintBaked)
        {
            tintBaked = false;
            var layers = new[] { "2nd", "3rd" };
            bool any = false;
            if (main != null) foreach (var l in layers) any |= Bakeable(m, l);
            var decals = PoiDecals(m);
            var relief = FlatRelief(m);
            if (!any && decals.Count == 0 && relief == null) return null;

            int w, h, srcSide = 0;
            Color[] px;
            if (main != null)
            {
                px = TextureUtil.ReadSource(main, out w, out h);
                srcSide = Mathf.Max(w, h);
                // Decals sharper than the base (tattoos on a 512 skin) would blur: bake at their size.
                int want = 0;
                foreach (var d in decals) { var dt = m.GetTexture("_DecalTexture" + d); if (dt != null) want = Mathf.Max(want, Mathf.Max(dt.width, dt.height)); }
                want = Mathf.Min(want, 2048);
                if (want > Mathf.Max(w, h)) px = Upscale(px, ref w, ref h, want);
            }
            else
            {
                // No main texture: Poiyomi shows the colour alone, so decals go onto a flat white base.
                w = h = Mathf.Clamp(size, 64, 512);
                px = new Color[w * h];
                for (int i = 0; i < px.Length; i++) px[i] = Color.white;
            }
            if (decals.Count > 0 && m.HasProperty("_Color"))
            {
                var tint = m.GetColor("_Color");
                for (int i = 0; i < px.Length; i++) px[i] = new Color(px[i].r * tint.r, px[i].g * tint.g, px[i].b * tint.b, px[i].a);
                tintBaked = true;
            }
            foreach (var l in layers)
            {
                if (!Bakeable(m, l)) continue;
                var tex = m.GetTexture("_Main" + l + "Tex");
                var color = m.GetColor("_Color" + l);
                int mode = m.HasProperty("_Main" + l + "TexBlendMode") ? (int)m.GetFloat("_Main" + l + "TexBlendMode") : 0;
                var st = m.GetVector("_Main" + l + "Tex_ST");
                var wrapU = tex != null ? tex.wrapModeU : TextureWrapMode.Repeat;
                var wrapV = tex != null ? tex.wrapModeV : TextureWrapMode.Repeat;
                int lw = 1, lh = 1;
                Color[] lp = tex != null ? TextureUtil.Pixels(tex, Mathf.Max(w, h), out lw, out lh) : new[] { Color.white };
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        float u = Wrap((x + 0.5f) / w * st.x + st.z, wrapU), v = Wrap((y + 0.5f) / h * st.y + st.w, wrapV);
                        var c = lp[Mathf.Min(lh - 1, (int)(v * lh)) * lw + Mathf.Min(lw - 1, (int)(u * lw))] * color;
                        var b = px[y * w + x];
                        Color r;
                        switch (mode)
                        {
                            case 1: r = b + c; break;
                            case 2: r = Color.white - (Color.white - b) * (Color.white - c); break;
                            case 3: r = b * c; break;
                            default: r = c; break;
                        }
                        float a = c.a;
                        px[y * w + x] = new Color(Mathf.Lerp(b.r, r.r, a), Mathf.Lerp(b.g, r.g, a), Mathf.Lerp(b.b, r.b, a), b.a);
                    }
            }
            foreach (var d in decals) BakePoiDecal(m, d, px, w, h);
            if (relief != null) BakeRelief(relief, px, w, h, m.HasProperty("_BumpScale") ? m.GetFloat("_BumpScale") : 1f);
            var path = folder + "/" + QuestBuilder.Safe(m.name) + "_Layers.png";
            var baked = TextureUtil.WritePng(px, w, h, path);
            // An upscaled bake keeps the same share of its source on Quest, up to 1024.
            if (srcSide > 0 && Mathf.Max(w, h) > srcSide) size = Mathf.Max(size, Mathf.Min(1024, size * Mathf.Max(w, h) / srcSide));
            // No main texture: the bake is only a colour plus decals and relief, never more than it was made at.
            if (main == null) size = Mathf.Min(size, Mathf.Max(w, h), 256);
            TextureUtil.SetAndroidSize(baked, size);
            return baked;
        }

        // Poiyomi decal slots (0-3) that show: enabled, with some blend alpha. An empty texture slot
        // is white in Poiyomi, so a decal without a texture is a flat colour.
        static System.Collections.Generic.List<string> PoiDecals(Material m)
        {
            var list = new System.Collections.Generic.List<string>();
            if (!m.shader.name.ToLowerInvariant().Contains("poiyomi")) return list;
            foreach (var suf in new[] { "", "1", "2", "3" })
            {
                if (!On(m, "_DecalEnabled" + suf) || !m.HasProperty("_DecalTexture" + suf)) continue;
                if (SavedFloat(m, "_DecalBlendAlpha" + suf, 1f) <= 0.001f) continue;
                list.Add(suf);
            }
            return list;
        }

        static void BakePoiDecal(Material m, string suf, Color[] px, int w, int h)
        {
            string idx = suf == "" ? "0" : suf;
            var tex = m.GetTexture("_DecalTexture" + suf);
            var color = m.HasProperty("_DecalColor" + suf) ? m.GetColor("_DecalColor" + suf) : Color.white;
            float alpha = SavedFloat(m, "_DecalBlendAlpha" + suf, 1f);
            int mode = (int)SavedFloat(m, "_DecalBlendType" + suf, 0f);
            var pos = m.HasProperty("_DecalPosition" + suf) ? (Vector2)m.GetVector("_DecalPosition" + suf) : new Vector2(0.5f, 0.5f);
            var scale = m.HasProperty("_DecalScale" + suf) ? (Vector2)m.GetVector("_DecalScale" + suf) : Vector2.one;
            float rot = m.HasProperty("_DecalRotation" + suf) ? m.GetFloat("_DecalRotation" + suf) * Mathf.Deg2Rad : 0f;
            bool tiled = On(m, "_DecalTiled" + suf);
            var st = m.HasProperty("_DecalTexture" + suf + "_ST") ? m.GetVector("_DecalTexture" + suf + "_ST") : new Vector4(1, 1, 0, 0);
            scale.x = Mathf.Abs(scale.x) < 1e-5f ? 1e-5f : scale.x;
            scale.y = Mathf.Abs(scale.y) < 1e-5f ? 1e-5f : scale.y;

            int tw = 1, th = 1, mw = 1, mh = 1;
            Color[] tp = tex != null ? TextureUtil.Pixels(tex, Mathf.Max(w, h), out tw, out th) : new[] { Color.white };
            var maskTex = m.HasProperty("_DecalMask") ? m.GetTexture("_DecalMask") : null;
            Color[] mp = maskTex != null ? TextureUtil.Pixels(maskTex, Mathf.Max(w, h), out mw, out mh) : null;
            int ch = m.HasProperty("_Decal" + idx + "MaskChannel") ? (int)m.GetFloat("_Decal" + idx + "MaskChannel") : 0;
            float cs = Mathf.Cos(rot), sn = Mathf.Sin(rot);

            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w - pos.x, v = (y + 0.5f) / h - pos.y;
                    float du = (u * cs - v * sn) / scale.x + 0.5f, dv = (u * sn + v * cs) / scale.y + 0.5f;
                    if (!tiled && (du < 0 || du > 1 || dv < 0 || dv > 1)) continue;
                    du = du * st.x + st.z; dv = dv * st.y + st.w;
                    if (tiled) { du = Frac(du); dv = Frac(dv); }
                    else { du = Mathf.Clamp01(du); dv = Mathf.Clamp01(dv); }
                    var c = tp[Mathf.Min(th - 1, (int)(dv * th)) * tw + Mathf.Min(tw - 1, (int)(du * tw))] * color;
                    float a = c.a * alpha;
                    if (mp != null)
                    {
                        var mc = mp[Mathf.Min(mh - 1, (int)((y + 0.5f) / h * mh)) * mw + Mathf.Min(mw - 1, (int)((x + 0.5f) / w * mw))];
                        a *= ch == 1 ? mc.g : ch == 2 ? mc.b : ch == 3 ? mc.a : mc.r;
                    }
                    if (a <= 0) continue;
                    var b = px[y * w + x];
                    Color r;
                    switch (mode)
                    {
                        case 1: r = new Color(Mathf.Min(b.r, c.r), Mathf.Min(b.g, c.g), Mathf.Min(b.b, c.b)); break;
                        case 2: r = b * c; break;
                        case 5: r = new Color(Mathf.Max(b.r, c.r), Mathf.Max(b.g, c.g), Mathf.Max(b.b, c.b)); break;
                        case 6: r = Color.white - (Color.white - b) * (Color.white - c); break;
                        case 7: r = b - c; break;
                        case 8: r = b + c; break;
                        case 9: r = new Color(Overlay(b.r, c.r), Overlay(b.g, c.g), Overlay(b.b, c.b)); break;
                        default: r = c; break;
                    }
                    a = Mathf.Clamp01(a);
                    px[y * w + x] = new Color(Mathf.Clamp01(Mathf.Lerp(b.r, r.r, a)), Mathf.Clamp01(Mathf.Lerp(b.g, r.g, a)), Mathf.Clamp01(Mathf.Lerp(b.b, r.b, a)), b.a);
                }
        }

        // A clamped layer (a scar or tattoo placed once with tiling and offset) must not repeat.
        static float Wrap(float t, TextureWrapMode mode)
        {
            switch (mode)
            {
                case TextureWrapMode.Clamp: return Mathf.Clamp01(t);
                case TextureWrapMode.Mirror: return Mathf.PingPong(t, 1f);
                case TextureWrapMode.MirrorOnce: return Mathf.Clamp01(Mathf.Abs(t));
                default: return Frac(t);
            }
        }

        static Color[] Upscale(Color[] px, ref int w, ref int h, int maxSide)
        {
            float k = maxSide / (float)Mathf.Max(w, h);
            int nw = Mathf.RoundToInt(w * k), nh = Mathf.RoundToInt(h * k);
            var o = new Color[nw * nh];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                {
                    float fx = (x + 0.5f) / k - 0.5f, fy = (y + 0.5f) / k - 0.5f;
                    int x0 = Mathf.Clamp((int)Mathf.Floor(fx), 0, w - 1), y0 = Mathf.Clamp((int)Mathf.Floor(fy), 0, h - 1);
                    int x1 = Mathf.Min(x0 + 1, w - 1), y1 = Mathf.Min(y0 + 1, h - 1);
                    float tx = Mathf.Clamp01(fx - x0), ty = Mathf.Clamp01(fy - y0);
                    o[y * nw + x] = Color.Lerp(Color.Lerp(px[y0 * w + x0], px[y0 * w + x1], tx), Color.Lerp(px[y1 * w + x0], px[y1 * w + x1], tx), ty);
                }
            w = nw; h = nh;
            return o;
        }

        // Poiyomi Flat materials still show their normal map through matcaps and reflections (knit
        // ribbing on white socks). The Quest copy drops normal maps there to save download, so the
        // relief is baked into the colour instead.
        static Texture FlatRelief(Material m)
        {
            if (!m.IsKeywordEnabled("_LIGHTINGMODE_FLAT") || !m.HasProperty("_BumpMap")) return null;
            return m.GetTexture("_BumpMap");
        }

        static void BakeRelief(Texture normal, Color[] px, int w, int h, float scale)
        {
            int nw, nh;
            var np = TextureUtil.ReadSource(normal, out nw, out nh);
            var light = new Vector3(0.35f, 0.45f, 0.82f).normalized;
            float flat = light.z;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var c = np[Mathf.Min(nh - 1, y * nh / h) * nw + Mathf.Min(nw - 1, x * nw / w)];
                    // DXT5nm-style maps keep X in alpha; plain ones in red.
                    float nx = (c.r > 0.99f && c.b > 0.99f ? c.a : c.r) * 2 - 1, ny = c.g * 2 - 1;
                    nx *= scale; ny *= scale;
                    float nz = Mathf.Sqrt(Mathf.Max(0, 1 - nx * nx - ny * ny));
                    float shade = Mathf.Clamp(Vector3.Dot(new Vector3(nx, ny, nz).normalized, light) / flat, 0.4f, 1.15f);
                    float k = Mathf.Lerp(1f, shade, 0.7f);
                    var b = px[y * w + x];
                    px[y * w + x] = new Color(Mathf.Clamp01(b.r * k), Mathf.Clamp01(b.g * k), Mathf.Clamp01(b.b * k), b.a);
                }
        }

        static float Overlay(float b, float c)
        {
            return b < 0.5f ? 2 * b * c : 1 - 2 * (1 - b) * (1 - c);
        }

        static float Frac(float f)
        {
            return f - Mathf.Floor(f);
        }

        static bool Bakeable(Material m, string l)
        {
            if (!On(m, "_UseMain" + l + "Tex")) return false;
            if (m.HasProperty("_Main" + l + "TexIsDecal") && m.GetFloat("_Main" + l + "TexIsDecal") > 0.5f) return false;
            if (m.HasProperty("_Main" + l + "Tex_UVMode") && m.GetFloat("_Main" + l + "Tex_UVMode") > 0.5f) return false;
            if (m.HasProperty("_Main" + l + "TexAngle") && Mathf.Abs(m.GetFloat("_Main" + l + "TexAngle")) > 0.001f) return false;
            return m.HasProperty("_Main" + l + "Tex") && m.HasProperty("_Color" + l);
        }
    }
}
