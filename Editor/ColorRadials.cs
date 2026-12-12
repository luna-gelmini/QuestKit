using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace QuestKit
{
    // Colour toggles made with PC shader features (Poiyomi decal alpha, hue shift, decal colour)
    // do nothing on Quest. On the Quest copy those FX layers are removed together with their menu
    // controls and parameters, and a hue radial on Toon Standard meshes becomes a colour radial:
    // the base texture is brightened and the material colour darkened by the same amount, so the
    // default look is unchanged and animating the colour can tint the mesh any hue.
    public static class ColorRadials
    {
        public class Layer
        {
            public string name;
            public bool hue;
            public HashSet<string> paths = new HashSet<string>();
            public HashSet<string> targetMats = new HashSet<string>(); // material names with spaces removed; "*" = any
        }

        public class Result
        {
            public List<Layer> dead = new List<Layer>();
            public Layer radial;
            public HashSet<string> radialPaths = new HashSet<string>();
            public HashSet<Material> colorize = new HashSet<Material>();
        }

        static Shader toonStandard;

        static bool QuestHas(string prop)
        {
            if (toonStandard == null) toonStandard = Shader.Find("VRChat/Mobile/Toon Standard");
            return toonStandard != null && toonStandard.FindPropertyIndex(prop) >= 0;
        }

        // "_DecalHueShift1_NewMaterial21" -> base "_DecalHueShift1", suffix "NewMaterial21".
        static void Split(Material[] mats, string prop, out string baseProp, out string suffix)
        {
            baseProp = prop;
            suffix = null;
            foreach (var m in mats)
            {
                if (m == null) continue;
                var s = "_" + m.name.Replace(" ", "");
                if (prop.EndsWith(s)) { baseProp = prop.Substring(0, prop.Length - s.Length); suffix = s.Substring(1); return; }
            }
        }

        static IEnumerable<AnimationClip> Clips(Motion m)
        {
            var c = m as AnimationClip;
            if (c != null) { yield return c; yield break; }
            var t = m as BlendTree;
            if (t == null) yield break;
            foreach (var ch in t.children) foreach (var x in Clips(ch.motion)) yield return x;
        }

        static IEnumerable<AnimatorState> States(AnimatorStateMachine sm)
        {
            foreach (var s in sm.states) yield return s.state;
            foreach (var c in sm.stateMachines) foreach (var s in States(c.stateMachine)) yield return s;
        }

        public static AnimatorController Fx(VRCAvatarDescriptor d)
        {
            if (d == null || d.baseAnimationLayers == null) return null;
            foreach (var l in d.baseAnimationLayers)
                if (l.type == VRCAvatarDescriptor.AnimLayerType.FX && !l.isDefault) return l.animatorController as AnimatorController;
            return null;
        }

        public static Result Analyze(QuestPlan plan)
        {
            var res = new Result();
            var fx = Fx(plan.avatar.GetComponent<VRCAvatarDescriptor>());
            if (fx == null) return res;
            var root = plan.avatar.transform;
            foreach (var l in fx.layers)
            {
                var clips = States(l.stateMachine).SelectMany(s => Clips(s.motion)).Distinct().ToList();
                if (clips.Count == 0) continue;
                var info = new Layer { name = l.name, hue = true };
                bool dead = true, any = false;
                foreach (var clip in clips)
                {
                    if (AnimationUtility.GetObjectReferenceCurveBindings(clip).Length > 0) { dead = false; break; }
                    foreach (var b in AnimationUtility.GetCurveBindings(clip))
                    {
                        if (!b.propertyName.StartsWith("material.") || !typeof(Renderer).IsAssignableFrom(b.type)) { dead = false; break; }
                        any = true;
                        var t = root.Find(b.path);
                        var r = t != null ? t.GetComponent<Renderer>() : null;
                        var mats = r != null ? r.sharedMaterials : new Material[0];
                        var prop = b.propertyName.Substring(9);
                        int dot = prop.IndexOf('.');
                        if (dot >= 0) prop = prop.Substring(0, dot);
                        string baseProp, suffix;
                        Split(mats, prop, out baseProp, out suffix);
                        if (QuestHas(baseProp) || baseProp == "_EmissionBlend") { dead = false; break; }
                        if (!baseProp.Contains("HueShift") || baseProp.Contains("Enabled") || baseProp.Contains("Toggle")) info.hue = false;
                        info.paths.Add(b.path);
                        info.targetMats.Add(suffix ?? "*");
                    }
                    if (!dead) break;
                }
                if (dead && any) res.dead.Add(info);
            }

            // Hue radials -> one colour radial over meshes whose Quest materials are all Toon
            // Standard and all named by some hue layer.
            // Materials named by any hue layer (a mesh may mix two hair materials, one per layer).
            var named = new HashSet<string>(res.dead.Where(x => x.hue).SelectMany(x => x.targetMats));
            named.Remove("*");
            foreach (var l in res.dead.Where(x => x.hue))
            {
                var hueMats = l.targetMats.Contains("*") ? new HashSet<string>(l.targetMats.Concat(named)) : named;
                var paths = new HashSet<string>();
                foreach (var p in l.paths)
                {
                    var t = root.Find(p);
                    var r = t != null ? t.GetComponent<Renderer>() : null;
                    if (r == null) continue;
                    var mats = r.sharedMaterials.Where(m => m != null).ToList();
                    bool ok = mats.Count > 0 && mats.All(m =>
                    {
                        var e = plan.Mat(m);
                        if (e == null || (e.mode != MatMode.ToonStandard && e.mode != MatMode.ToonStandardOutline)) return false;
                        return hueMats.Contains("*") || hueMats.Contains(m.name.Replace(" ", ""));
                    });
                    if (ok && !res.radialPaths.Contains(p)) paths.Add(p);
                }
                if (paths.Count == 0) continue;
                if (res.radial == null)
                {
                    res.radial = l;
                    res.radialPaths.UnionWith(paths);
                }
            }
            foreach (var p in res.radialPaths)
            {
                var r = root.Find(p).GetComponent<Renderer>();
                foreach (var m in r.sharedMaterials) if (m != null) res.colorize.Add(m);
            }
            return res;
        }

        // ------------------------------------------------------------ materials

        // Brightens a colourable material's texture so a white tint shows its full colour, and
        // returns the tint that restores the original look.
        public static float Brighten(Color[] px)
        {
            var lum = px.Where(c => c.a > 0.1f).Select(c => Mathf.Max(c.r, Mathf.Max(c.g, c.b))).OrderBy(v => v).ToList();
            if (lum.Count == 0) return 1f;
            float top = Mathf.Max(0.05f, lum[Mathf.Min(lum.Count - 1, (int)(lum.Count * 0.995f))]);
            float k = Mathf.Min(8f, 1f / top);
            for (int i = 0; i < px.Length; i++)
                px[i] = new Color(Mathf.Clamp01(px[i].r * k), Mathf.Clamp01(px[i].g * k), Mathf.Clamp01(px[i].b * k), px[i].a);
            return 1f / k;
        }

        // ------------------------------------------------------------ Quest copy

        public static string Apply(GameObject copy, QuestPlan plan, string folder)
        {
            var res = plan.colorRadials;
            if (res == null || res.dead.Count == 0) return null;
            var d = copy.GetComponent<VRCAvatarDescriptor>();
            var fx = Fx(d);
            if (fx == null) return null;

            // Own copy of FX (AnimationRemap leaves the PC one when it changed nothing).
            if (!AssetDatabase.GetAssetPath(fx).StartsWith(folder))
            {
                var path = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + QuestBuilder.Safe(fx.name) + "_Quest.controller");
                AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(fx), path);
                fx = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
                var layers = d.baseAnimationLayers;
                for (int i = 0; i < layers.Length; i++)
                    if (layers[i].type == VRCAvatarDescriptor.AnimLayerType.FX) layers[i].animatorController = fx;
                d.baseAnimationLayers = layers;
            }

            var deadNames = new HashSet<string>(res.dead.Select(x => x.name));
            string radialParam = null;
            var kept = new List<AnimatorControllerLayer>();
            var removedParams = new HashSet<string>();
            foreach (var l in fx.layers)
            {
                if (!deadNames.Contains(l.name)) { kept.Add(l); continue; }
                if (res.radial != null && l.name == res.radial.name)
                {
                    radialParam = MakeRadial(l, plan, res, folder);
                    if (radialParam != null) { kept.Add(l); continue; }
                }
                foreach (var p in Params(l.stateMachine)) removedParams.Add(p);
            }
            fx.layers = kept.ToArray();
            var stillUsed = new HashSet<string>();
            foreach (var layer in d.baseAnimationLayers.Concat(d.specialAnimationLayers))
            {
                var ac = layer.animatorController as AnimatorController;
                if (ac == null) continue;
                foreach (var l in ac.layers) foreach (var p in Params(l.stateMachine)) stillUsed.Add(p);
                foreach (var l in ac.layers) foreach (var b in States(l.stateMachine).SelectMany(s => s.behaviours).OfType<VRC.SDK3.Avatars.Components.VRCAvatarParameterDriver>())
                    foreach (var pd in b.parameters) { stillUsed.Add(pd.name); stillUsed.Add(pd.source); }
            }
            removedParams.ExceptWith(stillUsed);
            EditorUtility.SetDirty(fx);

            // Parameters and menu: Quest copies without the removed ones.
            if (d.expressionParameters != null && removedParams.Count > 0)
            {
                var ep = Object.Instantiate(d.expressionParameters);
                ep.parameters = ep.parameters.Where(p => !removedParams.Contains(p.name)).ToArray();
                AssetDatabase.CreateAsset(ep, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + QuestBuilder.Safe(d.expressionParameters.name) + "_Quest.asset"));
                d.expressionParameters = ep;
            }
            int controls = 0;
            if (d.expressionsMenu != null && removedParams.Count > 0)
                d.expressionsMenu = CleanMenu(d.expressionsMenu, removedParams, radialParam, folder, new Dictionary<VRCExpressionsMenu, VRCExpressionsMenu>(), ref controls);
            EditorUtility.SetDirty(d);
            AssetDatabase.SaveAssets();
            return (res.dead.Count - (radialParam != null ? 1 : 0)) + " colour layers removed (" + controls + " menu controls)"
                + (radialParam != null ? ", \"" + radialParam + "\" now tints " + res.radialPaths.Count + " meshes" : "");
        }

        static IEnumerable<string> Params(AnimatorStateMachine sm)
        {
            foreach (var s in States(sm))
            {
                if (s.timeParameterActive) yield return s.timeParameter;
                if (s.speedParameterActive) yield return s.speedParameter;
                foreach (var t in s.transitions) foreach (var c in t.conditions) yield return c.parameter;
                foreach (var p in TreeParams(s.motion)) yield return p;
            }
            foreach (var t in sm.anyStateTransitions) foreach (var c in t.conditions) yield return c.parameter;
            foreach (var t in sm.entryTransitions) foreach (var c in t.conditions) yield return c.parameter;
        }

        static IEnumerable<string> TreeParams(Motion m)
        {
            var t = m as BlendTree;
            if (t == null) yield break;
            yield return t.blendParameter;
            if (t.blendType != BlendTreeType.Simple1D) yield return t.blendParameterY;
            foreach (var c in t.children) { if (t.blendType == BlendTreeType.Direct) yield return c.directBlendParameter; foreach (var p in TreeParams(c.motion)) yield return p; }
        }

        // Replaces the layer's clips with one colour clip played by the same motion-time parameter.
        static string MakeRadial(AnimatorControllerLayer l, QuestPlan plan, Result res, string folder)
        {
            var state = States(l.stateMachine).FirstOrDefault(s => s.timeParameterActive);
            if (state == null) return null;
            var clip = new AnimationClip { name = "Quest hair colour" };
            var root = plan.avatar.transform;
            foreach (var p in res.radialPaths)
            {
                var r = root.Find(p).GetComponent<Renderer>();
                var e = plan.Mat(r.sharedMaterials.First(m => m != null));
                float dim = e != null && e.colorScale > 0 ? e.colorScale : 1f;
                var curves = new[] { new AnimationCurve(), new AnimationCurve(), new AnimationCurve() };
                // 0: the original colour; then a hue wheel.
                const int steps = 12;
                for (int i = 0; i <= steps; i++)
                {
                    float t = i / (float)steps;
                    // The material tint is already in the brightened texture.
                    Color c = i == 0 ? new Color(dim, dim, dim) : Color.HSVToRGB((i - 1) / (float)(steps - 1), 0.75f, 1f);
                    // Time in seconds: the clip is 1 s long, motion time 0..1.
                    for (int ch = 0; ch < 3; ch++) curves[ch].AddKey(new Keyframe(t, c[ch]));
                }
                var type = r.GetType();
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(p, type, "material._Color.r"), curves[0]);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(p, type, "material._Color.g"), curves[1]);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(p, type, "material._Color.b"), curves[2]);
            }
            AssetDatabase.CreateAsset(clip, AssetDatabase.GenerateUniqueAssetPath(folder + "/Quest hair colour.anim"));
            state.motion = clip;
            return state.timeParameter;
        }

        static VRCExpressionsMenu CleanMenu(VRCExpressionsMenu menu, HashSet<string> removed, string radialParam, string folder,
            Dictionary<VRCExpressionsMenu, VRCExpressionsMenu> done, ref int dropped)
        {
            if (menu == null) return null;
            VRCExpressionsMenu cached;
            if (done.TryGetValue(menu, out cached)) return cached;
            // Menus from packages stay as they are unless something in them changes.
            done[menu] = menu;
            var controls = new List<VRCExpressionsMenu.Control>();
            bool changed = false;
            foreach (var c in menu.controls)
            {
                var names = new List<string>();
                if (c.parameter != null && !string.IsNullOrEmpty(c.parameter.name)) names.Add(c.parameter.name);
                if (c.subParameters != null) names.AddRange(c.subParameters.Where(s => s != null && !string.IsNullOrEmpty(s.name)).Select(s => s.name));
                if (names.Count > 0 && names.All(removed.Contains)) { changed = true; dropped++; continue; }
                var nc = c;
                if (c.type == VRCExpressionsMenu.Control.ControlType.SubMenu && c.subMenu != null)
                {
                    var sub = CleanMenu(c.subMenu, removed, radialParam, folder, done, ref dropped);
                    if (sub != c.subMenu || (sub != null && sub.controls.Count == 0))
                    {
                        changed = true;
                        if (sub == null || sub.controls.Count == 0) { dropped++; continue; }
                        nc = Copy(c);
                        nc.subMenu = sub;
                    }
                }
                if (radialParam != null && c.subParameters != null && c.subParameters.Any(s => s != null && s.name == radialParam) && !c.name.StartsWith("Hair colour"))
                {
                    nc = Copy(nc);
                    nc.name = "Hair colour";
                    changed = true;
                }
                controls.Add(nc);
            }
            if (!changed) return menu;
            var q = Object.Instantiate(menu);
            q.controls = controls;
            AssetDatabase.CreateAsset(q, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + QuestBuilder.Safe(menu.name) + "_Quest.asset"));
            done[menu] = q;
            return q;
        }

        static VRCExpressionsMenu.Control Copy(VRCExpressionsMenu.Control c)
        {
            return new VRCExpressionsMenu.Control
            {
                name = c.name, icon = c.icon, type = c.type, parameter = c.parameter, value = c.value, style = c.style,
                subMenu = c.subMenu, subParameters = c.subParameters, labels = c.labels
            };
        }
    }
}
