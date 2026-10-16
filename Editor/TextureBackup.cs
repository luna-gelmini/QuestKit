using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace QuestKit
{
    // Quest texture sizes are Android overrides on the original textures, which other avatars may
    // share. Before the first change to a texture its original Android settings are saved here, so
    // they can be put back.
    public static class TextureBackup
    {
        [Serializable]
        class Entry
        {
            public string guid;
            public bool overridden;
            public int maxTextureSize;
            public int format;
        }

        [Serializable]
        class Data
        {
            public List<Entry> entries = new List<Entry>();
        }

        public static string PathFor(string folder)
        {
            return folder + "/texture_backup.json";
        }

        public static bool Exists(string folder)
        {
            return File.Exists(PathFor(folder));
        }

        public static int Count(string folder)
        {
            return Exists(folder) ? Load(folder).entries.Count : 0;
        }

        // Records textures not already in the backup, so repeated builds keep the true originals.
        public static void Save(string folder, IEnumerable<Texture> textures)
        {
            var data = Exists(folder) ? Load(folder) : new Data();
            var known = new HashSet<string>();
            foreach (var e in data.entries) known.Add(e.guid);
            foreach (var t in textures)
            {
                var path = AssetDatabase.GetAssetPath(t);
                var ti = AssetImporter.GetAtPath(path) as TextureImporter;
                var guid = AssetDatabase.AssetPathToGUID(path);
                if (ti == null || string.IsNullOrEmpty(guid) || !known.Add(guid)) continue;
                var ps = ti.GetPlatformTextureSettings("Android");
                data.entries.Add(new Entry { guid = guid, overridden = ps.overridden, maxTextureSize = ps.maxTextureSize, format = (int)ps.format });
            }
            Directory.CreateDirectory(folder);
            File.WriteAllText(PathFor(folder), JsonUtility.ToJson(data, true));
        }

        // Puts every saved texture back to its original Android settings and deletes the backup.
        public static int Restore(string folder)
        {
            if (!Exists(folder)) return 0;
            int restored = 0;
            foreach (var e in Load(folder).entries)
            {
                var path = AssetDatabase.GUIDToAssetPath(e.guid);
                var ti = string.IsNullOrEmpty(path) ? null : AssetImporter.GetAtPath(path) as TextureImporter;
                if (ti == null) continue;
                var ps = ti.GetPlatformTextureSettings("Android");
                if (ps.overridden == e.overridden && ps.maxTextureSize == e.maxTextureSize && (int)ps.format == e.format) continue;
                ps.overridden = e.overridden;
                ps.maxTextureSize = e.maxTextureSize;
                ps.format = (TextureImporterFormat)e.format;
                ti.SetPlatformTextureSettings(ps);
                ti.SaveAndReimport();
                restored++;
            }
            File.Delete(PathFor(folder));
            AssetDatabase.Refresh();
            return restored;
        }

        static Data Load(string folder)
        {
            return JsonUtility.FromJson<Data>(File.ReadAllText(PathFor(folder))) ?? new Data();
        }
    }
}
