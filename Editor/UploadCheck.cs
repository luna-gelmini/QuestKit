using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase.Validation.Performance;
using VRC.SDKBase.Validation.Performance.Stats;

namespace QuestKit
{
    // Runs the VRChat SDK's own Quest performance rating and upload validation on a built copy,
    // plus a few problems the SDK only reports when you press Build & Publish.
    public class UploadCheck
    {
        public enum Level { Info, Warning, Blocker }

        public struct Item
        {
            public Level level;
            public string text;
        }

        public string avatarName;
        public PerformanceRating overall;
        public List<KeyValuePair<string, PerformanceRating>> categories = new List<KeyValuePair<string, PerformanceRating>>();
        public List<Item> items = new List<Item>();

        public bool HasBlockers { get { return items.Any(i => i.level == Level.Blocker); } }

        // Over Poor on these, Quest drops every one of them, whatever the overall rank.
        static readonly HashSet<AvatarPerformanceCategory> HardCaps = new HashSet<AvatarPerformanceCategory>
        {
            AvatarPerformanceCategory.PhysBoneComponentCount, AvatarPerformanceCategory.PhysBoneTransformCount,
            AvatarPerformanceCategory.PhysBoneColliderCount, AvatarPerformanceCategory.PhysBoneCollisionCheckCount,
            AvatarPerformanceCategory.ContactCount,
        };

        public static UploadCheck Run(GameObject avatar)
        {
            var c = new UploadCheck { avatarName = avatar.name };

            AvatarPerformanceStats.Initialize();
            var stats = new AvatarPerformanceStats(true);
            AvatarPerformance.CalculatePerformanceStats(avatar.name, avatar, stats, true);
            stats.CalculateAllPerformanceRatings(true);
            c.overall = stats.GetPerformanceRatingForCategory(AvatarPerformanceCategory.Overall);
            foreach (AvatarPerformanceCategory cat in System.Enum.GetValues(typeof(AvatarPerformanceCategory)))
            {
                if (cat == AvatarPerformanceCategory.None || cat == AvatarPerformanceCategory.Overall || cat == AvatarPerformanceCategory.AvatarPerformanceCategoryCount) continue;
                PerformanceRating r;
                try { r = stats.GetPerformanceRatingForCategory(cat); }
                catch (System.IndexOutOfRangeException) { continue; }
                if (r == PerformanceRating.None || r == PerformanceRating.Excellent) continue;
                var name = AvatarPerformanceStats.GetPerformanceCategoryDisplayName(cat);
                c.categories.Add(new KeyValuePair<string, PerformanceRating>(name, r));
                if (HardCaps.Contains(cat) && r == PerformanceRating.VeryPoor)
                    c.items.Add(new Item { level = Level.Warning, text = name + " is over the Poor limit, so Quest removes all of them." });
            }

            foreach (var comp in VRC.SDK3.Validation.AvatarValidation.FindIllegalComponents(avatar))
                c.items.Add(new Item { level = Level.Blocker, text = comp.GetType().Name + " on " + comp.name + " isn't allowed on Quest avatars." });
            foreach (var shader in VRC.SDK3.Validation.AvatarValidation.FindIllegalShaders(avatar))
                c.items.Add(new Item { level = Level.Blocker, text = "Shader not allowed on Quest: " + shader });

            if (avatar.GetComponent<VRCAvatarDescriptor>() == null)
                c.items.Add(new Item { level = Level.Blocker, text = "No VRC Avatar Descriptor on the root." });

            int missing = 0;
            foreach (var t in avatar.GetComponentsInChildren<Transform>(true))
                missing += GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);
            if (missing > 0)
                c.items.Add(new Item { level = Level.Blocker, text = missing + " missing script" + (missing == 1 ? "" : "s") + " (components whose script was deleted)." });

            foreach (var r in avatar.GetComponentsInChildren<Renderer>(true))
                if (r.sharedMaterials.Any(m => m == null))
                    c.items.Add(new Item { level = Level.Warning, text = r.name + " has an empty material slot; it renders pink or not at all." });

            if (c.items.Count == 0)
                c.items.Add(new Item { level = Level.Info, text = "Nothing blocks the upload." });
            return c;
        }

        public static string RatingName(PerformanceRating r)
        {
            return AvatarPerformanceStats.GetPerformanceRatingDisplayName(r);
        }
    }
}
