using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace QuestKit
{
    public static class Edits
    {
        [System.Serializable]
        public class Edit
        {
            public string kind, path, name, value;
            public string Target { get { return kind + "|" + path + "|" + name; } }

            public string Describe()
            {
                string where = string.IsNullOrEmpty(path) ? "(root)" : path;
                switch (kind)
                {
                    case "deleted": return "Deleted " + where;
                    case "active": return (value == "1" ? "Turned on " : "Turned off ") + where;
                    case "transform": return "Moved " + where;
                    case "rendererEnabled": return (value == "1" ? "Enabled renderer on " : "Disabled renderer on ") + where;
                    case "material": return "Material slot " + name + " on " + where + " -> " + Path.GetFileNameWithoutExtension(value);
                    case "blend": return "Shape " + name + " on " + where + " = " + value;
                    case "componentRemoved": return "Removed " + name + " from " + where;
                    case "componentEnabled": return (value == "1" ? "Enabled " : "Disabled ") + name + " on " + where;
                }
                return kind + " " + where;
            }
        }

        [System.Serializable]
        class Store { public List<Edit> edits = new List<Edit>(); }

        [System.Serializable]
        class Snapshot { public List<Edit> state = new List<Edit>(); }

        static string StorePath(string folder) { return folder + "/quest_edits.json"; }
        static string SnapshotPath(string folder) { return folder + "/quest_snapshot.json"; }

        public static List<Edit> Load(string folder)
        {
            var p = StorePath(folder);
            return File.Exists(p) ? JsonUtility.FromJson<Store>(File.ReadAllText(p)).edits : new List<Edit>();
        }

        public static void SaveEdits(string folder, List<Edit> edits)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(StorePath(folder), JsonUtility.ToJson(new Store { edits = edits }, true));
        }

        public static void Forget(string folder, Edit e)
        {
            var list = Load(folder);
            list.RemoveAll(x => x.Target == e.Target);
            SaveEdits(folder, list);
        }

        static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        static string N(float f) { return f.ToString("R", Inv); }
        static string F(Vector3 v) { return N(v.x) + "," + N(v.y) + "," + N(v.z); }
        static string F(Quaternion q) { return N(q.x) + "," + N(q.y) + "," + N(q.z) + "," + N(q.w); }

        static float[] Floats(string s) { return s.Split(',').Select(x => float.Parse(x, Inv)).ToArray(); }

        static bool TryTransform(string value, out float[][] parts)
        {
            parts = null;
            var p = value.Split(';');
            if (p.Length != 3) return false;
            try { parts = p.Select(Floats).ToArray(); }
            catch (System.FormatException) { return false; }
            if (parts[0].Length != 3 || parts[1].Length != 4 || parts[2].Length != 3) return false;
            return parts.SelectMany(a => a).All(f => !float.IsNaN(f) && !float.IsInfinity(f) && Mathf.Abs(f) < 1e5f);
        }

        static string ComponentName(Component c, Component[] all)
        {
            var type = c.GetType();
            return type.FullName + "#" + System.Array.IndexOf(all.Where(x => x != null && x.GetType() == type).ToArray(), c);
        }

        static List<Edit> Capture(GameObject root)
        {
            var state = new List<Edit>();
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                var path = QuestPlan.RelPath(root.transform, t);
                state.Add(new Edit { kind = "exists", path = path });
                state.Add(new Edit { kind = "active", path = path, value = t.gameObject.activeSelf ? "1" : "0" });
                if (t != root.transform)
                    state.Add(new Edit { kind = "transform", path = path, value = F(t.localPosition) + ";" + F(t.localRotation) + ";" + F(t.localScale) });
                var all = t.GetComponents<Component>();
                foreach (var c in all)
                {
                    if (c == null || c is Transform) continue;
                    var name = ComponentName(c, all);
                    state.Add(new Edit { kind = "component", path = path, name = name });
                    var b = c as Behaviour;
                    if (b != null) state.Add(new Edit { kind = "componentEnabled", path = path, name = name, value = b.enabled ? "1" : "0" });
                }
                var r = t.GetComponent<Renderer>();
                if (r == null) continue;
                state.Add(new Edit { kind = "rendererEnabled", path = path, value = r.enabled ? "1" : "0" });
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                    state.Add(new Edit { kind = "material", path = path, name = i.ToString(), value = mats[i] != null ? AssetDatabase.GetAssetPath(mats[i]) : "" });
                var smr = r as SkinnedMeshRenderer;
                if (smr != null && smr.sharedMesh != null)
                    for (int i = 0; i < smr.sharedMesh.blendShapeCount; i++)
                        state.Add(new Edit { kind = "blend", path = path, name = smr.sharedMesh.GetBlendShapeName(i), value = N(smr.GetBlendShapeWeight(i)) });
            }
            return state;
        }

        public static void SaveSnapshot(GameObject copy, string folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(SnapshotPath(folder), JsonUtility.ToJson(new Snapshot { state = Capture(copy) }));
        }

        public static bool HasSnapshot(string folder) { return File.Exists(SnapshotPath(folder)); }

        static Dictionary<Transform, bool> SelfMoving(GameObject root)
        {
            var result = new Dictionary<Transform, bool>();
            foreach (var pb in root.GetComponentsInChildren<VRCPhysBone>(true))
            {
                var start = pb.rootTransform != null ? pb.rootTransform : pb.transform;
                AddChain(start, true, new HashSet<Transform>(pb.ignoreTransforms.Where(x => x != null)), result);
            }
            foreach (var c in root.GetComponentsInChildren<VRC.Dynamics.VRCConstraintBase>(true))
                result[c.TargetTransform != null ? c.TargetTransform : c.transform] = false;
            foreach (var c in root.GetComponentsInChildren<UnityEngine.Animations.IConstraint>(true))
                result[((Component)c).transform] = false;
            return result;
        }

        static void AddChain(Transform t, bool start, HashSet<Transform> ignore, Dictionary<Transform, bool> into)
        {
            if (ignore.Contains(t)) return;
            bool known;
            into[t] = start && (!into.TryGetValue(t, out known) || known);
            foreach (Transform c in t) AddChain(c, false, ignore, into);
        }

        static bool IsSwing(Dictionary<Transform, bool> moving, Transform t, string from, string to)
        {
            bool positionCounts;
            float[][] a, b;
            if (t == null || !moving.TryGetValue(t, out positionCounts)) return false;
            if (!TryTransform(from, out a) || !TryTransform(to, out b)) return false;
            if (a[2].Where((v, i) => Mathf.Abs(v - b[2][i]) > 1e-3f * Mathf.Max(1f, Mathf.Abs(v))).Any()) return false;
            return !positionCounts || !a[0].Where((v, i) => Mathf.Abs(v - b[0][i]) > 1e-5f).Any();
        }

        public static int DropSwings(GameObject copy, List<Edit> edits)
        {
            if (!edits.Any(e => e.kind == "transform")) return 0;
            var moving = SelfMoving(copy);
            return edits.RemoveAll(e =>
            {
                if (e.kind != "transform") return false;
                var t = copy.transform.Find(e.path);
                return t != null && IsSwing(moving, t, F(t.localPosition) + ";" + F(t.localRotation) + ";" + F(t.localScale), e.value);
            });
        }

        public static List<Edit> Diff(GameObject copy, string folder)
        {
            var result = new List<Edit>();
            if (copy == null || !HasSnapshot(folder)) return result;
            var before = JsonUtility.FromJson<Snapshot>(File.ReadAllText(SnapshotPath(folder))).state;
            var now = Capture(copy).ToDictionary(e => e.kind + "|" + e.path + "|" + e.name, e => e.value);
            var deleted = new HashSet<string>(before.Where(e => e.kind == "exists" && !now.ContainsKey("exists|" + e.path + "|")).Select(e => e.path));
            foreach (var p in deleted)
                if (!deleted.Contains(ParentPath(p))) result.Add(new Edit { kind = "deleted", path = p });
            var moving = SelfMoving(copy);
            foreach (var e in before)
            {
                if (e.kind == "exists" || deleted.Contains(e.path)) continue;
                string v;
                bool present = now.TryGetValue(e.kind + "|" + e.path + "|" + e.name, out v);
                if (e.kind == "component")
                {
                    if (!present) result.Add(new Edit { kind = "componentRemoved", path = e.path, name = e.name });
                    continue;
                }
                if (!present || v == e.value) continue;
                if (e.kind == "transform" && (SameTransform(v, e.value) || IsSwing(moving, copy.transform.Find(e.path), e.value, v))) continue;
                result.Add(new Edit { kind = e.kind, path = e.path, name = e.name, value = v });
            }
            return result;
        }

        static string ParentPath(string p)
        {
            int i = p.LastIndexOf('/');
            return i < 0 ? "" : p.Substring(0, i);
        }

        static bool SameTransform(string a, string b)
        {
            float[][] pa, pb;
            if (!TryTransform(a, out pa) || !TryTransform(b, out pb)) return true;
            var x = pa.SelectMany(v => v).ToArray();
            var y = pb.SelectMany(v => v).ToArray();
            return !x.Where((v, i) => Mathf.Abs(v - y[i]) > 1e-5f).Any();
        }

        public static List<Edit> Record(GameObject copy, string folder)
        {
            var stored = Load(folder);
            foreach (var e in Diff(copy, folder))
            {
                stored.RemoveAll(x => x.Target == e.Target);
                stored.Add(e);
            }
            SaveEdits(folder, stored);
            return stored;
        }

        public static int Apply(GameObject copy, List<Edit> edits, List<string> failed)
        {
            int applied = 0;
            foreach (var e in edits.Where(x => x.kind != "deleted").Concat(edits.Where(x => x.kind == "deleted")))
            {
                var t = string.IsNullOrEmpty(e.path) ? copy.transform : copy.transform.Find(e.path);
                if (t == null) { failed.Add(e.Describe() + " (not found)"); continue; }
                bool ok = true;
                switch (e.kind)
                {
                    case "deleted": Object.DestroyImmediate(t.gameObject); break;
                    case "active": t.gameObject.SetActive(e.value == "1"); break;
                    case "transform":
                        float[][] parts;
                        if (!TryTransform(e.value, out parts)) { ok = false; break; }
                        t.localPosition = new Vector3(parts[0][0], parts[0][1], parts[0][2]);
                        t.localRotation = new Quaternion(parts[1][0], parts[1][1], parts[1][2], parts[1][3]);
                        t.localScale = new Vector3(parts[2][0], parts[2][1], parts[2][2]);
                        break;
                    case "rendererEnabled":
                        var r = t.GetComponent<Renderer>();
                        if (r != null) r.enabled = e.value == "1"; else ok = false;
                        break;
                    case "material":
                        var rm = t.GetComponent<Renderer>();
                        var mat = string.IsNullOrEmpty(e.value) ? null : AssetDatabase.LoadAssetAtPath<Material>(e.value);
                        int slot = int.Parse(e.name);
                        if (rm != null && slot < rm.sharedMaterials.Length && (mat != null || string.IsNullOrEmpty(e.value)))
                        {
                            var mats = rm.sharedMaterials;
                            mats[slot] = mat;
                            rm.sharedMaterials = mats;
                        }
                        else ok = false;
                        break;
                    case "blend":
                        var smr = t.GetComponent<SkinnedMeshRenderer>();
                        int idx = smr != null && smr.sharedMesh != null ? smr.sharedMesh.GetBlendShapeIndex(e.name) : -1;
                        float weight;
                        if (idx >= 0 && float.TryParse(e.value, System.Globalization.NumberStyles.Float, Inv, out weight)) smr.SetBlendShapeWeight(idx, weight); else ok = false;
                        break;
                    case "componentRemoved":
                    case "componentEnabled":
                        var all = t.GetComponents<Component>();
                        var c = all.FirstOrDefault(x => x != null && ComponentName(x, all) == e.name);
                        if (c == null) { ok = e.kind == "componentRemoved"; break; }
                        if (e.kind == "componentRemoved") Object.DestroyImmediate(c);
                        else { var b = c as Behaviour; if (b != null) b.enabled = e.value == "1"; else ok = false; }
                        break;
                }
                if (ok) applied++; else failed.Add(e.Describe());
            }
            return applied;
        }
    }
}
