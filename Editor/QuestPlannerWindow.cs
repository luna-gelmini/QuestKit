using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace QuestKit
{
    public class QuestPlannerWindow : EditorWindow
    {
        GameObject avatar;
        QuestPlan plan;
        Vector2 scroll;
        readonly Dictionary<string, bool> open = new Dictionary<string, bool>();
        [System.NonSerialized] GUIStyle wrap, small, header;
        float measuredMB = -1;
        UploadCheck check;
        Texture2D preview;
        string previewOf;
        string measuredFor;
        float fitTargetMB = 10f;
        int tab;
        static readonly string[] Tabs = { "Overview", "Materials", "Textures", "PhysBones", "Meshes", "Result" };
        static readonly string[] TabNames = Tabs.Select(t => t.ToUpperInvariant()).ToArray();
        List<string> fitLog = new List<string>();
        LivePreview live;
        bool showLive = true;
        float liveWidth = 500, liveHeight = 320;
        bool dragSplit;

        static readonly string[] MatModeNames =
        {
            "Keep as is", "Toon Standard", "Toon Standard (Outline)", "Toon Lit", "MatCap Lit",
            "Additive (glow)", "Multiply (darken)", "Drop", "Other shader...", "Invisible"
        };
        static string[] questShaders;

        static string[] QuestShaders()
        {
            if (questShaders == null)
                questShaders = ShaderUtil.GetAllShaderInfo().Select(s => s.name)
                    .Where(n => n.StartsWith("VRChat/Mobile/")).OrderBy(n => n).ToArray();
            return questShaders;
        }
        static readonly int[] Sizes = { 128, 256, 512, 1024, 2048 };

        [MenuItem("Tools/Quest Kit")]
        static void Open()
        {
            GetWindow<QuestPlannerWindow>("Quest Kit").minSize = new Vector2(520, 400);
        }

        void OnSelectionChange()
        {
            if (plan == null && Selection.activeGameObject != null && Selection.activeGameObject.GetComponent<VRCAvatarDescriptor>() != null)
            {
                avatar = Selection.activeGameObject;
                Repaint();
            }
        }

        void Styles()
        {
            if (wrap != null && styled == Theme.version) return;
            styled = Theme.version;
            wrap = new GUIStyle(EditorStyles.label) { wordWrap = true };
            small = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };
            header = new GUIStyle(EditorStyles.boldLabel) { fontSize = 13 };
            metaStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
            chip = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, padding = new RectOffset(6, 6, 1, 1) };
            sectionTitle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 11, margin = new RectOffset(4, 4, 8, 5) };
            sectionTitle.normal.textColor = Theme.Bright;
        }

        [System.NonSerialized] GUIStyle metaStyle, chip, sectionTitle;
        [System.NonSerialized] int styled;

        static Color RankColor(string rankName)
        {
            switch (rankName.Replace(" ", "").ToLowerInvariant())
            {
                case "excellent": return new Color(0.20f, 0.62f, 0.38f);
                case "good": return new Color(0.33f, 0.62f, 0.25f);
                case "medium": return new Color(0.75f, 0.60f, 0.15f);
                case "poor": return new Color(0.82f, 0.42f, 0.15f);
                default: return new Color(0.75f, 0.25f, 0.25f);
            }
        }

        void Chip(string text, Color color, float width = 0)
        {
            var content = new GUIContent(text);
            var size = chip.CalcSize(content);
            var rect = GUILayoutUtility.GetRect(content, chip, GUILayout.Width(width > 0 ? width : size.x), GUILayout.Height(16));
            rect.y += 1;
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(rect, Color.Lerp(Theme.Panel, color, 0.25f));
            Theme.Frame(rect, color);
            chip.normal.textColor = Color.Lerp(color, Color.white, 0.45f);
            GUI.Label(rect, content, chip);
        }

        void Title(string text)
        {
            var c = new GUIContent(text.ToUpperInvariant());
            var rect = GUILayoutUtility.GetRect(c, sectionTitle, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            float w = sectionTitle.CalcSize(c).x, mid = Mathf.Round(rect.center.y);
            EditorGUI.DrawRect(new Rect(rect.x, mid - 5, 4, 10), Theme.Accent);
            GUI.Label(new Rect(rect.x + 9, rect.y, w + 4, rect.height), c, sectionTitle);
            EditorGUI.DrawRect(new Rect(rect.x + w + 18, mid, Mathf.Max(0, rect.width - w - 18), 1), Theme.Line);
        }

        GameObject Built()
        {
            return plan.avatar.scene.GetRootGameObjects().FirstOrDefault(g => g.name == plan.outputName && g != plan.avatar);
        }

        void OnGUI()
        {
            Theme.Begin(position);
            try { DrawWindow(); }
            finally { Theme.End(); }
        }

        void DrawWindow()
        {
            Styles();
            EditorGUILayout.Space(6);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("<color=#f6f6f3>QUEST KIT</color>  <color=#8a8d90>// PC AVATAR</color>", Theme.prompt, GUILayout.Width(150), GUILayout.Height(20));
                var a = (GameObject)EditorGUILayout.ObjectField(avatar, typeof(GameObject), true);
                if (a != avatar) { avatar = a; plan = null; }
                using (new EditorGUI.DisabledScope(avatar == null))
                    if (GUILayout.Button(plan == null ? "Analyze" : "Re-analyze", GUILayout.Width(90))) Analyze();
                using (new EditorGUI.DisabledScope(plan == null))
                    if (GUILayout.Button(new GUIContent("...", "More: measure the download, check copies, restore, reset"), GUILayout.Width(28))) MoreMenu();
            }

            if (avatar != null && avatar.GetComponent<VRCAvatarDescriptor>() == null)
                EditorGUILayout.HelpBox("This object has no VRC Avatar Descriptor.", MessageType.Warning);

            if (plan == null || plan.avatar == null)
            {
                EditorGUILayout.HelpBox("Pick the PC avatar and press Analyze. The PC avatar is never changed: Apply builds a separate Quest copy.", MessageType.Info);
                if (GUILayout.Button(new GUIContent("Check every Quest copy in this scene", "Compares copies you already built with their PC avatars. Nothing is rebuilt or changed."), GUILayout.Height(24))) copyChecks = CopyCheck.Run();
                scroll = EditorGUILayout.BeginScrollView(scroll);
                DrawCopyChecks();
                EditorGUILayout.EndScrollView();
                return;
            }

            EditorGUILayout.Space(6);
            var built = Built();
            using (new EditorGUILayout.HorizontalScope())
            {
                int newTab = GUILayout.Toolbar(Mathf.Clamp(tab, 0, Tabs.Length - 1), TabNames, Theme.tab, GUILayout.Height(24));
                if (newTab != tab) { tab = newTab; FocusTab(); }
                showLive = GUILayout.Toggle(showLive, new GUIContent("PREVIEW", "Live preview of the Quest copy"), Theme.tab, GUILayout.Width(70), GUILayout.Height(24));
            }
            EditorGUILayout.Space(4);

            bool side = showLive;
            bool wide = position.width >= 760 + 200;
            if (side && !wide)
            {
                liveHeight = Mathf.Clamp(liveHeight, 180, position.height - 200);
                DrawLive(position.width - 12, liveHeight);
                Splitter(false);
            }
            EditorGUILayout.BeginHorizontal();
            scroll = EditorGUILayout.BeginScrollView(scroll);
            switch (tab)
            {
                case 0:
                    DrawStats();
                    DrawTargets();
                    DrawComponents();
                    if (plan.warnings.Count > 0 && Fold("warnings", "Warnings (" + plan.warnings.Count + ")"))
                    {
                        foreach (var w in plan.warnings) EditorGUILayout.HelpBox(w, MessageType.Warning);
                    }
                    break;
                case 1: DrawMaterials(); break;
                case 2: DrawTextures(); break;
                case 3: DrawPhysBones(); break;
                case 4: DrawMeshes(); break;
                default:
                    if (built == null) EditorGUILayout.HelpBox("Nothing built yet. Press Build to make " + plan.outputName + ".", MessageType.Info);
                    else { DrawSummary(built); DrawReport(); }
                    DrawCopyChecks();
                    if (built != null)
                    {
                        if (Fold("photo", "Photo, PC next to Quest", preview != null && previewOf == built.name)) DrawPreview();
                        if (Fold("edits", "Your edits to the copy")) DrawEdits();
                    }
                    break;
            }
            EditorGUILayout.EndScrollView();
            if (side && wide)
            {
                liveWidth = Mathf.Clamp(liveWidth, 260, position.width - 430);
                Splitter(true);
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(liveWidth)))
                    DrawLive(liveWidth, Mathf.Max(260, position.height - 170));
            }
            EditorGUILayout.EndHorizontal();

            DrawHelper();
            var line = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(line, Theme.Line);
            Theme.Hazard(new Rect(line.xMax - 183, line.y - 5, 180, 5));
            EditorGUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent("Fit under", "Build to fit: builds, measures the real Android size, and lowers textures then triangles until it fits"), GUILayout.Width(66));
                fitTargetMB = EditorGUILayout.FloatField(fitTargetMB, GUILayout.Width(40), GUILayout.Height(24));
                GUILayout.Label("MB", GUILayout.Width(24));
                if (GUILayout.Button(new GUIContent("Build to fit", "Builds, measures the real Android download, then lowers textures and triangles until it fits"), GUILayout.Width(100), GUILayout.Height(26))) FitToSize();
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("Build " + plan.outputName, "Makes a separate Quest copy with these choices. The PC avatar is never changed."), Theme.primary, GUILayout.MinWidth(180), GUILayout.Height(26))) Apply();
            }
            foreach (var l in fitLog) GUILayout.Label(l, small);
            EditorGUILayout.Space(4);
        }

        static readonly string[] TabHelp =
        {
            "Where the plan lands. Everything starts on the recommended choice, so you can press Build right away.",
            "Quest has no alpha blending or Poiyomi, so every material gets a mobile shader. The recommended one is preselected.",
            "Quest download size is mostly textures. Lower sizes where they show least; the face keeps more detail.",
            "Over the Poor limits Quest turns off every PhysBone, so keep the ones that move the most and thin the rest.",
            "Merge meshes, reduce triangles and drop unused shape keys and bones. Turn on Wire in the preview to see triangles.",
            "The last build. The right half shows the real copy: pick a pose under it to test how it bends.",
        };
        string helpText;

        void DrawHelper()
        {
            if (Event.current.type == EventType.Repaint)
            {
                string hover = GUI.tooltip;
                helpText = !string.IsNullOrEmpty(hover) ? hover : TabHelp[Mathf.Clamp(tab, 0, TabHelp.Length - 1)];
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                bool hovering = Event.current.type == EventType.Repaint ? !string.IsNullOrEmpty(GUI.tooltip) : false;
                GUILayout.Label(new GUIContent("?", "Hover anything for help. This line explains it."), GUILayout.Width(18), GUILayout.Height(18));
                var st = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };
                if (hovering) st.normal.textColor = Theme.Bright;
                GUILayout.Label(helpText ?? "", st, GUILayout.MinHeight(28));
            }
            if (Event.current.type == EventType.MouseMove) Repaint();
        }

        void Splitter(bool vertical)
        {
            var r = vertical ? GUILayoutUtility.GetRect(6, 6, GUILayout.Width(6), GUILayout.ExpandHeight(true))
                             : GUILayoutUtility.GetRect(6, 6, GUILayout.Height(6), GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(vertical ? new Rect(r.x + 2, r.y, 2, r.height) : new Rect(r.x, r.y + 2, r.width, 2), dragSplit ? Theme.LineLit : Theme.Line);
            EditorGUIUtility.AddCursorRect(r, vertical ? MouseCursor.ResizeHorizontal : MouseCursor.ResizeVertical);
            var ev = Event.current;
            if (ev.type == EventType.MouseDown && r.Contains(ev.mousePosition)) { dragSplit = true; ev.Use(); }
            else if (dragSplit && ev.type == EventType.MouseDrag)
            {
                if (vertical) liveWidth -= ev.delta.x; else liveHeight += ev.delta.y;
                ev.Use();
                Repaint();
            }
            else if (dragSplit && (ev.type == EventType.MouseUp || ev.rawType == EventType.MouseUp))
            {
                dragSplit = false;
                EditorPrefs.SetFloat("QuestKit.liveWidth", liveWidth);
                EditorPrefs.SetFloat("QuestKit.liveHeight", liveHeight);
            }
        }

        void FocusTab()
        {
            if (live == null) return;
            if (live.face) { live.ResetView(); return; }
            switch (tab)
            {
                case 3: live.FocusHead(1.3f); break;
                default: live.FocusBody(); break;
            }
        }

        void OnEnable()
        {
            wantsMouseMove = true;
            liveWidth = EditorPrefs.GetFloat("QuestKit.liveWidth", 500);
            liveHeight = EditorPrefs.GetFloat("QuestKit.liveHeight", 320);
        }

        void DrawLive(float w, float h)
        {
            if (live == null) live = new LivePreview();
            var built = tab == Tabs.Length - 1 ? Built() : null;
            live.ShowBuilt(built);
            var head = GUILayoutUtility.GetRect(w, 22, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                float half = Mathf.Floor(head.width / 2);
                var l = new Rect(head.x, head.y, half - 1, head.height);
                var r = new Rect(head.x + half + 1, head.y, head.width - half - 1, head.height);
                EditorGUI.DrawRect(l, Theme.Panel);
                EditorGUI.DrawRect(r, Theme.Field);
                EditorGUI.DrawRect(new Rect(r.x, r.yMax - 2, r.width, 2), Theme.Accent);
                var st = new GUIStyle(EditorStyles.miniBoldLabel) { alignment = TextAnchor.MiddleCenter };
                st.normal.textColor = Theme.Dim;
                GUI.Label(l, "ORIGINAL  //  PC", st);
                st.normal.textColor = Theme.Bright;
                GUI.Label(r, built != null ? "BUILT  //  QUEST" : "PREVIEW  //  QUEST", st);
            }
            GUI.Label(head, new GUIContent("", "Left: the PC avatar as it is. Right: the Quest copy as planned, updated live. Arrows point at what you changed. Drag to turn, right-drag to pan, scroll to zoom, double-click to reset."));
            var rect = GUILayoutUtility.GetRect(w, h - 74, GUILayout.ExpandWidth(true));
            live.Draw(rect, plan);
            if (live.needsRepaint) { live.needsRepaint = false; Repaint(); }
            DrawPoses();
            using (new EditorGUILayout.HorizontalScope())
            {
                live.wire = GUILayout.Toggle(live.wire, new GUIContent("Wire", "Show triangle edges"), EditorStyles.miniButtonLeft, GUILayout.Width(40));
                bool body = GUILayout.Toggle(!live.face, new GUIContent("Body", "Frame the whole avatar"), EditorStyles.miniButtonMid, GUILayout.Width(44));
                bool face = GUILayout.Toggle(live.face, new GUIContent("Face", "Zoom to the head; stays on while you switch tabs. Double-click the view to reset the camera."), EditorStyles.miniButtonRight, GUILayout.Width(44));
                live.floor = GUILayout.Toggle(live.floor, new GUIContent("Floor", "Shows the ground, to see feet that sink or float"), EditorStyles.miniButton, GUILayout.Width(48));
                if (body != !live.face) { if (body) live.face = false; live.ResetView(); }
                else if (face != live.face) { if (face) live.face = true; live.ResetView(); }
                GUILayout.Space(6);
                GUILayout.Label(live.marks.Count > 0 ? live.marks.Count + " change(s)" : "", small);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(live.marks.Count == 0))
                    if (GUILayout.Button(new GUIContent("Clear marks", "Forget the arrows: changes from now on are compared to how things are now"), EditorStyles.miniButton, GUILayout.Width(92))) { live.ClearMarks(); Repaint(); }
            }
        }

        List<Pose> poses;
        GameObject posesOf;

        void DrawPoses()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("Pose", GUILayout.Width(34));
                if (EditorGUILayout.DropdownButton(new GUIContent(live.Pose == null ? "As in the scene" : live.Pose.name, "Bends both avatars, to find spots where the mesh breaks. Nothing in the scene changes."), FocusType.Passive, EditorStyles.popup, GUILayout.MinWidth(120), GUILayout.MaxWidth(220))) PoseMenu();
                using (new EditorGUI.DisabledScope(live.Pose == null || live.Pose.Length < 0.1f))
                {
                    live.playing = GUILayout.Toggle(live.playing, new GUIContent("Play", "Runs the animation"), EditorStyles.miniButton, GUILayout.Width(44));
                    float len = live.Pose != null ? Mathf.Max(0.01f, live.Pose.Length) : 1;
                    float t = GUILayout.HorizontalSlider(live.PoseTime, 0, len, GUILayout.MinWidth(60));
                    if (!live.Playing && live.Pose != null) live.PoseTime = t;
                }
            }
        }

        void PoseMenu()
        {
            if (poses == null || posesOf != plan.avatar) { poses = Pose.All(plan.avatar); posesOf = plan.avatar; }
            var menu = new GenericMenu();
            var anim = plan.avatar.GetComponent<Animator>();
            if (anim == null || !anim.isHuman) { menu.AddDisabledItem(new GUIContent("Only humanoid avatars can be posed")); menu.ShowAsContext(); return; }
            menu.AddItem(new GUIContent("As in the scene"), live.Pose == null, () => { live.SetPose(null); Repaint(); });
            menu.AddSeparator("");
            foreach (var p in poses)
            {
                var pp = p;
                menu.AddItem(new GUIContent((p.group == "VRChat" ? "" : p.group + "/") + p.name), live.Pose == p, () => { live.SetPose(pp); live.floor = true; Repaint(); });
            }
            menu.ShowAsContext();
        }

        void MoreMenu()
        {
            var menu = new GenericMenu();
            var built = Built();
            if (built != null) menu.AddItem(new GUIContent("Measure real download size"), false, () => Measure(built));
            else menu.AddDisabledItem(new GUIContent("Measure real download size"));
            menu.AddItem(new GUIContent("Check every Quest copy in this scene"), false, () => { copyChecks = CopyCheck.Run(); tab = Tabs.Length - 1; Repaint(); });
            var folder = QuestBuilder.FolderFor(plan.outputName);
            int saved = TextureBackup.Count(folder);
            if (saved > 0)
                menu.AddItem(new GUIContent("Restore original texture sizes (" + saved + ")"), false, () =>
                {
                    if (!EditorUtility.DisplayDialog("Restore texture sizes",
                        "Puts the Quest (Android) settings of " + saved + " textures back to how they were before Quest Kit changed them. "
                        + plan.outputName + " uses the original sizes until you build again.", "Restore", "Cancel")) return;
                    ShowNotification(new GUIContent("Restored " + TextureBackup.Restore(folder) + " textures"));
                });
            else menu.AddDisabledItem(new GUIContent("Restore original texture sizes"));
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Reset every choice to recommended"), false, () =>
            {
                if (!EditorUtility.DisplayDialog("Reset", "Forget every choice you changed for " + plan.avatar.name + " and go back to the recommendations?", "Reset", "Cancel")) return;
                plan.ClearSaved();
                Analyze();
            });
            menu.ShowAsContext();
        }

        void Measure(GameObject built)
        {
            long bytes = QuestBuilder.MeasureAndroid(built);
            measuredMB = bytes > 0 ? bytes / (1024f * 1024f) : -1;
            measuredFor = plan.outputName;
            if (bytes > 0) Report.SetMeasured(QuestBuilder.FolderFor(plan.outputName), measuredMB, QuestBuilder.lastWeights);
            else ShowNotification(new GUIContent("Android build failed, see the Console"));
            Repaint();
        }

        void DrawSummary(GameObject built)
        {
            if (check != null && check.avatarName != built.name) check = null;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(built.name, header);
                    if (check != null) Chip(UploadCheck.RatingName(check.overall), RankColor(UploadCheck.RatingName(check.overall)), 80);
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button(check == null ? "Run upload check" : "Re-check", GUILayout.Width(130))) check = UploadCheck.Run(built);
                }
                if (check == null) { GUILayout.Label("Runs the VRChat SDK's own Quest rating and upload validation.", small); return; }
                int blockers = check.items.Count(i => i.level == UploadCheck.Level.Blocker);
                int warns = check.items.Count(i => i.level == UploadCheck.Level.Warning);
                string verdict = blockers > 0 ? blockers + " thing(s) block the upload" : warns > 0 ? "Uploads, with " + warns + " warning(s)" : "Ready to upload";
                string size = measuredMB > 0 && measuredFor == plan.outputName ? "   ·   " + measuredMB.ToString("0.00") + " MB download" : "";
                GUILayout.Label(verdict + size, blockers > 0 ? EditorStyles.boldLabel : wrap);
                foreach (var i in check.items.Where(i => i.level != UploadCheck.Level.Info))
                    EditorGUILayout.HelpBox(i.text, i.level == UploadCheck.Level.Blocker ? MessageType.Error : MessageType.Warning);
                bool o;
                if (!open.TryGetValue("ratingDetails", out o)) o = false;
                o = EditorGUILayout.Foldout(o, "Rating by category", true);
                open["ratingDetails"] = o;
                if (!o) return;
                foreach (var c in check.categories.OrderByDescending(c => (int)c.Value))
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        var rn = UploadCheck.RatingName(c.Value);
                        Chip(rn, RankColor(rn), 70);
                        GUILayout.Space(6);
                        GUILayout.Label(c.Key, small);
                    }
            }
        }

        void FitToSize()
        {
            plan.Save();
            fitLog.Clear();
            GameObject result;
            try { result = QuestBuilder.FitToSize(plan, fitTargetMB, fitLog); }
            finally { EditorUtility.ClearProgressBar(); }
            if (result == null) return;
            check = UploadCheck.Run(result);
            tab = Tabs.Length - 1;
            SetPreview(Preview.Render(plan.avatar, result), result.name);
            GUIUtility.ExitGUI();
        }

        void DrawChecks(Report.Stats s)
        {
            if (s.checks == null || s.checks.Count == 0) return;
            Title("Expected vs result");
            DrawItems(s.checks, "checksOk", true);
        }

        List<CopyCheck.Result> copyChecks;

        void DrawCopyChecks()
        {
            if (copyChecks == null) return;
            Title("Quest copies in this scene");
            if (copyChecks.Count == 0) GUILayout.Label("No Quest Kit copy found in the open scenes.", small);
            foreach (var r in copyChecks.Where(x => x.copy != null))
            {
                Ping(r.copy, r.copy.name + (r.pc != null ? "  (PC: " + r.pc.name + ")" : ""));
                if (r.pc == null) EditorGUILayout.HelpBox("Its PC avatar is not in the open scenes, so there is nothing to compare with.", MessageType.Info);
                else DrawItems(r.items, "copyOk:" + r.copy.GetInstanceID());
            }
        }

        void DrawWeights(Report.Stats s)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (s.weights == null || s.weights.Count == 0)
                {
                    GUILayout.Label("Measure the real download size (... menu) to see what takes up space.", small);
                    return;
                }
                float total = s.weights.Sum(w => w.MB);
                GUILayout.Label(total.ToString("0.0") + " MB unpacked:  " + string.Join("  ·  ", s.weights.GroupBy(w => w.kind).OrderByDescending(g => g.Sum(w => w.bytes))
                    .Select(g => g.Key + " " + g.Sum(w => w.MB).ToString("0.0")).ToArray()), EditorStyles.boldLabel);
                GUILayout.Label("The download is smaller, because the whole bundle is compressed together.", small);
                bool all = s.weights.Count > 12 && Fold("weightsAll", "Show all " + s.weights.Count);
                foreach (var w in s.weights.Take(all ? s.weights.Count : 12))
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label(w.MB.ToString("0.00") + " MB", EditorStyles.miniLabel, GUILayout.Width(60));
                        GUILayout.Label(w.kind, EditorStyles.miniLabel, GUILayout.Width(60));
                        var asset = string.IsNullOrEmpty(w.path) ? null : AssetDatabase.LoadMainAssetAtPath(w.path);
                        if (GUILayout.Button(new GUIContent(Weights.NameOf(w), w.path), EditorStyles.label) && asset != null) EditorGUIUtility.PingObject(asset);
                        GUILayout.FlexibleSpace();
                        var t = w.kind == "Texture" ? plan.Tex(asset as Texture) : null;
                        if (t != null && t.used && t.size > 128)
                        {
                            if (GUILayout.Button(new GUIContent("Halve to " + t.size / 2, "Takes effect on the next build"), EditorStyles.miniButton, GUILayout.Width(100))) { t.userSize = t.size / 2; Changed(); }
                        }
                        else if (w.kind == "Mesh" && GUILayout.Button("Mesh options", EditorStyles.miniButton, GUILayout.Width(100))) tab = 4;
                    }
            }
        }

        void DrawItems(List<BuildCheck.Item> items, string key, bool titled = false)
        {
            var bad = items.Where(c => !c.ok).ToList();
            var good = items.Where(c => c.ok).ToList();
            using (new EditorGUILayout.VerticalScope(titled ? Theme.panel : EditorStyles.helpBox))
            {
                GUILayout.Label(bad.Count == 0 ? "All " + good.Count + " checks passed." : bad.Count + " of " + items.Count + " checks need a look.", EditorStyles.boldLabel);
                foreach (var c in bad)
                    EditorGUILayout.HelpBox(c.name + "\nExpected: " + c.expected + "\nResult: " + c.result + (string.IsNullOrEmpty(c.hint) ? "" : "\n" + c.hint), MessageType.Warning);
                if (good.Count > 0 && Fold(key, "Passed (" + good.Count + ")"))
                    foreach (var c in good) GUILayout.Label("✓ " + c.name + ": " + c.result + (c.expected != c.result ? "  (expected " + c.expected + ")" : ""), small);
            }
        }

        void DrawReport()
        {
            var pair = Report.Load(QuestBuilder.FolderFor(plan.outputName));
            if (pair == null || pair.current == null) return;
            DrawChecks(pair.current);
            if (Fold("weights", "What takes up space")) DrawWeights(pair.current);
            if (!Fold("report", "Build numbers")) return;
            var rows = new List<string[]>();
            string builtLine = null;
            foreach (var l in Report.Lines(pair))
            {
                int colon = l.IndexOf(": ");
                if (colon < 0 || l.StartsWith("Built")) { builtLine = builtLine ?? l; continue; }
                string value = l.Substring(colon + 2), was = "";
                int w = value.IndexOf("  (was ");
                if (w >= 0) { was = "was " + value.Substring(w + 7).TrimEnd(')', ' '); value = value.Substring(0, w); }
                rows.Add(new[] { l.Substring(0, colon), value, was });
            }
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (builtLine != null) GUILayout.Label(builtLine, small);
                int half = (rows.Count + 1) / 2;
                using (new EditorGUILayout.HorizontalScope())
                    for (int col = 0; col < 2; col++)
                        using (new EditorGUILayout.VerticalScope())
                            for (int i = col * half; i < Mathf.Min(rows.Count, (col + 1) * half); i++)
                                using (new EditorGUILayout.HorizontalScope())
                                {
                                    GUILayout.Label(rows[i][0], small, GUILayout.Width(130));
                                    GUILayout.Label(rows[i][1], EditorStyles.boldLabel, GUILayout.Width(70));
                                    GUILayout.Label(rows[i][2], small);
                                }
                foreach (var n in pair.current.notes) EditorGUILayout.HelpBox(n, MessageType.Warning);
            }
        }

        void DrawEdits()
        {
            var folder = QuestBuilder.FolderFor(plan.outputName);
            var edits = Edits.Load(folder);
            var keep = EditorGUILayout.ToggleLeft(new GUIContent("Keep my edits on rebuild",
                "Change the Quest copy by hand (delete, toggle, move, swap materials, set shapes, remove components). Every rebuild re-applies those changes."), plan.keepEdits);
            if (keep != plan.keepEdits) { plan.keepEdits = keep; plan.Save(); }
            var built = Built();
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(edits.Count == 0 ? "No edits recorded. Edit " + plan.outputName + " in the scene, then press Record." : edits.Count + " edits are re-applied after every build.", small);
                using (new EditorGUI.DisabledScope(built == null || !Edits.HasSnapshot(folder)))
                    if (GUILayout.Button("Record", GUILayout.Width(70))) Edits.Record(built, folder);
                using (new EditorGUI.DisabledScope(edits.Count == 0))
                    if (GUILayout.Button("Forget all", GUILayout.Width(90))) Edits.SaveEdits(folder, new List<Edits.Edit>());
            }
            foreach (var e in edits)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(e.Describe(), small);
                    if (GUILayout.Button("x", GUILayout.Width(22))) { Edits.Forget(folder, e); GUIUtility.ExitGUI(); }
                }
        }

        void Analyze()
        {
            EditorUtility.DisplayProgressBar("Quest Kit", "Analyzing " + avatar.name, 0.3f);
            statsCache = null;
            try { plan = QuestPlan.Analyze(avatar); }
            finally { EditorUtility.ClearProgressBar(); }
        }

        void Changed()
        {
            plan.FitTextures();
            plan.Save();
            statsCache = null;
        }

        void DrawTargets()
        {
            Title("Target");
            using (new EditorGUILayout.VerticalScope(Theme.panel))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    var names = System.Enum.GetValues(typeof(Rank)).Cast<Rank>().Select(QuestLimits.RankName).ToArray();
                    var t = (Rank)EditorGUILayout.Popup("Target rank", (int)plan.target, names);
                    if (t != plan.target)
                    {
                        plan.target = t;
                        plan.textureBudgetMB = plan.DefaultTextureBudget();
                        plan.Recommend();
                        plan.Save();
                    }
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    float b = EditorGUILayout.Slider(new GUIContent("Texture budget", "Megabytes shared by all textures on Quest"), plan.textureBudgetMB, 1, 40);
                    if (GUILayout.Button("auto", GUILayout.Width(44))) b = plan.DefaultTextureBudget();
                    if (!Mathf.Approximately(b, plan.textureBudgetMB)) { plan.textureBudgetMB = b; Changed(); }
                }
                var n = EditorGUILayout.TextField("Output name", plan.outputName);
                if (n != plan.outputName) { plan.outputName = n; plan.Save(); }
            }
        }

        Dictionary<Stat, float> statsCache;
        double statsAt;

        void DrawStats()
        {
            if (statsCache == null || (Event.current.type == EventType.Layout && EditorApplication.timeSinceStartup - statsAt > 0.3)) { statsCache = plan.Project(); statsAt = EditorApplication.timeSinceStartup; }
            var s = statsCache;
            var shown = System.Enum.GetValues(typeof(Stat)).Cast<Stat>().Where(st => s[st] > 0 || st == Stat.Triangles).ToList();
            var worst = shown.Where(st => st != Stat.DownloadMB).Select(st => QuestLimits.RankOf(st, s[st])).Concat(new[] { Rank.Excellent }).Max();
            var over = shown.Where(st => s[st] > QuestLimits.Limit(st, plan.target)).ToList();
            bool measured = measuredMB > 0 && measuredFor == plan.outputName;
            Title("Quest version");
            using (new EditorGUILayout.VerticalScope(Theme.panel))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    Chip(QuestLimits.RankName(worst), RankColor(QuestLimits.RankName(worst)), 80);
                    GUILayout.Space(8);
                    GUILayout.Label(measured ? new GUIContent(measuredMB.ToString("0.00") + " MB", "Real Android download of the last build")
                        : new GUIContent("~" + s[Stat.DownloadMB].ToString("0.0") + " MB", "Estimated download. Build, then ... > Measure for the real size."), header, GUILayout.Width(80));
                    GUILayout.Label("of " + QuestLimits.Limit(Stat.DownloadMB, plan.target).ToString("0") + " MB download", EditorStyles.miniLabel);
                    GUILayout.FlexibleSpace();
                }
                EditorGUILayout.Space(4);
                if (over.Count == 0) GUILayout.Label("Nothing is over the " + QuestLimits.RankName(plan.target) + " limits.", small);
                foreach (var st in over) StatRow(st, s[st]);
                if (Fold("allStats", "All numbers"))
                    foreach (var st in shown.Where(x => !over.Contains(x))) StatRow(st, s[st]);
            }
        }

        void StatRow(Stat st, float v)
        {
            float limit = QuestLimits.Limit(st, plan.target);
            bool over = v > limit, mb = st == Stat.TextureMemoryMB || st == Stat.DownloadMB;
            string rank = st == Stat.DownloadMB ? (over ? "Too big" : "OK") : QuestLimits.RankName(QuestLimits.RankOf(st, v));
            string tip = over && QuestLimits.IsHardCap(st) ? "Over this, Quest removes ALL of them" : mb ? "Estimate" : "";
            using (new EditorGUILayout.HorizontalScope())
            {
                Chip(rank, RankColor(rank == "Too big" ? "verypoor" : rank == "OK" ? "excellent" : rank), 70);
                GUILayout.Space(6);
                GUILayout.Label(new GUIContent(QuestLimits.StatNames[(int)st], tip), GUILayout.Width(150));
                var c = GUI.color;
                if (over) GUI.color = new Color(1f, 0.45f, 0.4f);
                GUILayout.Label(new GUIContent((mb ? "~" + v.ToString("0.0") : v.ToString("0")) + (float.IsInfinity(limit) ? "" : " / " + limit.ToString("0")), tip), EditorStyles.boldLabel);
                GUI.color = c;
            }
        }

        void SetPreview(Texture2D tex, string of)
        {
            if (preview != null) DestroyImmediate(preview);
            preview = tex;
            previewOf = of;
        }

        void Update()
        {
            if (live != null && (live.Animating || live.Reducing)) Repaint();
        }

        void OnDisable()
        {
            if (live != null) live.Dispose();
            live = null;
            if (preview != null) DestroyImmediate(preview);
        }

        void DrawPreview()
        {
            var built = Built();
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                bool have = preview != null && previewOf == built.name;
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(have ? Preview.ShortSummary : "PC and Quest side by side, full body and face.", small);
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button(have ? "Re-render" : "Render", GUILayout.Width(90))) SetPreview(Preview.Render(plan.avatar, built), built.name);
                }
                if (!have) return;
                float w = EditorGUIUtility.currentViewWidth - 40 - (showLive && position.width >= 960 ? liveWidth : 0);
                float h = Mathf.Min(w * preview.height / preview.width, 300);
                var rect = GUILayoutUtility.GetRect(w, h);
                GUI.DrawTexture(rect, preview, ScaleMode.ScaleToFit);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("PC  |  Quest", small);
                    GUILayout.FlexibleSpace();
                    Chip("brighter on Quest", new Color(0.85f, 0.25f, 0.25f));
                    GUILayout.Space(4);
                    Chip("darker on Quest", new Color(0.25f, 0.45f, 0.9f));
                }
            }
        }

        bool Section(string id, string title, int count)
        {
            bool o;
            if (!open.TryGetValue(id, out o)) o = true;
            o = EditorGUILayout.BeginFoldoutHeaderGroup(o, title + " (" + count + ")");
            EditorGUILayout.EndFoldoutHeaderGroup();
            open[id] = o;
            return o && count > 0;
        }

        static void Ping(Object o, string label)
        {
            if (GUILayout.Button(label, EditorStyles.label, GUILayout.ExpandWidth(true))) EditorGUIUtility.PingObject(o);
        }

        void Recommended(bool isRecommended)
        {
            GUILayout.Label(isRecommended ? new GUIContent("") : new GUIContent("*", "Changed from the recommendation"), EditorStyles.boldLabel, GUILayout.Width(10));
        }

        void DrawShaderPicker(MatEntry e)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var list = QuestShaders();
                int i = System.Array.IndexOf(list, e.customShader);
                int ni = EditorGUILayout.Popup("Quest shader", i, list);
                var picked = (Shader)EditorGUILayout.ObjectField(string.IsNullOrEmpty(e.customShader) ? null : Shader.Find(e.customShader), typeof(Shader), false, GUILayout.Width(150));
                string name = ni != i && ni >= 0 ? list[ni] : picked != null ? picked.name : e.customShader;
                if (name != e.customShader) { e.customShader = name; Changed(); }
            }
            if (!string.IsNullOrEmpty(e.customShader) && !e.customShader.StartsWith("VRChat/Mobile/"))
                EditorGUILayout.HelpBox("Quest only allows VRChat/Mobile shaders. The SDK will block the upload with " + e.customShader + ".", MessageType.Error);
            else if (string.IsNullOrEmpty(e.customShader))
                EditorGUILayout.HelpBox("Pick a shader. Until then this material builds as Toon Standard.", MessageType.Info);
        }

        void Row(string key, Texture icon, Object ping, string name, string meta, string why, bool warn,
            System.Action control, bool isRecommended, System.Action details = null)
        {
            bool det;
            if (!open.TryGetValue(key, out det)) det = false;
            using (new EditorGUILayout.HorizontalScope(GUILayout.Height(22)))
            {
                bool canOpen = details != null || !string.IsNullOrEmpty(why);
                if (canOpen) { bool was = det; det = GUILayout.Toggle(det, "", EditorStyles.foldout, GUILayout.Width(14), GUILayout.Height(20)); if (det != was) { open[key] = det; if (det && live != null) live.FocusKey(key); } }
                else GUILayout.Space(16);
                if (icon != null || key.StartsWith("m:") || key.StartsWith("t:")) GUILayout.Label(new GUIContent(icon, why), GUILayout.Width(20), GUILayout.Height(20));
                if (GUILayout.Button(new GUIContent(name, why), EditorStyles.label, GUILayout.MinWidth(50), GUILayout.MaxWidth(320), GUILayout.Height(18)))
                {
                    if (ping != null) EditorGUIUtility.PingObject(ping);
                    if (live != null) live.FocusKey(key);
                }
                if (warn) GUILayout.Label(new GUIContent(EditorGUIUtility.IconContent("console.warnicon.sml").image, why), GUILayout.Width(18), GUILayout.Height(18));
                GUILayout.FlexibleSpace();
                if (!string.IsNullOrEmpty(meta)) GUILayout.Label(new GUIContent(meta, why), metaStyle, GUILayout.Height(20));
                control();
                Recommended(isRecommended);
            }
            if (det)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(18);
                    using (new EditorGUILayout.VerticalScope())
                    {
                        if (!string.IsNullOrEmpty(why)) GUILayout.Label(why, small);
                        if (details != null) details();
                    }
                }
            var line = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(line, new Color(Theme.Line.r, Theme.Line.g, Theme.Line.b, 0.45f));
        }

        void Rows<T>(string key, List<T> items, int first, System.Func<T, bool> changed, System.Action<T> draw)
        {
            foreach (var x in items.Take(first)) draw(x);
            if (items.Count <= first) return;
            int n = items.Skip(first).Count(changed);
            if (Fold(key, (first == 0 ? "" : "+ ") + (items.Count - first) + (first == 0 ? "" : " more") + (n > 0 ? "  ·  " + n + " changed" : "")))
                foreach (var x in items.Skip(first)) draw(x);
        }

        static string Leaf(string path) { return string.IsNullOrEmpty(path) ? "" : path.Substring(path.LastIndexOf('/') + 1); }

        bool Fold(string key, string title, bool def = false)
        {
            bool o;
            if (!open.TryGetValue(key, out o)) o = def;
            o = EditorGUILayout.Foldout(o, title, true);
            open[key] = o;
            return o;
        }

        void DrawMaterials()
        {
            System.Func<MatEntry, bool> changed = e => e.mode != e.recommended;
            var mesh = plan.materials.Where(e => e.tris > 0).OrderByDescending(e => e.tris).ToList();
            Rows("matmore", mesh, 8, changed, MaterialRow);
            foreach (var g in new[] { new { key = "matswap", title = "Worn by toggles", list = plan.materials.Where(e => e.swapOnly).ToList() },
                                      new { key = "matfx", title = "Particles and effects", list = plan.materials.Where(e => e.tris == 0 && !e.swapOnly).ToList() } })
                if (g.list.Count > 0 && Fold(g.key, g.title + " (" + g.list.Count + ")"))
                    foreach (var e in g.list) MaterialRow(e);
        }

        void MaterialRow(MatEntry e)
        {
            string why = e.mode == e.recommended ? e.reason : "Recommended: " + MatModeNames[(int)e.recommended] + ". " + e.reason;
            Row("m:" + e.src.GetInstanceID(), e.mainTex != null ? AssetPreview.GetAssetPreview(e.mainTex) : null, e.src, e.src.name,
                "", why, e.reason.Contains("Check it"),
                () =>
                {
                    var mode = (MatMode)EditorGUILayout.Popup((int)e.mode, MatModeNames, GUILayout.Width(172));
                    if (mode != e.mode) { e.mode = mode; e.userSet = mode != e.recommended; Changed(); }
                },
                e.mode == e.recommended,
                () => GUILayout.Label(e.src.shader.name + "  ·  " + e.tris + " tris  ·  used by " + string.Join(", ", e.users.Select(Leaf).ToArray()), small));
            if (e.mode == MatMode.Custom) DrawShaderPicker(e);
        }

        void DrawTextures()
        {
            var used = plan.textures.Where(t => t.used).OrderByDescending(t => t.MB(t.size)).ThenByDescending(t => t.weight).ToList();
            float total = used.Sum(t => t.MB(t.size));
            var bar = GUILayoutUtility.GetRect(1, 18, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                float k = Mathf.Clamp01(total / Mathf.Max(0.01f, plan.textureBudgetMB));
                EditorGUI.DrawRect(bar, Theme.Field);
                EditorGUI.DrawRect(new Rect(bar.x, bar.y, bar.width * k, bar.height), total > plan.textureBudgetMB * 1.02f ? new Color(0.5f, 0.2f, 0.2f) : Theme.Line);
                Theme.Frame(bar, Theme.Line);
            }
            GUI.Label(bar, new GUIContent("  " + total.ToString("0.0") + " of " + plan.textureBudgetMB.ToString("0.0") + " MB", "Sizes go where they show most: big areas and the face. Only the Android build changes."), EditorStyles.miniLabel);
            EditorGUILayout.Space(4);
            Rows("texmore", used, 10, t => t.userSize >= 0, TextureRow);
        }

        void TextureRow(TexEntry t)
        {
            Row("t:" + t.tex.GetInstanceID(), AssetPreview.GetAssetPreview(t.tex), t.tex, t.tex.name, t.MB(t.size).ToString("0.00") + " MB", null, false,
                () =>
                {
                    var options = new List<string> { "Auto (" + t.recommended + ")" };
                    var values = new List<int> { -1 };
                    foreach (var sz in Sizes) if (sz <= t.sourceSize) { options.Add(sz.ToString()); values.Add(sz); }
                    int cur = Mathf.Max(0, values.IndexOf(t.userSize));
                    int pick = EditorGUILayout.Popup(cur, options.ToArray(), GUILayout.Width(100));
                    if (pick != cur) { t.userSize = values[pick]; Changed(); }
                },
                t.userSize < 0,
                () => GUILayout.Label("PC " + t.sourceSize + "  ·  Quest " + t.size + (t.flat ? "  ·  single colour" : t.IsFace ? "  ·  face" : "") + "\nUsed by " + string.Join(", ", t.users.ToArray()), small));
        }

        void DrawPhysBones()
        {
            System.Func<PBEntry, bool> changed = e => e.keep != e.recommended || e.thin != e.recommendedThin;
            var all = plan.physBones.OrderByDescending(x => x.weight).ToList();
            var kept = all.Where(e => e.keep).ToList();
            var gone = all.Where(e => !e.keep).ToList();
            if (all.Count == 0) GUILayout.Label("No PhysBones on this avatar.", small);
            if (kept.Count > 0) Title("Kept (" + kept.Count + ")");
            foreach (var e in kept) PhysBoneRow(e);
            int n = gone.Count(changed);
            if (gone.Count > 0 && Fold("pbgone", "Removed (" + gone.Count + ")" + (n > 0 ? "  ·  " + n + " changed" : ""), kept.Count == 0))
                foreach (var e in gone) PhysBoneRow(e);
            if (plan.contacts.Count > 0 && Fold("contacts", "Contacts (" + plan.contacts.Count(c => c.keep) + " of " + plan.contacts.Count + " kept)"))
                foreach (var e in plan.contacts.OrderByDescending(x => x.priority))
                {
                    var ee = e;
                    Row("c:" + e.key, null, e.c, Leaf(e.path), e.receiver ? "receiver" : "sender", e.reason, false,
                        () => KeepPopup(ee.keep, k => { ee.keep = k; ee.userSet = k != ee.recommended; Changed(); }),
                        e.keep == e.recommended,
                        () => GUILayout.Label(ee.path + (string.IsNullOrEmpty(ee.parameter) ? "" : "\nParameter: " + ee.parameter), small));
                }
        }

        void PhysBoneRow(PBEntry ee)
        {
            Row("pb:" + ee.key, null, ee.pb, Leaf(ee.path), ee.Transforms + " bones", null, false,
                () =>
                {
                    int cur = !ee.keep ? 0 : ee.thin ? 2 : 1;
                    var opts = ee.CanThin ? new[] { "Remove", "Keep", "Thin (" + ee.thinTransforms + " bones)" } : new[] { "Remove", "Keep" };
                    int pick = EditorGUILayout.Popup(cur, opts, GUILayout.Width(130));
                    if (pick != cur)
                    {
                        ee.keep = pick > 0;
                        ee.thin = pick == 2;
                        ee.userSet = ee.keep != ee.recommended || ee.thin != ee.recommendedThin;
                        plan.AssignColliders(plan.physBones.Where(x => x.keep).ToList(),
                            (int)QuestLimits.Limit(Stat.PhysBoneColliders, plan.target), (int)QuestLimits.Limit(Stat.CollisionChecks, plan.target));
                        plan.FindUnusedBones();
                        Changed();
                        GUIUtility.ExitGUI();
                    }
                },
                ee.keep == ee.recommended && ee.thin == ee.recommendedThin,
                () => GUILayout.Label(ee.path + "\nMoves " + ee.weight.ToString("0") + " vertices  ·  "
                    + (ee.keep && ee.trimColliders ? ee.keptColliders.Count + " of " : "") + ee.colliders.Count + " colliders"
                    + (ee.members.Count > 1 ? "  ·  " + ee.members.Count + " chains merged into one" : "") + (ee.thin ? "  ·  every other chain follows its neighbours" : ""), small));
        }

        void KeepPopup(bool keep, System.Action<bool> set)
        {
            int pick = EditorGUILayout.Popup(keep ? 0 : 1, new[] { "Keep", "Remove" }, GUILayout.Width(90));
            if ((pick == 0) != keep) set(pick == 0);
        }

        void DrawCompression()
        {
            EditorGUILayout.Space(4);
            var c = (ModelImporterMeshCompression)EditorGUILayout.EnumPopup(new GUIContent("Mesh compression",
                "Smaller download without decimation. Medium keeps positions exact and UVs within a pixel. Meshes that meet another mesh at an open seam stay uncompressed."), plan.meshCompression);
            if (c != plan.meshCompression) { plan.meshCompression = c; plan.Save(); }
            bool h = EditorGUILayout.ToggleLeft(new GUIContent("High for meshes hidden by default", "Toggled-off outfits and props get High compression: about 0.1% shape error, a few pixels of UV error."), plan.highForHidden);
            if (h != plan.highForHidden) { plan.highForHidden = h; plan.Save(); }
            var cr = plan.colorRadials;
            bool ct = EditorGUILayout.ToggleLeft(new GUIContent("Replace PC colour toggles",
                "Toggles and radials that only change PC shader settings (decal alpha, hue shift) do nothing on Quest. They are removed with their menu controls; a hue radial becomes a colour radial."), plan.convertColorToggles);
            if (ct != plan.convertColorToggles) { plan.convertColorToggles = ct; plan.PlanColorRadials(); plan.Save(); }
            if (ct && cr != null && cr.dead.Count > 0)
                GUILayout.Label(cr.dead.Count + " PC-only colour layers" + (cr.radial != null ? "; \"" + cr.radial.name + "\" becomes a colour radial on " + cr.radialPaths.Count + " meshes" : ""), small);
            if (Fold("compressExclude", "    Keep uncompressed (" + plan.compressExclude.Count + ")"))
                foreach (var i in plan.renderers.Where(x => x.r is SkinnedMeshRenderer || x.r is MeshRenderer))
                {
                    bool ex = plan.compressExclude.Contains(i.path);
                    bool nx = EditorGUILayout.ToggleLeft("    " + i.path, ex, EditorStyles.miniLabel);
                    if (nx != ex) { if (nx) plan.compressExclude.Add(i.path); else plan.compressExclude.Remove(i.path); plan.Save(); }
                }
            if (plan.lastCompression.Count > 0)
            {
                GUILayout.Label(plan.lastCompression[0], small);
                if (plan.lastCompression.Count > 1 && Fold("compressReport", "    Per mesh"))
                    foreach (var l in plan.lastCompression.Skip(1)) GUILayout.Label(l, EditorStyles.miniLabel);
            }
        }

        void DrawMeshes()
        {
            DrawTrianglesInner();
            Title("Clean-up");
            var withUnused = plan.renderers.Where(i => i.unusedShapes != null && i.unusedShapes.Count > 0).ToList();
            int unusedCount = withUnused.Sum(i => i.unusedShapes.Count);
            float unusedMB = withUnused.Sum(i => i.unusedShapesMB);
            using (new EditorGUILayout.VerticalScope(Theme.panel))
            {
                bool rs = EditorGUILayout.ToggleLeft(new GUIContent("Remove unused shape keys  (" + unusedCount + ", ~" + unusedMB.ToString("0.0") + " MB)",
                    "Removes shape keys nothing animates. Ones turned up on the renderer are baked in, so the look doesn't change."), plan.removeShapes);
                if (rs != plan.removeShapes) { plan.removeShapes = rs; plan.Save(); }
                bool rb = EditorGUILayout.ToggleLeft(new GUIContent("Remove bones that move nothing  (" + plan.unusedBones.Count + ")", "Removes bones no mesh, PhysBone or script needs."), plan.removeBones);
                if (rb != plan.removeBones) { plan.removeBones = rb; plan.Save(); }
                DrawAtlasToggle();
                if (Fold("meshAdvanced", "More options"))
                {
                    bool strip = EditorGUILayout.ToggleLeft(new GUIContent("Remove blend shape normals", "Smaller download; faces shade the same."), plan.stripBlendShapeNormals);
                    if (strip != plan.stripBlendShapeNormals) { plan.stripBlendShapeNormals = strip; plan.Save(); }
                    if (plan.scan != null && plan.scan.toolStrings.Count > 0) GUILayout.Label("VRCFury is on this avatar: shape keys it names are kept.", small);
                    else if (plan.removeShapes && withUnused.Count > 0 && Fold("unusedShapes", "    Which shape keys"))
                        foreach (var i in withUnused)
                            GUILayout.Label(Leaf(i.path) + ": " + string.Join(", ", i.unusedShapes.Take(8).ToArray()) + (i.unusedShapes.Count > 8 ? " … +" + (i.unusedShapes.Count - 8) : ""), EditorStyles.miniLabel);
                    if (plan.removeBones && plan.unusedBones.Count > 0 && Fold("unusedBones", "    Which bones"))
                        GUILayout.Label(string.Join(", ", plan.unusedBones.Select(b => b.name).ToArray()), small);
                    DrawCompression();
                    DrawAtlasDetails();
                }
            }

            if (plan.merges.Count > 0)
            {
                Title("Merge meshes");
                foreach (var g in plan.merges)
                {
                    var gg = g;
                    Row("mg:" + g.key, null, g.baseRenderer, g.members.Count + " meshes → " + g.baseRenderer.name,
                        g.signature == "" ? "always visible" : "toggled together", null, g.excluded.Count > 0,
                        () =>
                        {
                            int pick = EditorGUILayout.Popup(gg.enabled ? 0 : 1, new[] { "Merge", "Keep apart" }, GUILayout.Width(100));
                            if ((pick == 0) != gg.enabled) { gg.enabled = pick == 0; gg.userSet = gg.enabled != gg.recommended; Changed(); }
                        },
                        g.enabled == g.recommended,
                        () =>
                        {
                            GUILayout.Label(string.Join(", ", gg.members.Select(m => m.name).ToArray()), small);
                            if (gg.signature != "") GUILayout.Label("Toggled by: " + gg.signature.Replace("|", ", ").Replace("+", " (on)").Replace("-", " (off)"), EditorStyles.miniLabel);
                            foreach (var x in gg.excluded) GUILayout.Label("Left out: " + x, EditorStyles.miniLabel);
                        });
                }
            }
        }

        void DrawTrianglesInner()
        {
            Title("Triangles");
            using (new EditorGUILayout.VerticalScope(Theme.panel))
            {
                bool r = EditorGUILayout.ToggleLeft("Reduce triangles  (" + plan.totalTris + " now)", plan.reduce);
                if (r != plan.reduce) { plan.reduce = r; plan.reduceUserSet = true; plan.ComputeRatios(); plan.Save(); }
                if (!plan.reduce)
                {
                    if (plan.target != Rank.VeryPoor) GUILayout.Label("Off: the avatar stays above the " + QuestLimits.RankName(plan.target) + " triangle limit.", small);
                    return;
                }
                int t = EditorGUILayout.IntSlider("Target", plan.triTarget, 1000, Mathf.Max(1000, plan.totalTris));
                if (t != plan.triTarget) { plan.triTarget = t; plan.ComputeRatios(); plan.Save(); }
                if (Fold("trisPer", "Per mesh"))
                    foreach (var info in plan.renderers.Where(i => i.tris > 0).OrderByDescending(i => i.tris))
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            Ping(info.r, Leaf(info.path));
                            GUILayout.Label(info.tris + " → ~" + Mathf.RoundToInt(info.tris * info.ratio) + (info.headShare > 0.5f ? "  (face, protected)" : ""), EditorStyles.miniLabel, GUILayout.Width(180));
                        }
            }
        }

        void DrawAtlasToggle()
        {
            bool a = EditorGUILayout.ToggleLeft(new GUIContent("Combine materials into shared textures", "Materials with the same Quest settings share one texture, so there are fewer material slots."), plan.atlas);
            if (a != plan.atlas) { plan.atlas = a; plan.atlasUserSet = true; Changed(); }
        }

        void DrawAtlasDetails()
        {
            if (!Fold("atlas", "    What can be combined")) return;
            var was = plan.atlas;
            plan.atlas = true;
            var groups = Atlas.Plan(plan);
            plan.atlas = was;
            if (groups.Count == 0) GUILayout.Label("Nothing: no two materials share Quest settings.", small);
            foreach (var g in groups)
                GUILayout.Label("• " + string.Join(" + ", g.materials.Select(m => m.src.name).ToArray()) + "  →  " + g.side
                    + (g.scale >= 0.99f ? "" : "  (" + Mathf.RoundToInt(g.scale * 100) + "% size)"), small);
            foreach (var e in plan.materials) { string why; if (!Atlas.Eligible(plan, e, out why)) GUILayout.Label(e.src.name + ": " + why, small); }
        }

        void DrawComponents()
        {
            int rm = plan.components.Count(c => c.remove);
            if (plan.components.Count == 0 || !Fold("components", "Parts Quest can't run (" + rm + " of " + plan.components.Count + " removed)")) return;
            foreach (var group in plan.components.GroupBy(c => c.type).OrderBy(g => g.Key))
                if (Fold("cp-" + group.Key, "    " + group.Key + " (" + group.Count() + ")"))
                    foreach (var e in group)
                    {
                        var ee = e;
                        Row("cp:" + e.key, null, e.c, Leaf(e.path), "", e.reason, false,
                            () => KeepPopup(!ee.remove, k => { ee.remove = !k; ee.userSet = ee.remove != ee.recommended; Changed(); }),
                            e.remove == e.recommended,
                            () => GUILayout.Label(ee.path, small));
                    }
        }

        void Apply()
        {
            var merges = plan.merges.Where(g => g.enabled).ToList();
            var lines = new List<string>();
            lines.Add("Builds \"" + plan.outputName + "\" as a separate copy. " + avatar.name + " stays untouched.");
            if (plan.avatar.scene.GetRootGameObjects().Any(g => g.name == plan.outputName && g != plan.avatar))
                lines.Add("\nThe existing \"" + plan.outputName + "\" in the scene will be replaced.");
            if (merges.Count > 0)
            {
                lines.Add("\nMeshes to merge:");
                foreach (var g in merges)
                    lines.Add("• " + string.Join(" + ", g.members.Select(m => m.name).ToArray()) + " → " + g.baseRenderer.name);
                lines.Add("Blend shapes and toggles keep working; anything else that points at the merged-away meshes won't.");
            }
            var dropped = plan.materials.Where(m => m.mode == MatMode.Drop).ToList();
            if (dropped.Count > 0) lines.Add("\nDropped: " + string.Join(", ", dropped.Select(m => m.src.name).ToArray()));
            lines.Add("\nQuest texture sizes are set as Android overrides on the original textures; the PC build doesn't change.");
            var changes = new List<string>();
            foreach (var t in plan.textures.Where(x => x.used))
            {
                var ti = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(t.tex)) as TextureImporter;
                if (ti == null) continue;
                var ps = ti.GetPlatformTextureSettings("Android");
                if (ps.overridden && ps.maxTextureSize != t.size) changes.Add(t.tex.name + ": " + ps.maxTextureSize + " → " + t.size);
            }
            if (changes.Count > 0)
            {
                lines.Add("These textures already have a Quest size, which other Quest avatars using them will also get:");
                foreach (var c in changes.Take(12)) lines.Add("• " + c);
                if (changes.Count > 12) lines.Add("• … and " + (changes.Count - 12) + " more");
            }

            if (!EditorUtility.DisplayDialog("Build Quest avatar", string.Join("\n", lines.ToArray()), "Build", "Cancel")) return;
            plan.Save();
            GameObject result;
            try { result = QuestBuilder.Build(plan); }
            finally { EditorUtility.ClearProgressBar(); }
            check = UploadCheck.Run(result);
            tab = Tabs.Length - 1;
            SetPreview(Preview.Render(plan.avatar, result), result.name);
            ShowNotification(new GUIContent("Built " + result.name + (check.HasBlockers ? " (see Upload check)" : plan.lastChecks.Any(c => !c.ok) ? " (see Expected vs result)" : "")));
        }
    }
}
