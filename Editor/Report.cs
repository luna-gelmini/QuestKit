using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace QuestKit
{
    public static class Report
    {
        [System.Serializable]
        public class Stats
        {
            public string when;
            public int triangles, materialSlots, skinnedMeshes, physBones, physBoneTransforms, contacts, parameterCost, editsApplied, layersLifted;
            public float measuredMB = -1;
            public float expectedMB = -1;
            public List<string> notes = new List<string>();
            public List<BuildCheck.Item> checks = new List<BuildCheck.Item>();
            public List<Weights.Item> weights = new List<Weights.Item>();
        }

        [System.Serializable]
        public class Pair
        {
            public Stats current, previous;
        }

        static string PathFor(string folder) { return folder + "/build_report.json"; }

        public static Pair Load(string folder)
        {
            var p = PathFor(folder);
            return File.Exists(p) ? JsonUtility.FromJson<Pair>(File.ReadAllText(p)) : null;
        }

        public static Stats Measure(GameObject copy)
        {
            var s = new Stats { when = System.DateTime.Now.ToString("yyyy-MM-dd HH:mm") };
            foreach (var r in copy.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer) continue;
                var smr = r as SkinnedMeshRenderer;
                var mf = r.GetComponent<MeshFilter>();
                var mesh = smr != null ? smr.sharedMesh : mf != null ? mf.sharedMesh : null;
                if (mesh == null) continue;
                if (smr != null) s.skinnedMeshes++;
                s.materialSlots += r.sharedMaterials.Length;
                for (int i = 0; i < mesh.subMeshCount; i++) s.triangles += (int)(mesh.GetIndexCount(i) / 3);
            }
            var pbs = copy.GetComponentsInChildren<VRCPhysBone>(true);
            s.physBones = pbs.Length;
            foreach (var pb in pbs)
            {
                var root = pb.rootTransform != null ? pb.rootTransform : pb.transform;
                var ignore = new HashSet<Transform>(pb.ignoreTransforms.Where(t => t != null));
                var live = root.GetComponentsInChildren<Transform>(true).Where(t => !Ignored(t, root, ignore)).ToList();
                s.physBoneTransforms += live.Count;
                if (pb.endpointPosition != Vector3.zero) s.physBoneTransforms += live.Count(t => !t.Cast<Transform>().Any(c => !ignore.Contains(c)));
            }
            s.contacts = copy.GetComponentsInChildren<VRC.Dynamics.ContactBase>(true).Length;
            var desc = copy.GetComponent<VRCAvatarDescriptor>();
            if (desc != null && desc.expressionParameters != null) s.parameterCost = desc.expressionParameters.CalcTotalCost();
            return s;
        }

        static bool Ignored(Transform t, Transform root, HashSet<Transform> ignore)
        {
            for (var x = t; x != null && x != root.parent; x = x.parent) if (ignore.Contains(x)) return true;
            return false;
        }

        public static void Save(QuestPlan plan, GameObject copy, string folder)
        {
            var old = Load(folder);
            var s = Measure(copy);
            s.editsApplied = plan.lastEdits;
            s.layersLifted = plan.lastLayers;
            s.notes = plan.lastNotes.ToList();
            s.checks = plan.lastChecks.ToList();
            s.expectedMB = plan.Project()[Stat.DownloadMB];
            Directory.CreateDirectory(folder);
            File.WriteAllText(PathFor(folder), JsonUtility.ToJson(new Pair { current = s, previous = old != null ? old.current : null }, true));
        }

        public static void SetMeasured(string folder, float mb, List<Weights.Item> weights = null)
        {
            var pair = Load(folder);
            if (pair == null || pair.current == null) return;
            pair.current.measuredMB = mb;
            pair.current.checks.RemoveAll(c => c.name == BuildCheck.DownloadName || c.name == BuildCheck.UnpackedName);
            if (pair.current.expectedMB > 0) pair.current.checks.Add(BuildCheck.Download(pair.current.expectedMB, mb));
            pair.current.weights = weights ?? new List<Weights.Item>();
            if (pair.current.weights.Count > 0) pair.current.checks.Add(BuildCheck.Unpacked(pair.current.weights.Sum(w => w.MB)));
            File.WriteAllText(PathFor(folder), JsonUtility.ToJson(pair, true));
        }

        public static IEnumerable<string> Lines(Pair pair)
        {
            if (pair == null || pair.current == null) yield break;
            var c = pair.current;
            var p = pair.previous != null && !string.IsNullOrEmpty(pair.previous.when) ? pair.previous : null;
            yield return "Built " + c.when + (p != null ? "   (previous build " + p.when + ")" : "");
            yield return Line("Triangles", c.triangles, p != null ? p.triangles : -1);
            yield return Line("Material slots", c.materialSlots, p != null ? p.materialSlots : -1);
            yield return Line("Skinned meshes", c.skinnedMeshes, p != null ? p.skinnedMeshes : -1);
            yield return Line("PhysBones", c.physBones, p != null ? p.physBones : -1);
            yield return Line("PhysBone transforms", c.physBoneTransforms, p != null ? p.physBoneTransforms : -1);
            yield return Line("Contacts", c.contacts, p != null ? p.contacts : -1);
            yield return Line("Parameter cost", c.parameterCost, p != null ? p.parameterCost : -1) + " / 256";
            if (c.measuredMB > 0)
                yield return "Download size: " + c.measuredMB.ToString("0.00") + " MB" + (p != null && p.measuredMB > 0 ? "  (was " + p.measuredMB.ToString("0.00") + ")" : "");
            if (c.editsApplied > 0) yield return "Your edits re-applied: " + c.editsApplied;
            if (c.layersLifted > 0) yield return "Layered surfaces lifted: " + c.layersLifted;
        }

        static string Line(string label, int now, int before)
        {
            if (before < 0 || before == now) return label + ": " + now;
            return label + ": " + now + "  (was " + before + ")";
        }
    }
}
