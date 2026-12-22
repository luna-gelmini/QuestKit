using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace QuestKit
{
    public class AnimationRemap
    {
        static readonly Dictionary<string, string> Properties = new Dictionary<string, string>
        {
            { "_EmissionBlend", "_EmissionStrength" },
        };

        const float MaxStrength = 1.3f;

        readonly QuestPlan plan;
        readonly Dictionary<string, string> mergedPaths;
        readonly Dictionary<string, int[]> movedSlots;
        readonly Dictionary<Material, Material> questMats;
        readonly string folder;
        readonly Dictionary<string, Dictionary<string, float>> baseValues;
        readonly Dictionary<string, Object> done = new Dictionary<string, Object>();
        public int changed;
        Transform copyRoot;
        readonly HashSet<Material> questSet;

        AnimationRemap(QuestPlan plan, Dictionary<string, string> mergedPaths, Dictionary<string, int[]> movedSlots, Dictionary<Material, Material> questMats, string folder)
        {
            this.plan = plan;
            this.mergedPaths = mergedPaths;
            this.movedSlots = movedSlots;
            this.questMats = questMats;
            this.folder = folder;
            baseValues = BaseValues(plan);
            questSet = new HashSet<Material>(questMats.Values);
        }

        bool Foreign(Material m)
        {
            return m != null && !questMats.ContainsKey(m) && !questSet.Contains(m) && !AssetDatabase.GetAssetPath(m).StartsWith(folder.Substring(0, folder.LastIndexOf('/')));
        }

        Material SlotMaterial(string prefix, EditorCurveBinding b)
        {
            if (copyRoot == null) return null;
            var t = copyRoot.Find(Absolute(prefix, b.path));
            var r = t != null ? t.GetComponent<Renderer>() : null;
            if (r == null) return null;
            int i = 0;
            var m = System.Text.RegularExpressions.Regex.Match(b.propertyName, @"\[(\d+)\]");
            if (m.Success) i = int.Parse(m.Groups[1].Value);
            var mats = r.sharedMaterials;
            return i < mats.Length ? mats[i] : null;
        }

        public static int Apply(GameObject copy, QuestPlan plan, Dictionary<string, string> mergedPaths, Dictionary<string, int[]> movedSlots, Dictionary<Material, Material> questMats, string folder)
        {
            var r = new AnimationRemap(plan, mergedPaths, movedSlots, questMats, folder);
            r.copyRoot = copy.transform;
            var desc = copy.GetComponent<VRCAvatarDescriptor>();
            if (desc != null)
            {
                if (desc.baseAnimationLayers != null)
                    for (int i = 0; i < desc.baseAnimationLayers.Length; i++)
                    {
                        var l = desc.baseAnimationLayers[i];
                        l.animatorController = r.Controller(l.animatorController, "");
                        desc.baseAnimationLayers[i] = l;
                    }
                if (desc.specialAnimationLayers != null)
                    for (int i = 0; i < desc.specialAnimationLayers.Length; i++)
                    {
                        var l = desc.specialAnimationLayers[i];
                        l.animatorController = r.Controller(l.animatorController, "");
                        desc.specialAnimationLayers[i] = l;
                    }
            }

            foreach (var c in copy.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (c == null) continue;
                var ns = c.GetType().Namespace ?? "";
                if (!ns.StartsWith("nadena") && !ns.StartsWith("VF")) continue;
                string prefix = PrefixFor(c, copy.transform);
                r.climb = ns.StartsWith("VF");
                var so = new SerializedObject(c);
                var it = so.GetIterator();
                bool dirty = false;
                while (it.Next(true))
                {
                    if (it.propertyType != SerializedPropertyType.ObjectReference || it.objectReferenceValue == null) continue;
                    var o = it.objectReferenceValue;
                    Object q = o;
                    if (o is RuntimeAnimatorController) q = r.Controller((RuntimeAnimatorController)o, prefix);
                    else if (o is AnimationClip) q = r.Clip((AnimationClip)o, prefix);
                    else if (o is Material && questMats.ContainsKey((Material)o)) q = questMats[(Material)o];
                    if (q != o) { it.objectReferenceValue = q; dirty = true; }
                }
                if (r.MoveSlots(so)) dirty = true;
                if (dirty) so.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.SaveAssets();
            return r.changed;
        }

        internal static string PrefixFor(MonoBehaviour c, Transform root)
        {
            if ((c.GetType().Namespace ?? "").StartsWith("VF"))
            {
                var over = new SerializedObject(c).FindProperty("content.rootObjOverride");
                var go = over != null ? over.objectReferenceValue as GameObject : null;
                return QuestPlan.RelPath(root, go != null ? go.transform : c.transform);
            }
            if (!c.GetType().Name.Contains("MergeAnimator")) return "";
            var so = new SerializedObject(c);
            var mode = so.FindProperty("pathMode");
            if (mode == null || mode.enumValueIndex != 0) return "";
            var rel = so.FindProperty("relativePathRoot.referencePath");
            return rel != null && !string.IsNullOrEmpty(rel.stringValue) ? rel.stringValue : QuestPlan.RelPath(root, c.transform);
        }

        static Dictionary<string, Dictionary<string, float>> BaseValues(QuestPlan plan)
        {
            var result = new Dictionary<string, Dictionary<string, float>>();
            foreach (var info in plan.renderers)
            {
                var values = new Dictionary<string, float>();
                foreach (var m in info.r.sharedMaterials)
                {
                    if (m == null) continue;
                    foreach (var p in Properties.Keys)
                        if (m.HasProperty(p) && !values.ContainsKey(p)) values[p] = m.GetFloat(p);
                }
                result[info.path] = values;
            }
            return result;
        }

        bool Slot(string prefix, EditorCurveBinding b, out string property)
        {
            property = b.propertyName;
            int[] map;
            if (!movedSlots.TryGetValue(Absolute(prefix, b.path), out map)) return true;
            int i = QuestBuilder.SlotOf(property);
            if (i < 0) return true;
            if (i >= map.Length || map[i] < 0) return false;
            property = property.Substring(0, property.LastIndexOf('[') + 1) + map[i] + "]";
            return true;
        }

        bool MoveSlots(SerializedObject so)
        {
            var gone = new List<string>();
            bool dirty = false;
            var it = so.GetIterator();
            while (it.Next(true))
            {
                Transform target;
                int[] map;
                if (!AnimationScan.SlotReference(it, copyRoot, out target) || !movedSlots.TryGetValue(QuestPlan.RelPath(copyRoot, target), out map)) continue;
                int i = it.intValue;
                int to = i >= 0 && i < map.Length ? map[i] : -1;
                if (to < 0) gone.Add(it.propertyPath);
                else if (to != i) { it.intValue = to; dirty = true; }
            }
            for (int k = gone.Count - 1; k >= 0; k--)
            {
                var owner = gone[k].Substring(0, gone[k].LastIndexOf('.'));
                var renderer = so.FindProperty(owner + ".renderer");
                if (renderer != null) renderer.objectReferenceValue = null;
                else so.FindProperty(owner).DeleteCommand();
                dirty = true;
            }
            return dirty;
        }

        bool SlotMoved(string prefix, EditorCurveBinding b)
        {
            string property;
            return !Slot(prefix, b, out property) || property != b.propertyName;
        }

        RuntimeAnimatorController Override(AnimatorOverrideController oc, string prefix)
        {
            Object cached;
            var key = "oc:" + oc.GetInstanceID() + ":" + climb + ":" + prefix;
            if (done.TryGetValue(key, out cached)) return (RuntimeAnimatorController)cached;
            var pairs = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            oc.GetOverrides(pairs);
            var baseController = Controller(oc.runtimeAnimatorController, prefix);
            var remapped = pairs.Select(p => new KeyValuePair<AnimationClip, AnimationClip>(Clip(p.Key, prefix), Clip(p.Value, prefix))).ToList();
            if (baseController == oc.runtimeAnimatorController && !remapped.Where((p, i) => p.Value != pairs[i].Value).Any()) { done[key] = oc; return oc; }
            var q = new AnimatorOverrideController(baseController) { name = oc.name + "_Quest" };
            q.ApplyOverrides(remapped);
            AssetDatabase.CreateAsset(q, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + QuestBuilder.Safe(oc.name) + "_Quest.overrideController"));
            done[key] = q;
            return q;
        }

        RuntimeAnimatorController Controller(RuntimeAnimatorController rc, string prefix)
        {
            if (rc is AnimatorOverrideController) return Override((AnimatorOverrideController)rc, prefix);
            var ac = rc as AnimatorController;
            if (ac == null) return rc;
            Object cached;
            var key = "ac:" + ac.GetInstanceID() + ":" + climb + ":" + prefix;
            if (done.TryGetValue(key, out cached)) return (RuntimeAnimatorController)cached;

            var clipMap = new Dictionary<AnimationClip, AnimationClip>();
            foreach (var clip in ac.animationClips.Distinct())
            {
                var q = Clip(clip, prefix);
                if (q != clip) clipMap[clip] = q;
            }
            if (clipMap.Count == 0) { done[key] = ac; return ac; }

            var path = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + QuestBuilder.Safe(ac.name) + "_Quest.controller");
            AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(ac), path);
            var qac = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            var layers = qac.layers;
            var trees = new Dictionary<BlendTree, BlendTree>();
            foreach (var l in layers) ReplaceIn(l.stateMachine, clipMap, qac, trees);
            bool synced = false;
            foreach (var l in layers)
            {
                if (l.syncedLayerIndex < 0 || l.syncedLayerIndex >= layers.Length) continue;
                foreach (var s in States(layers[l.syncedLayerIndex].stateMachine))
                {
                    var motion = l.GetOverrideMotion(s);
                    if (motion == null) continue;
                    var q = Replace(motion, clipMap, qac, trees);
                    if (q == motion) continue;
                    l.SetOverrideMotion(s, q);
                    synced = true;
                }
            }
            if (synced) qac.layers = layers;
            EditorUtility.SetDirty(qac);
            done[key] = qac;
            return qac;
        }

        AnimationClip Clip(AnimationClip clip, string prefix)
        {
            if (clip == null) return null;
            Object cached;
            var key = "clip:" + clip.GetInstanceID() + ":" + climb + ":" + prefix;
            if (done.TryGetValue(key, out cached)) return (AnimationClip)cached;
            var q = RemapClip(clip, prefix);
            if (q == null) { done[key] = clip; return clip; }
            AssetDatabase.CreateAsset(q, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + QuestBuilder.Safe(clip.name) + "_Quest.anim"));
            done[key] = q;
            changed++;
            return q;
        }

        bool climb;

        string Absolute(string prefix, string path)
        {
            if (climb)
            {
                if (path.StartsWith("/")) return path.TrimStart('/');
                for (var p = prefix; !string.IsNullOrEmpty(p); p = p.Contains("/") ? p.Substring(0, p.LastIndexOf('/')) : "")
                    if (plan.avatar.transform.Find(p + "/" + path) != null) return p + "/" + path;
                return path;
            }
            if (string.IsNullOrEmpty(prefix)) return path;
            return string.IsNullOrEmpty(path) ? prefix : prefix + "/" + path;
        }

        string Relative(string prefix, string abs)
        {
            if (string.IsNullOrEmpty(prefix)) return abs;
            return abs.StartsWith(prefix + "/") ? abs.Substring(prefix.Length + 1) : climb ? "/" + abs : abs;
        }

        bool Merged(string prefix, string path, out string target)
        {
            string abs;
            if (mergedPaths.TryGetValue(Absolute(prefix, path), out abs)) { target = Relative(prefix, abs); return true; }
            target = path;
            return false;
        }

        AnimationClip RemapClip(AnimationClip clip, string prefix)
        {
            var bindings = AnimationUtility.GetCurveBindings(clip);
            var objBindings = AnimationUtility.GetObjectReferenceCurveBindings(clip);
            string unused;
            bool needed = bindings.Any(b => Merged(prefix, b.path, out unused)
                    || (b.propertyName.StartsWith("material.") && Properties.ContainsKey(b.propertyName.Substring(9))))
                || objBindings.Any(b => Merged(prefix, b.path, out unused) || SlotMoved(prefix, b)
                    || AnimationUtility.GetObjectReferenceCurve(clip, b).Any(k => k.value is Material && (questMats.ContainsKey((Material)k.value) || Foreign((Material)k.value))));
            if (!needed) return null;

            var q = Object.Instantiate(clip);
            q.name = clip.name + "_Quest";
            foreach (var b in AnimationUtility.GetCurveBindings(q)) AnimationUtility.SetEditorCurve(q, b, null);
            foreach (var b in AnimationUtility.GetObjectReferenceCurveBindings(q)) AnimationUtility.SetObjectReferenceCurve(q, b, null);

            var written = new HashSet<string>();
            foreach (var b in bindings)
            {
                var curve = AnimationUtility.GetEditorCurve(clip, b);
                var nb = b;
                string target;
                if (Merged(prefix, b.path, out target)) nb.path = target;
                if (b.propertyName.StartsWith("material."))
                {
                    var prop = b.propertyName.Substring(9);
                    string questProp;
                    if (Properties.TryGetValue(prop, out questProp))
                    {
                        RemapValues(curve, BaseValue(Absolute(prefix, b.path), prop));
                        nb.propertyName = "material." + questProp;
                    }
                }
                if (!written.Add(nb.path + "|" + nb.type + "|" + nb.propertyName)) continue;
                AnimationUtility.SetEditorCurve(q, nb, curve);
            }
            foreach (var b in objBindings)
            {
                string property;
                if (!Slot(prefix, b, out property)) continue;
                var keys = AnimationUtility.GetObjectReferenceCurve(clip, b);
                bool drop = false;
                for (int i = 0; i < keys.Length; i++)
                {
                    var m = keys[i].value as Material;
                    if (m != null && questMats.ContainsKey(m)) keys[i].value = questMats[m];
                    else if (Foreign(m))
                    {
                        string mp;
                        var sb2 = b;
                        sb2.propertyName = property;
                        if (Merged(prefix, b.path, out mp)) sb2.path = mp;
                        var slot = SlotMaterial(prefix, sb2);
                        if (slot == null) { drop = true; break; }
                        Debug.LogWarning("[Quest Kit] " + clip.name + ": swap to PC-only material " + m.name + " on " + b.path + " kept the Quest material instead.");
                        keys[i].value = slot;
                    }
                }
                var nb = b;
                nb.propertyName = property;
                string target;
                if (Merged(prefix, b.path, out target)) nb.path = target;
                if (drop) continue;
                if (!written.Add(nb.path + "|" + nb.type + "|" + nb.propertyName)) continue;
                AnimationUtility.SetObjectReferenceCurve(q, nb, keys);
            }
            return q;
        }

        float BaseValue(string absPath, string prop)
        {
            Dictionary<string, float> values;
            if (baseValues.TryGetValue(absPath, out values) && values.ContainsKey(prop) && values[prop] > 1e-4f) return values[prop];
            return 1f;
        }

        static void RemapValues(AnimationCurve curve, float baseValue)
        {
            var keys = curve.keys;
            if (keys.Length == 0) return;
            float rawLo = keys.Min(k => k.value);
            float lo = rawLo / baseValue, hi = keys.Max(k => k.value) / baseValue;
            float a = 1f / baseValue, c = 0f;
            if (hi > MaxStrength && hi - lo > 1e-4f)
            {
                a = (MaxStrength - lo) / (hi - lo) / baseValue;
                c = lo - a * rawLo;
            }
            for (int k = 0; k < keys.Length; k++)
            {
                keys[k].value = keys[k].value * a + c;
                keys[k].inTangent *= a;
                keys[k].outTangent *= a;
            }
            curve.keys = keys;
        }

        static IEnumerable<AnimatorState> States(AnimatorStateMachine sm)
        {
            return sm.states.Select(s => s.state).Concat(sm.stateMachines.SelectMany(c => States(c.stateMachine)));
        }

        static void ReplaceIn(AnimatorStateMachine sm, Dictionary<AnimationClip, AnimationClip> map, AnimatorController owner, Dictionary<BlendTree, BlendTree> trees)
        {
            if (sm == null) return;
            foreach (var s in States(sm)) s.motion = Replace(s.motion, map, owner, trees);
        }

        static Motion Replace(Motion m, Dictionary<AnimationClip, AnimationClip> map, AnimatorController owner, Dictionary<BlendTree, BlendTree> trees)
        {
            var clip = m as AnimationClip;
            AnimationClip q;
            if (clip != null) return map.TryGetValue(clip, out q) ? q : m;
            var tree = m as BlendTree;
            if (tree == null) return m;
            BlendTree known;
            if (trees.TryGetValue(tree, out known)) return known;
            var children = tree.children;
            bool changed = false;
            for (int i = 0; i < children.Length; i++)
            {
                var r = Replace(children[i].motion, map, owner, trees);
                changed |= r != children[i].motion;
                children[i].motion = r;
            }
            var result = tree;
            if (changed && AssetDatabase.GetAssetPath(tree) != AssetDatabase.GetAssetPath(owner))
            {
                result = Object.Instantiate(tree);
                result.name = tree.name;
                result.hideFlags = HideFlags.HideInHierarchy;
                AssetDatabase.AddObjectToAsset(result, owner);
            }
            if (changed) { result.children = children; EditorUtility.SetDirty(result); }
            trees[tree] = result;
            return result;
        }
    }
}
