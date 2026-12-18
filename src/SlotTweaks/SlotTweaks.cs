using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using CUCoreLib.Data;
using CUCoreLib.Registries;

namespace YuCU.SlotTweaks
{
    [BepInPlugin(Guid, "CU Slot Tweaks", "1.0.0")]
    [BepInDependency("net.cucorelib", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.gouxi.tailstrinkets", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInProcess("CasualtiesUnknown.exe")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "yu.cu.slottweaks";
        internal static ManualLogSource Log;
        internal static bool HasCoreLib;

        private void Awake()
        {
            Log = Logger;
            HasCoreLib = Chainloader.PluginInfos.ContainsKey("net.cucorelib");
            SlotTweaks.Bind(Config);
            CraftNoSwap.Enabled = Config.Bind("Slots", "CraftedGearDoesNotSwap", true, "A crafted wearable whose slot is already in use goes to your hands/bag instead of replacing the worn item. / 制作出的装备若槽位已占用，放进手里或包里，不顶掉身上的装备");
            gameObject.AddComponent<WearWatch>();
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
            Log.LogInfo("CU Slot Tweaks loaded.");
        }
    }

    [HarmonyPatch(typeof(Item), "SetupItems")]
    internal static class ApplySlotsOnSetup
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix() { try { SlotTweaks.Apply(); } catch (Exception e) { Plugin.Log.LogError(e); } }
    }

    // =====================================================================
    // Wear-slot tweaks: let gear share body parts by giving it its own slot id
    // =====================================================================
    internal static class SlotTweaks
    {
        internal static ConfigEntry<bool> Back, ChestArmor, ChestLiquid, Tail, AutoPump;
        internal static readonly Dictionary<string, string> Map = new Dictionary<string, string>();

        internal static void Bind(ConfigFile cfg)
        {
            Back = cfg.Bind("Slots", "JetpackScubaSeparate", true, "Jetpack, scuba gear and a back container can all be worn at once. / 喷气背包、潜水装备、背包可同时装备");
            ChestArmor = cfg.Bind("Slots", "BellyArmorSeparate", true, "Belly armor can be worn with a chest container (fanny pack / trauma rig). / 腹部装甲可与胸前容器同时装备");
            ChestLiquid = cfg.Bind("Slots", "LiquidPouchSeparate", true, "Liquid pouch can be worn in addition to the chest container. / 随身水包可额外装备");
            Tail = cfg.Bind("Slots", "TailCategories", true, "Tail gear split into 5 slots: container / device / decoration / crystal / light. / 尾巴装备分为容器、仪器、装饰、水晶、灯具 5 个槽");

            if (Back.Value) { Map["jetpack"] = "backjet"; Map["scubadivinggear"] = "backscuba"; }
            if (ChestArmor.Value) Map["bellyarmor"] = "torsoarmor";
            if (ChestLiquid.Value) Map["liquidpouch"] = "torsoliquid";
            AutoPump = cfg.Bind("Slots", "AutoPumpSeparate", true, "The auto pump gets its own slot, so a hoodie or coat can be worn over it. / 自动泵单独一个栏位，可与连帽衫等外套同时穿");
            if (AutoPump.Value) Map["autopump"] = "torsopump";
            if (Tail.Value)
            {
                foreach (var id in new[] { "tailpouch", "tailbeltgravbag", "tailmaterialpouch", "tailbelt", "tailtourniquetmedkit", "tailfoodbox", "tailwaterbottle",
                    "advtailpouch", "advtailbeltgravbag", "advtailmaterialpouch", "advtailbelt", "advtailtourniquetmedkit", "advtailfoodbox", "advtailwaterbottle" }) Map[id] = "tail_container";
                foreach (var id in new[] { "tailscanner", "tailcharger" }) Map[id] = "tail_device";
                foreach (var id in new[] { "stringandballoon", "tailbell", "tailscarf", "tailleash", "tailhairchip" }) Map[id] = "tail_deco";
                foreach (var id in new[] { "tailbeltbloodcrystalshard", "tailbeltdigestioncrystalshard", "tailbeltemissivecrystalshard", "tailbeltoxygencrystalshard", "tailbeltreliefcrystalshard", "tailbeltsoothingcrystalshard", "tailbeltturbulentcrystalshard" }) Map[id] = "tail_crystal";
                foreach (var id in new[] { "taillantern", "taillightbulb", "tailbeltroselight", "ropeglowfruit" }) Map[id] = "tail_light";
            }
        }

        internal static string SlotFor(string id, string fallback)
        {
            string v; return Map.TryGetValue(id, out v) ? v : fallback;
        }

        internal static void Apply()
        {
            if (Item.GlobalItems == null) return;
            int n = 0;
            foreach (var kv in Map)
            {
                ItemInfo info;
                if (Item.GlobalItems.TryGetValue(kv.Key, out info) && info != null && info.wearSlotId != kv.Value) { info.wearSlotId = kv.Value; n++; }
            }
            if (n > 0) Plugin.Log.LogInfo("Wear slots adjusted for " + n + " items.");
        }
    }

    [HarmonyPatch(typeof(SaveSystem), "TryLoadGame")]
    internal static class LoadingFlag
    {
        internal static bool Loading;
        private static void Prefix() { Loading = true; }
        private static Exception Finalizer(Exception __exception) { Loading = false; return __exception; }
    }

    [HarmonyPatch(typeof(Body), "GetWearableBySlotID", new Type[] { typeof(string) })]
    internal static class LegacySlotLookup
    {
        // Saves made before the slot split store worn-container contents under the old "tail" slot name.
        // Only answer that old name while a save is loading; at any other time it must not match anything,
        // otherwise auto-equip (e.g. a freshly crafted tail item) could drop the worn tail container.
        private static void Postfix(Body __instance, string id, ref Item __result)
        {
            if (!LoadingFlag.Loading || __result != null || id != "tail") return;
            try
            {
                foreach (Item w in __instance.GetAllWearables())
                    if (w != null && w.Stats.wearSlotId != null && w.Stats.wearSlotId.StartsWith("tail_") && w.GetComponent<Container>() != null) { __result = w; return; }
            }
            catch { }
        }
    }

    // Guard: while a wearable is being auto-equipped / worn, never drop a worn item that sits in a DIFFERENT
    // slot. (Something in the mod stack drops the worn tail container when a new tail item is equipped.)
    internal static class EquipGuard
    {
        internal static Item Equipping;
        internal static int Logs;
        internal static readonly List<Item> Blocked = new List<Item>();

        // Other mods' DropItem prefixes still run when ours cancels the drop and may have swapped the worn sprite
        // back to the icon; put the worn look back the way CUCoreLib does after WearWearable.
        internal static void RestoreBlocked(Body body)
        {
            if (Blocked.Count == 0) return;
            var list = new List<Item>(Blocked); Blocked.Clear();
            foreach (var it in list)
            {
                try
                {
                    if (it == null || it.transform.parent == null || it.transform.parent.GetComponent<Limb>() == null) continue;
                    if (Plugin.HasCoreLib) RestoreCustom(it);
                    Wearable w = it.GetComponent<Wearable>();
                    if (w != null && body != null) w.CreateSprites(body, it.GetComponent<WearableSpriteSwap>());
                }
                catch (Exception e) { Plugin.Log.LogWarning("[EquipGuard] restore failed: " + e.Message); }
            }
        }

        // CUCoreLib items: put the custom worn look back (kept in its own method so this mod also loads without CUCoreLib).
        private static void RestoreCustom(Item it)
        {
            CustomItemInfo info;
            if (ItemRegistry.TryGetCustomInfo(it, out info) && info != null)
            {
                if (info.WornSprite != null) { var sr = it.GetComponent<SpriteRenderer>(); if (sr != null) sr.sprite = info.WornSprite; }
                var t1 = AccessTools.TypeByName("CUCoreLib.Patches.CustomWearablePatches");
                var m1 = t1 == null ? null : AccessTools.Method(t1, "ApplyPrimaryWornVisualState");
                if (m1 != null) m1.Invoke(null, new object[] { it, info });
                var t2 = AccessTools.TypeByName("CUCoreLib.Patches.ItemRegistryPatches");
                var m2 = t2 == null ? null : AccessTools.Method(t2, "ApplyCustomItemRuntime");
                if (m2 != null) m2.Invoke(null, new object[] { it, true, true });
            }
        }

        internal static bool AllowDrop(Body body, Item item, string via)
        {
            Item eq = Equipping;
            if (eq == null || item == null || item == eq) return true;
            try
            {
                if (!SlotTweaks.Tail.Value && !SlotTweaks.Back.Value && !SlotTweaks.ChestArmor.Value && !SlotTweaks.ChestLiquid.Value) return true;
                bool worn = item.transform.parent != null && item.transform.parent.GetComponent<Limb>() != null;
                if (!worn) return true;
                string a = eq.Stats != null ? eq.Stats.wearSlotId : null;
                string b = item.Stats != null ? item.Stats.wearSlotId : null;
                if (a == null || b == null || a == b) return true;
                if (Logs++ < 10)
                    Plugin.Log.LogWarning("[EquipGuard] blocked " + via + " of worn '" + item.id + "' (slot " + b + ") while equipping '" + eq.id + "' (slot " + a + ")\n" + Environment.StackTrace);
                if (!Blocked.Contains(item)) Blocked.Add(item);
                return false;
            }
            catch { return true; }
        }
    }

    [HarmonyPatch(typeof(Body), "AutoPickUpItem")]
    internal static class EquipGuardAuto
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Item item, out Item __state)
        {
            __state = EquipGuard.Equipping;
            try { if (item != null && item.Stats != null && item.Stats.wearable) { EquipGuard.Equipping = item; WearWatch.Arm(item); } } catch { }
        }
        private static Exception Finalizer(Body __instance, Exception __exception, Item __state)
        {
            EquipGuard.Equipping = __state;
            if (__state == null) EquipGuard.RestoreBlocked(__instance);
            return __exception;
        }
    }

    // Right before the game decides which worn item to swap out, make sure the slot ids it compares are ours
    // (repairs any stale item-info object), and log the decision once for diagnosis.
    internal static class SlotRepair
    {
        internal static int Logs;
        internal static void Fix(Item it)
        {
            if (it == null) return;
            string want;
            ItemInfo st = it.Stats;
            if (st != null && SlotTweaks.Map.TryGetValue(it.id, out want) && st.wearSlotId != want)
            {
                if (Logs++ < 10) Plugin.Log.LogWarning("[SlotRepair] '" + it.id + "' had slot '" + st.wearSlotId + "', set to '" + want + "'");
                st.wearSlotId = want;
            }
        }
        internal static void Before(Body body, Item item, string via)
        {
            try
            {
                Fix(item);
                foreach (Item w in body.GetAllWearables()) Fix(w);
                if (false)
                {
                    Item ex = body.GetWearableBySlotID(item.Stats.wearSlotId);
                    if (ex != null && ex != item)
                    {
                        Logs++;
                        Plugin.Log.LogInfo("[SlotRepair] " + via + " '" + item.id + "' slot '" + item.Stats.wearSlotId + "' -> currently occupied by '" + ex.id + "' (slot '" + ex.Stats.wearSlotId + "')");
                    }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[SlotRepair] " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Body), "AutoPickUpItem")]
    internal static class SlotRepairAuto
    {
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(Body __instance, Item item) { SlotRepair.Before(__instance, item, "AutoPickUp"); if (item != null && EquipGuard.Equipping == null) { try { if (item.Stats.wearable) { EquipGuard.Equipping = item; WearWatch.Arm(item); } } catch { } } }
    }

    [HarmonyPatch(typeof(Body), "WearWearable")]
    internal static class SlotRepairWear
    {
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(Body __instance, Item item) { SlotRepair.Before(__instance, item, "WearWearable"); }
    }

    // Crafted wearables must not push already-worn gear off. QoL Unknown crafts missing intermediates first
    // (e.g. a tail belt before a tail crystal); the game auto-equips that intermediate, which swaps out
    // whatever is worn in the same slot (the tail grav bag). For crafted results whose slot is taken by
    // something else, pick them up like a normal item instead (hand, then a worn/held bag, else the ground).
    [HarmonyPatch(typeof(RecipeResult), "SpawnResult")]
    internal static class CraftSpawnFlag
    {
        internal static int Depth;
        // must run BEFORE CUCoreLib's SpawnResult prefix, which spawns and auto-picks-up the result itself
        [HarmonyPriority(Priority.First + 1)]
        private static void Prefix() { Depth++; }
        private static Exception Finalizer(Exception __exception) { if (Depth > 0) Depth--; return __exception; }
    }

    [HarmonyPatch(typeof(Body), "AutoPickUpItem")]
    internal static class CraftNoSwap
    {
        internal static ConfigEntry<bool> Enabled;
        [HarmonyPriority(Priority.First + 1)]
        private static bool Prefix(Body __instance, Item item)
        {
            try
            {
                if (Enabled == null || !Enabled.Value || CraftSpawnFlag.Depth <= 0 || item == null || item.Stats == null || !item.Stats.wearable) return true;
                SlotRepair.Fix(item);
                Item worn = __instance.GetWearableBySlotID(item.Stats.wearSlotId);
                if (worn == null || worn == item) return true;          // slot free: let the game equip it
                // slot taken: stow instead of swapping
                int? free = __instance.FirstEmptySlot();
                if (free.HasValue) { __instance.PickUpItem(item, free.Value, force: true); }
                else
                {
                    foreach (Item inv in __instance.GetSurfaceInventoryItems())
                        if (inv != null && inv.container != null && inv.container.CanHoldItem(item)) { inv.container.LoadItem(item); break; }
                }
                Plugin.Log.LogInfo("[CraftNoSwap] crafted '" + item.id + "' not auto-equipped (slot " + item.Stats.wearSlotId + " already has '" + worn.id + "')");
                return false;
            }
            catch (Exception e) { Plugin.Log.LogWarning("[CraftNoSwap] " + e.Message); return true; }
        }
    }

    [HarmonyPatch(typeof(Body), "WearWearable")]
    internal static class EquipGuardWear
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Item item, out Item __state)
        {
            __state = EquipGuard.Equipping;
            if (item != null) { EquipGuard.Equipping = item; WearWatch.Arm(item); }
        }
        private static Exception Finalizer(Body __instance, Exception __exception, Item __state)
        {
            EquipGuard.Equipping = __state;
            if (__state == null) EquipGuard.RestoreBlocked(__instance);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Body), "DropItem", new Type[] { typeof(Item) })]
    internal static class EquipGuardDropItem
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Body __instance, Item item) { return EquipGuard.AllowDrop(__instance, item, "DropItem"); }
    }

    [HarmonyPatch(typeof(Body), "DropWearable")]
    internal static class EquipGuardDropWearable
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Body __instance, Item item) { return EquipGuard.AllowDrop(__instance, item, "DropWearable"); }
    }

    // WearWatch: if equipping a new piece of gear makes a DIFFERENT-slot item fall off (whatever the cause),
    // put it back on; and log exactly how it left so the root cause can be found.
    internal class WearWatch : MonoBehaviour
    {
        internal static WearWatch Inst;
        private static readonly List<string> events = new List<string>();
        private static int eventsFrame;
        private readonly Dictionary<Item, string> wornLast = new Dictionary<Item, string>();
        private readonly Dictionary<Item, int> restoreUntil = new Dictionary<Item, int>();
        private int armFrame = -100;
        private string armSlot;
        private int logs;

        private void Awake() { Inst = this; }

        internal static bool IsWorn(Item it) { return it != null && it.transform.parent != null && it.transform.parent.GetComponent<Limb>() != null; }

        internal static void Note(string what, Item it)
        {
            try
            {
                if (!IsWorn(it)) return;
                if (eventsFrame != Time.frameCount) { events.Clear(); eventsFrame = Time.frameCount; }
                if (events.Count < 8) events.Add(what + "(" + it.id + ")\n" + Environment.StackTrace);
            }
            catch { }
        }

        // called when a wearable is about to be equipped
        internal static void Arm(Item newItem)
        {
            if (Inst == null || newItem == null) return;
            try { Inst.armFrame = Time.frameCount; Inst.armSlot = newItem.Stats != null ? newItem.Stats.wearSlotId : null; } catch { }
        }

        private void LateUpdate()
        {
            Body body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
            if (body == null) { wornLast.Clear(); return; }
            List<Item> now;
            try { now = body.GetAllWearables(); } catch { return; }
            var nowSet = new HashSet<Item>(now);
            bool armed = Time.frameCount - armFrame <= 3;
            foreach (var kv in wornLast)
            {
                Item it = kv.Key;
                if (it == null || nowSet.Contains(it)) continue;
                // it stopped being worn this frame
                string where = it.transform.parent == null ? "ground" : it.transform.parent.name;
                if (armed && kv.Value != armSlot)
                {
                    if (logs++ < 10)
                        Plugin.Log.LogWarning("[WearWatch] '" + it.id + "' (slot " + kv.Value + ") came off while equipping slot " + armSlot + "; now in: " + where +
                            (events.Count > 0 ? "\n" + string.Join("\n---\n", events.ToArray()) : " (no drop/load call seen)"));
                    restoreUntil[it] = Time.frameCount + 30;
                }
            }
            // put it back on as soon as its slot is free
            if (restoreUntil.Count > 0)
            {
                var doneList = new List<Item>();
                foreach (var kv in restoreUntil)
                {
                    Item it = kv.Key;
                    if (it == null || Time.frameCount > kv.Value || IsWorn(it)) { doneList.Add(it); continue; }
                    try
                    {
                        if (it.Stats != null && body.GetWearableBySlotID(it.Stats.wearSlotId) == null)
                        {
                            Container pc; if (it.TryGetParentContainer(out pc)) pc.UnloadItem(it);
                            if (body.HoldingItem(it)) body.DropItem(it);
                            body.WearWearable(it);
                            if (IsWorn(it)) { Plugin.Log.LogInfo("[WearWatch] re-equipped '" + it.id + "'"); doneList.Add(it); PlayerCamera.main.UpdateWearables(); }
                        }
                    }
                    catch (Exception e) { Plugin.Log.LogWarning("[WearWatch] re-equip failed: " + e.Message); doneList.Add(it); }
                }
                foreach (var it in doneList) restoreUntil.Remove(it);
            }
            wornLast.Clear();
            foreach (var it in now) if (it != null) { try { wornLast[it] = it.Stats != null ? it.Stats.wearSlotId : null; } catch { } }
        }
    }

    [HarmonyPatch(typeof(Body), "DropItem", new Type[] { typeof(Item) })]
    internal static class WatchDropItem { [HarmonyPriority(Priority.First)] private static void Prefix(Item item) { WearWatch.Note("DropItem", item); } }

    [HarmonyPatch(typeof(Body), "DropWearable")]
    internal static class WatchDropWearable { [HarmonyPriority(Priority.First)] private static void Prefix(Item item) { WearWatch.Note("DropWearable", item); } }

    [HarmonyPatch(typeof(Body), "PickUpItem")]
    internal static class WatchPickUp { [HarmonyPriority(Priority.First)] private static void Prefix(Item item) { WearWatch.Note("PickUpItem", item); } }

    [HarmonyPatch(typeof(Container), "LoadItem")]
    internal static class WatchLoad { [HarmonyPriority(Priority.First)] private static void Prefix(Item item) { WearWatch.Note("Container.LoadItem", item); } }

    // A worn item used up as an ingredient is taken off first, so the crafted replacement can be worn right away.
    [HarmonyPatch(typeof(RecipeItem), "UseItem")]
    internal static class TakeOffConsumedWearable
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(RecipeItem __instance, Item item)
        {
            try
            {
                if (item == null || !__instance.destroyItem || __instance.isLiquid || !WearWatch.IsWorn(item)) return;
                Body body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
                if (body != null) body.DropWearable(item);
            }
            catch { }
        }
    }
}
