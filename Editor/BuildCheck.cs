using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace QuestKit
{
    public static class BuildCheck
    {
        [System.Serializable]
        public class Item
        {
            public string name, expected, result, hint;
            public bool ok;
        }

        public const string DownloadName = "Download size", UnpackedName = "Unpacked size";
        const float UnpackedLimitMB = 40f;

        public static Item Unpacked(float mb)
        {
            bool ok = mb <= UnpackedLimitMB;
            return Make(UnpackedName, ok, "under 40 MB", mb.ToString("0.0") + " MB", ok ? "" : "VRChat blocks Android avatars over 40 MB unpacked. See What takes up space.");
        }

        static Item Make(string name, bool ok, string expected, string result, string hint = "")
        {
            return new Item { name = name, ok = ok, expected = expected, result = result, hint = hint };
        }

        public static List<Item> Numbers(QuestPlan plan, GameObject copy)
        {
            var want = plan.Project();
            var got = Report.Measure(copy);
            var items = new List<Item>();
            int tris = Mathf.RoundToInt(want[Stat.Triangles]);
            bool over = got.triangles > tris * 1.1f + 50, under = got.triangles < tris * 0.7f - 50;
            items.Add(Make("Triangles", !over && !under, "about " + tris, got.triangles.ToString(),
                over ? "The simplifier stopped early to protect the shape." : under ? "More geometry is gone than planned. Check for missing parts." : ""));
            int slots = copy.GetComponentsInChildren<Renderer>(true).Where(r => !(r is ParticleSystemRenderer)).Sum(r => Mathf.Min(r.sharedMaterials.Length, SubMeshes(r)));
            items.Add(AtMost("Material slots", want[Stat.MaterialSlots], slots, "Merging or the atlas joined less than planned."));
            items.Add(Same("Skinned meshes", want[Stat.SkinnedMeshes], got.skinnedMeshes, "A merge was skipped, or a mesh was lost."));
            items.Add(Same("PhysBones", want[Stat.PhysBones], got.physBones, "Quest turns all of them off over the Poor limit."));
            items.Add(AtMost("PhysBone transforms", want[Stat.PhysBoneTransforms], got.physBoneTransforms, "Quest turns all PhysBones off over the Poor limit."));
            items.Add(Same("Contacts", want[Stat.Contacts], got.contacts, ""));
            return items;
        }

        public static Item Download(float expected, float measured)
        {
            bool ok = measured <= Mathf.Max(expected * 1.3f, expected + 0.5f);
            return Make(DownloadName, ok, "about " + expected.ToString("0.0") + " MB", measured.ToString("0.00") + " MB",
                ok ? "" : "Something bigger than planned is in the upload. Audio, animations and textures the plan does not count are the usual cause.");
        }

        static Item Same(string name, float want, int got, string hint)
        {
            int w = Mathf.RoundToInt(want);
            return Make(name, w == got, w.ToString(), got.ToString(), w == got ? "" : hint);
        }

        static Item AtMost(string name, float want, int got, string hint)
        {
            int w = Mathf.RoundToInt(want);
            return Make(name, got <= w, w.ToString(), got.ToString(), got <= w ? "" : hint);
        }

        static Mesh MeshOf(Renderer r)
        {
            var smr = r as SkinnedMeshRenderer;
            if (smr != null) return smr.sharedMesh;
            var mf = r.GetComponent<MeshFilter>();
            return mf != null && !(r is ParticleSystemRenderer) ? mf.sharedMesh : null;
        }

        static int SubMeshes(Renderer r)
        {
            var m = MeshOf(r);
            return m != null ? m.subMeshCount : 0;
        }

        public static List<Item> Behaviour(QuestPlan plan, GameObject copy)
        {
            var items = new List<Item>();
            var pc = plan.avatar;
            var a = pc.GetComponent<VRCAvatarDescriptor>();
            var b = copy.GetComponent<VRCAvatarDescriptor>();
            if (a != null && b == null) items.Add(Make("Avatar Descriptor", false, "present", "missing"));
            if (a != null && b != null)
            {
                Visemes(a, b, items);
                Blink(a, b, items);
                items.Add(Make("View point", (a.ViewPosition - b.ViewPosition).magnitude < 0.001f, V(a.ViewPosition), V(b.ViewPosition), ""));
            }
            Parameters(pc, copy, items);
            items.Add(Make("Avatar scale", (pc.transform.localScale - copy.transform.localScale).magnitude < 0.0001f, V(pc.transform.localScale), V(copy.transform.localScale), ""));
            Bones(pc, copy, items);
            Height(plan, copy, items);
            Feet(copy, items);
            Skin(pc, copy, items);
            Animations(plan, copy, items);
            PcMaterials(copy, items);
            Poses(pc, copy, items);
            Look(pc, copy, items);
            return items;
        }

        static void Poses(GameObject pc, GameObject copy, List<Item> items)
        {
            var anim = pc.GetComponent<Animator>();
            if (anim == null || !anim.isHuman) return;
            var poses = new[] { Pose.Proxy("Sit"), Pose.Proxy("Crouch"), Pose.Proxy("Crawl"), Pose.ArmsUp }.Where(p => p != null).ToList();
            var bad = new List<string>();
            try
            {
                using (var a = new PoseRig(pc))
                using (var b = new PoseRig(copy))
                {
                    if (!b.Ok) bad.Add("the copy is not humanoid");
                    else
                        foreach (var p in poses)
                        {
                            float off = PoseRig.Stray(a, b, p, Mathf.Max(0.01f, 0.015f * pc.transform.lossyScale.y));
                            if (off > 0.002f) bad.Add(p.name + " " + (off * 100).ToString("0.#") + "%");
                        }
                }
            }
            catch (System.Exception ex) { bad.Add("could not run: " + ex.Message); }
            items.Add(Make("Poses", bad.Count == 0, "bends like PC", bad.Count == 0 ? "bends like PC" : "vertices out of place: " + string.Join(", ", bad.ToArray()),
                bad.Count == 0 ? "" : "Pick that pose under the preview to see where."));
        }

        static void Look(GameObject pc, GameObject copy, List<Item> items)
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null || pc.scene != copy.scene) return;
            Object.DestroyImmediate(Preview.Render(pc, copy));
            if (Preview.bodyAreas + Preview.faceAreas == 0) return;
            bool ok = Preview.bodyOff <= Preview.bodyAreas * 0.1f && Preview.faceOff <= Preview.faceAreas * 0.1f;
            items.Add(Make("Colours", ok, "close to PC", Preview.bodyOff + " of " + Preview.bodyAreas + " body and " + Preview.faceOff + " of " + Preview.faceAreas + " face areas look different",
                ok ? "" : "A material came out too bright, too dark or in another colour. Open the photo below to see where."));
        }

        static string V(Vector3 v) { return v.x.ToString("0.###") + " / " + v.y.ToString("0.###") + " / " + v.z.ToString("0.###"); }

        static string Few(IEnumerable<string> names)
        {
            var l = names.Distinct().ToList();
            return string.Join(", ", l.Take(6).ToArray()) + (l.Count > 6 ? " and " + (l.Count - 6) + " more" : "");
        }

        static void Visemes(VRCAvatarDescriptor a, VRCAvatarDescriptor b, List<Item> items)
        {
            if (a.lipSync != VRC.SDKBase.VRC_AvatarDescriptor.LipSyncStyle.VisemeBlendShape || a.VisemeBlendShapes == null) return;
            var from = a.VisemeSkinnedMesh != null ? a.VisemeSkinnedMesh.sharedMesh : null;
            if (from == null) return;
            var works = a.VisemeBlendShapes.Where(s => !string.IsNullOrEmpty(s) && from.GetBlendShapeIndex(s) >= 0).Distinct().ToList();
            var to = b.VisemeSkinnedMesh != null ? b.VisemeSkinnedMesh.sharedMesh : null;
            var lost = to == null ? works : works.Where(s => to.GetBlendShapeIndex(s) < 0).ToList();
            items.Add(Make("Visemes", lost.Count == 0, works.Count + " shapes", works.Count - lost.Count + " shapes",
                lost.Count == 0 ? "" : to == null ? "The face mesh is missing, so the mouth won't move." : "Missing: " + Few(lost)));
        }

        static void Parameters(GameObject pc, GameObject copy, List<Item> items)
        {
            var a = Synced(pc);
            var b = Synced(copy);
            if (a.Count == 0 && b.Count == 0) return;
            int at = 0;
            while (at < a.Count && at < b.Count && a[at] == b[at]) at++;
            bool ok = at == a.Count && at == b.Count;
            items.Add(Make("Synced parameters", ok, a.Count + " in PC order", ok ? b.Count + " in PC order" : b.Count + ", different from number " + (at + 1),
                ok ? "" : "PC and Quest players will see each other's toggles wrong. PC has " + (at < a.Count ? a[at] : "nothing") + " there, Quest has " + (at < b.Count ? b[at] : "nothing") + "."));
        }

        static List<string> Synced(GameObject root)
        {
            var list = new List<string>();
            var d = root.GetComponent<VRCAvatarDescriptor>();
            if (d != null && d.expressionParameters != null && d.expressionParameters.parameters != null)
                list.AddRange(d.expressionParameters.parameters.Where(p => p != null && p.networkSynced && !string.IsNullOrEmpty(p.name)).Select(p => p.name + " (" + p.valueType + ")"));
            foreach (var c in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (c == null || c.GetType().Name != "ModularAvatarParameters") continue;
                var arr = new SerializedObject(c).FindProperty("parameters");
                for (int i = 0; arr != null && i < arr.arraySize; i++)
                {
                    var e = arr.GetArrayElementAtIndex(i);
                    var type = e.FindPropertyRelative("syncType");
                    var local = e.FindPropertyRelative("localOnly");
                    if (type == null || type.intValue == 0 || (local != null && local.boolValue)) continue;
                    list.Add(e.FindPropertyRelative("nameOrPrefix").stringValue + " (" + type.enumDisplayNames[type.enumValueIndex] + ")");
                }
            }
            return list;
        }

        static List<string> Lids(VRCAvatarDescriptor d)
        {
            var s = d.customEyeLookSettings;
            var m = s.eyelidsSkinnedMesh != null ? s.eyelidsSkinnedMesh.sharedMesh : null;
            return (s.eyelidsBlendshapes ?? new int[0]).Select(i => i < 0 ? "none" : m != null && i < m.blendShapeCount ? m.GetBlendShapeName(i) : "missing").ToList();
        }

        static void Blink(VRCAvatarDescriptor a, VRCAvatarDescriptor b, List<Item> items)
        {
            if (!a.enableEyeLook || a.customEyeLookSettings.eyelidType != VRCAvatarDescriptor.EyelidType.Blendshapes) return;
            var x = string.Join(", ", Lids(a).ToArray());
            var y = string.Join(", ", Lids(b).ToArray());
            items.Add(Make("Blink shapes", x == y, x, y, x == y ? "" : "Blinking or looking up and down uses the wrong expression."));
        }

        static void Bones(GameObject pc, GameObject copy, List<Item> items)
        {
            var x = pc.GetComponent<Animator>();
            var y = copy.GetComponent<Animator>();
            if (x == null || !x.isHuman) return;
            if (y == null || !y.isHuman) { items.Add(Make("Humanoid rig", false, "humanoid", "not humanoid")); return; }
            float worst = 0;
            string where = "";
            var lost = new List<string>();
            foreach (HumanBodyBones hb in System.Enum.GetValues(typeof(HumanBodyBones)))
            {
                if (hb == HumanBodyBones.LastBone) continue;
                var p = x.GetBoneTransform(hb);
                if (p == null) continue;
                var q = y.GetBoneTransform(hb);
                if (q == null) { lost.Add(hb.ToString()); continue; }
                float d = (pc.transform.InverseTransformPoint(p.position) - copy.transform.InverseTransformPoint(q.position)).magnitude;
                if (d > worst) { worst = d; where = hb.ToString(); }
            }
            items.Add(Make("Humanoid bones", lost.Count == 0, "all present", lost.Count == 0 ? "all present" : lost.Count + " missing", lost.Count == 0 ? "" : "Missing: " + Few(lost)));
            bool ok = worst < 0.002f;
            items.Add(Make("Bone positions", ok, "same as PC", ok ? "same as PC" : (worst * 100f).ToString("0.0") + " cm off at " + where,
                ok ? "" : "The Quest copy can sink, float or stand differently."));
        }

        static void Height(QuestPlan plan, GameObject copy, List<Item> items)
        {
            var removed = new HashSet<Component>(plan.components.Where(c => c.remove).Select(c => c.c));
            float lowA, highA, lowB, highB;
            bool a = Extent(plan.avatar, r => !removed.Contains(r), m => { var e = plan.Mat(m); return e == null || (e.mode != MatMode.Drop && e.mode != MatMode.Hidden); }, out lowA, out highA);
            bool b = Extent(copy, r => true, m => true, out lowB, out highB);
            if (!a) return;
            if (!b) { items.Add(Make("Visible body", false, "visible", "nothing visible")); return; }
            float slack = Mathf.Max(0.01f, (highA - lowA) * 0.01f);
            bool feet = Mathf.Abs(lowA - lowB) <= slack, top = Mathf.Abs(highA - highB) <= slack;
            items.Add(Make("Lowest point", feet, Cm(lowA), Cm(lowB), feet ? "" : "The feet are at another height, so it can sink or float. A part you removed can also explain it."));
            items.Add(Make("Highest point", top, Cm(highA), Cm(highB), top ? "" : "A part you removed can explain it."));
        }

        static void Feet(GameObject copy, List<Item> items)
        {
            var animator = copy.GetComponent<Animator>();
            if (animator == null || !animator.isHuman) return;
            var feet = new HashSet<Transform>();
            foreach (var hb in new[] { HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot })
            {
                var t = animator.GetBoneTransform(hb);
                if (t != null) feet.UnionWith(t.GetComponentsInChildren<Transform>(true));
            }
            float low = float.MaxValue;
            string who = "";
            foreach (var smr in copy.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = smr.sharedMesh;
                if (mesh == null || !mesh.isReadable || !smr.enabled || !Shown(smr.transform, copy.transform)) continue;
                var bones = smr.bones;
                var bw = mesh.boneWeights;
                if (bw.Length != mesh.vertexCount || !bones.Any(b => b != null && feet.Contains(b))) continue;
                var baked = new Mesh();
                Skinning.Bake(smr, baked);
                var v = baked.vertices;
                Object.DestroyImmediate(baked);
                var m = copy.transform.worldToLocalMatrix * Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
                for (int i = 0; i < v.Length; i++)
                {
                    int b = bw[i].boneIndex0;
                    if (b >= bones.Length || bones[b] == null || !feet.Contains(bones[b])) continue;
                    float y = m.MultiplyPoint3x4(v[i]).y;
                    if (y < low) { low = y; who = smr.name; }
                }
            }
            if (low == float.MaxValue) return;
            low *= copy.transform.lossyScale.y;
            bool ok = low > -0.015f && low < 0.03f;
            items.Add(Make("Feet on the floor", ok, "0 cm", Cm(low), ok ? "" : (low < 0 ? "The soles sink into the floor" : "The soles hang above the floor") + " (" + who + "). Check the PC avatar too: the build keeps its height."));
        }

        static string Cm(float m) { return (m * 100f).ToString("0.0") + " cm"; }

        static bool Extent(GameObject root, System.Func<Renderer, bool> use, System.Func<Material, bool> draws, out float low, out float high)
        {
            low = float.MaxValue;
            high = float.MinValue;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = MeshOf(r);
                if (mesh == null || !mesh.isReadable || !r.enabled || !Shown(r.transform, root.transform) || !use(r)) continue;
                var smr = r as SkinnedMeshRenderer;
                Vector3[] v;
                Matrix4x4 m;
                if (smr != null)
                {
                    var baked = new Mesh();
                    Skinning.Bake(smr, baked);
                    v = baked.vertices;
                    Object.DestroyImmediate(baked);
                    m = Matrix4x4.TRS(r.transform.position, r.transform.rotation, Vector3.one);
                }
                else { v = mesh.vertices; m = r.transform.localToWorldMatrix; }
                m = root.transform.worldToLocalMatrix * m;
                var mats = r.sharedMaterials;
                for (int s = 0; s < mesh.subMeshCount && s < mats.Length; s++)
                {
                    if (!draws(mats[s])) continue;
                    foreach (var i in mesh.GetIndices(s))
                    {
                        float y = m.MultiplyPoint3x4(v[i]).y;
                        if (y < low) low = y;
                        if (y > high) high = y;
                    }
                }
            }
            return low <= high;
        }

        static bool Shown(Transform t, Transform root)
        {
            for (var x = t; x != null && x != root; x = x.parent) if (!x.gameObject.activeSelf) return false;
            return true;
        }

        static IEnumerable<string> Unbound(GameObject root)
        {
            foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.sharedMesh == null) { yield return smr.name; continue; }
                var bones = smr.bones;
                if (bones.Length == 0) continue;
                foreach (var w in smr.sharedMesh.boneWeights)
                    if ((w.weight0 > 0 && Gone(bones, w.boneIndex0)) || (w.weight1 > 0 && Gone(bones, w.boneIndex1))
                        || (w.weight2 > 0 && Gone(bones, w.boneIndex2)) || (w.weight3 > 0 && Gone(bones, w.boneIndex3))) { yield return smr.name; break; }
            }
        }

        static bool Gone(Transform[] bones, int i) { return i >= bones.Length || bones[i] == null; }

        static void Skin(GameObject pc, GameObject copy, List<Item> items)
        {
            var before = new HashSet<string>(Unbound(pc));
            var bad = Unbound(copy).Where(n => !before.Contains(n)).ToList();
            items.Add(Make("Meshes and their bones", bad.Count == 0, "all attached", bad.Count == 0 ? "all attached" : bad.Count + " broken", bad.Count == 0 ? "" : "Missing mesh or bone: " + Few(bad)));
        }

        struct Source
        {
            public RuntimeAnimatorController controller;
            public string prefix;
            public bool climb;
        }

        static IEnumerable<Source> Controllers(GameObject root)
        {
            var d = root.GetComponent<VRCAvatarDescriptor>();
            if (d != null)
                foreach (var l in (d.baseAnimationLayers ?? new VRCAvatarDescriptor.CustomAnimLayer[0]).Concat(d.specialAnimationLayers ?? new VRCAvatarDescriptor.CustomAnimLayer[0]))
                    if (l.animatorController != null) yield return new Source { controller = l.animatorController, prefix = "" };
            foreach (var c in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (c == null) continue;
                var ns = c.GetType().Namespace ?? "";
                if (!ns.StartsWith("nadena") && !ns.StartsWith("VF")) continue;
                var prefix = AnimationRemap.PrefixFor(c, root.transform);
                var it = new SerializedObject(c).GetIterator();
                while (it.Next(true))
                    if (it.propertyType == SerializedPropertyType.ObjectReference && it.objectReferenceValue is RuntimeAnimatorController)
                        yield return new Source { controller = (RuntimeAnimatorController)it.objectReferenceValue, prefix = prefix, climb = ns.StartsWith("VF") };
            }
        }

        static Transform Resolve(Transform root, Source s, string path)
        {
            if (s.climb && path.StartsWith("/")) return root.Find(path.TrimStart('/'));
            if (s.climb)
                for (var p = s.prefix; !string.IsNullOrEmpty(p); p = p.Contains("/") ? p.Substring(0, p.LastIndexOf('/')) : "")
                {
                    var t = root.Find(p + "/" + path);
                    if (t != null) return t;
                }
            else if (!string.IsNullOrEmpty(s.prefix)) path = path == "" ? s.prefix : s.prefix + "/" + path;
            return path == "" ? root : root.Find(path);
        }

        static string Missing(Transform root, Source s, EditorCurveBinding b)
        {
            var t = Resolve(root, s, b.path);
            if (t == null) return "object";
            if (b.type == typeof(GameObject) || b.type == typeof(Transform) || b.type == typeof(Animator)) return null;
            if (!typeof(Component).IsAssignableFrom(b.type)) return null;
            var c = t.GetComponent(b.type);
            if (c == null) return b.type.Name;
            var smr = c as SkinnedMeshRenderer;
            if (smr != null && b.propertyName.StartsWith("blendShape.") && (smr.sharedMesh == null || smr.sharedMesh.GetBlendShapeIndex(b.propertyName.Substring(11)) < 0))
                return "shape " + b.propertyName.Substring(11);
            var r = c as Renderer;
            int slot = QuestBuilder.SlotOf(b.propertyName);
            if (r != null && slot >= r.sharedMaterials.Length) return "material slot " + slot;
            return null;
        }

        static void Animations(QuestPlan plan, GameObject copy, List<Item> items)
        {
            var removed = new HashSet<string>(plan.components.Where(c => c.remove).Select(c => c.path));
            var was = new HashSet<string>();
            foreach (var s in Controllers(plan.avatar))
                foreach (var clip in s.controller.animationClips.Where(c => c != null).Distinct())
                    foreach (var b in AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip)))
                        if (Missing(plan.avatar.transform, s, b) == null) was.Add(Key(s, b));

            int curves = 0;
            var broken = new List<string>();
            foreach (var s in Controllers(copy))
                foreach (var clip in s.controller.animationClips.Where(c => c != null).Distinct())
                    foreach (var b in AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip)))
                    {
                        if (!was.Contains(Key(s, b)) && (QuestBuilder.SlotOf(b.propertyName) < 0 || Resolve(copy.transform, s, b.path) == null)) continue;
                        curves++;
                        var gone = Missing(copy.transform, s, b);
                        if (gone == null) continue;
                        var full = string.IsNullOrEmpty(s.prefix) ? b.path : s.prefix + "/" + b.path;
                        if (removed.Contains(full) || removed.Contains(b.path)) continue;
                        broken.Add(clip.name.Replace("_Quest", "") + " (" + b.path + ": " + gone + ")");
                    }
            broken = broken.Distinct().ToList();
            items.Add(Make("Animation targets", broken.Count == 0, "every target found", broken.Count == 0 ? "every target found" : broken.Count + " lost", broken.Count == 0 ? "" : "These toggles or expressions can stop working: " + Few(broken)));
        }

        static string Key(Source s, EditorCurveBinding b) { return s.prefix + "|" + b.path + "|" + b.type + "|" + b.propertyName; }

        static void PcMaterials(GameObject copy, List<Item> items)
        {
            var bad = EditorUtility.CollectDependencies(new Object[] { copy }).OfType<Material>()
                .Where(m => m.shader != null && !m.shader.name.StartsWith("VRChat/Mobile/") && !m.shader.name.StartsWith("Hidden/")).Select(m => m.name).Distinct().ToList();
            items.Add(Make("PC materials in the upload", bad.Count == 0, "none", bad.Count == 0 ? "none" : bad.Count.ToString(), bad.Count == 0 ? "" : "Still referenced: " + Few(bad)));
        }
    }
}
