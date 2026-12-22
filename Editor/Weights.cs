using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace QuestKit
{
    public static class Weights
    {
        [System.Serializable]
        public class Item
        {
            public string path, kind;
            public long bytes;
            public float MB { get { return bytes / (1024f * 1024f); } }
        }

        public static List<Item> FromLastBuild()
        {
            const string written = "Library/LastBuild.buildreport", temp = "Assets/QuestKit/Generated/_lastbuild.buildreport";
            if (!File.Exists(written)) return new List<Item>();
            try
            {
                File.Copy(written, temp, true);
                AssetDatabase.ImportAsset(temp);
                var report = AssetDatabase.LoadAssetAtPath<BuildReport>(temp);
                return report != null ? Read(report) : new List<Item>();
            }
            finally { AssetDatabase.DeleteAsset(temp); }
        }

        static List<Item> Read(BuildReport report)
        {
            var sums = new Dictionary<string, Item>();
            foreach (var pack in report.packedAssets)
            {
                Add(sums, "", "Other", (long)pack.overhead);
                foreach (var c in pack.contents)
                {
                    var kind = Kind(c.type);
                    Add(sums, kind == "Other" ? "" : c.sourceAssetPath, kind, (long)c.packedSize);
                }
            }
            return sums.Values.OrderByDescending(i => i.bytes).ToList();
        }

        static void Add(Dictionary<string, Item> sums, string path, string kind, long bytes)
        {
            Item i;
            if (!sums.TryGetValue(kind + "|" + path, out i)) sums[kind + "|" + path] = i = new Item { path = path, kind = kind };
            i.bytes += bytes;
        }

        static string Kind(System.Type t)
        {
            if (t == null) return "Other";
            if (typeof(Texture).IsAssignableFrom(t)) return "Texture";
            if (t == typeof(Mesh)) return "Mesh";
            if (t == typeof(AudioClip)) return "Audio";
            if (t == typeof(AnimationClip)) return "Animation";
            return "Other";
        }

        public static string NameOf(Item i)
        {
            return string.IsNullOrEmpty(i.path) ? "Objects, controllers, materials" : Path.GetFileNameWithoutExtension(i.path);
        }
    }
}
