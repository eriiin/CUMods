using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using CUCoreLib.Registries;
using YuCU.Shared;

namespace YuCU.JetpackTweaks
{
    [BepInPlugin(Guid, "CU Jetpack Tweaks", "1.0.0")]
    [BepInDependency("net.cucorelib", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("org.bepinex.plugins.qol_unknown", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInProcess("CasualtiesUnknown.exe")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "yu.cu.jetpacktweaks";
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> AlwaysShowRecipe;

        private void Awake()
        {
            Log = Logger;
            try { JetpackRefuel.Register(Config); } catch (Exception e) { Log.LogError("Jetpack refuel recipe failed: " + e); }
            JetpackSwitch.Bind(Config);
            AlwaysShowRecipe = Config.Bind("JetpackRefuel", "RecipeAlwaysVisible", true, "Always list the refuel recipe in the crafting menu, whatever your INT. / 加油配方无视智力始终显示");
            var h = new Harmony(Guid);
            h.PatchAll(typeof(Plugin).Assembly);
            gameObject.AddComponent<JetpackKey>();
            LateHooks.Add(gameObject, () => QoLJetpackPlanner.Apply(h));
            Log.LogInfo("CU Jetpack Tweaks loaded.");
        }
    }

    // Toggle key for the jetpack (default J), ignored while typing.
    internal class JetpackKey : MonoBehaviour
    {
        private void Update()
        {
            try
            {
                KeyCode jk = JetpackSwitch.Key.Value.MainKey;
                if (jk != KeyCode.None && Input.GetKeyDown(jk) && !TextInput.Typing()) JetpackSwitch.Toggle();
            }
            catch { }
        }
    }

    // Jetpack weight and pouch capacity.
    internal static class JetpackStats
    {
        internal static void ApplyWeight()
        {
            ItemInfo info;
            if (Item.GlobalItems != null && Item.GlobalItems.TryGetValue("jetpack", out info) && info != null) info.weight = JetpackSwitch.Weight.Value;
        }
        internal static void ApplyCapacity(Container c)
        {
            if (c == null) return;
            Item owner = c.GetComponent<Item>();
            if (owner != null && owner.id == "jetpack") c.maxWeight = JetpackSwitch.Capacity.Value + 0.001f;
        }
    }

    [HarmonyPatch(typeof(Item), "SetupItems")]
    internal static class JetpackWeightOnSetup
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix() { try { JetpackStats.ApplyWeight(); } catch { } }
    }

    [HarmonyPatch(typeof(Recipes), "SetUpRecipes")]
    internal static class JetpackOnRecipes
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try
            {
                JetpackStats.ApplyWeight();
                if (Plugin.AlwaysShowRecipe.Value && Recipes.recipes != null)
                    foreach (Recipe r in Recipes.recipes)
                        if (r != null && r.result != null && r.result.id == "jetpack" && r.items != null && r.items.Exists(JetpackRefuel.IsRefuel)) r.specialKnown = true;
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Item), "Start")]
    internal static class JetpackCapacityOnStart
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Item __instance) { try { if (__instance != null && __instance.id == "jetpack") JetpackStats.ApplyCapacity(__instance.GetComponent<Container>()); } catch { } }
    }

    // Also right while a save loads: the loader fills containers before Item.Start runs.
    [HarmonyPatch(typeof(Container), "CanHoldItem")]
    internal static class JetpackCapacityBeforeCheck
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Container __instance) { try { JetpackStats.ApplyCapacity(__instance); } catch { } }
    }

    [HarmonyPatch(typeof(RecipeResult), "SpawnResult")]
    internal static class JetpackSpawnFlag
    {
        [HarmonyPriority(Priority.First + 1)]
        private static void Prefix() { JetpackRefuel.SpawnDepth++; }
        private static Exception Finalizer(Exception __exception) { if (JetpackRefuel.SpawnDepth > 0) JetpackRefuel.SpawnDepth--; return __exception; }
    }

    // A worn jetpack used up by the refuel recipe is taken off first, so the refuelled one can be worn right away.
    [HarmonyPatch(typeof(RecipeItem), "UseItem")]
    internal static class TakeOffWornJetpack
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(RecipeItem __instance, Item item)
        {
            try
            {
                if (item == null || !JetpackRefuel.IsRefuel(__instance)) return;
                if (item.transform.parent == null || item.transform.parent.GetComponent<Limb>() == null) return;
                Body body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
                if (body != null) body.DropWearable(item);
            }
            catch { }
        }
    }

    // ---------- Jetpack refuel ----------
    internal static class JetpackRefuel
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> OilMl;
        internal static ConfigEntry<int> Int;
        internal static RecipeItem JetpackIngredient;
        // CUCoreLib clones registered recipes, so identify our ingredient by a marker, not by reference.
        internal const string Marker = "yu_jetpack_refuel";
        internal static bool IsRefuel(RecipeItem ri) { return ri != null && !ri.isLiquid && ri.specificId == "jetpack"; } // no other recipe uses a jetpack as ingredient
        internal static string LastDiag;
        internal static List<Item> Pending;     // contents of the jetpack being refuelled
        internal static Item NewJetpack;        // the refuelled jetpack just spawned
        internal static float Missing = -1f;
        internal static int SpawnDepth;          // > 0 while a crafted result is being spawned    // fuel the jetpack being refuelled is missing (0..1), -1 = no refuel in progress

        internal static void Register(ConfigFile cfg)
        {
            Enabled = cfg.Bind("JetpackRefuel", "Enabled", true, "Recipe: jetpack + crude oil -> fully fuelled jetpack. / 喷气背包加油配方");
            OilMl = cfg.Bind("JetpackRefuel", "CrudeOilMl", 250f, "Crude oil needed per refuel (mL). / 每次加油需要的原油（毫升）");
            Int = cfg.Bind("JetpackRefuel", "RecipeINT", 6, "INT requirement (below it the refuel can come out partial, like any recipe). / 智力要求");
            if (!Enabled.Value) return;
            RecipeRegistry.Register(new Recipe
            {
                INT = Int.Value,
                category = Recipes.RecipeCategory.Utilities,
                result = new RecipeResult { id = "jetpack", amount = 1, isLiquid = false, resultCondition = 1f },
                items = new List<RecipeItem>
                {
                    (JetpackIngredient = new RecipeItem(0f) { specific = true, specificId = "jetpack", ignoredId = Marker }),
                    new RecipeItem(Mathf.Max(1f, OilMl.Value)) { specific = true, specificId = "oil", isLiquid = true }
                }
            });
        }
    }

    // The jetpack has a small pouch. The game refuses container ingredients that hold items,
    // so for the refuel recipe accept it anyway and move its contents into the refuelled jetpack.
    [HarmonyPatch(typeof(RecipeItem), "GetMatchingItem")]
    internal static class JetpackMatch
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(RecipeItem __instance, List<Item> items, List<Item> exclusions, ref Item __result)
        {
            if (!JetpackRefuel.IsRefuel(__instance) || items == null) return true;
            Item found = null; int seen = 0, fav = 0, excl = 0;
            foreach (Item it in items)
            {
                if (it == null || it.id != "jetpack") continue;
                seen++;
                if (it.favourited) { fav++; continue; }
                if (exclusions != null && exclusions.Contains(it)) { excl++; continue; }
                if (found == null) found = it;
            }
            string diag = "pool " + items.Count + ", jetpacks " + seen + ", favourited " + fav + ", excluded " + excl + ", matched " + (found != null);
            if (diag != JetpackRefuel.LastDiag) { JetpackRefuel.LastDiag = diag; Plugin.Log.LogInfo("[JetpackRefuel] match: " + diag); }
            __result = found;
            return false;
        }
    }

    [HarmonyPatch(typeof(RecipeItem), "UseItem")]
    internal static class JetpackKeepContents
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(RecipeItem __instance, Item item)
        {
            try
            {
                if (!JetpackRefuel.IsRefuel(__instance) || item == null) return;
                JetpackRefuel.Missing = Mathf.Clamp01(1f - item.condition);
                Container c = item.GetComponent<Container>();
                if (c == null) return;
                var list = new List<Item>();
                foreach (Transform t in c.transform) { Item ch = t.GetComponent<Item>(); if (ch != null) list.Add(ch); }
                JetpackRefuel.Pending = list.Count > 0 ? list : null;
                JetpackRefuel.NewJetpack = null;
            }
            catch { }
        }
    }

    // Only drain the crude oil the jetpack actually needs: CrudeOilMl × missing fuel.
    [HarmonyPatch(typeof(RecipeItem), "UseItem")]
    internal static class JetpackOilByNeed
    {
        [HarmonyPriority(Priority.First - 1)]
        private static bool Prefix(RecipeItem __instance, Item item)
        {
            try
            {
                float miss = JetpackRefuel.Missing;
                if (miss < 0f || __instance == null || !__instance.isLiquid || __instance.specificId != "oil" || item == null) return true;
                JetpackRefuel.Missing = -1f;
                WaterContainerItem w;
                if (!item.TryGetComponent<WaterContainerItem>(out w)) return true;
                float ml = Mathf.Max(1f, __instance.minimumCondition * miss);
                w.Drain(w.CalculateDrainSingleLiquid("oil", ml));
                Plugin.Log.LogInfo("[JetpackRefuel] missing " + Mathf.RoundToInt(miss * 100f) + "% fuel, used " + ml.ToString("0") + " mL crude oil");
                return false;
            }
            catch (Exception e) { Plugin.Log.LogWarning("[JetpackRefuel] oil: " + e.Message); return true; }
        }
    }

    [HarmonyPatch(typeof(Recipe), "TryMake")]
    internal static class JetpackRefuelReset
    {
        private static void Finalizer() { JetpackRefuel.Missing = -1f; }
    }

    [HarmonyPatch(typeof(Body), "AutoPickUpItem")]
    internal static class JetpackCatchNew
    {
        [HarmonyPriority(Priority.First + 2)]
        private static void Prefix(Item item)
        {
            if (JetpackRefuel.Pending != null && JetpackRefuel.SpawnDepth > 0 && item != null && item.id == "jetpack") JetpackRefuel.NewJetpack = item;
        }
    }

    [HarmonyPatch(typeof(RecipeResult), "SpawnResult")]
    internal static class JetpackRestoreContents
    {
        private static void Finalizer()
        {
            var pend = JetpackRefuel.Pending; var nj = JetpackRefuel.NewJetpack;
            if (pend == null || nj == null) return;
            JetpackRefuel.Pending = null; JetpackRefuel.NewJetpack = null;
            try
            {
                Container c = nj.GetComponent<Container>();
                if (c == null) return;
                int moved = 0;
                foreach (Item it in pend) if (it != null) { c.LoadItem(it); if (it.transform.parent == c.transform) moved++; }
                Plugin.Log.LogInfo("[JetpackRefuel] moved " + moved + "/" + pend.Count + " items into the refuelled jetpack");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[JetpackRefuel] " + e.Message); }
        }
    }

    // ---------- Jetpack on/off switch ----------
    internal static class JetpackSwitch
    {
        internal static ConfigEntry<bool> On;
        internal static ConfigEntry<KeyboardShortcut> Key;

        internal static ConfigEntry<float> Weight, Capacity;

        internal static void Bind(ConfigFile cfg)
        {
            Weight = cfg.Bind("JetpackSwitch", "JetpackWeight", 1.8f, "Weight of the jetpack itself (vanilla 2.5). / 喷气背包自重（原版 2.5）");
            Capacity = cfg.Bind("JetpackSwitch", "JetpackPouchCapacity", 5f, "Capacity of the jetpack's pouch (vanilla 2.5). / 喷气背包口袋容量（原版 2.5）");
            On = cfg.Bind("JetpackSwitch", "JetpackOn", true, "Whether the jetpack fires when holding Up. Toggle in game with the key below or in the F8 window. / 喷气背包开关");
            Key = cfg.Bind("JetpackSwitch", "ToggleKey", new KeyboardShortcut(KeyCode.J), "Key that turns the jetpack on/off. / 喷气背包开关按键");
        }

        internal static void Toggle()
        {
            On.Value = !On.Value;
            try
            {
                bool zh = Lang.Chinese;
                if (PlayerCamera.main != null) PlayerCamera.main.DoAlert(zh ? (On.Value ? "喷气背包：已开启" : "喷气背包：已关闭") : (On.Value ? "Jetpack: ON" : "Jetpack: OFF"));
            }
            catch { }
        }
    }

    // When switched off, the jetpack behaves as if Up isn't held: no thrust, no fuel use, flame off, sound fades.
    [HarmonyPatch(typeof(CustomItemBehaviour), "Update")]
    internal static class JetpackOffPatch
    {
        private static bool Prefix(CustomItemBehaviour __instance)
        {
            if (JetpackSwitch.On == null || JetpackSwitch.On.Value) return true;
            try
            {
                Item item = __instance.GetComponent<Item>();
                if (item == null || item.id != "jetpack") return true;
                if (__instance.transform.childCount > 0)
                {
                    SpriteRenderer flame = __instance.transform.GetChild(0).GetComponent<SpriteRenderer>();
                    if (flame != null) flame.color = Color.clear;
                }
                AudioSource a = __instance.GetComponent<AudioSource>();
                if (a != null)
                {
                    a.volume = Mathf.MoveTowards(a.volume, 0f, Time.deltaTime * 5f);
                    a.pitch = Mathf.MoveTowards(a.pitch, 0f, Time.deltaTime * 5f);
                    if (a.isPlaying && a.volume <= 0f) a.Stop();
                }
                return false;
            }
            catch { return true; }
        }
    }

    // QoL Unknown's crafting planner (which draws the ✓/✗ marks) skips containers that hold items, so a jetpack
    // with things in its pouch always showed ✗ on the refuel recipe. Let the planner treat the jetpack as empty;
    // the real crafting path already handles the pouch contents (JetpackRefuel).
    internal static class QoLJetpackPlanner
    {
        internal static void Apply(Harmony h)
        {
            try
            {
                Type t = AccessTools.TypeByName("QoL_Unknown.CraftItem");
                var m = t == null ? null : AccessTools.Method(t, "FromItem", new[] { typeof(Item) });
                if (m == null) return;
                h.Patch(m, postfix: new HarmonyMethod(typeof(QoLJetpackPlanner), nameof(Postfix)));
                Type inv = AccessTools.TypeByName("QoL_Unknown.CraftInventory");
                var f = inv == null ? null : AccessTools.Method(inv, "Find", new[] { typeof(RecipeItem) });
                if (f != null) h.Patch(f, postfix: new HarmonyMethod(typeof(QoLJetpackPlanner), nameof(FindPostfix)));
                Plugin.Log.LogInfo("[JetpackRefuel] QoL crafting planner hooked (find=" + (f != null) + ").");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[JetpackRefuel] QoL planner hook failed: " + e.Message); }
        }
        private static string lastDiag;
        // Final say for the planner: if QoL found nothing for the refuel ingredient, hand it any unused jetpack.
        private static void FindPostfix(object __instance, RecipeItem ingredient, ref int __result)
        {
            try
            {
                if (__result >= 0 || !JetpackRefuel.IsRefuel(ingredient)) return;
                var tr = Traverse.Create(__instance);
                var items = tr.Field("items").GetValue() as System.Collections.IList;
                var claimed = tr.Field("claimed").GetValue() as HashSet<int>;
                if (items == null) return;
                var sb = new System.Text.StringBuilder();
                sb.Append("min=").Append(ingredient.minimumCondition).Append(" noMax=").Append(ingredient.noMaxCondition);
                int pick = -1;
                for (int i = 0; i < items.Count; i++)
                {
                    var ci = Traverse.Create(items[i]);
                    if (ci.Field("Id").GetValue<string>() != "jetpack" || ci.Field("Actual").GetValue<Item>() == null) continue; // real jetpacks only, not planned results
                    bool consumed = ci.Field("Consumed").GetValue<bool>(), fav = ci.Field("Favourited").GetValue<bool>();
                    bool cl = claimed != null && claimed.Contains(i);
                    sb.Append(" | cond=").Append(ci.Field("Condition").GetValue<float>()).Append(" cnt=").Append(ci.Field("ContainerItemCount").GetValue<int>())
                      .Append(" d0=").Append(ci.Field("DestroyAtZeroCondition").GetValue<bool>()).Append(" fav=").Append(fav).Append(" used=").Append(consumed).Append(" claimed=").Append(cl);
                    if (pick < 0 && !consumed && !fav && !cl) pick = i;
                }
                string d = sb.ToString();
                if (d != lastDiag) { lastDiag = d; Plugin.Log.LogInfo("[JetpackRefuel] planner: " + d + " -> " + pick); }
                if (pick >= 0) __result = pick;
            }
            catch (Exception e) { Plugin.Log.LogWarning("[JetpackRefuel] planner find: " + e.Message); }
        }
        private static void Postfix(Item item, object __result)
        {
            try
            {
                if (item != null && item.id == "jetpack" && __result != null)
                    Traverse.Create(__result).Field("ContainerItemCount").SetValue(0);
            }
            catch { }
        }
    }
}
