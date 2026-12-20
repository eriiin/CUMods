using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using CUCoreLib.Data;
using CUCoreLib.Registries;
using YuCU.Shared;

namespace YuCU.BagWeight
{
    [BepInPlugin(Guid, "CU Bag Weight", "1.0.0")]
    [BepInDependency("net.cucorelib", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("Sholopie.UpgradableStoragePacks", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.gouxi.tailstrinkets", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("org.bepinex.plugins.qol_unknown", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInProcess("CasualtiesUnknown.exe")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "yu.cu.bagweight";
        internal static ManualLogSource Log;

        internal static ConfigEntry<float> BagMult;
        internal static ConfigEntry<float> MaterialPouchMult;
        internal static ConfigEntry<float> MaterialPouchCapMult;
        internal static ConfigEntry<float> TraumaRigMult;
        internal static ConfigEntry<float> BandolierMult;
        internal static ConfigEntry<float> MedkitMult;
        internal static ConfigEntry<string> ExcludeWords;
        internal static ConfigEntry<float> TailWeightMult;
        internal static ConfigEntry<float> GravBagWeightMult;
        internal static ConfigEntry<bool> ShowUspRecipes;
        internal static ConfigEntry<bool> Diagnostics;

        internal static readonly HashSet<string> TailIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "taillantern","ropeglowfruit","stringandballoon","tailbell","tailbeltgravbag","tailbelt","tailpouch",
            "tailwaterbottle","tailscarf","tailleash","tailbeltbloodcrystalshard","tailbeltdigestioncrystalshard",
            "tailbeltemissivecrystalshard","tailbeltoxygencrystalshard","tailbeltreliefcrystalshard",
            "tailbeltsoothingcrystalshard","tailbeltturbulentcrystalshard","taillightbulb","tailmaterialpouch",
            "tailbeltroselight","tailtourniquetmedkit","tailfoodbox","tailscanner","tailhairchip","tailcharger"
        };

        internal static readonly string[] UspIds =
        {
            "upgradeMaterialpouch","improvedbackpack","improvedbackpackplus","reinforcedtraumarig","reinforcedlegpouch","expandedbelt"
        };
        private void Awake()
        {
            Log = Logger;
            BagMult = Config.Bind("Encumbrance", "BagEncumbranceMult", 1f,
                "Fraction of stored weight still felt for bags/pouches/belts. 1 = vanilla, 0.1 = 90% reduction. Only ever lowers, never raises. / 包内物品仍计入的重量比例，1 为原版，0.1 即减免 90%");
            MaterialPouchMult = Config.Bind("Encumbrance", "MaterialPouchEncumbranceMultiplier", 1f,
                "Same, for material pouches (vanilla, upgraded, tail). 1 = vanilla, 0.02 = 98% reduction. / 材料袋类，1 为原版，0.02 即减免 98%");
            TraumaRigMult = Config.Bind("Encumbrance", "TraumaRigEncumbranceMult", 1f,
                "Same, for the trauma rig and its upgraded version. 1 = vanilla, 0.05 = 95% reduction. / 战术胸挂及升级版，1 为原版，0.05 即减免 95%");
            BandolierMult = Config.Bind("Encumbrance", "BandolierEncumbranceMult", 1f,
                "Same, for the bandolier's contents. 1 = vanilla, 0.01 = 99% reduction. / 子弹带类，1 为原版，0.01 即减免 99%");
            MedkitMult = Config.Bind("Encumbrance", "MedkitEncumbranceMult", 1f,
                "Same, for medkits (vanilla, tail, advanced tail). 1 = vanilla, 0.02 = 98% reduction. / 医疗箱类（原版、尾巴、高级尾巴），1 为原版，0.02 即减免 98%");
            MaterialPouchCapMult = Config.Bind("Encumbrance", "MaterialPouchCapacityMult", 1.8f,
                "Capacity multiplier for every material pouch (vanilla, upgraded, tail, advanced tail). / 所有材料袋的容量倍率");
            ExcludeWords = Config.Bind("Encumbrance", "ExcludeKeywords", "medkit,foodbox,box,crate,case,chest,locker,cabinet",
                "Containers whose ID contains any of these words are not treated as bags (comma separated). / ID 含这些词的容器不算包");
            TailWeightMult = Config.Bind("Weight", "TailTrinketWeightMult", 0.5f,
                "Multiplier for the item weight of every Tails Trinkets item. / 尾巴饰品自重倍率");
            GravBagWeightMult = Config.Bind("Weight", "GravBagWeightMult", 0.5f,
                "Multiplier for the item weight of every gravity bag (vanilla gravbag and tail gravbag). / 重力袋自重倍率");
            ShowUspRecipes = Config.Bind("Recipes", "ShowUpgradableStorageRecipesAlways", true,
                "Always list Upgradable Storage Packs recipes in the crafting menu even when INT is too low to normally see them (crafting below the INT requirement keeps the vanilla failure risk). / 升级背包配方无视智力始终显示");
            Diagnostics = Config.Bind("Debug", "LogDiagnostics", true,
                "Write a report about Upgradable Storage Packs items/recipes to LogOutput.log at each run start. / 每局开始时把升级背包物品和配方状态写进日志");

            UspCapacity.Bind(Config);
            try { UspCapacity.Apply(); } catch (Exception e) { Log.LogError("USP capacity override failed: " + e); }
            var h = new Harmony(Guid);
            h.PatchAll(typeof(Plugin).Assembly);
            LateHooks.Add(gameObject, () => QoLSortWeights.Apply(h));
            Log.LogInfo("CU Bag Weight loaded.");
        }

        // ---------- helpers ----------
        internal static bool IsExcluded(string id)
        {
            string s = ExcludeWords.Value ?? "";
            foreach (string raw in s.Split(','))
            {
                string w = raw.Trim();
                if (w.Length > 0 && id.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        internal static bool IsGravBag(string id)
        {
            return id != null && id.IndexOf("gravbag", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Returns target mult for a container item, or -1 if not a bag.
        internal static float TargetMult(Item item)
        {
            if (item == null || string.IsNullOrEmpty(item.id)) return -1f;
            if (item.id.IndexOf("medkit", StringComparison.OrdinalIgnoreCase) >= 0) return Mathf.Clamp01(MedkitMult.Value);
            if (IsExcluded(item.id)) return -1f;
            if (IsGravBag(item.id)) return -1f; // gravity bags: battery only
            if (item.id.IndexOf("materialpouch", StringComparison.OrdinalIgnoreCase) >= 0) return Mathf.Clamp01(MaterialPouchMult.Value);
            if (item.id.IndexOf("traumarig", StringComparison.OrdinalIgnoreCase) >= 0) return Mathf.Clamp01(TraumaRigMult.Value);
            if (item.id.IndexOf("bandolier", StringComparison.OrdinalIgnoreCase) >= 0 || item.id.IndexOf("ammo", StringComparison.OrdinalIgnoreCase) >= 0) return Mathf.Clamp01(BandolierMult.Value);
            return Mathf.Clamp01(BagMult.Value);
        }
    }

    // ---------- Encumbrance ----------
    [HarmonyPatch(typeof(Container), "GetEncumberance")]
    internal static class EncumbrancePatch
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Container __instance, ref float __result)
        {
            try
            {
                Item item = __instance.GetComponent<Item>();
                float t = Plugin.TargetMult(item);
                if (t < 0f) return;
                float capped = __instance.GetHoldingWeight() * t;
                if (capped < __result) __result = capped;
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Item), "Start")]
    internal static class ItemStartPatch
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Item __instance)
        {
            try
            {
                Container c = __instance.GetComponent<Container>();
                if (c == null) return;
                float t = Plugin.TargetMult(__instance);
                if (t >= 0f && c.encumberanceMult > t) c.encumberanceMult = t; // so the tooltip shows the new %
            }
            catch { }
        }
    }

    // ---------- Item weights ----------
    internal static class WeightTweaks
    {
        private static readonly Dictionary<ItemInfo, float> Original = new Dictionary<ItemInfo, float>();

        internal static void Apply()
        {
            if (Item.GlobalItems == null) return;
            int n = 0;
            foreach (KeyValuePair<string, ItemInfo> kv in Item.GlobalItems)
            {
                if (kv.Value == null) continue;
                if (kv.Key == "reinforcedgravbag" || kv.Key == "jetpack") continue;   // own weight settings in CU Reinforced Gear / CU Jetpack Tweaks
                float mult = 1f;
                if (Plugin.TailIds.Contains(kv.Key) || kv.Key.StartsWith("advtail", StringComparison.OrdinalIgnoreCase)) mult = Plugin.TailWeightMult.Value;
                if (kv.Key.IndexOf("gravbag", StringComparison.OrdinalIgnoreCase) >= 0) mult = Mathf.Min(mult, Plugin.GravBagWeightMult.Value);
                if (mult == 1f) continue;
                float orig;
                if (!Original.TryGetValue(kv.Value, out orig)) { orig = kv.Value.weight; Original[kv.Value] = orig; }
                kv.Value.weight = orig * mult;
                n++;
            }
            Plugin.Log.LogInfo("Weight tweaks applied to " + n + " items.");
        }
    }

    [HarmonyPatch(typeof(Item), "SetupItems")]
    internal static class SetupItemsPatch
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try { WeightTweaks.Apply(); } catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    // ---------- Recipes + diagnostics ----------
    [HarmonyPatch(typeof(Recipes), "SetUpRecipes")]
    internal static class SetUpRecipesPatch
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try
            {
                WeightTweaks.Apply(); // catch items injected late
                if (Recipes.recipes == null) return;
                var usp = new HashSet<string>(Plugin.UspIds, StringComparer.OrdinalIgnoreCase);
                if (Plugin.ShowUspRecipes.Value)
                    foreach (Recipe r in Recipes.recipes)
                        if (r != null && r.result != null && r.result.id != null && usp.Contains(r.result.id)) r.specialKnown = true;
                if (Plugin.Diagnostics.Value) Report();
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        internal static void Report()
        {
            foreach (string id in Plugin.UspIds)
            {
                bool item = Item.GlobalItems != null && Item.GlobalItems.ContainsKey(id);
                string rec = "missing";
                for (int i = 0; i < Recipes.recipes.Count; i++)
                {
                    Recipe r = Recipes.recipes[i];
                    if (r != null && r.result != null && string.Equals(r.result.id, id, StringComparison.OrdinalIgnoreCase))
                    { rec = "index " + i + ", INT " + r.INT + ", alwaysShown " + r.specialKnown; break; }
                }
                Plugin.Log.LogInfo("[USP check] " + id + ": item " + (item ? "OK" : "MISSING") + ", recipe " + rec);
            }
        }
    }

    // ---------- Upgradable Storage Packs capacity override ----------
    // USP's own values are also stored by CUCoreLib's in-game mod options (settings.json), which
    // overwrite the .cfg on every launch and clamp to the slider range, so we enforce our own values here.
    internal static class UspCapacity
    {
        internal static ConfigEntry<bool> Enabled;
        internal static readonly Dictionary<string, ConfigEntry<float>> Cap = new Dictionary<string, ConfigEntry<float>>();
        private static readonly string[,] Defaults =
        {
            {"upgradeMaterialpouch","30"},{"improvedbackpack","40"},{"improvedbackpackplus","48"},
            {"reinforcedtraumarig","33.6"},{"reinforcedlegpouch","35"},{"expandedbelt","26"}
        };

        internal static void Bind(ConfigFile cfg)
        {
            Enabled = cfg.Bind("UpgradedCapacity", "Enabled", true,
                "Force the capacities below onto Upgradable Storage Packs items (overrides that mod's own settings). / 强制使用下面的升级包容量（覆盖升级背包模组自己的设置）");
            for (int i = 0; i < Defaults.GetLength(0); i++)
                Cap[Defaults[i, 0]] = cfg.Bind("UpgradedCapacity", Defaults[i, 0],
                    float.Parse(Defaults[i, 1], System.Globalization.CultureInfo.InvariantCulture), "Capacity / 容量");
        }

        internal static void Apply()
        {
            if (!Enabled.Value) return;
            FieldInfo f = AccessTools.Field(typeof(ItemRegistry), "RegisteredItems");
            var dict = f == null ? null : f.GetValue(null) as Dictionary<string, CustomItemInfo>;
            if (dict == null) { Plugin.Log.LogWarning("CUCoreLib RegisteredItems not found; capacity override skipped."); return; }
            foreach (var kv in Cap)
            {
                CustomItemInfo info;
                if (dict.TryGetValue(kv.Key, out info) && info != null && info.Container != null)
                {
                    info.Container.Capacity = kv.Value.Value;
                    Plugin.Log.LogInfo("[USP capacity] " + kv.Key + " = " + kv.Value.Value);
                }
            }
        }
    }

    // Base capacity per material-pouch id, so the multiplier never compounds.
    internal static class MatPouchCap
    {
        private static readonly Dictionary<string, float> Bases = new Dictionary<string, float>();
        internal static float Base(string id, float current)
        {
            ConfigEntry<float> e;
            if (UspCapacity.Enabled.Value && UspCapacity.Cap.TryGetValue(id, out e)) return e.Value;
            CustomItemInfo info;
            if (ItemRegistry.TryGetCustomInfo(id, out info) && info != null && info.Container != null && info.Container.Capacity > 0f)
                return info.Container.Capacity;
            float b;
            if (!Bases.TryGetValue(id, out b)) { b = Mathf.Round(current * 100f) / 100f; Bases[id] = b; Plugin.Log.LogInfo("[MatPouch] base capacity " + id + " = " + b); }
            return b;
        }
    }

    // Capacities must also be right while a save is being loaded: the loader fills containers in the same frame
    // the items are created, before Item.Start runs, and anything over the old capacity was left on the ground.
    [HarmonyPatch(typeof(Container), "CanHoldItem")]
    internal static class CapacityBeforeCheck
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Container __instance) { CapacityFix.Ensure(__instance); }
    }

    internal static class CapacityFix
    {
        internal static void Ensure(Container c)
        {
            try
            {
                if (c == null) return;
                Item owner = c.GetComponent<Item>();
                if (owner == null || owner.id == null) return;
                string id = owner.id;
                ConfigEntry<float> e;
                bool usp = UspCapacity.Enabled != null && UspCapacity.Enabled.Value && UspCapacity.Cap.TryGetValue(id, out e);
                if (id.IndexOf("materialpouch", StringComparison.OrdinalIgnoreCase) >= 0 && Plugin.MaterialPouchCapMult != null)
                    c.maxWeight = MatPouchCap.Base(id, c.maxWeight) * Mathf.Max(0.01f, Plugin.MaterialPouchCapMult.Value) + 0.001f;
                else if (usp) c.maxWeight = UspCapacity.Cap[id].Value + 0.001f;
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Item), "Start")]
    internal static class UspCapacityOnStart
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Item __instance)
        {
            try
            {
                if (__instance == null) return;
                Container c = __instance.GetComponent<Container>();
                if (c == null) return;
                ConfigEntry<float> e;
                bool usp = UspCapacity.Enabled.Value && UspCapacity.Cap.TryGetValue(__instance.id, out e);
                if (usp) c.maxWeight = UspCapacity.Cap[__instance.id].Value + 0.001f;
                if (__instance.id.IndexOf("materialpouch", StringComparison.OrdinalIgnoreCase) >= 0)
                    c.maxWeight = MatPouchCap.Base(__instance.id, c.maxWeight) * Mathf.Max(0.01f, Plugin.MaterialPouchCapMult.Value) + 0.001f;
            }
            catch { }
        }
    }

    // QoL Unknown's inventory sort plans with each bag's vanilla weight multiplier; give it the real one.
    internal static class QoLSortWeights
    {
        internal static void Apply(Harmony h)
        {
            try
            {
                Type outer = AccessTools.TypeByName("QoL_Unknown.InventorySortPatcher");
                Type model = outer == null ? null : AccessTools.Inner(outer, "InventoryModel");
                Type info = model == null ? null : AccessTools.Inner(model, "ContainerInfo");
                MethodInfo m = info == null ? null : AccessTools.PropertyGetter(info, "Mult");
                if (m == null) { Plugin.Log.LogInfo("[Sort] QoL inventory sort not found (fine without QoL)."); return; }
                h.Patch(m, postfix: new HarmonyMethod(typeof(QoLSortWeights), nameof(Postfix)));
                Plugin.Log.LogInfo("[Sort] QoL inventory sort uses this mod's weight reductions.");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Sort] hook failed: " + e.Message); }
        }
        private static void Postfix(object __instance, ref float __result)
        {
            try
            {
                Container c = Traverse.Create(__instance).Property("Container").GetValue<Container>();
                float t = Plugin.TargetMult(c == null ? null : c.GetComponent<Item>());
                if (t >= 0f && t < __result) __result = t;
            }
            catch { }
        }
    }
}
