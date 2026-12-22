using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace QuestKit
{
    public class LivePreview
    {
        class Part
        {
            public Renderer r;
            public Mesh mesh;
            public bool ownsMesh;
            public Matrix4x4 matrix;
            public Material[] src;
            public Vector3[] subCenter;
            public bool hidden, sps;
            public Mesh origMesh;
            public bool hasQMatrix, previewOnly, editHidden;
            public Matrix4x4 qMatrix;
            public Material[] editMats;
            public Mesh reduced;
            public float reducedRatio = 1f, wantRatio = 1f;
            public Mesh posedPc, posedQ, posedQOf;
            public int[] posedMap;
            public Matrix4x4 posedMatrix, posedQMatrix;
            public List<int> lifted;
            public float liftBy;
            public Mesh Draw { get { return reduced != null ? reduced : mesh; } }
        }

        public class Mark
        {
            public string key, text, title, value;
            public bool hasPos;
            public Vector3 pos;
            public Color color;
            public double at;
        }

        PreviewRenderUtility pru;
        List<Part> parts;
        GameObject of;
        Bounds bounds;
        Transform head;
        readonly Dictionary<string, Material> cache = new Dictionary<string, Material>();
        readonly Dictionary<string, RenderTexture> lowRes = new Dictionary<string, RenderTexture>();
        readonly Dictionary<Material, Vector3> matPos = new Dictionary<Material, Vector3>();
        Dictionary<string, string> baseline;
        public readonly List<Mark> marks = new List<Mark>();
        Material ghostMat;
        float yaw = 180, pitch = 5, zoom = 1;
        Vector3 focus, focusTarget;
        float dist = 2, distTarget = 2;
        bool faceWas;
        float height = 1.6f;
        Vector3 rootPos;
        Dictionary<string, Item> lastItems = new Dictionary<string, Item>();
        public bool face, wire, needsRepaint;
        public bool Reducing { get { return parts != null && parts.Any(p => Mathf.Abs(p.wantRatio - p.reducedRatio) > 0.001f); } }
        double ratioChangedAt;
        float tolerance = 0.004f;
        const double Pulse = 2.5;

        static readonly Color Changed = new Color(1f, 0.82f, 0.25f);
        static readonly Color Removed = new Color(1f, 0.4f, 0.4f);
        static readonly Color Global = new Color(0.55f, 0.8f, 1f);

        public bool Animating { get { return Moving || Playing || marks.Any(m => EditorApplication.timeSinceStartup - m.at < Pulse + 0.2); } }

        public void Dispose()
        {
            if (pru != null) pru.Cleanup();
            pru = null;
            ClearParts();
            foreach (var m in cache.Values)
            {
                if (m == null || m.hideFlags != HideFlags.HideAndDontSave) continue;
                foreach (var n in m.GetTexturePropertyNames())
                {
                    var t = m.GetTexture(n);
                    if (t != null && t.hideFlags == HideFlags.HideAndDontSave) Object.DestroyImmediate(t);
                }
                Object.DestroyImmediate(m);
            }
            cache.Clear();
            foreach (var t in lowRes.Values) if (t != null) { t.Release(); Object.DestroyImmediate(t); }
            lowRes.Clear();
            if (ghostMat != null) Object.DestroyImmediate(ghostMat);
            if (floorMesh != null) Object.DestroyImmediate(floorMesh);
            ShowBuilt(null);
        }

        void ClearParts()
        {
            if (parts != null) foreach (var p in parts) { if (p.origMesh != null) Object.DestroyImmediate(p.origMesh); if (p.ownsMesh && p.mesh != null) Object.DestroyImmediate(p.mesh); if (p.reduced != null) Object.DestroyImmediate(p.reduced); DropPosed(p); }
            parts = null;
            DropRigs();
        }

        public void ClearMarks() { baseline = null; marks.Clear(); }

        Mesh MeshFor(Part p, bool original)
        {
            var rest = original ? (p.origMesh ?? p.mesh) : p.Draw;
            return pose == null ? rest : (original ? p.posedPc : p.posedQ) ?? rest;
        }

        Matrix4x4 MatrixFor(Part p, bool original)
        {
            if (pose != null) return original ? p.posedMatrix : p.posedQMatrix;
            return !original && p.hasQMatrix ? p.qMatrix : p.matrix;
        }

        Pose pose;
        float poseTime;
        public bool playing, floor;
        double playedAt, poseDue;
        PoseRig pcRig, editRig, builtRig;
        Vector3 poseHead;
        GameObject builtOf;
        List<Part> builtParts;
        Mesh floorMesh;

        public Pose Pose { get { return pose; } }
        public bool Playing { get { return pose != null && playing && pose.Length > 0; } }
        public float PoseTime { get { return poseTime; } set { if (poseTime != value) { poseTime = value; poseDue = 0; needsRepaint = true; } } }

        public void SetPose(Pose p)
        {
            pose = p;
            poseTime = 0;
            poseDue = 0;
            playedAt = EditorApplication.timeSinceStartup;
            playing = p != null && p.Length > 0.1f && playing;
            if (p == null) DropRigs();
            needsRepaint = true;
            posedAny = false;
            reframe = true;
        }
        bool posedAny, reframe;

        public void ShowBuilt(GameObject built)
        {
            if (built == builtOf && (built == null) == (builtParts == null)) return;
            if (builtParts != null) foreach (var p in builtParts) { DropPosed(p); if (p.ownsMesh && p.mesh != null) Object.DestroyImmediate(p.mesh); }
            if (builtRig != null) builtRig.Dispose();
            builtRig = null;
            builtParts = null;
            builtOf = built;
            poseDue = 0;
            needsRepaint = true;
            if (built == null || of == null) return;
            var shift = Matrix4x4.Translate(of.transform.position - built.transform.position);
            builtParts = new List<Part>();
            foreach (var r in built.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled) continue;
                Matrix4x4 m;
                var mesh = Bake(r, out m);
                if (mesh == null) continue;
                mesh.hideFlags = HideFlags.HideAndDontSave;
                builtParts.Add(new Part { r = r, src = r.sharedMaterials, mesh = mesh, ownsMesh = true, matrix = shift * m, subCenter = new Vector3[Mathf.Min(mesh.subMeshCount, r.sharedMaterials.Length)] });
            }
        }

        static void DropPosed(Part p)
        {
            if (p.posedQ != null && p.posedQ != p.posedPc) Object.DestroyImmediate(p.posedQ);
            if (p.posedPc != null) Object.DestroyImmediate(p.posedPc);
            p.posedPc = p.posedQ = p.posedQOf = null;
            p.posedMap = null;
        }

        void DropRigs()
        {
            foreach (var r in new[] { pcRig, editRig, builtRig }) if (r != null) r.Dispose();
            pcRig = editRig = builtRig = null;
            poseDue = 0;
        }

        void SyncPose(QuestPlan plan)
        {
            if (pose == null) return;
            double now = EditorApplication.timeSinceStartup;
            if (Playing) { poseTime = Mathf.Repeat(poseTime + (float)(now - playedAt), pose.Length); needsRepaint = true; }
            playedAt = now;
            bool stale = parts.Any(p => !p.previewOnly && p.posedPc != null && p.posedQOf != p.Draw);
            if (posedAny && !stale && (poseDue > 0 ? now < poseDue || !Playing : false)) return;

            if (pcRig == null) pcRig = new PoseRig(of);
            if (!pcRig.Ok) { pose = null; DropRigs(); return; }
            pcRig.Set(pose, poseTime);
            bool edited = parts.Any(p => p.hasQMatrix || p.previewOnly);
            if (edited)
            {
                if (editRig == null) editRig = new PoseRig(of, c => Edits.Apply(c, PendingEdits(plan).Where(e => e.kind != "material").ToList(), new List<string>()));
                editRig.Set(pose, poseTime);
            }
            foreach (var p in parts)
            {
                Bend(p, p.origMesh ?? p.mesh, pcRig, ref p.posedPc, out p.posedMatrix, null);
                var target = p.Draw;
                bool own = p.hasQMatrix || p.previewOnly;
                if (!own && target == p.mesh && p.origMesh == null)
                {
                    if (p.posedQ != null && p.posedQ != p.posedPc) Object.DestroyImmediate(p.posedQ);
                    p.posedQ = p.posedPc;
                    p.posedQMatrix = p.posedMatrix;
                }
                else
                {
                    if (p.posedQ == p.posedPc || p.posedQOf != target)
                    {
                        if (p.posedQ != null && p.posedQ != p.posedPc) Object.DestroyImmediate(p.posedQ);
                        p.posedQ = null;
                        p.posedMap = target == p.mesh ? null : MapVertices(p.mesh, target);
                    }
                    Bend(p, target, own ? editRig : pcRig, ref p.posedQ, out p.posedQMatrix, p.posedMap);
                }
                p.posedQOf = target;
            }
            if (builtParts != null && builtOf != null)
            {
                if (builtRig == null) builtRig = new PoseRig(builtOf);
                builtRig.Set(pose, poseTime);
                var shift = Matrix4x4.Translate(of.transform.position - builtOf.transform.position);
                foreach (var p in builtParts) { Bend(p, p.mesh, builtRig, ref p.posedPc, out p.posedMatrix, null); p.posedMatrix = shift * p.posedMatrix; }
            }
            var h = pcRig.Bone(HumanBodyBones.Head);
            poseHead = h != null ? h.position : rootPos;
            posedAny = true;
            double cost = EditorApplication.timeSinceStartup - now;
            poseDue = now + System.Math.Max(0.05, cost * 2.5);
            if (reframe) { reframe = false; ResetView(); }
        }

        static void Bend(Part p, Mesh rest, PoseRig rig, ref Mesh posed, out Matrix4x4 matrix, int[] map)
        {
            matrix = p.matrix;
            Renderer c;
            if (rest == null || p.r == null || !rig.map.TryGetValue(p.r, out c) || c == null) return;
            var smr = c as SkinnedMeshRenderer;
            if (smr == null) { matrix = c.localToWorldMatrix; return; }
            var baked = Bake(c, out matrix);
            if (baked == null) return;
            var v = baked.vertices;
            var n = baked.normals;
            Object.DestroyImmediate(baked);
            if (p.lifted != null && n.Length == v.Length) foreach (var i in p.lifted) if (i < v.Length) v[i] += n[i] * p.liftBy;
            if (map != null)
            {
                var mv = new Vector3[map.Length];
                var mn = new Vector3[map.Length];
                for (int i = 0; i < map.Length; i++) if (map[i] < v.Length) { mv[i] = v[map[i]]; if (n.Length == v.Length) mn[i] = n[map[i]]; }
                v = mv;
                n = mn;
            }
            if (v.Length != rest.vertexCount) return;
            if (posed == null) { posed = Object.Instantiate(rest); posed.hideFlags = HideFlags.HideAndDontSave; posed.MarkDynamic(); }
            posed.vertices = v;
            if (n.Length == v.Length) posed.normals = n;
            posed.RecalculateBounds();
        }

        static int[] MapVertices(Mesh from, Mesh to)
        {
            var exact = new Dictionary<Vector3, int>();
            var near = new Dictionary<Vector3, int>();
            Vector3[] fv = from.vertices, fn = from.normals, tv = to.vertices, tn = to.normals;
            bool normals = fn.Length == fv.Length && tn.Length == tv.Length;
            for (int i = 0; i < fv.Length; i++) { near[fv[i]] = i; if (normals) exact[fv[i] + fn[i] * 0.01f] = i; }
            var map = new int[tv.Length];
            for (int i = 0; i < tv.Length; i++)
            {
                int k;
                if ((normals && exact.TryGetValue(tv[i] + tn[i] * 0.01f, out k)) || near.TryGetValue(tv[i], out k)) map[i] = k;
            }
            return map;
        }

        Mesh FloorMesh()
        {
            if (floorMesh != null) return floorMesh;
            floorMesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            floorMesh.vertices = new[] { new Vector3(-1, 0, -1), new Vector3(-1, 0, 1), new Vector3(1, 0, 1), new Vector3(1, 0, -1) };
            floorMesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            floorMesh.RecalculateNormals();
            return floorMesh;
        }

        readonly Dictionary<Material, float> atlasScale = new Dictionary<Material, float>();
        double atlasAt = -10;

        void SyncAtlas(QuestPlan plan)
        {
            if (EditorApplication.timeSinceStartup - atlasAt < 1) return;
            atlasAt = EditorApplication.timeSinceStartup;
            atlasScale.Clear();
            if (!plan.atlas) return;
            try { foreach (var g in Atlas.Plan(plan)) foreach (var m in g.materials) if (m.src != null) atlasScale[m.src] = g.scale; }
            catch { }
        }

        string editsSig;
        double editsCheckedAt;

        static List<Edits.Edit> PendingEdits(QuestPlan plan)
        {
            var list = new List<Edits.Edit>();
            if (plan == null || !plan.keepEdits || string.IsNullOrEmpty(plan.outputName)) return list;
            var folder = QuestBuilder.FolderFor(plan.outputName);
            list.AddRange(Edits.Load(folder));
            var built = plan.avatar.scene.GetRootGameObjects().FirstOrDefault(g => g.name == plan.outputName && g != plan.avatar);
            if (built != null && Edits.HasSnapshot(folder))
                foreach (var e in Edits.Diff(built, folder)) { list.RemoveAll(x => x.Target == e.Target); list.Add(e); }
            return list;
        }

        static string EditsSignature(QuestPlan plan)
        {
            try { return string.Join(";", PendingEdits(plan).Select(e => e.Target + "=" + e.value).ToArray()); }
            catch { return ""; }
        }

        static Mesh Bake(Renderer r, out Matrix4x4 m)
        {
            m = r.transform.localToWorldMatrix;
            var smr = r as SkinnedMeshRenderer;
            if (smr != null)
            {
                if (smr.sharedMesh == null) return null;
                var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                Skinning.Bake(smr, mesh);
                mesh.RecalculateBounds();
                m = Matrix4x4.TRS(r.transform.position, r.transform.rotation, Vector3.one);
                return mesh;
            }
            var mf = r.GetComponent<MeshFilter>();
            return mf != null && mf.sharedMesh != null ? Object.Instantiate(mf.sharedMesh) : null;
        }

        void ApplyEdits(GameObject avatar, QuestPlan plan)
        {
            var edits = PendingEdits(plan);
            if (edits.Count == 0) return;
            var clone = Object.Instantiate(avatar, avatar.transform.position, avatar.transform.rotation);
            clone.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                var matEdits = edits.Where(e => e.kind == "material").ToList();
                Edits.Apply(clone, edits.Where(e => e.kind != "material").ToList(), new List<string>());
                foreach (var e in matEdits)
                {
                    var t = string.IsNullOrEmpty(e.path) ? clone.transform : clone.transform.Find(e.path);
                    var rr = t != null ? t.GetComponent<Renderer>() : null;
                    if (rr == null) continue;
                    var mats = rr.sharedMaterials;
                    var keep = new List<int>();
                    for (int i = 0; i < mats.Length; i++) { var me = plan.Mat(mats[i]); if (me == null || me.mode != MatMode.Drop) keep.Add(i); }
                    int slot;
                    if (!int.TryParse(e.name, out slot) || slot >= keep.Count) continue;
                    mats[keep[slot]] = string.IsNullOrEmpty(e.value) ? null : AssetDatabase.LoadAssetAtPath<Material>(e.value);
                    rr.sharedMaterials = mats;
                }
                bool reshape = edits.Any(e => e.kind == "transform" || e.kind == "blend");
                var seen = new HashSet<Renderer>();
                foreach (var p in parts)
                {
                    var rel = QuestPlan.RelPath(avatar.transform, p.r.transform);
                    var ct = string.IsNullOrEmpty(rel) ? clone.transform : clone.transform.Find(rel);
                    var cr = ct != null ? ct.GetComponent<Renderer>() : null;
                    if (cr == null || !cr.enabled || !ct.gameObject.activeInHierarchy) { p.editHidden = true; continue; }
                    seen.Add(p.r);
                    var cm = cr.sharedMaterials;
                    for (int i = 0; i < cm.Length && i < p.src.Length; i++)
                        if (cm[i] != p.src[i]) { if (p.editMats == null) p.editMats = new Material[p.src.Length]; p.editMats[i] = cm[i]; }
                    if (reshape)
                    {
                        Matrix4x4 m;
                        var baked = Bake(cr, out m);
                        if (baked == null) continue;
                        var cut = UdimDiscard.Apply(baked, p.src);
                        if (cut != null) { Object.DestroyImmediate(baked); baked = cut; baked.hideFlags = HideFlags.HideAndDontSave; }
                        p.origMesh = p.ownsMesh ? p.mesh : null;
                        if (!p.ownsMesh) { p.origMesh = Object.Instantiate(p.mesh); p.origMesh.hideFlags = HideFlags.HideAndDontSave; }
                        p.mesh = baked;
                        p.ownsMesh = true;
                        p.qMatrix = m;
                        p.hasQMatrix = true;
                    }
                }
                foreach (var cr in clone.GetComponentsInChildren<Renderer>(false))
                {
                    if (!cr.enabled) continue;
                    var rel = QuestPlan.RelPath(clone.transform, cr.transform);
                    var pt = string.IsNullOrEmpty(rel) ? avatar.transform : avatar.transform.Find(rel);
                    var pr = pt != null ? pt.GetComponent<Renderer>() : null;
                    if (pr == null || seen.Contains(pr) || parts.Any(x => x.r == pr)) continue;
                    Matrix4x4 m;
                    var baked = Bake(cr, out m);
                    if (baked == null) continue;
                    baked.hideFlags = HideFlags.HideAndDontSave;
                    var np = new Part { r = pr, src = pr.sharedMaterials, mesh = baked, ownsMesh = true, matrix = m, previewOnly = true };
                    np.subCenter = new Vector3[Mathf.Min(baked.subMeshCount, np.src.Length)];
                    for (int i = 0; i < np.subCenter.Length; i++) np.subCenter[i] = m.MultiplyPoint3x4(baked.GetSubMesh(i).bounds.center);
                    var cm = cr.sharedMaterials;
                    for (int i = 0; i < cm.Length && i < np.src.Length; i++)
                        if (cm[i] != np.src[i]) { if (np.editMats == null) np.editMats = new Material[np.src.Length]; np.editMats[i] = cm[i]; }
                    parts.Add(np);
                }
            }
            finally { Object.DestroyImmediate(clone); }
        }

        void Snapshot(GameObject avatar, QuestPlan plan)
        {
            ClearParts();
            if (of != avatar) ClearMarks();
            of = avatar;
            parts = new List<Part>();
            matPos.Clear();
            bounds = new Bounds(avatar.transform.position + Vector3.up, Vector3.one * 0.1f);
            bool first = true;
            foreach (var r in avatar.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled) continue;
                var p = new Part { r = r, src = r.sharedMaterials };
                var smr = r as SkinnedMeshRenderer;
                if (smr != null)
                {
                    if (smr.sharedMesh == null) continue;
                    p.mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                    Skinning.Bake(smr, p.mesh);
                    p.mesh.RecalculateBounds();
                    p.ownsMesh = true;
                    p.matrix = Matrix4x4.TRS(r.transform.position, r.transform.rotation, Vector3.one);
                }
                else if (r is MeshRenderer)
                {
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    p.mesh = mf.sharedMesh;
                    p.matrix = r.transform.localToWorldMatrix;
                }
                else continue;
                var cut = UdimDiscard.Apply(p.mesh, p.src);
                if (cut != null)
                {
                    if (p.ownsMesh) Object.DestroyImmediate(p.mesh);
                    cut.hideFlags = HideFlags.HideAndDontSave;
                    p.mesh = cut;
                    p.ownsMesh = true;
                }
                int n = Mathf.Min(p.mesh.subMeshCount, p.src.Length);
                p.subCenter = new Vector3[n];
                for (int i = 0; i < n; i++)
                {
                    var sb = p.mesh.GetSubMesh(i).bounds;
                    p.subCenter[i] = sb.size.sqrMagnitude > 0 ? p.matrix.MultiplyPoint3x4(sb.center) : r.bounds.center;
                    if (p.src[i] != null && !matPos.ContainsKey(p.src[i])) matPos[p.src[i]] = p.subCenter[i];
                }
                if (first) { bounds = r.bounds; first = false; } else bounds.Encapsulate(r.bounds);
                parts.Add(p);
            }
            try { ApplyEdits(avatar, plan); }
            catch (System.Exception ex) { Debug.LogWarning("Quest Kit preview: hand edits not shown: " + ex.Message); }

            try
            {
                foreach (var g in Layers.Tops(parts.Select(x => x.r)).GroupBy(u => u.r))
                {
                    var p = parts.FirstOrDefault(x => x.r == g.Key);
                    if (p == null) continue;
                    if (!p.ownsMesh) { p.mesh = Object.Instantiate(p.mesh); p.mesh.hideFlags = HideFlags.HideAndDontSave; p.ownsMesh = true; }
                    var v = p.mesh.vertices;
                    var n = p.mesh.normals;
                    if (n.Length != v.Length) { p.mesh.RecalculateNormals(); n = p.mesh.normals; }
                    float lift = Layers.Lift / Mathf.Max(1e-6f, p.matrix.lossyScale.x);
                    var done = new HashSet<int>();
                    foreach (var u in g)
                        if (u.sub < p.mesh.subMeshCount)
                            foreach (var i in p.mesh.GetIndices(u.sub))
                                if (done.Add(i)) v[i] += n[i] * lift;
                    p.mesh.vertices = v;
                    p.mesh.RecalculateBounds();
                    p.lifted = done.ToList();
                    p.liftBy = lift;
                }
            }
            catch (System.Exception ex) { Debug.LogWarning("Quest Kit preview: layer lift skipped: " + ex.Message); }

            var anim = avatar.GetComponent<Animator>();
            head = anim != null && anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.Head) : null;
            if (head == null)
                head = avatar.GetComponentsInChildren<Transform>(true).Where(t => t.name.ToLowerInvariant().Contains("head") && !t.name.ToLowerInvariant().Contains("end"))
                    .OrderBy(t => t.name.Length).FirstOrDefault();
            rootPos = avatar.transform.position;
            height = head != null ? Mathf.Max(0.3f, head.position.y - rootPos.y + 0.2f) : bounds.size.y;
            ResetView();
            focus = focusTarget;
            dist = distTarget;
        }

        struct Item
        {
            public string state, name, kind, orig;
            public bool hasPos;
            public Vector3 pos;
            public bool removed;
        }

        static string K(int n) { return n >= 1000 ? (n / 1000f).ToString(n >= 10000 ? "0" : "0.#", System.Globalization.CultureInfo.InvariantCulture) + "k" : n.ToString(); }

        static Vector3 PosOf(Component c) { return c != null ? c.transform.position : Vector3.zero; }

        Dictionary<string, Item> Collect(QuestPlan plan)
        {
            var d = new Dictionary<string, Item>();
            string kind = "";
            System.Action<string, string, string, Vector3?, bool> add = (k, name, state, pos, removed) =>
                d[k] = new Item { kind = kind, name = name, state = state, hasPos = pos.HasValue, pos = pos ?? Vector3.zero, removed = removed };

            kind = "Shader";
            foreach (var e in plan.materials)
            {
                if (e.src == null) continue;
                Vector3 p;
                add("m:" + e.src.GetInstanceID(), e.src.name, ModeName(e), matPos.TryGetValue(e.src, out p) ? p : (Vector3?)null, e.mode == MatMode.Drop);
            }
            kind = "Texture size";
            foreach (var t in plan.textures.Where(x => x.used && x.tex != null))
            {
                var ps = plan.materials.Where(m => m.src != null && (m.mainTex == t.tex || m.emissionTex == t.tex) && matPos.ContainsKey(m.src)).Select(m => matPos[m.src]).ToList();
                add("t:" + t.tex.GetInstanceID(), t.tex.name, t.size + " px", ps.Count > 0 ? ps[0] : (Vector3?)null, false);
            }
            foreach (var e in plan.physBones.Where(x => x.pb != null))
            {
                var root = e.pb.rootTransform != null ? e.pb.rootTransform : e.pb.transform;
                kind = "PhysBone";
                add("pb:" + e.key, root.name, !e.keep ? "removed" : e.thin ? "thinned" : "kept", root.position, !e.keep);
            }
            kind = "Contact";
            foreach (var e in plan.contacts.Where(x => x.c != null))
                add("c:" + e.key, e.c.name, e.keep ? "kept" : "removed", PosOf(e.c), !e.keep);
            foreach (var e in plan.components.Where(x => x.c != null))
            {
                kind = e.type;
                add("cp:" + e.key, e.c.name, e.remove ? "removed" : "kept", PosOf(e.c), e.remove);
            }
            kind = "Merge";
            foreach (var g in plan.merges.Where(x => x.baseRenderer != null))
                add("mg:" + g.key, g.members.Count + " meshes", g.enabled ? "merged" : "kept apart", g.baseRenderer.bounds.center, false);
            kind = "Mesh reduction";
            var ratios = new Dictionary<Renderer, float>();
            foreach (var info in plan.renderers) if (info.r != null) ratios[info.r] = plan.reduce ? info.ratio : 1f;
            foreach (var p in parts)
            {
                if (p.mesh == null) continue;
                float rr;
                if (!ratios.TryGetValue(p.r, out rr)) rr = 1f;
                int tris = 0;
                for (int i = 0; i < p.mesh.subMeshCount; i++) tris += (int)(p.mesh.GetIndexCount(i) / 3);
                if (tris == 0) continue;
                int after = Mathf.RoundToInt(tris * rr);
                if (rr < 0.999f && p.reduced != null && Mathf.Abs(p.reducedRatio - rr) < 0.001f)
                {
                    after = 0;
                    for (int i = 0; i < p.reduced.subMeshCount; i++) after += (int)(p.reduced.GetIndexCount(i) / 3);
                }
                add("tri:" + p.r.GetInstanceID(), p.r.name, K(after), p.r.bounds.center, false);
                var item = d["tri:" + p.r.GetInstanceID()];
                item.orig = K(tris);
                d["tri:" + p.r.GetInstanceID()] = item;
            }
            kind = "";
            add("g:atlas", "Atlas", plan.atlas ? "on" : "off", null, false);
            add("g:shapes", "Unused shape keys", plan.removeShapes ? "removed" : "kept", null, false);
            add("g:bones", "Unused bones", plan.removeBones ? "removed" : "kept", null, false);
            add("g:normals", "Blend shape normals", plan.stripBlendShapeNormals ? "removed" : "kept", null, false);
            add("g:compress", "Mesh compression", plan.meshCompression + (plan.highForHidden ? ", High when hidden" : "") + " (build only, see check)", null, false);
            add("g:rank", "Target", QuestLimits.RankName(plan.target), null, false);
            add("g:budget", "Texture budget", plan.textureBudgetMB.ToString("0") + " MB", null, false);
            return d;
        }

        public void Sync(QuestPlan plan)
        {
            if (parts == null || of != plan.avatar) { Snapshot(plan.avatar, plan); editsSig = EditsSignature(plan); editsCheckedAt = EditorApplication.timeSinceStartup; }
            else if (EditorApplication.timeSinceStartup - editsCheckedAt > 2)
            {
                editsCheckedAt = EditorApplication.timeSinceStartup;
                var sig = EditsSignature(plan);
                if (sig != editsSig) { editsSig = sig; Snapshot(plan.avatar, plan); needsRepaint = true; }
            }

            SyncAtlas(plan);
            var removed = new HashSet<Renderer>(plan.components.Where(c => c.remove && c.c is Renderer).Select(c => (Renderer)c.c));
            var spsSet = new HashSet<Renderer>(plan.renderers.Where(i => i.sps && i.r != null).Select(i => i.r));
            foreach (var p in parts) { p.hidden = removed.Contains(p.r); p.sps = spsSet.Contains(p.r); }

            tolerance = plan.reduceTolerance;
            var ratios = new Dictionary<Renderer, float>();
            foreach (var info in plan.renderers) if (info.r != null) ratios[info.r] = plan.reduce ? info.ratio : 1f;
            foreach (var p in parts)
            {
                float want;
                if (!ratios.TryGetValue(p.r, out want)) want = 1f;
                if (Mathf.Abs(want - p.wantRatio) > 0.001f) { p.wantRatio = want; ratioChangedAt = EditorApplication.timeSinceStartup; }
            }
            if (EditorApplication.timeSinceStartup - ratioChangedAt > 0.35)
            {
                var next = parts.FirstOrDefault(p => Mathf.Abs(p.wantRatio - p.reducedRatio) > 0.001f);
                if (next != null)
                {
                    if (next.reduced != null) Object.DestroyImmediate(next.reduced);
                    next.reduced = null;
                    if (next.wantRatio < 0.999f && next.mesh != null)
                    {
                        int b, a;
                        try
                        {
                            int openBefore = QuestBuilder.OpenEdges(next.mesh);
                            float ratio = next.wantRatio;
                            for (int attempt = 0; attempt < 4 && ratio < 0.999f; attempt++)
                            {
                                if (next.reduced != null) Object.DestroyImmediate(next.reduced);
                                next.reduced = Decimator.Simplify(next.mesh, new Decimator.Options { ratio = ratio, maxError = tolerance, protectedShapes = plan.protectedShapes }, out b, out a);
                                if (next.reduced == null || QuestBuilder.OpenEdges(next.reduced) <= openBefore * 1.1f + 8) break;
                                ratio = (1f + ratio) * 0.5f;
                                if (attempt == 3) { Object.DestroyImmediate(next.reduced); next.reduced = null; }
                            }
                        }
                        catch (System.Exception ex) { Debug.LogWarning("Quest Kit preview: couldn't reduce " + next.r.name + ": " + ex.Message); }
                        if (next.reduced != null) next.reduced.hideFlags = HideFlags.HideAndDontSave;
                    }
                    next.reducedRatio = next.wantRatio;
                }
            }
            if (Reducing) needsRepaint = true;
            SyncPose(plan);

            var now = Collect(plan);
            lastItems = now;
            if (baseline == null) { baseline = now.ToDictionary(k => k.Key, v => v.Value.orig ?? v.Value.state); return; }
            double t = EditorApplication.timeSinceStartup;
            foreach (var kv in now)
            {
                string was;
                if (!baseline.TryGetValue(kv.Key, out was)) { baseline[kv.Key] = kv.Value.orig ?? kv.Value.state; continue; }
                var mark = marks.FirstOrDefault(m => m.key == kv.Key);
                if (was == kv.Value.state)
                {
                    if (mark != null) { marks.Remove(mark); needsRepaint = true; }
                    continue;
                }
                var it = kv.Value;
                string title, value;
                if (it.removed) { title = "Disabled " + (it.kind == "Shader" ? "material" : it.kind.ToLowerInvariant()) + ":"; value = "\"" + it.name + "\""; }
                else if (it.kind == "Mesh reduction") { title = "Mesh reduction: " + it.name; value = was + " → " + it.state; }
                else if (it.kind == "") { title = it.name + ":"; value = was + " → " + it.state; }
                else { title = it.kind + ": " + it.name; value = was + " → " + it.state; }
                string text = title + "\n" + value;
                if (mark == null)
                {
                    mark = new Mark { key = kv.Key };
                    marks.Add(mark);
                }
                if (mark.text != text) { mark.at = t; needsRepaint = true; }
                mark.text = text;
                mark.title = title;
                mark.value = value;
                mark.hasPos = kv.Value.hasPos;
                mark.pos = kv.Value.pos;
                mark.color = !kv.Value.hasPos ? Global : kv.Value.removed ? Removed : Changed;
            }
        }

        static string ModeName(MatEntry e)
        {
            switch (e.mode)
            {
                case MatMode.Keep: return "PC shader";
                case MatMode.Drop: return "dropped";
                case MatMode.Hidden: return "invisible";
                case MatMode.Additive: return "Additive";
                case MatMode.Multiply: return "Multiply";
                case MatMode.ToonStandard: return "Toon Standard";
                case MatMode.ToonStandardOutline: return "Toon Standard Outline";
                case MatMode.ToonLit: return "Toon Lit";
                case MatMode.MatcapLit: return "MatCap Lit";
                default: return string.IsNullOrEmpty(e.customShader) ? "other shader" : e.customShader.Substring(e.customShader.LastIndexOf('/') + 1);
            }
        }

        Material QuestMat(QuestPlan plan, MatEntry e)
        {
            if (e.mode == MatMode.Keep) return e.src;
            if (e.mode == MatMode.Drop || e.mode == MatMode.Hidden) return null;
            string key = e.src.GetInstanceID() + "|" + e.mode + "|" + e.customShader;
            Material q;
            if (cache.TryGetValue(key, out q) && q != null) return q;
            try { q = QuestBuilder.PreviewMaterial(plan, e); }
            catch (System.Exception ex) { Debug.LogWarning("Quest Kit preview: " + e.src.name + ": " + ex.Message); q = null; }
            cache[key] = q;
            return q;
        }

        Texture LowRes(Texture src, int size)
        {
            if (src == null) return null;
            int big = Mathf.Max(src.width, src.height);
            if (size <= 0 || size >= big) return null;
            string key = src.GetInstanceID() + "|" + size;
            RenderTexture rt;
            if (lowRes.TryGetValue(key, out rt) && rt != null && rt.IsCreated()) return rt;
            float s = size / (float)big;
            rt = new RenderTexture(Mathf.Max(1, Mathf.RoundToInt(src.width * s)), Mathf.Max(1, Mathf.RoundToInt(src.height * s)), 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                hideFlags = HideFlags.HideAndDontSave, useMipMap = true, autoGenerateMips = true, filterMode = FilterMode.Bilinear
            };
            rt.Create();
            var prev = RenderTexture.active;
            Graphics.Blit(src, rt);
            RenderTexture.active = prev;
            lowRes[key] = rt;
            return rt;
        }

        Material GhostMat()
        {
            if (ghostMat != null) return ghostMat;
            ghostMat = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
            ghostMat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            ghostMat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            ghostMat.SetInt("_Cull", 0);
            ghostMat.SetInt("_ZWrite", 0);
            ghostMat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual);
            return ghostMat;
        }

        public void ResetView()
        {
            yaw = 180; pitch = 5; zoom = 1;
            if (face && head != null) { focusTarget = (pose != null ? poseHead : head.position) + Vector3.up * 0.06f; distTarget = 0.65f; }
            else if (pose != null && posedAny && poseHead != Vector3.zero) { focusTarget = rootPos + Vector3.up * Mathf.Max(height * 0.25f, (poseHead.y - rootPos.y) * 0.55f); distTarget = height * 2.4f; }
            else { focusTarget = rootPos + Vector3.up * height * 0.52f; distTarget = height * 2.2f; }
            needsRepaint = true;
        }

        public void FocusOn(Vector3 p, float d)
        {
            focusTarget = p;
            distTarget = d;
            zoom = 1;
            needsRepaint = true;
        }

        public bool FocusKey(string key)
        {
            Item it;
            if (!lastItems.TryGetValue(key, out it) || !it.hasPos) return false;
            FocusOn(it.pos, Mathf.Clamp(height * 0.9f, 0.5f, 2f));
            return true;
        }

        public void FocusHead(float d) { if (head != null) FocusOn(head.position, d); }
        public void FocusBody() { bool f = face; face = false; ResetView(); face = f; }
        public bool Moving { get { return (focus - focusTarget).sqrMagnitude > 1e-6f || Mathf.Abs(dist - distTarget) > 1e-3f; } }

        public int Triangles(bool original)
        {
            if (parts == null) return 0;
            int n = 0;
            bool asIs = original || builtParts != null;
            foreach (var p in !original && builtParts != null ? builtParts : parts)
            {
                if (!asIs && p.hidden) continue;
                if (asIs ? p.previewOnly : p.editHidden) continue;
                var m = MeshFor(p, asIs);
                if (m == null) continue;
                for (int i = 0; i < m.subMeshCount; i++) n += (int)(m.GetIndexCount(i) / 3);
            }
            return n;
        }

        public void Draw(Rect rect, QuestPlan plan)
        {
            var ev = Event.current;
            if (rect.Contains(ev.mousePosition))
            {
                if (ev.type == EventType.MouseDown && ev.clickCount == 2) { ResetView(); ev.Use(); }
                else if (ev.type == EventType.MouseDrag && pru != null)
                {
                    if (ev.button == 0 && !ev.alt) { yaw += ev.delta.x * 0.6f; pitch = Mathf.Clamp(pitch + ev.delta.y * 0.4f, -80, 80); }
                    else
                    {
                        var cam = pru.camera.transform;
                        float scale = Dist() / rect.height * 0.9f;
                        var d = (-cam.right * ev.delta.x + cam.up * ev.delta.y) * scale;
                        focus += d; focusTarget += d;
                    }
                    needsRepaint = true;
                    ev.Use();
                }
                else if (ev.type == EventType.ScrollWheel) { zoom = Mathf.Clamp(zoom * (1 + ev.delta.y * 0.05f), 0.1f, 3f); needsRepaint = true; ev.Use(); }
            }
            if (ev.type != EventType.Repaint) return;
            Sync(plan);
            if (pru == null)
            {
                pru = new PreviewRenderUtility();
                pru.camera.fieldOfView = 30;
                pru.camera.nearClipPlane = 0.01f;
                pru.camera.farClipPlane = 100;
            }

            if (face != faceWas) { faceWas = face; ResetView(); }
            focus = Vector3.Lerp(focus, focusTarget, 0.25f);
            dist = Mathf.Lerp(dist, distTarget, 0.25f);
            if (Moving) needsRepaint = true;
            var rot = Quaternion.Euler(pitch, yaw, 0);
            pru.camera.transform.position = focus + rot * Vector3.back * Dist();
            pru.camera.transform.rotation = Quaternion.LookRotation(focus - pru.camera.transform.position);
            pru.lights[0].intensity = 1.1f;
            pru.lights[0].transform.rotation = Quaternion.Euler(35, yaw + 20, 0);
            pru.lights[1].intensity = 0.5f;
            pru.lights[1].transform.rotation = Quaternion.Euler(-20, yaw + 160, 0);
            pru.ambientColor = new Color(0.4f, 0.4f, 0.42f);

            float half = Mathf.Floor(rect.width / 2);
            var left = new Rect(rect.x, rect.y, half - 1, rect.height);
            var right = new Rect(rect.x + half + 1, rect.y, rect.width - half - 1, rect.height);
            double now = EditorApplication.timeSinceStartup;
            Render(left, plan, true, now);
            Render(right, plan, false, now);
            EditorGUI.DrawRect(new Rect(rect.x + half - 1, rect.y, 2, rect.height), Theme.Line);
            Badge(left, "ORIGINAL  ·  " + Triangles(true) + " tris");
            Badge(right, (builtParts != null ? "BUILT  ·  " : "PREVIEW  ·  ") + Triangles(false) + " tris" + (Reducing ? "  ·  reducing…" : ""));
            if (pose == null && builtParts == null) DrawCallouts(right, now);
        }

        public Texture2D Capture(QuestPlan plan, bool original, int w, int h, bool faceView = false)
        {
            if (pru == null)
            {
                pru = new PreviewRenderUtility();
                pru.camera.fieldOfView = 30;
                pru.camera.nearClipPlane = 0.01f;
                pru.camera.farClipPlane = 100;
            }
            Sync(plan);
            for (int guard = 0; guard < 400 && Reducing; guard++) { ratioChangedAtReset(); Sync(plan); }
            face = faceView; faceWas = face; ResetView(); focus = focusTarget; dist = distTarget;
            var rot = Quaternion.Euler(pitch, yaw, 0);
            pru.camera.transform.position = focus + rot * Vector3.back * Dist();
            pru.camera.transform.rotation = Quaternion.LookRotation(focus - pru.camera.transform.position);
            pru.lights[0].intensity = 1.1f;
            pru.lights[0].transform.rotation = Quaternion.Euler(35, yaw + 20, 0);
            pru.lights[1].intensity = 0.5f;
            pru.lights[1].transform.rotation = Quaternion.Euler(-20, yaw + 160, 0);
            pru.ambientColor = new Color(0.4f, 0.4f, 0.42f);
            var t = Render(new Rect(0, 0, w, h), plan, original, -100, true) as Texture2D;
            return t;
        }

        void ratioChangedAtReset() { ratioChangedAt = -100; }

        float Dist() { return dist * zoom; }

        static void Badge(Rect r, string text)
        {
            var c = new GUIContent(text);
            var st = EditorStyles.miniBoldLabel;
            var sz = st.CalcSize(c);
            var b = new Rect(r.x + (r.width - sz.x) / 2 - 5, r.yMax - sz.y - 6, sz.x + 10, sz.y + 2);
            EditorGUI.DrawRect(b, new Color(0, 0, 0, 0.65f));
            var old = GUI.contentColor;
            GUI.contentColor = Color.white;
            GUI.Label(new Rect(b.x + 5, b.y + 1, sz.x, sz.y), c, st);
            GUI.contentColor = old;
        }

        Texture Render(Rect rect, QuestPlan plan, bool original, double now, bool capture = false)
        {
            bool asIs = original || builtParts != null;
            var list = !original && builtParts != null ? builtParts : parts;
            var byMat = new Dictionary<Material, MatEntry>();
            foreach (var e in plan.materials) if (e.src != null && !byMat.ContainsKey(e.src)) byMat[e.src] = e;
            var pulsing = new HashSet<string>(marks.Where(m => now - m.at < Pulse).Select(m => m.key));
            pru.camera.clearFlags = CameraClearFlags.SolidColor;
            pru.camera.backgroundColor = original ? new Color(0.155f, 0.16f, 0.165f) : new Color(0.18f, 0.185f, 0.19f);

            if (capture) pru.BeginStaticPreview(rect); else pru.BeginPreview(rect, GUIStyle.none);
            var overlays = new List<KeyValuePair<Part, int>>();
            var overlayColor = new List<Color>();
            foreach (var p in list)
            {
                if (asIs ? p.previewOnly : p.editHidden) continue;
                var mesh = MeshFor(p, asIs);
                var mx = MatrixFor(p, asIs);
                if (mesh == null) continue;
                int subs = Mathf.Min(mesh.subMeshCount, p.subCenter.Length);
                for (int i = 0; i < subs; i++)
                {
                    if (asIs) { if (p.src[i] != null) pru.DrawMesh(mesh, mx, p.src[i], i); continue; }
                    if (p.editMats != null && i < p.editMats.Length && p.editMats[i] != null) { if (!p.hidden) pru.DrawMesh(mesh, mx, p.editMats[i], i); continue; }
                    MatEntry e = null;
                    if (p.src[i] != null) byMat.TryGetValue(p.src[i], out e);
                    if (p.sps) { if (!p.hidden && p.src[i] != null) pru.DrawMesh(mesh, mx, p.src[i], i); continue; }
                    var mat = p.hidden ? null : e != null ? QuestMat(plan, e) : p.src[i];
                    if (mat != null)
                    {
                        MaterialPropertyBlock block = null;
                        if (e != null && e.mainTex != null && mat.HasProperty("_MainTex") && mat.GetTexture("_MainTex") != null)
                        {
                            var te = plan.Tex(e.mainTex);
                            float sc;
                            if (!atlasScale.TryGetValue(e.src, out sc)) sc = 1f;
                            var low = te != null ? LowRes(mat.GetTexture("_MainTex"), Mathf.RoundToInt(te.size * sc)) : null;
                            if (low != null) { block = new MaterialPropertyBlock(); block.SetTexture("_MainTex", low); }
                        }
                        if (block != null) pru.DrawMesh(mesh, mx, mat, i, block);
                        else pru.DrawMesh(mesh, mx, mat, i);
                    }
                    bool gone = p.hidden || (e != null && e.mode == MatMode.Drop);
                    bool pulse = e != null && (pulsing.Contains("m:" + e.src.GetInstanceID()) || (e.mainTex != null && pulsing.Contains("t:" + e.mainTex.GetInstanceID())));
                    if (gone || pulse)
                    {
                        float a = gone ? 0.18f : 0f;
                        if (pulse) a += 0.25f + 0.2f * Mathf.Sin((float)now * 10f);
                        var c = gone ? Removed : Changed;
                        overlays.Add(new KeyValuePair<Part, int>(p, i));
                        overlayColor.Add(new Color(c.r, c.g, c.b, a));
                    }
                }
            }
            for (int k = 0; k < overlays.Count; k++)
            {
                var block = new MaterialPropertyBlock();
                block.SetColor("_Color", overlayColor[k]);
                var p = overlays[k].Key;
                pru.DrawMesh(MeshFor(p, asIs), MatrixFor(p, asIs), GhostMat(), overlays[k].Value, block);
            }
            if (floor)
            {
                var block = new MaterialPropertyBlock();
                block.SetColor("_Color", new Color(0.75f, 0.75f, 0.72f, 0.22f));
                pru.DrawMesh(FloorMesh(), Matrix4x4.TRS(rootPos, Quaternion.identity, Vector3.one * height * 1.6f), GhostMat(), 0, block);
            }
            pru.Render(true);
            if (wire)
            {
                foreach (var p in list)
                {
                    if (!asIs && (p.hidden || p.editHidden)) continue;
                    if (asIs && p.previewOnly) continue;
                    var mesh = MeshFor(p, asIs);
                    if (mesh == null) continue;
                    var block = new MaterialPropertyBlock();
                    block.SetColor("_Color", new Color(0, 0, 0, 0.45f));
                    for (int i = 0; i < mesh.subMeshCount; i++) pru.DrawMesh(mesh, MatrixFor(p, asIs), GhostMat(), i, block);
                }
                pru.camera.clearFlags = CameraClearFlags.Nothing;
                bool was = GL.wireframe;
                GL.wireframe = true;
                pru.Render(true);
                GL.wireframe = was;
            }
            if (capture) return pru.EndStaticPreview();
            var tex = pru.EndPreview();
            GUI.DrawTexture(rect, tex, ScaleMode.StretchToFill, false);
            return tex;
        }

        void DrawCallouts(Rect rect, double now)
        {
            if (marks.Count == 0) return;
            GUI.BeginClip(rect);
            var titleStyle = new GUIStyle(EditorStyles.miniBoldLabel) { normal = { textColor = Color.white } };
            var valueStyle = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(0.92f, 0.92f, 0.92f) } };
            var taken = new List<Rect>();

            float y0 = 4;
            foreach (var m in marks.Where(x => !x.hasPos).OrderBy(x => x.at))
            {
                var t = new GUIContent(m.title + " " + m.value);
                var sz = titleStyle.CalcSize(t);
                var r = new Rect(6, y0, sz.x, sz.y);
                Outlined(r, t, titleStyle, m.color);
                taken.Add(r);
                y0 += sz.y + 1;
            }

            var c = pru.camera;
            float minX = rect.width, maxX = 0;
            for (int i = 0; i < 8; i++)
            {
                var corner = bounds.center + Vector3.Scale(bounds.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, ((i & 4) >> 1) - 1));
                var vp = c.WorldToViewportPoint(corner);
                if (vp.z <= 0) continue;
                minX = Mathf.Min(minX, vp.x * rect.width);
                maxX = Mathf.Max(maxX, vp.x * rect.width);
            }
            float midX = (minX + maxX) / 2;

            int outOfView = 0;
            var visible = new List<KeyValuePair<Mark, Vector2>>();
            foreach (var m in marks.Where(x => x.hasPos))
            {
                var vp = c.WorldToViewportPoint(m.pos);
                var pt = new Vector2(vp.x * rect.width, (1 - vp.y) * rect.height);
                if (vp.z <= 0 || pt.x < 0 || pt.y < 0 || pt.x > rect.width || pt.y > rect.height) { outOfView++; continue; }
                visible.Add(new KeyValuePair<Mark, Vector2>(m, pt));
            }
            foreach (var kv in visible.OrderBy(k => k.Value.y))
            {
                var m = kv.Key;
                var pt = kv.Value;
                bool right = pt.x >= midX;
                var tc = new GUIContent(m.title);
                var vc = new GUIContent(m.value);
                var ts = titleStyle.CalcSize(tc);
                var vs = valueStyle.CalcSize(vc);
                float w = Mathf.Max(ts.x, vs.x), h = ts.y + vs.y - 2;
                float gap = 26;
                float x = right ? Mathf.Max(maxX, pt.x) + gap : Mathf.Min(minX, pt.x) - gap - w;
                x = Mathf.Clamp(x, 2, rect.width - w - 2);
                float y = Mathf.Clamp(pt.y - h - 4, y0 + 2, rect.height - h - 2);
                var label = new Rect(x, y, w, h);
                for (int tries = 0; tries < 40 && taken.Any(o => o.Overlaps(new Rect(label.x, label.y - 3, label.width, label.height + 6))); tries++)
                    label.y = Mathf.Min(label.y + 8, rect.height - h - 2);
                taken.Add(label);

                float age = (float)(now - m.at);
                bool fresh = age < Pulse;
                var tip = new Vector2(right ? label.x - 4 : label.xMax + 4, label.y + ts.y * 0.9f);
                var t1 = pt + new Vector2((tip.x - pt.x) * 0.55f, 0);
                var t2 = tip + new Vector2((pt.x - tip.x) * 0.3f, (pt.y - tip.y) * 0.6f);
                var col = fresh ? Color.Lerp(Color.white, m.color, age / (float)Pulse) : m.color;
                Handles.DrawBezier(pt, tip, t1, t2, new Color(0, 0, 0, 0.7f), null, 4.5f);
                Handles.DrawBezier(pt, tip, t1, t2, col, null, 2.2f);
                var dir = (tip - t2).normalized;
                var side = new Vector2(-dir.y, dir.x);
                var a1 = tip - dir * 8 + side * 5;
                var a2 = tip - dir * 8 - side * 5;
                Handles.color = new Color(0, 0, 0, 0.7f);
                Handles.DrawAAPolyLine(4.5f, a1, tip, a2);
                Handles.color = col;
                Handles.DrawAAPolyLine(2.2f, a1, tip, a2);
                float rad = fresh ? 4.5f + 1.5f * Mathf.Sin((float)now * 10f) : 4f;
                Handles.color = Color.black;
                Handles.DrawSolidDisc(pt, Vector3.forward, rad + 1.2f);
                Handles.color = col;
                Handles.DrawSolidDisc(pt, Vector3.forward, rad);

                Outlined(new Rect(label.x, label.y, w, ts.y), tc, titleStyle, null);
                Outlined(new Rect(label.x, label.y + ts.y - 2, w, vs.y), vc, valueStyle, null);
            }
            if (outOfView > 0)
                Outlined(new Rect(6, rect.height - 34, 200, 16), new GUIContent("+" + outOfView + " out of view"), valueStyle, null);
            GUI.EndClip();
        }

        static void Outlined(Rect r, GUIContent c, GUIStyle st, Color? bar)
        {
            var old = st.normal.textColor;
            st.normal.textColor = new Color(0, 0, 0, 0.85f);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    if (dx != 0 || dy != 0) GUI.Label(new Rect(r.x + dx, r.y + dy, r.width, r.height), c, st);
            st.normal.textColor = old;
            GUI.Label(r, c, st);
            if (bar.HasValue) EditorGUI.DrawRect(new Rect(r.x - 4, r.y + 2, 2, r.height - 4), bar.Value);
        }
    }
}
