using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace QuestKit
{
    public static class TextureUtil
    {
        public static Color[] Read(Texture tex, int maxSize, out int w, out int h, Vector2? scale = null, Vector2? offset = null)
        {
            float s = maxSize > 0 ? Mathf.Min(1f, maxSize / (float)Mathf.Max(tex.width, tex.height)) : 1f;
            w = Mathf.Max(1, Mathf.RoundToInt(tex.width * s));
            h = Mathf.Max(1, Mathf.RoundToInt(tex.height * s));
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var prev = RenderTexture.active;
            Graphics.Blit(tex, rt, scale ?? Vector2.one, offset ?? Vector2.zero);
            RenderTexture.active = rt;
            var t2 = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            t2.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            t2.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            var px = t2.GetPixels();
            Object.DestroyImmediate(t2);
            return px;
        }

        public static int SourceSize(Texture tex)
        {
            var ti = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(tex)) as TextureImporter;
            if (ti == null) return Mathf.Max(tex.width, tex.height);
            int w, h;
            ti.GetSourceTextureWidthAndHeight(out w, out h);
            int max = ti.GetPlatformTextureSettings("Standalone").overridden ? ti.GetPlatformTextureSettings("Standalone").maxTextureSize : ti.maxTextureSize;
            return Mathf.Min(Mathf.Max(w, h), max);
        }

        public static Color[] ReadSource(Texture tex, out int w, out int h)
        {
            var path = AssetDatabase.GetAssetPath(tex);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".png" || ext == ".jpg" || ext == ".jpeg")
            {
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
                if (t.LoadImage(File.ReadAllBytes(path)))
                {
                    int max = SourceSize(tex);
                    if (Mathf.Max(t.width, t.height) <= max)
                    {
                        w = t.width; h = t.height;
                        var px = t.GetPixels();
                        Object.DestroyImmediate(t);
                        return px;
                    }
                    var scaled = Read(t, max, out w, out h);
                    Object.DestroyImmediate(t);
                    return scaled;
                }
                Object.DestroyImmediate(t);
            }
            return Read(tex, 0, out w, out h);
        }

        public const int FlatSize = 32;
        static readonly Dictionary<string, bool> flat = new Dictionary<string, bool>();

        public static bool IsFlat(Texture tex)
        {
            if (!(tex is Texture2D)) return false;
            var path = AssetDatabase.GetAssetPath(tex);
            if (string.IsNullOrEmpty(path)) return false;
            var key = path + "|" + AssetDatabase.GetAssetDependencyHash(path);
            bool f;
            if (flat.TryGetValue(key, out f)) return f;
            int w, h;
            f = OneColour(Read(tex, 64, out w, out h)) && OneColour(ReadSource(tex, out w, out h));
            flat[key] = f;
            return f;
        }

        static bool OneColour(Color[] px)
        {
            Color lo = px[0], hi = px[0];
            foreach (var c in px)
                for (int i = 0; i < 4; i++) { lo[i] = Mathf.Min(lo[i], c[i]); hi[i] = Mathf.Max(hi[i], c[i]); }
            for (int i = 0; i < 4; i++) if (hi[i] - lo[i] > 2.5f / 255f) return false;
            return true;
        }

        public static Color[] Pixels(Texture tex, int maxSide, out int w, out int h)
        {
            var px = ReadSource(tex, out w, out h);
            if (Mathf.Max(w, h) <= maxSide) return px;
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            t.SetPixels(px);
            t.Apply();
            var scaled = Read(t, maxSide, out w, out h);
            Object.DestroyImmediate(t);
            return scaled;
        }

        public static bool InMemory;

        public static Texture2D WritePng(Color[] px, int w, int h, string assetPath)
        {
            if (InMemory)
            {
                var mt = new Texture2D(w, h, TextureFormat.RGBA32, true, false) { hideFlags = HideFlags.HideAndDontSave, name = Path.GetFileNameWithoutExtension(assetPath) };
                mt.SetPixels(px);
                mt.Apply(true);
                return mt;
            }
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            t.SetPixels(px);
            t.Apply();
            Directory.CreateDirectory(Path.GetDirectoryName(assetPath));
            File.WriteAllBytes(assetPath, t.EncodeToPNG());
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(assetPath);
            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        public static void SetAndroidSize(Texture tex, int size)
        {
            if (InMemory || tex == null) return;
            var ti = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(tex)) as TextureImporter;
            if (ti == null) return;
            var ps = ti.GetPlatformTextureSettings("Android");
            if (ps.overridden && ps.maxTextureSize == size && ps.format == TextureImporterFormat.ASTC_6x6) return;
            ps.overridden = true;
            ps.maxTextureSize = size;
            ps.format = TextureImporterFormat.ASTC_6x6;
            ti.SetPlatformTextureSettings(ps);
            ti.SaveAndReimport();
        }
    }
}
