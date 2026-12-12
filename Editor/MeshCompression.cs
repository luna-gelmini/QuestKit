using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace QuestKit
{
    // Unity mesh compression for the generated Quest meshes: the level each renderer gets,
    // which meshes must stay uncompressed, and a check of what compression really changed.
    public static class MeshCompression
    {
        public static ModelImporterMeshCompression LevelFor(QuestPlan plan, Renderer r, string relPath, HashSet<Renderer> seams)
        {
            if (plan.compressExclude.Contains(relPath) || seams.Contains(r)) return ModelImporterMeshCompression.Off;
            bool hidden = !r.enabled || !r.gameObject.activeInHierarchy;
            if (plan.highForHidden && hidden) return ModelImporterMeshCompression.High;
            return plan.meshCompression;
        }

        // Renderers whose open boundary meets another renderer's open boundary (a head and a body
        // joined at the neck). Compressing either side differently would open a crack there.
        public static HashSet<Renderer> SharedSeams(GameObject root)
        {
            // Split meshes share boundary vertices at the same spot; clothing near skin only comes close.
            const float cell = 0.00002f;
            var owners = new Dictionary<Vector3Int, List<int>>();
            var renderers = new List<Renderer>();
            var counts = new List<int>();
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var pts = BoundaryWorld(r);
                if (pts == null || pts.Count == 0) continue;
                int id = renderers.Count;
                renderers.Add(r);
                counts.Add(pts.Count);
                foreach (var p in pts)
                {
                    var k = new Vector3Int(Mathf.RoundToInt(p.x / cell), Mathf.RoundToInt(p.y / cell), Mathf.RoundToInt(p.z / cell));
                    List<int> l;
                    if (!owners.TryGetValue(k, out l)) owners[k] = l = new List<int>();
                    if (!l.Contains(id)) l.Add(id);
                }
            }
            var pairs = new Dictionary<long, int>();
            foreach (var kv in owners)
            {
                foreach (var a in kv.Value)
                    foreach (var b in kv.Value)
                    {
                        if (b <= a) continue;
                        long key = ((long)a << 32) | (uint)b;
                        int c;
                        pairs.TryGetValue(key, out c);
                        pairs[key] = c + 1;
                    }
            }
            var result = new HashSet<Renderer>();
            foreach (var kv in pairs)
            {
                int a = (int)(kv.Key >> 32), b = (int)(kv.Key & 0xffffffff);
                // A real seam is a good part of at least one side's open edge, not a few stray points.
                if (kv.Value < 8 || kv.Value < 0.25f * Mathf.Min(counts[a], counts[b])) continue;
                result.Add(renderers[a]);
                result.Add(renderers[b]);
            }
            return result;
        }

        static List<Vector3> BoundaryWorld(Renderer r)
        {
            var smr = r as SkinnedMeshRenderer;
            var mf = r.GetComponent<MeshFilter>();
            var mesh = smr != null ? smr.sharedMesh : (mf != null && !(r is ParticleSystemRenderer) ? mf.sharedMesh : null);
            if (mesh == null || !mesh.isReadable) return null;
            Vector3[] v;
            Matrix4x4 toWorld;
            if (smr != null)
            {
                var baked = new Mesh();
                smr.BakeMesh(baked, true);
                v = baked.vertices;
                Object.DestroyImmediate(baked);
                toWorld = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
            }
            else
            {
                v = mesh.vertices;
                toWorld = r.transform.localToWorldMatrix;
            }
            if (v.Length != mesh.vertexCount) return null;
            float weldCell = Mathf.Max(1e-9f, mesh.bounds.size.magnitude * 1e-5f);
            var id = new Dictionary<Vector3Int, int>();
            var weld = new int[v.Length];
            var first = new List<int>();
            for (int i = 0; i < v.Length; i++)
            {
                var k = new Vector3Int(Mathf.RoundToInt(v[i].x / weldCell), Mathf.RoundToInt(v[i].y / weldCell), Mathf.RoundToInt(v[i].z / weldCell));
                int w;
                if (!id.TryGetValue(k, out w)) { id[k] = w = id.Count; first.Add(i); }
                weld[i] = w;
            }
            var edges = new Dictionary<long, int>();
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                if (mesh.GetTopology(s) != MeshTopology.Triangles) continue;
                var idx = mesh.GetIndices(s);
                for (int i = 0; i + 2 < idx.Length; i += 3)
                    for (int e = 0; e < 3; e++)
                    {
                        int x = weld[idx[i + e]], y = weld[idx[i + (e + 1) % 3]];
                        if (x == y) continue;
                        long key = x < y ? ((long)x << 32) | (uint)y : ((long)y << 32) | (uint)x;
                        int c;
                        edges.TryGetValue(key, out c);
                        edges[key] = c + 1;
                    }
            }
            var open = new HashSet<int>();
            foreach (var kv in edges)
                if (kv.Value == 1) { open.Add((int)(kv.Key >> 32)); open.Add((int)(kv.Key & 0xffffffff)); }
            return open.Select(w => toWorld.MultiplyPoint3x4(v[first[w]])).ToList();
        }

        // Builds the saved meshes into a throwaway Windows bundle, loads them back and reports the
        // largest position, UV and normal change per renderer. Medium keeps positions exact and
        // UVs under a pixel; High is coarser.
        public static List<string> Verify(List<KeyValuePair<Renderer, string>> meshes, Transform root)
        {
            var lines = new List<string>();
            var outDir = "Temp/QuestKitCmpCheck";
            var existing = new HashSet<string>(AssetDatabase.GetAllAssetBundleNames());
            string name = "qk_cmpcheck.bundle";
            for (int n = 2; existing.Contains(name); n++) name = "qk_cmpcheck" + n + ".bundle";
            AssetBundle bundle = null;
            try
            {
                if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
                Directory.CreateDirectory(outDir);
                var paths = meshes.Select(m => m.Value).Distinct().ToArray();
                var build = new AssetBundleBuild { assetBundleName = name, assetNames = paths };
                var manifest = BuildPipeline.BuildAssetBundles(outDir, new[] { build },
                    BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.UncompressedAssetBundle, BuildTarget.StandaloneWindows64);
                if (manifest == null) { lines.Add("Compression check: bundle build failed, see the Console"); return lines; }
                bundle = AssetBundle.LoadFromFile(Path.Combine(outDir, name));
                if (bundle == null) { lines.Add("Compression check: could not load the test bundle"); return lines; }
                float worstPos = 0, worstUv = 0, worstN = 0;
                var rows = new List<string>();
                foreach (var kv in meshes)
                {
                    var a = AssetDatabase.LoadAssetAtPath<Mesh>(kv.Value);
                    var b = bundle.LoadAsset<Mesh>(kv.Value);
                    if (a == null || b == null || !b.isReadable || a.vertexCount != b.vertexCount) { rows.Add(Leaf(kv.Key) + ": could not compare"); continue; }
                    var va = a.vertices; var vb = b.vertices;
                    float size = Mathf.Max(1e-6f, a.bounds.size.magnitude), pos = 0;
                    for (int i = 0; i < va.Length; i++) pos = Mathf.Max(pos, (va[i] - vb[i]).magnitude);
                    var ua = new List<Vector2>(); var ub = new List<Vector2>();
                    a.GetUVs(0, ua); b.GetUVs(0, ub);
                    float uv = 0;
                    if (ua.Count == ub.Count) for (int i = 0; i < ua.Count; i++) uv = Mathf.Max(uv, (ua[i] - ub[i]).magnitude * 1024f);
                    var na = a.normals; var nb = b.normals;
                    float ang = 0;
                    if (na.Length == nb.Length) for (int i = 0; i < na.Length; i++) if (na[i] != Vector3.zero) ang = Mathf.Max(ang, Vector3.Angle(na[i], nb[i]));
                    float posPct = pos / size * 100f;
                    worstPos = Mathf.Max(worstPos, posPct); worstUv = Mathf.Max(worstUv, uv); worstN = Mathf.Max(worstN, ang);
                    rows.Add(Leaf(kv.Key) + " (" + MeshUtility.GetMeshCompression(a) + "): position " + posPct.ToString("0.###") + "% of size, UV "
                        + uv.ToString("0.0") + " px @1024, normals " + ang.ToString("0.0") + "°");
                }
                lines.Add("Compression check: " + meshes.Count + " meshes, worst position " + worstPos.ToString("0.###") + "%, UV " + worstUv.ToString("0.0") + " px @1024, normals " + worstN.ToString("0.0") + "°");
                lines.AddRange(rows);
            }
            finally
            {
                if (bundle != null) bundle.Unload(true);
                if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
            }
            return lines;
        }

        static string Leaf(Renderer r) { return r != null ? r.name : "?"; }
    }
}
