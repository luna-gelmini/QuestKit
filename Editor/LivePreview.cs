using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace QuestKit
{
    // Quick, approximate look at the Quest copy while choices change. Nothing is built or written to disk:
    // the PC avatar is snapshotted once and drawn with stand-in Quest materials and downscaled textures.
    // Every choice that differs from when the preview opened gets a callout (dot, line, bubble).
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
            public Mesh reduced;
            public float reducedRatio = 1f, wantRatio = 1f;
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

        public bool Animating { get { return Moving || marks.Any(m => EditorApplication.timeSinceStartup - m.at < Pulse + 0.2); } }

        public void Dispose()
        {
            if (pru != null) pru.Cleanup();
            pru = null;
            ClearParts();
            foreach (var m in cache.Values) if (m != null) Object.DestroyImmediate(m);
            cache.Clear();
            foreach (var t in lowRes.Values) if (t != null) { t.Release(); Object.DestroyImmediate(t); }
            lowRes.Clear();
            if (ghostMat != null) Object.DestroyImmediate(ghostMat);
        }

        void ClearParts()
        {
            if (parts != null) foreach (var p in parts) { if (p.ownsMesh && p.mesh != null) Object.DestroyImmediate(p.mesh); if (p.reduced != null) Object.DestroyImmediate(p.reduced); }
            parts = null;
        }

        public void ClearMarks() { baseline = null; marks.Clear(); }

        void Snapshot(GameObject avatar)
        {
            ClearParts();
            ClearMarks();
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
                    smr.BakeMesh(p.mesh, true);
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
            // Same lift the build gives layered surfaces, so they don't z-fight here either.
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

        // ------------------------------------------------------------ what changed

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
            add("g:rank", "Target", QuestLimits.RankName(plan.target), null, false);
            add("g:budget", "Texture budget", plan.textureBudgetMB.ToString("0") + " MB", null, false);
            return d;
        }

        // Cheap enough to run every repaint, so every kind of choice updates live.
        public void Sync(QuestPlan plan)
        {
            if (parts == null || of != plan.avatar) Snapshot(plan.avatar);

            var removed = new HashSet<Renderer>(plan.components.Where(c => c.remove && c.c is Renderer).Select(c => (Renderer)c.c));
            var spsSet = new HashSet<Renderer>(plan.renderers.Where(i => i.sps && i.r != null).Select(i => i.r));
            foreach (var p in parts) { p.hidden = removed.Contains(p.r); p.sps = spsSet.Contains(p.r); }

            // Triangle reduction: same decimator as the build, run on the snapshot a mesh per repaint once the slider settles.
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
                        // Same hole check as the build: ease off when the reduction tears the mesh open.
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
                case MatMode.Additive: return "Additive";
                case MatMode.Multiply: return "Multiply";
                case MatMode.ToonStandard: return "Toon Standard";
                case MatMode.ToonStandardOutline: return "Toon Standard Outline";
                case MatMode.ToonLit: return "Toon Lit";
                case MatMode.MatcapLit: return "MatCap Lit";
                default: return string.IsNullOrEmpty(e.customShader) ? "other shader" : e.customShader.Substring(e.customShader.LastIndexOf('/') + 1);
            }
        }

        // ------------------------------------------------------------ materials

        Material QuestMat(MatEntry e)
        {
            if (e.mode == MatMode.Keep) return e.src;
            if (e.mode == MatMode.Drop) return null;
            string key = e.src.GetInstanceID() + "|" + e.mode + "|" + e.customShader;
            Material q;
            if (cache.TryGetValue(key, out q) && q != null) return q;
            var m = e.src;
            Color tint = m.HasProperty("_Color") ? m.GetColor("_Color") : Color.white;
            string shader;
            switch (e.mode)
            {
                case MatMode.Additive: shader = "VRChat/Mobile/Particles/Additive"; break;
                case MatMode.Multiply: shader = "VRChat/Mobile/Particles/Multiply"; break;
                case MatMode.ToonLit: shader = "VRChat/Mobile/Toon Lit"; break;
                case MatMode.MatcapLit: shader = "VRChat/Mobile/MatCap Lit"; break;
                case MatMode.ToonStandardOutline: shader = "VRChat/Mobile/Toon Standard (Outline)"; break;
                case MatMode.Custom: shader = string.IsNullOrEmpty(e.customShader) ? "VRChat/Mobile/Toon Standard" : e.customShader; break;
                default: shader = "VRChat/Mobile/Toon Standard"; break;
            }
            var sh = Shader.Find(shader) ?? Shader.Find("VRChat/Mobile/Toon Lit") ?? Shader.Find("Unlit/Texture");
            q = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            if (e.mode == MatMode.Custom) q.CopyPropertiesFromMaterial(m);
            if (q.HasProperty("_MainTex")) q.SetTexture("_MainTex", e.MainOrBaked);
            if (q.HasProperty("_Color")) q.SetColor("_Color", new Color(tint.r, tint.g, tint.b, 1));
            if (e.mode == MatMode.MatcapLit && q.HasProperty("_MatCap"))
                q.SetTexture("_MatCap", m.HasProperty("_MatCapTex") ? m.GetTexture("_MatCapTex") : m.HasProperty("_MatCap") ? m.GetTexture("_MatCap") : null);
            if (q.HasProperty("_EmissionColor")) q.SetColor("_EmissionColor", Color.black);
            if (q.HasProperty("_MinBrightness")) q.SetFloat("_MinBrightness", 0.05f);
            if (m.HasProperty("_Cull") && q.HasProperty("_Culling")) q.SetFloat("_Culling", m.GetFloat("_Cull"));
            cache[key] = q;
            return q;
        }

        // The texture at its planned Quest size, so lowering a size shows up right away.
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
            Graphics.Blit(src, rt);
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

        // ------------------------------------------------------------ drawing

        public void ResetView()
        {
            yaw = 180; pitch = 5; zoom = 1;
            if (face && head != null) { focusTarget = head.position + Vector3.up * 0.06f; distTarget = 0.65f; }
            else { focusTarget = rootPos + Vector3.up * height * 0.52f; distTarget = height * 2.2f; }
            needsRepaint = true;
        }

        // Glide the camera to a spot, e.g. the bone of the row you opened.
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
            foreach (var p in parts)
            {
                if (!original && p.hidden) continue;
                var m = original ? p.mesh : p.Draw;
                if (m == null) continue;
                for (int i = 0; i < m.subMeshCount; i++) n += (int)(m.GetIndexCount(i) / 3);
            }
            return n;
        }

        // Left half: the PC avatar as it is. Right half: the Quest copy as planned. Same camera on both.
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
            EditorGUI.DrawRect(new Rect(rect.x + half - 1, rect.y, 2, rect.height), new Color(0.05f, 0.05f, 0.05f));
            Badge(left, "ORIGINAL  ·  " + Triangles(true) + " tris");
            Badge(right, "PREVIEW  ·  " + Triangles(false) + " tris" + (Reducing ? "  ·  reducing…" : ""));
            DrawCallouts(right, now);
        }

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

        void Render(Rect rect, QuestPlan plan, bool original, double now)
        {
            var byMat = new Dictionary<Material, MatEntry>();
            foreach (var e in plan.materials) if (e.src != null && !byMat.ContainsKey(e.src)) byMat[e.src] = e;
            var pulsing = new HashSet<string>(marks.Where(m => now - m.at < Pulse).Select(m => m.key));
            pru.camera.clearFlags = CameraClearFlags.SolidColor;
            pru.camera.backgroundColor = original ? new Color(0.17f, 0.17f, 0.18f) : new Color(0.19f, 0.19f, 0.21f);

            pru.BeginPreview(rect, GUIStyle.none);
            var overlays = new List<KeyValuePair<Part, int>>();
            var overlayColor = new List<Color>();
            foreach (var p in parts)
            {
                var mesh = original ? p.mesh : p.Draw;
                if (mesh == null) continue;
                int subs = Mathf.Min(mesh.subMeshCount, p.subCenter.Length);
                for (int i = 0; i < subs; i++)
                {
                    if (original) { if (p.src[i] != null) pru.DrawMesh(mesh, p.matrix, p.src[i], i); continue; }
                    MatEntry e = null;
                    if (p.src[i] != null) byMat.TryGetValue(p.src[i], out e);
                    // SPS meshes are shaped and shown by SPS at runtime; draw them the way the PC view does
                    // instead of as plain undeformed meshes.
                    if (p.sps) { if (!p.hidden && p.src[i] != null) pru.DrawMesh(mesh, p.matrix, p.src[i], i); continue; }
                    var mat = p.hidden ? null : e != null ? QuestMat(e) : p.src[i];
                    if (mat != null)
                    {
                        MaterialPropertyBlock block = null;
                        if (e != null && e.mainTex != null && mat.HasProperty("_MainTex"))
                        {
                            var te = plan.Tex(e.mainTex);
                            var low = te != null ? LowRes(mat.GetTexture("_MainTex") ?? e.mainTex, te.size) : null;
                            if (low != null) { block = new MaterialPropertyBlock(); block.SetTexture("_MainTex", low); }
                        }
                        if (block != null) pru.DrawMesh(mesh, p.matrix, mat, i, block);
                        else pru.DrawMesh(mesh, p.matrix, mat, i);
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
                pru.DrawMesh(original ? p.mesh : p.Draw, p.matrix, GhostMat(), overlays[k].Value, block);
            }
            pru.Render(true);
            if (wire)
            {
                // Second pass on top of the shaded image: the triangle edges.
                foreach (var p in parts)
                {
                    if (!original && p.hidden) continue;
                    var mesh = original ? p.mesh : p.Draw;
                    if (mesh == null) continue;
                    var block = new MaterialPropertyBlock();
                    block.SetColor("_Color", new Color(0, 0, 0, 0.45f));
                    for (int i = 0; i < mesh.subMeshCount; i++) pru.DrawMesh(mesh, p.matrix, GhostMat(), i, block);
                }
                pru.camera.clearFlags = CameraClearFlags.Nothing;
                bool was = GL.wireframe;
                GL.wireframe = true;
                pru.Render(true);
                GL.wireframe = was;
            }
            GUI.DrawTexture(rect, pru.EndPreview(), ScaleMode.StretchToFill, false);
        }

        // Mind-map callouts: a dot on the part, a curved arrow out to the side, and the label at its tip.
        void DrawCallouts(Rect rect, double now)
        {
            if (marks.Count == 0) return;
            GUI.BeginClip(rect);
            var titleStyle = new GUIStyle(EditorStyles.miniBoldLabel) { normal = { textColor = Color.white } };
            var valueStyle = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(0.92f, 0.92f, 0.92f) } };
            var taken = new List<Rect>();

            // Avatar-wide settings: labels along the top.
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

            // Model outline on screen, so labels sit just outside it.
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
                // Arrow ends just short of the label, under its first line.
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
