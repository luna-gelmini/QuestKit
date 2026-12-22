using System.Collections.Generic;
using UnityEngine;

namespace QuestKit
{
    public static class Preview
    {
        const int Cell = 320;

        public static Texture2D Render(GameObject pc, GameObject quest)
        {
            var roots = new List<GameObject>(pc.scene.GetRootGameObjects());
            var wasActive = new Dictionary<GameObject, bool>();
            foreach (var r in roots) wasActive[r] = r.activeSelf;

            var camGo = new GameObject("QuestKit Preview Camera") { hideFlags = HideFlags.HideAndDontSave };
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.22f, 0.23f, 0.26f);
            cam.nearClipPlane = 0.01f;
            var rt = RenderTexture.GetTemporary(Cell, Cell * 3 / 2, 24);
            cam.targetTexture = rt;
            var result = new Texture2D(Cell * 4, Cell * 3 / 2, TextureFormat.RGB24, false);

            try
            {
                var shots = new[] { pc, quest };
                for (int view = 0; view < 2; view++)
                    for (int i = 0; i < 2; i++)
                    {
                        foreach (var r in roots) r.SetActive(r == shots[i] || (wasActive[r] && r.GetComponentInChildren<Light>() != null && r.GetComponentInChildren<Animator>() == null));
                        Frame(cam, shots[i], view == 1);
                        cam.Render();
                        var prev = RenderTexture.active;
                        RenderTexture.active = rt;
                        result.ReadPixels(new Rect(0, 0, rt.width, rt.height), (view * 2 + i) * Cell, 0);
                        RenderTexture.active = prev;
                    }
                LastSummary = Compare(result, cam.backgroundColor, rt.width, rt.height);
                result.Apply();
            }
            finally
            {
                foreach (var r in roots) if (r != null) r.SetActive(wasActive[r]);
                cam.targetTexture = null;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(camGo);
            }
            return result;
        }

        public static string LastSummary;

        public static int bodyOff, bodyAreas, faceOff, faceAreas;

        public static string ShortSummary
        {
            get
            {
                if (string.IsNullOrEmpty(LastSummary)) return "PC and Quest look alike.";
                int nl = LastSummary.IndexOf('\n');
                return (nl < 0 ? LastSummary : LastSummary.Substring(0, nl)).Trim();
            }
        }

        static float Lum(Color c) { return 0.299f * c.r + 0.587f * c.g + 0.114f * c.b; }

        static bool IsBackground(Color c, Color bg)
        {
            return Mathf.Abs(c.r - bg.r) + Mathf.Abs(c.g - bg.g) + Mathf.Abs(c.b - bg.b) < 0.03f;
        }

        static string Compare(Texture2D img, Color bg, int w, int h)
        {
            const int Grid = 32;
            var notes = new List<string>();
            string[] views = { "body", "face" };
            for (int view = 0; view < 2; view++)
            {
                int pcX = view * 2 * Cell, qX = (view * 2 + 1) * Cell;
                var pcPx = img.GetPixels(pcX, 0, w, h);
                var qPx = img.GetPixels(qX, 0, w, h);
                double pcSum = 0, qSum = 0;
                int pcN = 0, qN = 0, hot = 0, cells = 0, off = 0;
                for (int gy = 0; gy + Grid <= h; gy += Grid)
                    for (int gx = 0; gx + Grid <= w; gx += Grid)
                    {
                        double a = 0, b = 0;
                        Color ca = Color.clear, cb = Color.clear;
                        int na = 0, nb = 0;
                        for (int y = gy; y < gy + Grid; y++)
                            for (int x = gx; x < gx + Grid; x++)
                            {
                                var cp = pcPx[y * w + x];
                                var cq = qPx[y * w + x];
                                if (!IsBackground(cp, bg)) { a += Lum(cp); ca += cp; na++; }
                                if (!IsBackground(cq, bg)) { b += Lum(cq); cb += cq; nb++; }
                            }
                        pcSum += a; qSum += b; pcN += na; qN += nb;
                        int need = Grid * Grid / 3;
                        if (na < need || nb < need) continue;
                        cells++;
                        var cd = ca / na - cb / nb;
                        if (Mathf.Max(Mathf.Abs(cd.r), Mathf.Abs(cd.g), Mathf.Abs(cd.b)) > 0.2f) off++;
                        float d = (float)(b / nb - a / na);
                        if (Mathf.Abs(d) < 0.12f) continue;
                        hot++;
                        var col = d > 0 ? new Color(1f, 0.2f, 0.2f) : new Color(0.25f, 0.5f, 1f);
                        for (int i = 0; i < Grid; i++)
                        {
                            img.SetPixel(qX + gx + i, gy, col);
                            img.SetPixel(qX + gx + i, gy + Grid - 1, col);
                            img.SetPixel(qX + gx, gy + i, col);
                            img.SetPixel(qX + gx + Grid - 1, gy + i, col);
                        }
                    }
                if (view == 0) { bodyOff = off; bodyAreas = cells; } else { faceOff = off; faceAreas = cells; }
                if (pcN == 0 || qN == 0) continue;
                float pcL = (float)(pcSum / pcN), qL = (float)(qSum / qN);
                float pct = (qL - pcL) / Mathf.Max(0.01f, pcL) * 100f;
                if (Mathf.Abs(pct) >= 8f) notes.Add("Quest " + views[view] + " is " + Mathf.Abs(pct).ToString("0") + "% " + (pct > 0 ? "brighter" : "darker"));
                if (hot > 0) notes.Add(hot + " of " + cells + " " + views[view] + " areas differ a lot (red = brighter, blue = darker on Quest)");
            }
            return notes.Count == 0 ? "PC and Quest look alike in brightness." : string.Join(". ", notes.ToArray()) + ".";
        }

        static void Frame(Camera cam, GameObject avatar, bool face)
        {
            var bounds = new Bounds(avatar.transform.position, Vector3.zero);
            foreach (var r in avatar.GetComponentsInChildren<Renderer>()) bounds.Encapsulate(r.bounds);
            var forward = avatar.transform.forward;
            var animator = avatar.GetComponent<Animator>();
            var head = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;

            if (face && head != null)
            {
                cam.fieldOfView = 14;
                var target = head.position + avatar.transform.up * 0.04f;
                cam.transform.position = target + forward * 1.0f;
                cam.transform.LookAt(target);
            }
            else
            {
                float height = Mathf.Max(0.5f, bounds.size.y);
                cam.fieldOfView = 26;
                var target = new Vector3(avatar.transform.position.x, bounds.center.y, avatar.transform.position.z);
                float distance = height * 0.6f / Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
                cam.transform.position = target + forward * distance + avatar.transform.up * height * 0.05f;
                cam.transform.LookAt(target);
            }
        }
    }
}
