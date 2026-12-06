using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace QuestKit
{
    // Poiyomi "UV Tile Discard" (UDIM discard) hides parts of a mesh by UV tile, and toggles often animate it.
    // Quest shaders can't do that, so the parts hidden by default are cut out of the mesh instead.
    public static class UdimDiscard
    {
        static readonly Regex Row = new Regex(@"^_UDIMDiscardRow(\d)_(\d)$");

        // Reads the saved value even when a locked Poiyomi shader no longer exposes the property.
        static Dictionary<string, float> Saved(Material m)
        {
            var d = new Dictionary<string, float>();
            var so = new UnityEditor.SerializedObject(m);
            var floats = so.FindProperty("m_SavedProperties.m_Floats");
            if (floats == null) return d;
            for (int i = 0; i < floats.arraySize; i++)
            {
                var e = floats.GetArrayElementAtIndex(i);
                var k = e.FindPropertyRelative("first");
                var v = e.FindPropertyRelative("second");
                if (k != null && v != null && k.stringValue.Contains("UDIMDiscard")) d[k.stringValue] = v.floatValue;
            }
            return d;
        }

        // Null when the material hides nothing.
        public static bool[,] Tiles(Material m, out int uvChannel)
        {
            uvChannel = 0;
            if (m == null) return null;
            var saved = Saved(m);
            float on;
            if (!saved.TryGetValue("_EnableUDIMDiscardOptions", out on) || on < 0.5f) return null;
            float uv;
            if (saved.TryGetValue("_UDIMDiscardUV", out uv)) uvChannel = Mathf.Clamp(Mathf.RoundToInt(uv), 0, 3);
            var tiles = new bool[4, 4];
            bool any = false;
            foreach (var kv in saved)
            {
                var match = Row.Match(kv.Key);
                if (!match.Success) continue;
                int row = int.Parse(match.Groups[1].Value), col = int.Parse(match.Groups[2].Value);
                if (row <= 3 && col <= 3 && kv.Value > 0.5f) { tiles[row, col] = true; any = true; }
            }
            return any ? tiles : null;
        }

        static bool Hidden(bool[,] tiles, Vector2 uv)
        {
            int col = Mathf.FloorToInt(uv.x), row = Mathf.FloorToInt(uv.y);
            return col >= 0 && col <= 3 && row >= 0 && row <= 3 && tiles[row, col];
        }

        // Returns a copy of the mesh without the hidden triangles, or null when nothing is hidden.
        public static Mesh Apply(Mesh mesh, Material[] mats)
        {
            if (mesh == null || mats == null || !mesh.isReadable) return null;
            Mesh result = null;
            var uvCache = new Dictionary<int, List<Vector2>>();
            for (int s = 0; s < mesh.subMeshCount && s < mats.Length; s++)
            {
                int ch;
                var tiles = Tiles(mats[s], out ch);
                if (tiles == null || mesh.GetTopology(s) != MeshTopology.Triangles) continue;
                List<Vector2> uv;
                if (!uvCache.TryGetValue(ch, out uv)) { uv = new List<Vector2>(); mesh.GetUVs(ch, uv); uvCache[ch] = uv; }
                if (uv.Count == 0) continue;
                var src = (result ?? mesh).GetTriangles(s);
                var keep = new List<int>(src.Length);
                for (int t = 0; t + 2 < src.Length; t += 3)
                {
                    // Poiyomi discards per vertex: a triangle goes when its corners are in hidden tiles.
                    if (Hidden(tiles, uv[src[t]]) && Hidden(tiles, uv[src[t + 1]]) && Hidden(tiles, uv[src[t + 2]])) continue;
                    keep.Add(src[t]); keep.Add(src[t + 1]); keep.Add(src[t + 2]);
                }
                if (keep.Count == src.Length) continue;
                if (result == null) { result = Object.Instantiate(mesh); result.name = mesh.name; }
                result.SetTriangles(keep, s, false);
            }
            return result;
        }
    }
}
