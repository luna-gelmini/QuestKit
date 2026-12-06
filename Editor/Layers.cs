using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace QuestKit
{
    public static class Layers
    {
        const float Cell = 0.001f;
        const float SharedFraction = 0.3f;
        const float Push = 0.0006f;

        public struct Unit
        {
            public Renderer r;
            public int sub;
        }

        class Sample
        {
            public Unit unit;
            public int[] verts;
            public Vector3[] world;
            public int queue;
        }

        static Mesh MeshOf(Renderer r)
        {
            var smr = r as SkinnedMeshRenderer;
            if (smr != null) return smr.sharedMesh;
            var mf = r.GetComponent<MeshFilter>();
            return mf != null ? mf.sharedMesh : null;
        }

        static Vector3[] WorldVertices(Renderer r, Mesh mesh)
        {
            var smr = r as SkinnedMeshRenderer;
            Vector3[] v;
            if (smr != null)
            {
                var baked = new Mesh();
                smr.BakeMesh(baked, true);
                v = baked.vertices;
                Object.DestroyImmediate(baked);
            }
            else v = mesh.vertices;
            var m = r.transform.localToWorldMatrix;
            for (int i = 0; i < v.Length; i++) v[i] = m.MultiplyPoint3x4(v[i]);
            return v;
        }

        static List<Sample> Collect(IEnumerable<Renderer> renderers)
        {
            var samples = new List<Sample>();
            foreach (var r in renderers)
            {
                if (r == null || r is ParticleSystemRenderer) continue;
                var mesh = MeshOf(r);
                if (mesh == null || !mesh.isReadable) continue;
                var world = WorldVertices(r, mesh);
                var mats = r.sharedMaterials;
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    var verts = mesh.GetIndices(s).Distinct().ToArray();
                    if (verts.Length == 0) continue;
                    var mat = s < mats.Length ? mats[s] : null;
                    samples.Add(new Sample
                    {
                        unit = new Unit { r = r, sub = s },
                        verts = verts,
                        world = verts.Select(i => world[i]).ToArray(),
                        queue = mat != null ? mat.renderQueue : 2000,
                    });
                }
            }
            return samples;
        }

        static Vector3Int Key(Vector3 p)
        {
            return new Vector3Int(Mathf.RoundToInt(p.x / Cell), Mathf.RoundToInt(p.y / Cell), Mathf.RoundToInt(p.z / Cell));
        }

        static List<KeyValuePair<Sample, Sample>> Pairs(List<Sample> samples)
        {
            var owners = new Dictionary<Vector3Int, List<int>>();
            for (int i = 0; i < samples.Count; i++)
                foreach (var p in samples[i].world)
                {
                    var k = Key(p);
                    List<int> list;
                    if (!owners.TryGetValue(k, out list)) owners[k] = list = new List<int>();
                    if (list.Count == 0 || list[list.Count - 1] != i) list.Add(i);
                }

            var pairs = new List<KeyValuePair<Sample, Sample>>();
            for (int i = 0; i < samples.Count; i++)
            {
                var shared = new Dictionary<int, int>();
                foreach (var p in samples[i].world)
                    foreach (var j in owners[Key(p)])
                        if (j != i) { int c; shared.TryGetValue(j, out c); shared[j] = c + 1; }
                foreach (var kv in shared)
                {
                    var a = samples[i];
                    var b = samples[kv.Key];
                    if (kv.Value < a.world.Length * SharedFraction) continue;
                    bool aOnTop = a.queue != b.queue ? a.queue > b.queue : a.world.Length < b.world.Length
                        || (a.world.Length == b.world.Length && i > kv.Key);
                    if (aOnTop) pairs.Add(new KeyValuePair<Sample, Sample>(a, b));
                }
            }
            return pairs;
        }

        public static HashSet<Renderer> Find(IEnumerable<Renderer> renderers)
        {
            var result = new HashSet<Renderer>();
            foreach (var p in Pairs(Collect(renderers)))
            {
                result.Add(p.Key.unit.r);
                result.Add(p.Value.unit.r);
            }
            return result;
        }

        // Surfaces that lie on top of another one (decals, makeup, clothes over skin), and how far the build lifts them.
        public const float Lift = Push;
        public static List<Unit> Tops(IEnumerable<Renderer> renderers)
        {
            return Pairs(Collect(renderers)).Select(p => p.Key.unit).Distinct().ToList();
        }

        public static int Separate(GameObject copy)
        {
            var tops = Pairs(Collect(copy.GetComponentsInChildren<Renderer>(true))).Select(p => p.Key)
                .GroupBy(s => s.unit.r).ToList();
            int moved = 0;
            foreach (var group in tops)
            {
                var r = group.Key;
                var mesh = MeshOf(r);
                var meshScale = r.bounds.size.magnitude / Mathf.Max(1e-9f, mesh.bounds.size.magnitude);
                float push = Push / Mathf.Max(1e-9f, meshScale);
                var copyMesh = UnityEditor.AssetDatabase.Contains(mesh) ? Object.Instantiate(mesh) : mesh;
                copyMesh.name = mesh.name;
                var v = copyMesh.vertices;
                var n = copyMesh.normals;
                if (n.Length != v.Length) { copyMesh.RecalculateNormals(); n = copyMesh.normals; }
                var done = new HashSet<int>();
                foreach (var s in group)
                    foreach (var i in s.verts)
                        if (done.Add(i)) v[i] += n[i] * push;
                copyMesh.vertices = v;
                copyMesh.RecalculateBounds();
                var smr = r as SkinnedMeshRenderer;
                if (smr != null) smr.sharedMesh = copyMesh;
                else r.GetComponent<MeshFilter>().sharedMesh = copyMesh;
                moved += group.Count();
            }
            return moved;
        }
    }
}
