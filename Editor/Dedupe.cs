using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace QuestKit
{
    public static class Dedupe
    {
        public static Dictionary<Texture, Texture> Apply(QuestPlan plan, Dictionary<Material, Material> questMats, string folder, out string note)
        {
            var kept = plan.materials.Where(e => e.mode == MatMode.Keep).Select(e => e.src).ToList();
            var generated = questMats.Values.Where(m => m != null && !kept.Contains(m)).Distinct().ToList();
            var same = Textures(generated, folder);
            int mats = Materials(plan, questMats, kept);
            note = same.Count + mats == 0 ? null : same.Count + " duplicate textures and " + mats + " duplicate materials now shared";
            return same;
        }

        static Dictionary<Texture, Texture> Textures(List<Material> mats, string folder)
        {
            var same = new Dictionary<Texture, Texture>();
            var all = mats.SelectMany(m => m.GetTexturePropertyNames().Select(m.GetTexture)).Where(t => t != null).Distinct()
                .Where(t => AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(t)) is TextureImporter && File.Exists(AssetDatabase.GetAssetPath(t))).ToList();
            foreach (var g in all.GroupBy(t => new FileInfo(AssetDatabase.GetAssetPath(t)).Length).Where(g => g.Count() > 1))
                foreach (var h in g.GroupBy(t => Hash(AssetDatabase.GetAssetPath(t))).Where(h => h.Count() > 1))
                {
                    var firsts = new List<Texture>();
                    foreach (var t in h)
                    {
                        var match = firsts.FirstOrDefault(f => SameImport(f, t));
                        if (match == null) firsts.Add(t); else same[t] = match;
                    }
                }
            foreach (var m in mats)
                foreach (var p in m.GetTexturePropertyNames())
                {
                    var t = m.GetTexture(p);
                    Texture k;
                    if (t != null && same.TryGetValue(t, out k)) { m.SetTexture(p, k); EditorUtility.SetDirty(m); }
                }
            foreach (var g in same.Where(kv => AssetDatabase.GetAssetPath(kv.Value).StartsWith(folder + "/")).GroupBy(kv => kv.Value))
                TextureUtil.SetAndroidSize(g.Key, g.Select(kv => kv.Key).Concat(new[] { g.Key }).Max(t => AndroidSize(t)));
            return same;
        }

        static int AndroidSize(Texture t)
        {
            return ((TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(t))).GetPlatformTextureSettings("Android").maxTextureSize;
        }

        static string Hash(string path)
        {
            using (var md5 = MD5.Create())
            using (var f = File.OpenRead(path)) return System.BitConverter.ToString(md5.ComputeHash(f));
        }

        static bool SameImport(Texture a, Texture b)
        {
            if (TextureUtil.SourceSize(a) != TextureUtil.SourceSize(b)) return false;
            var x = new TextureImporterSettings();
            var y = new TextureImporterSettings();
            ((TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(a))).ReadTextureSettings(x);
            ((TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(b))).ReadTextureSettings(y);
            return TextureImporterSettings.Equal(x, y);
        }

        static int Materials(QuestPlan plan, Dictionary<Material, Material> questMats, List<Material> kept)
        {
            if (plan.avatar.GetComponentsInChildren<MonoBehaviour>(true).Any(c => c != null && c.GetType().Name == "ModularAvatarMaterialSwap")) return 0;
            var skip = new HashSet<Material>(Atlas.Plan(plan).SelectMany(g => g.materials).Select(e => e.src).Concat(kept));
            var first = new Dictionary<string, Material>();
            var swap = new Dictionary<Material, Material>();
            foreach (var e in plan.materials)
            {
                Material q;
                if (skip.Contains(e.src) || !questMats.TryGetValue(e.src, out q) || q == null) continue;
                var name = q.name;
                q.name = "";
                var key = EditorJsonUtility.ToJson(q);
                q.name = name;
                Material f;
                if (first.TryGetValue(key, out f)) { if (f != q) swap[q] = f; }
                else first[key] = q;
            }
            foreach (var src in questMats.Keys.ToList())
            {
                Material f;
                if (questMats[src] != null && swap.TryGetValue(questMats[src], out f)) questMats[src] = f;
            }
            return swap.Count;
        }
    }
}
