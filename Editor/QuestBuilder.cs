using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace QuestKit
{
    public static class QuestBuilder
    {
        public static int SlotOf(string property)
        {
            var m = System.Text.RegularExpressions.Regex.Match(property, @"^m_Materials.*\[(\d+)\]");
            return m.Success ? int.Parse(m.Groups[1].Value) : -1;
        }

        static string MaterialFolder(QuestPlan plan, MatEntry e, string folder)
        {
            var name = Safe(e.src.name).ToLowerInvariant();
            if (plan.materials.First(x => Safe(x.src.name).ToLowerInvariant() == name) == e) return folder;
            var own = folder + "/" + Safe(e.key.Substring(4)).Replace(':', '_');
            Directory.CreateDirectory(own);
            AssetDatabase.ImportAsset(own);
            return own;
        }

        public static GameObject Build(QuestPlan plan, System.Action<GameObject> afterBuild = null)
        {
            var src = plan.avatar;
            mergedChains.Clear();
            plan.lastNotes = plan.EnforceHardCaps();
            foreach (var n in plan.lastNotes) Debug.LogWarning("Quest Kit: " + n);
            string folder = FolderFor(plan.outputName);
            Directory.CreateDirectory(folder + "/Meshes");

            var old = src.scene.GetRootGameObjects().FirstOrDefault(g => g.name == plan.outputName && g != src);
            Vector3 pos = old != null ? old.transform.position : src.transform.position + src.transform.right * 1.5f;
            if (old == null)
            {
                var others = src.scene.GetRootGameObjects().Where(g => g != src && g.GetComponent<Animator>() != null).ToList();
                while (others.Any(g => Vector3.Distance(g.transform.position, pos) < 0.5f)) pos += src.transform.right * 1.5f;
            }
            var edits = plan.keepEdits ? Edits.Record(old, folder) : new List<Edits.Edit>();
            if (old != null) Undo.DestroyObjectImmediate(old);

            var copy = Object.Instantiate(src, pos, src.transform.rotation);
            copy.name = plan.outputName;
            copy.SetActive(true);
            Undo.RegisterCreatedObjectUndo(copy, "Build Quest avatar");
            var planData = copy.GetComponent<QuestPlanData>();
            if (planData != null) Object.DestroyImmediate(planData);

            var map = new ObjectMap(src.transform, copy.transform);

            try
            {
                AssetDatabase.StartAssetEditing();
                Progress("Removing components", 0.05f);
                foreach (var e in plan.components.Where(c => c.remove))
                {
                    var c = map.Get(e.c);
                    if (c == null) continue;
                    if (e.isParticles)
                    {
                        var psr = c.GetComponent<ParticleSystemRenderer>();
                        Object.DestroyImmediate(c);
                        if (psr != null) Object.DestroyImmediate(psr);
                    }
                    else DestroyWithDependents(c);
                }

                var keptColliders = new HashSet<Component>();
                foreach (var e in plan.physBones)
                {
                    VRCPhysBone pb;
                    if (e.groupRoot != null)
                    {
                        var memberCopies = e.members.Select(m => map.Get(m) as VRCPhysBone).Where(m => m != null).ToList();
                        pb = e.keep && memberCopies.Count > 0 ? MergeStrands(e, memberCopies, map) : null;
                        foreach (var m in memberCopies) Object.DestroyImmediate(m);
                        if (pb == null) continue;
                    }
                    else
                    {
                        pb = map.Get(e.pb) as VRCPhysBone;
                        if (pb == null) continue;
                        if (!e.keep) { Object.DestroyImmediate(pb); continue; }
                    }
                    if (e.thin) Thin(e, pb, map);
                    if (e.trimColliders)
                    {
                        pb.colliders.Clear();
                        foreach (var c in e.keptColliders)
                        {
                            var cc = map.Get(c) as VRC.Dynamics.VRCPhysBoneColliderBase;
                            if (cc != null) pb.colliders.Add(cc);
                        }
                    }
                    foreach (var c in pb.colliders) if (c != null) keptColliders.Add(c);
                }
                foreach (var col in copy.GetComponentsInChildren<VRCPhysBoneCollider>(true))
                    if (!keptColliders.Contains(col)) Object.DestroyImmediate(col);

                foreach (var e in plan.contacts.Where(c => !c.keep))
                {
                    var c = map.Get(e.c);
                    if (c != null) Object.DestroyImmediate(c);
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            Progress("Baking lilToon layers", 0.15f);
            foreach (var e in plan.materials)
            {
                e.bakedMain = null;
                if (e.mode == MatMode.Drop || e.mode == MatMode.Keep || e.mode == MatMode.Hidden) continue;
                var tex = plan.Tex(e.mainTex);
                e.bakedMain = LilLooks.BakeLayers(e.src, e.mainTex, MaterialFolder(plan, e, folder), tex != null ? tex.size : 1024, out e.tintBaked);
            }

            Progress("Converting materials", 0.2f);
            var questMats = new Dictionary<Material, Material>();
            foreach (var e in plan.materials)
                if (e.mode != MatMode.Drop) questMats[e.src] = MakeMaterial(plan, e, MaterialFolder(plan, e, folder));
            foreach (var r in copy.GetComponentsInChildren<Renderer>(true))
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null || questMats.ContainsKey(m)) continue;
                    var me = plan.Mat(m);
                    if (me != null && questMats.ContainsKey(me.src)) questMats[m] = questMats[me.src];
                }

            var sameTex = Dedupe.Apply(plan, questMats, folder, out plan.lastShared);
            if (plan.lastShared != null) Debug.Log("Quest Kit: " + plan.lastShared);

            Progress("Rebuilding meshes", 0.45f);
            var movedSlots = new Dictionary<string, int[]>();
            foreach (var r in copy.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                var keep = new List<int>();
                for (int i = 0; i < mats.Length; i++)
                {
                    var me = plan.Mat(mats[i]);
                    if (me == null || me.mode != MatMode.Drop) keep.Add(i);
                }
                if (keep.Count < mats.Length)
                    movedSlots[QuestPlan.RelPath(copy.transform, r.transform)] = Enumerable.Range(0, mats.Length).Select(i => keep.IndexOf(i)).ToArray();
                var smr = r as SkinnedMeshRenderer;
                var mf = r.GetComponent<MeshFilter>();
                var mesh = smr != null ? smr.sharedMesh : (mf != null && !(r is ParticleSystemRenderer) ? mf.sharedMesh : null);
                var cut = UdimDiscard.Apply(mesh, mats);
                if (cut != null)
                {
                    if (smr != null) smr.sharedMesh = cut; else mf.sharedMesh = cut;
                    mesh = cut;
                }
                bool strip = plan.stripBlendShapeNormals && mesh != null && mesh.blendShapeCount > 0;
                if (mesh != null && (keep.Count < mats.Length || strip))
                {
                    var nm = CopyMesh(mesh, mats.Length, keep, strip);
                    if (smr != null) smr.sharedMesh = nm; else mf.sharedMesh = nm;
                }
                r.sharedMaterials = keep.Select(i => mats[i] != null && questMats.ContainsKey(mats[i]) ? questMats[mats[i]] : mats[i]).ToArray();
                if (keep.Count == 0) r.enabled = false;
            }

            if (plan.removeShapes)
            {
                Progress("Removing unused shape keys", 0.5f);
                foreach (var info in plan.renderers)
                {
                    if (info.unusedShapes == null || info.unusedShapes.Count == 0) continue;
                    var smr = map.Get(info.r) as SkinnedMeshRenderer;
                    if (smr == null || smr.sharedMesh == null) continue;
                    Cleanup.RemoveShapes(smr, smr.sharedMesh, new HashSet<string>(info.unusedShapes));
                }
            }

            if (plan.reduce)
            {
                Progress("Reducing triangles", 0.55f);
                int before = 0, after = 0;
                var opt = new Decimator.Options { protectedShapes = plan.protectedShapes, maxError = plan.reduceTolerance };
                var removed = new HashSet<Component>(plan.components.Where(c => c.remove).Select(c => c.c));
                int holesAvoided = 0;
                foreach (var info in plan.renderers)
                {
                    if (info.ratio >= 0.999f || info.neverVisible || removed.Contains(info.r)) continue;
                    var r = map.Get(info.r) as Renderer;
                    if (r == null) continue;
                    var smr = r as SkinnedMeshRenderer;
                    var mf = r.GetComponent<MeshFilter>();
                    var mesh = smr != null ? smr.sharedMesh : mf != null ? mf.sharedMesh : null;
                    if (mesh == null) continue;
                    int b = 0, a = 0;
                    Mesh nm = null;
                    int openBefore = OpenEdges(mesh);
                    float ratio = info.ratio;
                    for (int attempt = 0; attempt < 4 && ratio < 0.999f; attempt++)
                    {
                        opt.ratio = ratio;
                        if (nm != null) Object.DestroyImmediate(nm);
                        nm = Decimator.Simplify(mesh, opt, out b, out a);
                        if (nm == null || OpenEdges(nm) <= openBefore * 1.1f + 8) break;
                        holesAvoided++;
                        ratio = (1f + ratio) * 0.5f;
                        if (attempt == 3) { Object.DestroyImmediate(nm); nm = null; b = a = 0; }
                    }
                    before += b; after += a;
                    if (nm == null) continue;
                    if (smr != null) smr.sharedMesh = nm; else mf.sharedMesh = nm;
                }
                plan.lastReduction = before + " → " + after + (holesAvoided > 0 ? " (eased off " + holesAvoided + "x to avoid holes)" : "");
            }

            Progress("Separating layers", 0.62f);
            plan.lastLayers = Layers.Separate(copy);

            Progress("Merging meshes", 0.65f);
            var mergedPaths = new Dictionary<string, string>();
            var mergeGroups = plan.merges.Where(x => x.enabled).Select(g => new
            {
                members = g.members.Select(m => map.Get(m) as SkinnedMeshRenderer).Where(m => m != null && m.sharedMesh != null).ToList(),
                baseR = map.Get(g.baseRenderer) as SkinnedMeshRenderer
            }).ToList();
            foreach (var g in mergeGroups)
            {
                var members = g.members;
                var baseR = g.baseR;
                if (members.Count < 2 || baseR == null) continue;
                var basePath = QuestPlan.RelPath(copy.transform, baseR.transform);
                foreach (var m in members)
                    if (m != baseR) mergedPaths[QuestPlan.RelPath(copy.transform, m.transform)] = basePath;
                MeshMerger.Merge(members, baseR);
            }
            Cleanup.RemapEyelids(src, copy);

            Progress("Fixing animations", 0.7f);
            var animFolder = folder + "/Animations";
            AssetDatabase.DeleteAsset(animFolder);
            Directory.CreateDirectory(animFolder);
            AssetDatabase.Refresh();
            AnimationRemap.Apply(copy, plan, mergedPaths, movedSlots, questMats, animFolder);
            plan.lastColorToggles = ColorRadials.Apply(copy, plan, animFolder);
            var rootAnimator = copy.GetComponent<Animator>();
            if (rootAnimator != null && rootAnimator.runtimeAnimatorController != null) rootAnimator.runtimeAnimatorController = null;

            Progress("Building atlases", 0.72f);
            var groups = Atlas.Plan(plan);
            foreach (var g in groups)
            {
                Material atlasMat;
                var template = questMats[g.materials[0].src];
                var rects = Atlas.Build(plan, g, folder, out atlasMat, template);
                var finalMats = new Dictionary<Material, Material>();
                foreach (var e in g.materials) finalMats[questMats[e.src]] = atlasMat;
                var questRects = new Dictionary<Material, Rect>();
                foreach (var kv in rects) questRects[questMats[kv.Key]] = kv.Value;
                foreach (var r in copy.GetComponentsInChildren<Renderer>(true))
                {
                    if (!r.sharedMaterials.Any(m => m != null && questRects.ContainsKey(m))) continue;
                    var smr = r as SkinnedMeshRenderer;
                    var mf = r.GetComponent<MeshFilter>();
                    var mesh = smr != null ? smr.sharedMesh : mf != null ? mf.sharedMesh : null;
                    if (mesh == null) continue;
                    Material[] newMats;
                    var nm = Atlas.Remap(mesh, r.sharedMaterials, questRects, finalMats, out newMats);
                    if (smr != null) smr.sharedMesh = nm; else mf.sharedMesh = nm;
                    r.sharedMaterials = newMats;
                }
            }

            foreach (var r in copy.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer || plan.renderers.Any(i => i.materialsAnimated && i.path == QuestPlan.RelPath(copy.transform, r.transform))) continue;
                JoinSameMaterial(r);
            }

            if (plan.removeBones)
            {
                Progress("Removing unused bones", 0.74f);
                var keptPBs = copy.GetComponentsInChildren<VRCPhysBone>(true);
                var unused = Cleanup.UnusedBones(copy, new AnimationScan(copy), keptPBs);
                plan.lastBones = unused.Count + " unused, " + Cleanup.RemoveBones(copy, unused) + " deleted";
            }

            Progress("Saving meshes", 0.75f);
            var seams = plan.meshCompression != ModelImporterMeshCompression.Off || plan.highForHidden ? MeshCompression.SharedSeams(copy) : new HashSet<Renderer>();
            var compressed = new List<KeyValuePair<Renderer, string>>();
            int levelsOff = 0;
            foreach (var r in copy.GetComponentsInChildren<Renderer>(true))
            {
                var smr = r as SkinnedMeshRenderer;
                var mf = r.GetComponent<MeshFilter>();
                var mesh = smr != null ? smr.sharedMesh : mf != null ? mf.sharedMesh : null;
                if (mesh == null) continue;
                var relPath = QuestPlan.RelPath(copy.transform, r.transform);
                var level = MeshCompression.LevelFor(plan, r, relPath, seams);
                bool questShaders = r.sharedMaterials.All(m => m != null && UsesUV0Only(m.shader));
                bool dropTangents = !r.sharedMaterials.Any(m => m != null && m.HasProperty("_BumpMap") && m.GetTexture("_BumpMap") != null)
                    && mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Tangent);
                if (AssetDatabase.Contains(mesh))
                {
                    bool saves = level != ModelImporterMeshCompression.Off || dropTangents || (questShaders && HasExtraVertexData(mesh, r.sharedMaterials));
                    if (!saves || !mesh.isReadable) continue;
                    var copyMesh = Object.Instantiate(mesh);
                    copyMesh.name = mesh.name + "_Quest";
                    if (smr != null) smr.sharedMesh = copyMesh; else mf.sharedMesh = copyMesh;
                    mesh = copyMesh;
                }
                if (questShaders) StripExtraVertexData(mesh, r.sharedMaterials);
                if (dropTangents) mesh.tangents = new Vector4[0];
                if (level == ModelImporterMeshCompression.Off && (plan.compressExclude.Contains(relPath) || seams.Contains(r))) levelsOff++;
                MeshUtility.SetMeshCompression(mesh, level);
                var path = AssetDatabase.GenerateUniqueAssetPath(folder + "/Meshes/" + Safe(relPath) + ".asset");
                AssetDatabase.CreateAsset(mesh, path);
                if (level != ModelImporterMeshCompression.Off) compressed.Add(new KeyValuePair<Renderer, string>(r, path));
            }

            if (plan.setTextureSizes)
            {
                Progress("Setting Quest texture sizes", 0.85f);
                var used = plan.textures.Where(x => x.used).ToList();
                TextureBackup.Save(folder, used.Select(x => x.tex));
                foreach (var t in used)
                {
                    var shared = used.Where(o => o == t || (sameTex.ContainsKey(o.tex) && sameTex[o.tex] == t.tex));
                    TextureUtil.SetAndroidSize(t.tex, shared.Max(o => o.size));
                }
                var detail = DetailTextures(copy).Where(x => !used.Any(u => u.tex == x)).ToList();
                TextureBackup.Save(folder, detail);
                var matcaps = new HashSet<Texture>(copy.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                    .Where(m => m != null && m.HasProperty("_Matcap")).SelectMany(m => new[] { m.GetTexture("_Matcap"), m.HasProperty("_MatcapMask") ? m.GetTexture("_MatcapMask") : null }).Where(x => x != null));
                foreach (var x in detail) TextureUtil.SetAndroidSize(x, Mathf.Min(TextureUtil.IsFlat(x) ? TextureUtil.FlatSize : matcaps.Contains(x) ? 256 : 512, TextureUtil.SourceSize(x)));
            }

            AssetDatabase.SaveAssets();
            plan.lastCompression.Clear();
            if (compressed.Count > 0)
            {
                Progress("Checking mesh compression", 0.9f);
                plan.lastCompression = MeshCompression.Verify(compressed, copy.transform);
                if (levelsOff > 0) plan.lastCompression.Insert(1, levelsOff + " mesh(es) kept uncompressed (shared seam or excluded): " + string.Join(", ", seams.Select(x => x.name).Concat(plan.compressExclude.Select(x => x.Substring(x.LastIndexOf('/') + 1))).Distinct().ToArray()));
                Debug.Log("Quest Kit mesh compression check:\n" + string.Join("\n", plan.lastCompression.ToArray()));
            }
            EditorUtility.ClearProgressBar();
            plan.lastChecks = BuildCheck.Numbers(plan, copy);
            if (afterBuild != null) afterBuild(copy);
            IgnoreNewChildren();
            if (edits.Count > 0)
            {
                var failed = new List<string>();
                if (Edits.DropSwings(copy, edits) > 0) Edits.SaveEdits(folder, edits);
                plan.lastEdits = Edits.Apply(copy, edits, failed);
                foreach (var f in failed) plan.lastNotes.Add("Could not re-apply your edit: " + f);
            }
            else plan.lastEdits = 0;
            Edits.SaveSnapshot(copy, folder);
            plan.lastChecks.AddRange(BuildCheck.Behaviour(plan, copy));
            foreach (var c in plan.lastChecks.Where(c => !c.ok))
                Debug.LogWarning("Quest Kit check: " + c.name + ": expected " + c.expected + ", got " + c.result + (string.IsNullOrEmpty(c.hint) ? "" : ". " + c.hint), copy);
            Report.Save(plan, copy, folder);
            Selection.activeGameObject = copy;
            return copy;
        }

        static void JoinSameMaterial(Renderer r)
        {
            var smr = r as SkinnedMeshRenderer;
            var mf = r.GetComponent<MeshFilter>();
            var mesh = smr != null ? smr.sharedMesh : mf != null ? mf.sharedMesh : null;
            var mats = r.sharedMaterials;
            if (mesh == null || !mesh.isReadable || mats.Length != mesh.subMeshCount || mats.Any(m => m == null) || mats.Distinct().Count() == mats.Length) return;
            for (int s = 0; s < mesh.subMeshCount; s++) if (mesh.GetTopology(s) != MeshTopology.Triangles) return;
            var final = mats.Distinct().ToArray();
            var parts = final.Select(m => Enumerable.Range(0, mats.Length).Where(s => mats[s] == m).SelectMany(s => mesh.GetTriangles(s)).ToArray()).ToList();
            var joined = Object.Instantiate(mesh);
            joined.name = mesh.name;
            joined.subMeshCount = final.Length;
            for (int s = 0; s < final.Length; s++) joined.SetTriangles(parts[s], s, false);
            joined.bounds = mesh.bounds;
            if (smr != null) smr.sharedMesh = joined; else mf.sharedMesh = joined;
            r.sharedMaterials = final;
        }

        static Texture EmissionMask(Material m)
        {
            foreach (var prop in new[] { "_EmissionBlendMask", "_EmissionMask" })
                if (m.HasProperty(prop) && m.GetTexture(prop) != null) return m.GetTexture(prop);
            return null;
        }

        static Texture BakeGlow(QuestPlan plan, MatEntry e, string folder)
        {
            var m = e.src;
            var mask = EmissionMask(m);
            if (!e.emissive || e.emissionTex == null || mask == null) return null;
            var tex = plan.Tex(e.mainTex);
            int size = Mathf.Clamp(tex != null ? tex.size : 512, 256, 1024);
            var sum = new Color[size * size];
            foreach (var x in new[] { "", "1", "2", "3" })
            {
                Texture map = e.emissionTex, slotMask = mask;
                float strength = 1f;
                var color = EmissionColorFor(m);
                if (x != "")
                {
                    if (!m.HasProperty("_EnableEmission" + x) || m.GetFloat("_EnableEmission" + x) < 0.5f || !m.HasProperty("_EmissionColor" + x)) continue;
                    map = m.HasProperty("_EmissionMap" + x) ? m.GetTexture("_EmissionMap" + x) : null;
                    slotMask = m.HasProperty("_EmissionMask" + x) ? m.GetTexture("_EmissionMask" + x) : null;
                    if (map == null || slotMask == null) continue;
                    if (slotMask == mask && m.HasProperty("_EmissionCenterOutEnabled" + x) && m.GetFloat("_EmissionCenterOutEnabled" + x) > 0.5f) continue;
                    color = m.GetColor("_EmissionColor" + x);
                    strength = m.HasProperty("_EmissionStrength" + x) ? m.GetFloat("_EmissionStrength" + x) : 1f;
                }
                int pi = m.shader.FindPropertyIndex("_EmissionColor" + x);
                bool hdr = pi >= 0 && (m.shader.GetPropertyFlags(pi) & UnityEngine.Rendering.ShaderPropertyFlags.HDR) != 0;
                if (!hdr) { float peak = Mathf.Max(1f, color.maxColorComponent); color = (color / peak).linear * peak; }
                bool poiyomi = m.HasProperty("_EnableEmission");
                string mapProp = "_EmissionMap" + x, maskProp = poiyomi ? "_EmissionMask" + x : "_EmissionBlendMask";
                var a = Square(map, size, m, mapProp);
                var b = Square(slotMask, size, m, maskProp);
                for (int i = 0; i < sum.Length; i++)
                {
                    var c = a[i].linear * color * strength;
                    var k = b[i].linear;
                    sum[i] += poiyomi ? c * k.r : new Color(c.r * k.r, c.g * k.g, c.b * k.b) * b[i].a;
                }
            }
            for (int i = 0; i < sum.Length; i++)
            {
                var c = new Color(Mathf.Clamp01(sum[i].r), Mathf.Clamp01(sum[i].g), Mathf.Clamp01(sum[i].b)).gamma;
                c.a = 1;
                sum[i] = c;
            }
            var t = TextureUtil.WritePng(sum, size, size, folder + "/" + Safe(m.name) + "_Glow.png");
            TextureUtil.SetAndroidSize(t, size);
            return t;
        }

        static Color[] Square(Texture t, int size, Material m, string prop)
        {
            int w, h;
            var px = TextureUtil.Read(t, size, out w, out h, m.HasProperty(prop) ? m.GetTextureScale(prop) : Vector2.one, m.HasProperty(prop) ? m.GetTextureOffset(prop) : Vector2.zero);
            if (w == size && h == size) return px;
            var r = new Color[size * size];
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) r[y * size + x] = px[y * h / size * w + x * w / size];
            return r;
        }

        static IEnumerable<Texture> DetailTextures(GameObject copy)
        {
            var seen = new HashSet<Texture>();
            foreach (var r in copy.GetComponentsInChildren<Renderer>(true))
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null || !QuestPlan.IsQuestShader(m.shader)) continue;
                    foreach (var prop in new[] { "_BumpMap", "_MatCap", "_Matcap", "_MatcapMask" })
                    {
                        var x = m.HasProperty(prop) ? m.GetTexture(prop) : null;
                        if (x != null && AssetDatabase.Contains(x) && seen.Add(x)) yield return x;
                    }
                }
        }

        static void DestroyWithDependents(Component c)
        {
            if (c == null) return;
            var type = c.GetType();
            foreach (var other in c.GetComponents<Component>())
            {
                if (other == null || other == c) continue;
                var needs = other.GetType().GetCustomAttributes(typeof(RequireComponent), true).Cast<RequireComponent>();
                if (needs.Any(r => (r.m_Type0 != null && r.m_Type0.IsAssignableFrom(type)) || (r.m_Type1 != null && r.m_Type1.IsAssignableFrom(type)) || (r.m_Type2 != null && r.m_Type2.IsAssignableFrom(type))))
                    DestroyWithDependents(other);
            }
            Object.DestroyImmediate(c);
        }

        static readonly Dictionary<VRCPhysBone, HashSet<Transform>> mergedChains = new Dictionary<VRCPhysBone, HashSet<Transform>>();

        static void IgnoreNewChildren()
        {
            foreach (var kv in mergedChains)
            {
                var pb = kv.Key;
                if (pb == null || pb.rootTransform == null) continue;
                foreach (Transform c in pb.rootTransform)
                    if (!kv.Value.Contains(c) && !pb.ignoreTransforms.Contains(c)) pb.ignoreTransforms.Add(c);
            }
            mergedChains.Clear();
        }

        static VRCPhysBone MergeStrands(PBEntry e, List<VRCPhysBone> memberCopies, ObjectMap map)
        {
            var parent = map.Get(e.groupRoot) as Transform;
            if (parent == null) return null;
            var pb = parent.gameObject.AddComponent<VRCPhysBone>();
            EditorUtility.CopySerialized(memberCopies[0], pb);
            var chains = new HashSet<Transform>(e.groupChains.Select(c => map.Get(c) as Transform).Where(c => c != null));
            pb.rootTransform = parent;
            pb.ignoreTransforms = parent.Cast<Transform>().Where(c => !chains.Contains(c)).ToList();
            mergedChains[pb] = chains;
            pb.colliders = memberCopies.SelectMany(m => m.colliders).Where(c => c != null).Distinct().ToList();
            return pb;
        }

        static void Thin(PBEntry e, VRCPhysBone pb, ObjectMap map)
        {
            foreach (var t in e.thinIgnored)
            {
                var ct = map.Get(t) as Transform;
                if (ct != null) pb.ignoreTransforms.Add(ct);
            }
            foreach (var kv in e.followers)
            {
                var target = map.Get(kv.Key) as Transform;
                if (target == null) continue;
                var con = target.gameObject.AddComponent<VRC.SDK3.Dynamics.Constraint.Components.VRCRotationConstraint>();
                con.SolveInLocalSpace = true;
                float w = 1f / kv.Value.Length;
                foreach (var src in kv.Value)
                {
                    var cs = map.Get(src) as Transform;
                    if (cs != null) con.Sources.Add(new VRC.Dynamics.VRCConstraintSource(cs, w, Vector3.zero, Vector3.zero));
                }
                con.ActivateConstraint();
                con.Locked = true;
                con.IsActive = true;
            }
        }

        public static GameObject FitToSize(QuestPlan plan, float targetMB, List<string> log)
        {
            GameObject copy = null;
            for (int attempt = 1; attempt <= 5; attempt++)
            {
                copy = Build(plan);
                long bytes = MeasureAndroid(copy);
                if (bytes <= 0) { log.Add("Android build failed, see the Console"); break; }
                float mb = bytes / (1024f * 1024f);
                Report.SetMeasured(FolderFor(plan.outputName), mb, lastWeights);
                log.Add("Try " + attempt + ": texture budget " + plan.textureBudgetMB.ToString("0.0") + " MB, "
                    + (plan.reduce ? plan.triTarget + " triangles" : "no reduction") + ", " + plan.meshCompression + " compression" + (plan.highForHidden ? " (High hidden)" : "") + " -> " + mb.ToString("0.00") + " MB");
                if (mb <= targetMB) return copy;
                float f = targetMB / mb * 0.95f;
                if (plan.meshCompression < ModelImporterMeshCompression.Medium)
                {
                    plan.meshCompression = ModelImporterMeshCompression.Medium;
                    log.Add("  next: Medium mesh compression");
                }
                else if (!plan.highForHidden)
                {
                    plan.highForHidden = true;
                    log.Add("  next: High compression on meshes hidden by default");
                }
                else if (plan.textureBudgetMB > 4f)
                {
                    plan.textureBudgetMB = Mathf.Max(4f, plan.textureBudgetMB * f);
                    plan.FitTextures();
                }
                else
                {
                    plan.reduce = true;
                    plan.reduceUserSet = true;
                    plan.triTarget = Mathf.RoundToInt(Mathf.Min(plan.triTarget > 0 ? plan.triTarget : plan.totalTris, plan.totalTris) * Mathf.Max(0.5f, f));
                    plan.ComputeRatios();
                }
            }
            return copy;
        }

        public static List<Weights.Item> lastWeights = new List<Weights.Item>();

        public static long MeasureAndroid(GameObject quest)
        {
            lastWeights = new List<Weights.Item>();
            string folder = "Assets/QuestKit/Generated";
            Directory.CreateDirectory(folder);
            var prefabPath = folder + "/_measure.prefab";
            var outDir = "Temp/QuestKitMeasure";
            try
            {
                EditorUtility.DisplayProgressBar("Quest Kit", "Building an Android bundle (first time can take a while)", 0.5f);
                CopyVrcDefinesToAndroid();
                PrefabUtility.SaveAsPrefabAsset(quest, prefabPath);
                if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
                Directory.CreateDirectory(outDir);
                var build = new AssetBundleBuild { assetBundleName = "measure", assetNames = new[] { prefabPath } };
                if (File.Exists("Library/LastBuild.buildreport")) File.Delete("Library/LastBuild.buildreport");
                var manifest = BuildPipeline.BuildAssetBundles(outDir, new[] { build }, BuildAssetBundleOptions.ForceRebuildAssetBundle, BuildTarget.Android);
                if (manifest == null) return -1;
                lastWeights = Weights.FromLastBuild();
                return new FileInfo(Path.Combine(outDir, "measure")).Length;
            }
            finally
            {
                AssetDatabase.DeleteAsset(prefabPath);
                EditorUtility.ClearProgressBar();
            }
        }

        static void CopyVrcDefinesToAndroid()
        {
            var pc = PlayerSettings.GetScriptingDefineSymbolsForGroup(BuildTargetGroup.Standalone).Split(';');
            var android = PlayerSettings.GetScriptingDefineSymbolsForGroup(BuildTargetGroup.Android).Split(';').Where(x => x != "").ToList();
            var missing = pc.Where(x => x.StartsWith("VRC_") && !android.Contains(x)).ToList();
            if (missing.Count == 0) return;
            android.AddRange(missing);
            PlayerSettings.SetScriptingDefineSymbolsForGroup(BuildTargetGroup.Android, string.Join(";", android.ToArray()));
        }

        static void Progress(string what, float f)
        {
            EditorUtility.DisplayProgressBar("Quest Kit", what, f);
        }

        public static string FolderFor(string outputName)
        {
            return "Assets/QuestKit/Generated/" + Safe(outputName);
        }

        public static string Safe(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Replace('/', '_');
        }

        public static Material PreviewMaterial(QuestPlan plan, MatEntry e)
        {
            if (e.mode == MatMode.Drop || e.mode == MatMode.Hidden) return null;
            if (e.mode == MatMode.Keep) return e.src;
            var wasBaked = e.bakedMain;
            var wasTint = e.tintBaked;
            var wasGlow = e.bakedGlow;
            TextureUtil.InMemory = true;
            try
            {
                var tex = plan.Tex(e.mainTex);
                e.bakedMain = LilLooks.BakeLayers(e.src, e.mainTex, "Assets/_QuestKitPreview", tex != null ? tex.size : 1024, out e.tintBaked);
                return MakeMaterial(plan, e, "Assets/_QuestKitPreview");
            }
            finally
            {
                TextureUtil.InMemory = false;
                e.bakedMain = wasBaked;
                e.tintBaked = wasTint;
                e.bakedGlow = wasGlow;
            }
        }

        static Material MakeMaterial(QuestPlan plan, MatEntry e, string folder)
        {
            if (e.mode == MatMode.Keep) return e.src;
            var m = e.src;
            Material q;
            string suffix;
            e.bakedGlow = e.mode == MatMode.Hidden ? null : BakeGlow(plan, e, folder);
            Color tint = m.HasProperty("_Color") ? m.GetColor("_Color") : Color.white;
            if (e.tintBaked && e.bakedMain != null) tint = new Color(1, 1, 1, tint.a);
            var tex = plan.Tex(e.mainTex);
            int size = tex != null ? tex.size : 512;

            switch (e.mode)
            {
                case MatMode.Hidden:
                {
                    q = new Material(Shader.Find("VRChat/Mobile/Particles/Additive"));
                    suffix = "_Hidden";
                    var black = new Color[16];
                    for (int i = 0; i < black.Length; i++) black[i] = Color.black;
                    var bt = TextureUtil.WritePng(black, 4, 4, folder + "/Hidden_black.png");
                    q.SetTexture("_MainTex", bt);
                    break;
                }
                case MatMode.Additive:
                case MatMode.Multiply:
                {
                    bool add = e.mode == MatMode.Additive;
                    q = new Material(Shader.Find(add ? "VRChat/Mobile/Particles/Additive" : "VRChat/Mobile/Particles/Multiply"));
                    suffix = add ? "_Additive" : "_Multiply";
                    int maskMode;
                    if (e.MainOrBaked != null || QuestPlan.AlphaMask(m, out maskMode) != null)
                    {
                        int w, h;
                        Color[] px;
                        if (e.MainOrBaked != null) px = TextureUtil.ReadSource(e.MainOrBaked, out w, out h);
                        else
                        {
                            w = h = 512;
                            px = new Color[w * h];
                            for (int i = 0; i < px.Length; i++) px[i] = Color.white;
                        }
                        QuestPlan.ApplyAlphaMask(m, px, w, h);
                        Color glow = add && e.emissive ? e.GlowColor : Color.black;
                        float cutoff = e.cutout && !e.transparent && m.HasProperty("_Cutoff") ? m.GetFloat("_Cutoff") : -1f;
                        Color[] glowMap = null;
                        var glowTex = e.GlowTex != null ? e.GlowTex : EmissionMask(m);
                        if (add && e.emissive && glowTex != null)
                        {
                            int gw, gh;
                            glowMap = TextureUtil.ReadSource(glowTex, out gw, out gh);
                            if (gw != w || gh != h) { glowMap = null; glow = Color.black; }
                        }
                        for (int i = 0; i < px.Length; i++)
                        {
                            var c = px[i] * tint;
                            float a = px[i].a * tint.a;
                            if (cutoff >= 0) a = a >= cutoff ? 1f : 0f;
                            var g = glow * (glowMap != null ? glowMap[i].grayscale : 0.5f) * a;
                            px[i] = add
                                ? new Color(Mathf.Clamp01(c.r * a + g.r), Mathf.Clamp01(c.g * a + g.g), Mathf.Clamp01(c.b * a + g.b), 1)
                                : new Color(Mathf.Lerp(1, c.r, a), Mathf.Lerp(1, c.g, a), Mathf.Lerp(1, c.b, a), 1);
                        }
                        var baked = TextureUtil.WritePng(px, w, h, folder + "/" + QuestBuilder.Safe(m.name) + suffix + ".png");
                        TextureUtil.SetAndroidSize(baked, size);
                        q.SetTexture("_MainTex", baked);
                    }
                    break;
                }
                case MatMode.Custom:
                {
                    var shader = string.IsNullOrEmpty(e.customShader) ? null : Shader.Find(e.customShader);
                    q = new Material(shader != null ? shader : Shader.Find("VRChat/Mobile/Toon Standard"));
                    suffix = "_Custom";
                    q.CopyPropertiesFromMaterial(m);
                    if (q.HasProperty("_MainTex")) q.SetTexture("_MainTex", e.MainOrBaked);
                    if (q.HasProperty("_Color")) q.SetColor("_Color", new Color(tint.r, tint.g, tint.b, 1));
                    if (q.HasProperty("_EmissionMap") && e.emissive) q.SetTexture("_EmissionMap", e.GlowTex != null ? e.GlowTex : EmissionMask(m));
                    if (q.HasProperty("_EmissionColor")) q.SetColor("_EmissionColor", e.emissive ? e.GlowColor : Color.black);
                    q.renderQueue = -1;
                    break;
                }
                case MatMode.ToonLit:
                    q = new Material(Shader.Find("VRChat/Mobile/Toon Lit"));
                    suffix = "_ToonLit";
                    q.SetTexture("_MainTex", e.mainTex);
                    break;
                case MatMode.MatcapLit:
                    q = new Material(Shader.Find("VRChat/Mobile/MatCap Lit"));
                    suffix = "_MatcapLit";
                    q.SetTexture("_MainTex", e.mainTex);
                    if (m.HasProperty("_MatCapTex")) q.SetTexture("_MatCap", m.GetTexture("_MatCapTex"));
                    else if (m.HasProperty("_MatCap")) q.SetTexture("_MatCap", m.GetTexture("_MatCap"));
                    break;
                default:
                {
                    bool outline = e.mode == MatMode.ToonStandardOutline;
                    q = new Material(Shader.Find(outline ? "VRChat/Mobile/Toon Standard (Outline)" : "VRChat/Mobile/Toon Standard"));
                    suffix = "_Quest";
                    q.SetTexture("_MainTex", e.MainOrBaked);
                    q.SetColor("_Color", new Color(tint.r, tint.g, tint.b, 1));
                    if (e.colorScale > 0 && e.MainOrBaked != null)
                    {
                        int cw, ch;
                        var cpx = TextureUtil.ReadSource(e.MainOrBaked, out cw, out ch);
                        float k = 1f / e.colorScale;
                        for (int i = 0; i < cpx.Length; i++) cpx[i] = new Color(Mathf.Clamp01(cpx[i].r * tint.r * k), Mathf.Clamp01(cpx[i].g * tint.g * k), Mathf.Clamp01(cpx[i].b * tint.b * k), cpx[i].a);
                        var ct = TextureUtil.WritePng(cpx, cw, ch, folder + "/" + Safe(m.name) + "_Colour.png");
                        TextureUtil.SetAndroidSize(ct, size);
                        q.SetTexture("_MainTex", ct);
                        q.SetColor("_Color", new Color(e.colorScale, e.colorScale, e.colorScale, 1));
                    }
                    LilLooks.Apply(m, q);
                    var ramp = Resources.Load<Texture>("VRChat/" + RampFor(m));
                    if (ramp != null) q.SetTexture("_Ramp", ramp);
                    q.SetFloat("_MinBrightness", 0.05f);
                    bool reflective = m.HasProperty("_UseReflection") ? m.GetFloat("_UseReflection") > 0.5f : m.HasProperty("_Glossiness");
                    float smooth = m.HasProperty("_Smoothness") ? m.GetFloat("_Smoothness") : m.HasProperty("_Glossiness") ? m.GetFloat("_Glossiness") : 0f;
                    q.SetFloat("_GlossStrength", reflective ? smooth : 0f);
                    if (reflective && smooth > 0) q.EnableKeyword("USE_SPECULAR");
                    if (m.HasProperty("_Cull")) q.SetFloat("_Culling", m.GetFloat("_Cull"));
                    if (e.emissive)
                    {
                        q.SetTexture("_EmissionMap", e.GlowTex != null ? e.GlowTex : EmissionMask(m));
                        q.SetColor("_EmissionColor", e.GlowColor);
                        q.SetFloat("_EmissionStrength", 1f);
                    }
                    else q.SetColor("_EmissionColor", Color.black);
                    if (outline)
                    {
                        if (m.HasProperty("_OutlineColor")) q.SetColor("_OutlineColor", m.GetColor("_OutlineColor"));
                        if (m.HasProperty("_OutlineWidth")) q.SetFloat("_OutlineThickness", m.GetFloat("_OutlineWidth"));
                    }
                    break;
                }
            }
            q.name = m.name + suffix;
            if (TextureUtil.InMemory) { q.hideFlags = HideFlags.HideAndDontSave; return q; }
            var path = folder + "/" + Safe(q.name) + ".mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null)
            {
                existing.shader = q.shader;
                existing.CopyPropertiesFromMaterial(q);
                Object.DestroyImmediate(q);
                EditorUtility.SetDirty(existing);
                return existing;
            }
            AssetDatabase.CreateAsset(q, path);
            return q;
        }

        public static Color EmissionColorFor(Material m)
        {
            if (!m.HasProperty("_EmissionColor")) return Color.black;
            var glow = m.GetColor("_EmissionColor");
            if (m.HasProperty("_EmissionBlend")) glow *= m.GetFloat("_EmissionBlend");
            if (m.HasProperty("_EnableEmission") && m.HasProperty("_EmissionStrength")) glow *= m.GetFloat("_EmissionStrength");
            return new Color(glow.r, glow.g, glow.b, 1);
        }

        public static string RampFor(Material m)
        {
            var kind = SkinKind(m);
            if (kind == 2) return "ShadowRampFlat";
            if (kind == 1) return "ShadowRampRealisticVerySoft";
            if (m.IsKeywordEnabled("_LIGHTINGMODE_FLAT")) return "ShadowRampFlat";
            if (m.shader.name.ToLowerInvariant().Contains("poiyomi") && m.HasProperty("_ShadowStrength") && m.GetFloat("_ShadowStrength") < 0.5f)
                return "ShadowRampRealisticVerySoft";
            if (m.HasProperty("_UseShadow"))
            {
                if (m.GetFloat("_UseShadow") < 0.5f) return "ShadowRampFlat";
                if (m.HasProperty("_ShadowBlur") && m.GetFloat("_ShadowBlur") >= 0.3f) return "ShadowRampRealisticVerySoft";
            }
            return "ShadowRampToon2Band";
        }

        static bool UsesUV0Only(Shader s)
        {
            return s != null && s.name.StartsWith("VRChat/Mobile/");
        }

        static bool ReadsVertexColor(Material[] mats)
        {
            return mats.Any(m => m != null && m.shader.name.Contains("Particles"));
        }

        static bool HasExtraVertexData(Mesh mesh, Material[] mats)
        {
            for (int c = 1; c < 8; c++) if (mesh.HasVertexAttribute((UnityEngine.Rendering.VertexAttribute)((int)UnityEngine.Rendering.VertexAttribute.TexCoord0 + c))) return true;
            return !ReadsVertexColor(mats) && mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color);
        }

        static void StripExtraVertexData(Mesh mesh, Material[] mats)
        {
            var none = new List<Vector2>();
            for (int c = 1; c < 8; c++) if (mesh.HasVertexAttribute((UnityEngine.Rendering.VertexAttribute)((int)UnityEngine.Rendering.VertexAttribute.TexCoord0 + c))) mesh.SetUVs(c, none);
            if (!ReadsVertexColor(mats) && mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color)) mesh.colors = new Color[0];
        }

        public static int OpenEdges(Mesh mesh)
        {
            var v = mesh.vertices;
            float cell = Mathf.Max(1e-9f, mesh.bounds.size.magnitude * 1e-5f);
            var id = new Dictionary<Vector3Int, int>();
            var weld = new int[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                var k = new Vector3Int(Mathf.RoundToInt(v[i].x / cell), Mathf.RoundToInt(v[i].y / cell), Mathf.RoundToInt(v[i].z / cell));
                int w;
                if (!id.TryGetValue(k, out w)) id[k] = w = id.Count;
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
            return edges.Values.Count(c => c == 1);
        }

        static readonly string[] FaceWords = { "face", "kao", "顔" };
        static readonly string[] SkinWords = { "skin", "body", "hada", "肌", "体" };

        public static int SkinKind(Material m)
        {
            var n = m.name.ToLowerInvariant();
            var tex = QuestPlan.MainTexture(m);
            var tn = tex != null ? tex.name.ToLowerInvariant() : "";
            if (FaceWords.Any(w => n.Contains(w) || tn.Contains(w))) return 2;
            if (SkinWords.Any(w => n.Contains(w) || tn.Contains(w))) return 1;
            return 0;
        }

        static Mesh CopyMesh(Mesh src, int slotCount, List<int> keepSlots, bool stripNormals)
        {
            var m = Object.Instantiate(src);
            m.name = src.name + "_Quest";
            if (keepSlots.Count < slotCount)
            {
                var subs = keepSlots.Where(i => i < src.subMeshCount).Select(i => new { idx = src.GetIndices(i), topo = src.GetTopology(i) }).ToList();
                m.subMeshCount = subs.Count;
                for (int i = 0; i < subs.Count; i++) m.SetIndices(subs[i].idx, subs[i].topo, i);
            }
            if (stripNormals)
            {
                var shapes = new List<KeyValuePair<string, List<KeyValuePair<float, Vector3[]>>>>();
                for (int s = 0; s < src.blendShapeCount; s++)
                {
                    var frames = new List<KeyValuePair<float, Vector3[]>>();
                    for (int f = 0; f < src.GetBlendShapeFrameCount(s); f++)
                    {
                        var d = new Vector3[src.vertexCount];
                        src.GetBlendShapeFrameVertices(s, f, d, null, null);
                        frames.Add(new KeyValuePair<float, Vector3[]>(src.GetBlendShapeFrameWeight(s, f), d));
                    }
                    shapes.Add(new KeyValuePair<string, List<KeyValuePair<float, Vector3[]>>>(src.GetBlendShapeName(s), frames));
                }
                m.ClearBlendShapes();
                foreach (var s in shapes)
                    foreach (var f in s.Value) m.AddBlendShapeFrame(s.Key, f.Key, f.Value, null, null);
            }
            return m;
        }

        class ObjectMap
        {
            readonly Transform from, to;
            public ObjectMap(Transform from, Transform to) { this.from = from; this.to = to; }

            public Component Get(Component c)
            {
                if (c == null) return null;
                var indices = new List<int>();
                for (var x = c.transform; x != from; x = x.parent)
                {
                    if (x == null) return null;
                    indices.Add(x.GetSiblingIndex());
                }
                var t = to;
                for (int k = indices.Count - 1; k >= 0; k--)
                {
                    if (indices[k] >= t.childCount) return null;
                    t = t.GetChild(indices[k]);
                }
                var all = c.GetComponents(c.GetType());
                int i = System.Array.IndexOf(all, c);
                var there = t.GetComponents(c.GetType());
                return i >= 0 && i < there.Length ? there[i] : null;
            }
        }
    }
}
