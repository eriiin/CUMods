using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

namespace YuCU.MendingPlus
{
    [BepInPlugin(Guid, "CU Mending Plus", "1.0.0")]
    [BepInDependency("lasea.mendingkit", BepInDependency.DependencyFlags.HardDependency)]
    [BepInProcess("CasualtiesUnknown.exe")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "yu.cu.mendingplus";
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> MendAllBags, MendGear;
        internal static ConfigEntry<string> ExcludeWords;

        private void Awake()
        {
            Log = Logger;
            MendAllBags = Config.Bind("Mending", "MendAllBags", true,
                "Let Lasea's Mending Kit thread spool repair every bag/pouch/belt container, including modded ones. / 线卷可修复所有包类容器（含模组的包）");
            MendGear = Config.Bind("Mending", "MendWornGear", true,
                "Let the thread spool repair worn gear: helmets, armour, knee pads, gloves, boots, clothing (not jetpack/scuba/pump/electronics/crystal gear). / 线卷可修复头盔、护甲、护膝、手套等穿戴装备");
            ExcludeWords = Config.Bind("Mending", "ExcludeKeywords", "medkit,foodbox,box,crate,case,chest,locker,cabinet",
                "Containers whose ID contains any of these words are not treated as bags (comma separated). / ID 含这些词的容器不算包");
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
            Log.LogInfo("CU Mending Plus loaded.");
        }

        internal static bool IsExcluded(string id)
        {
            foreach (string raw in (ExcludeWords.Value ?? "").Split(','))
            {
                string w = raw.Trim();
                if (w.Length > 0 && id.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }
    }

    // Lasea's Mending Kit only lets the spool mend items listed in its FabricItems set; add the target on demand.
    internal static class MendingBridge
    {
        private static HashSet<string> fabric;
        private static bool looked;

        private static HashSet<string> Fabric
        {
            get
            {
                if (!looked)
                {
                    looked = true;
                    try
                    {
                        Type t = AccessTools.TypeByName("LaseasMendingKit.Content");
                        FieldInfo f = t == null ? null : AccessTools.Field(t, "FabricItems");
                        fabric = f == null ? null : f.GetValue(null) as HashSet<string>;
                        if (fabric == null) Plugin.Log.LogWarning("Lasea's Mending Kit item list not found; nothing to do.");
                    }
                    catch (Exception e) { Plugin.Log.LogWarning("Mending lookup failed: " + e.Message); }
                }
                return fabric;
            }
        }

        private static readonly string[] NoMend = { "jetpack", "scubadivinggear", "autopump", "crystal", "tail", "gravbag", "headlamp", "goggles" };
        private static bool IsGear(Item t)
        {
            ItemInfo st = t.Stats;
            if (st == null || !st.wearable || t.battery != null) return false;
            string id = t.id.ToLowerInvariant();
            foreach (string n in NoMend) if (id.Contains(n)) return false;
            return true;
        }

        internal static void Allow(Item target)
        {
            if (target == null || (!Plugin.MendAllBags.Value && !Plugin.MendGear.Value)) return;
            HashSet<string> set = Fabric;
            if (set == null || set.Contains(target.id)) return;
            if (Plugin.MendGear.Value && IsGear(target)) { set.Add(target.id); return; }
            if (!Plugin.MendAllBags.Value || target.GetComponent<Container>() == null) return;
            if (Plugin.IsExcluded(target.id) || target.id.IndexOf("gravbag", StringComparison.OrdinalIgnoreCase) >= 0) return;
            set.Add(target.id);
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), "TryPerformUIActions")]
    internal static class MendUiPatch
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(PlayerCamera __instance, List<RaycastResult> uiCasts)
        {
            try
            {
                Item drag = __instance.dragItem;
                if (drag == null || drag.id != "threadspool" || uiCasts == null) return;
                foreach (RaycastResult cast in uiCasts)
                {
                    if (cast.gameObject == null) continue;
                    Item item = null;
                    InvButton b; ItemLabel l;
                    if (cast.gameObject.TryGetComponent<InvButton>(out b) && b.Overlaps(uiCasts)) item = b.GetItem();
                    else if (cast.gameObject.TryGetComponent<ItemLabel>(out l)) item = l.refItem;
                    if (item != null && item != drag) { MendingBridge.Allow(item); return; }
                }
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), "TryPerformWorldActions")]
    internal static class MendWorldPatch
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(PlayerCamera __instance)
        {
            try
            {
                Item drag = __instance.dragItem;
                if (drag == null || drag.id != "threadspool" || Camera.main == null) return;
                Collider2D col = Physics2D.OverlapPoint(Camera.main.ScreenToWorldPoint(Input.mousePosition), LayerMask.GetMask("Item"));
                Item item;
                if (col != null && col.TryGetComponent<Item>(out item) && item != drag) MendingBridge.Allow(item);
            }
            catch { }
        }
    }
}
