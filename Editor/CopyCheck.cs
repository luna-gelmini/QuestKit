using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;

namespace QuestKit
{
    public static class CopyCheck
    {
        public class Result
        {
            public GameObject copy, pc;
            public List<BuildCheck.Item> items = new List<BuildCheck.Item>();
        }

        public static List<Result> Run()
        {
            var roots = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(s => s.isLoaded)
                .SelectMany(s => s.GetRootGameObjects()).Where(g => g.GetComponent<VRCAvatarDescriptor>() != null).ToList();
            var copies = roots.Where(g => AssetDatabase.IsValidFolder(QuestBuilder.FolderFor(g.name))).ToList();
            var pcs = roots.Except(copies).ToList();
            var plans = new Dictionary<GameObject, QuestPlan>();
            var results = new List<Result>();
            try
            {
                foreach (var copy in copies)
                {
                    EditorUtility.DisplayProgressBar("Quest Kit", "Checking " + copy.name, results.Count / (float)copies.Count);
                    var r = new Result { copy = copy, pc = PcFor(copy, pcs) };
                    results.Add(r);
                    if (r.pc == null) continue;
                    QuestPlan plan;
                    if (!plans.TryGetValue(r.pc, out plan)) plans[r.pc] = plan = QuestPlan.Analyze(r.pc);
                    r.items = BuildCheck.Behaviour(plan, copy);
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            return results;
        }

        static GameObject PcFor(GameObject copy, List<GameObject> pcs)
        {
            var named = pcs.FirstOrDefault(p =>
            {
                var d = p.GetComponent<QuestPlanData>();
                return (d != null && !string.IsNullOrEmpty(d.outputName) ? d.outputName : p.name + "_Quest") == copy.name;
            });
            return named != null ? named : pcs.Where(p => copy.name.StartsWith(p.name)).OrderByDescending(p => p.name.Length).FirstOrDefault();
        }
    }
}
