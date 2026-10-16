using System.Collections.Generic;
using UnityEngine;

namespace QuestKit
{
    // Renders the PC avatar and its Quest copy side by side: full body, then a face close-up.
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
                        // Only the avatar being shot and the lights stay visible.
                        foreach (var r in roots) r.SetActive(r == shots[i] || (wasActive[r] && r.GetComponentInChildren<Light>() != null && r.GetComponentInChildren<Animator>() == null));
                        Frame(cam, shots[i], view == 1);
                        cam.Render();
                        var prev = RenderTexture.active;
                        RenderTexture.active = rt;
                        result.ReadPixels(new Rect(0, 0, rt.width, rt.height), (view * 2 + i) * Cell, 0);
                        RenderTexture.active = prev;
                    }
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
