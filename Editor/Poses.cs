using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace QuestKit
{
    public class Pose
    {
        public string group, name;
        public AnimationClip clip;
        public string[] muscles;
        public float Length { get { return clip != null ? clip.length : 0; } }

        static readonly string[,] Proxies =
        {
            { "Stand", "proxy_stand_still" }, { "Walk", "proxy_walk_forward" }, { "Run", "proxy_run_forward" }, { "Crouch", "proxy_crouch_still" },
            { "Crawl", "proxy_low_crawl_still" }, { "Sit", "proxy_sit" }, { "T-pose", "proxy_tpose" }, { "Dance", "proxy_dance" }, { "AFK", "proxy_afk" },
        };
        static readonly string[] Skip = { "/smooth/", "/eyepuppet/", "/puppet/", "/root/", "/hip_drift/", "/prefab_animation/", "/fly/", "/viseme", "go_empty", "go_init", "_init", "hands_fist", "additive" };

        public static readonly Pose ArmsUp = new Pose { group = "Stretch", name = "Arms up", muscles = new[] { "Left Arm Down-Up", "Right Arm Down-Up", "Left Shoulder Down-Up", "Right Shoulder Down-Up", "Left Forearm Stretch", "Right Forearm Stretch" } };
        public static readonly Pose Wide = new Pose { group = "Stretch", name = "Legs wide", muscles = new[] { "Left Upper Leg In-Out", "Right Upper Leg In-Out", "Left Lower Leg Stretch", "Right Lower Leg Stretch" } };
        public static readonly Pose Twist = new Pose { group = "Stretch", name = "Twist", muscles = new[] { "Spine Twist Left-Right", "Chest Twist Left-Right", "Head Turn Left-Right", "Left Lower Leg Stretch", "Right Lower Leg Stretch" } };

        public static Pose Proxy(string name)
        {
            for (int i = 0; i < Proxies.GetLength(0); i++)
            {
                if (Proxies[i, 0] != name) continue;
                foreach (var g in AssetDatabase.FindAssets(Proxies[i, 1] + " t:AnimationClip"))
                {
                    var c = AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(g));
                    if (c != null && c.name == Proxies[i, 1]) return new Pose { group = "VRChat", name = name, clip = c };
                }
            }
            return null;
        }

        public static List<Pose> All(GameObject avatar)
        {
            var list = new List<Pose>();
            for (int i = 0; i < Proxies.GetLength(0); i++) { var p = Proxy(Proxies[i, 0]); if (p != null) list.Add(p); }
            list.Add(ArmsUp);
            list.Add(Wide);
            list.Add(Twist);

            var seen = new HashSet<AnimationClip>(list.Where(p => p.clip != null).Select(p => p.clip));
            var gogo = new List<Pose>();
            foreach (var g in AssetDatabase.FindAssets("go_ t:AnimationClip"))
            {
                var path = AssetDatabase.GUIDToAssetPath(g);
                var low = path.ToLowerInvariant();
                if (!low.Contains("gogo") && !low.Contains("goloco")) continue;
                var c = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                if (c == null || !c.name.StartsWith("go_") || !c.isHumanMotion || Skip.Any(low.Contains) || !seen.Add(c)) continue;
                gogo.Add(new Pose { group = "GoGo Loco/" + Kind(c.name), name = Nice(c.name.Substring(3)), clip = c });
            }
            list.AddRange(gogo.OrderBy(p => p.group).ThenBy(p => p.name));

            var own = new List<Pose>();
            var d = avatar.GetComponent<VRCAvatarDescriptor>();
            if (d != null && d.baseAnimationLayers != null)
                foreach (var l in d.baseAnimationLayers.Concat(d.specialAnimationLayers ?? new VRCAvatarDescriptor.CustomAnimLayer[0]))
                    if (!l.isDefault && l.animatorController != null)
                        foreach (var c in l.animatorController.animationClips)
                            if (c != null && c.isHumanMotion && !c.name.StartsWith("proxy_") && !Skip.Any((c.name.ToLowerInvariant() + "/").Contains) && seen.Add(c))
                                own.Add(new Pose { group = "This avatar/" + l.type, name = Nice(c.name), clip = c });
            list.AddRange(own.OrderBy(p => p.group).ThenBy(p => p.name));
            return list;
        }

        static string Kind(string n)
        {
            if (n.Contains("prone") || n.Contains("crawl")) return "Prone";
            if (n.Contains("laydown") || n.Contains("sleep")) return "Lie down";
            if (n.Contains("sit") || n.Contains("seat") || n.Contains("seiza") || n.Contains("kne") || n.Contains("cross") || n.Contains("squat") || n.Contains("chair")) return "Sit";
            if (n.Contains("jump")) return "Jump";
            return "Stand and actions";
        }

        static string Nice(string n) { return n.Replace('_', ' ').Replace('/', '-'); }
    }

    public class PoseRig : System.IDisposable
    {
        public readonly GameObject source, clone;
        public readonly Dictionary<Renderer, Renderer> map = new Dictionary<Renderer, Renderer>();
        readonly UnityEngine.SceneManagement.Scene scene;
        readonly Animator anim;
        readonly Vector3 pos, scale;
        readonly Quaternion rot;

        public bool Ok { get { return anim != null && anim.isHuman; } }

        public PoseRig(GameObject src, System.Action<GameObject> prepare = null)
        {
            source = src;
            scene = EditorSceneManager.NewPreviewScene();
            var holder = new GameObject("Quest Kit pose");
            EditorSceneManager.MoveGameObjectToScene(holder, scene);
            holder.SetActive(false);
            clone = Object.Instantiate(src, holder.transform);
            clone.transform.SetPositionAndRotation(src.transform.position, src.transform.rotation);
            clone.transform.localScale = src.transform.lossyScale;
            var a = src.GetComponentsInChildren<Renderer>(true);
            var b = clone.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < a.Length && i < b.Length; i++) map[a[i]] = b[i];
            foreach (var m in clone.GetComponentsInChildren<MonoBehaviour>(true)) if (m != null) m.enabled = false;
            if (prepare != null) prepare(clone);
            holder.SetActive(true);
            anim = clone.GetComponent<Animator>();
            pos = clone.transform.position;
            rot = clone.transform.rotation;
            scale = clone.transform.localScale;
        }

        public void Set(Pose p, float time)
        {
            if (!Ok) return;
            if (p.clip != null) p.clip.SampleAnimation(clone, time);
            else
            {
                using (var h = new HumanPoseHandler(anim.avatar, clone.transform))
                {
                    var hp = new HumanPose();
                    h.GetHumanPose(ref hp);
                    for (int i = 0; i < hp.muscles.Length; i++) hp.muscles[i] = 0;
                    foreach (var n in p.muscles)
                    {
                        int i = System.Array.IndexOf(HumanTrait.MuscleName, n);
                        if (i >= 0) hp.muscles[i] = 1;
                    }
                    hp.bodyPosition = new Vector3(0, 1, 0);
                    hp.bodyRotation = Quaternion.identity;
                    h.SetHumanPose(ref hp);
                }
            }
            clone.transform.SetPositionAndRotation(pos, rot);
            clone.transform.localScale = scale;
        }

        public Transform Bone(HumanBodyBones b) { return Ok ? anim.GetBoneTransform(b) : null; }

        public void Dispose() { EditorSceneManager.ClosePreviewScene(scene); }

        public List<Vector3> Points()
        {
            var list = new List<Vector3>();
            var toRoot = Matrix4x4.TRS(pos, rot, Vector3.one).inverse;
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            foreach (var r in clone.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled) continue;
                var smr = r as SkinnedMeshRenderer;
                if (smr != null && smr.sharedMesh != null)
                {
                    mesh.Clear();
                    Skinning.Bake(smr, mesh);
                    var m = toRoot * Matrix4x4.TRS(r.transform.position, r.transform.rotation, Vector3.one);
                    list.AddRange(mesh.vertices.Select(v => m.MultiplyPoint3x4(v)));
                }
                var mf = r is MeshRenderer ? r.GetComponent<MeshFilter>() : null;
                if (mf != null && mf.sharedMesh != null && mf.sharedMesh.isReadable)
                {
                    var m = toRoot * r.transform.localToWorldMatrix;
                    list.AddRange(mf.sharedMesh.vertices.Select(v => m.MultiplyPoint3x4(v)));
                }
            }
            Object.DestroyImmediate(mesh);
            return list;
        }

        public static float Stray(PoseRig pc, PoseRig copy, Pose p, float cell)
        {
            pc.Set(p, p.Length * 0.5f);
            copy.Set(p, p.Length * 0.5f);
            var grid = new HashSet<Vector3Int>();
            foreach (var v in pc.Points())
            {
                var c = Vector3Int.FloorToInt(v / cell);
                grid.Add(c);
            }
            var q = copy.Points();
            int step = Mathf.Max(1, q.Count / 20000), n = 0, off = 0;
            for (int i = 0; i < q.Count; i += step)
            {
                n++;
                var c = Vector3Int.FloorToInt(q[i] / cell);
                bool hit = false;
                for (int x = -1; x <= 1 && !hit; x++) for (int y = -1; y <= 1 && !hit; y++) for (int z = -1; z <= 1 && !hit; z++)
                    hit = grid.Contains(new Vector3Int(c.x + x, c.y + y, c.z + z));
                if (!hit) off++;
            }
            return n > 0 ? off / (float)n : 0;
        }
    }
}
