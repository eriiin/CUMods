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

namespace YuCU.ReinforcedGear
{
    [BepInPlugin(Guid, "CU Reinforced Gear", "1.0.0")]
    [BepInDependency("net.cucorelib", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("org.bepinex.plugins.qol_unknown", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInProcess("CasualtiesUnknown.exe")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "yu.cu.reinforcedgear";
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> BandolierMagazines, BandolierFill, AlwaysShowRecipes;

        private void Awake()
        {
            Log = Logger;
            Tint.Log = Logger;
            BandolierMagazines = Config.Bind("Bandolier", "BandolierHoldsMagazines", true,
                "The bandolier also holds magazines and 12-gauge boxes, not just loose rounds. / 子弹带也能放弹匣和霰弹盒");
            BandolierFill = Config.Bind("Bandolier", "BandolierFillsMagazines", true,
                "Dropping a not-full magazine on the bandolier loads it from the rounds inside; a full one is stored. / 把未满弹匣拖到子弹带上时用带内子弹装满，满弹匣则放入");
            AlwaysShowRecipes = Config.Bind("Recipes", "AlwaysVisible", true, "Always list this mod's recipes in the crafting menu, whatever your INT. / 本模组配方无视智力始终显示");
            GravBag.Enabled = Config.Bind("ReinforcedGravBag", "Enabled", true, "Add the Reinforced Grav Bag item and recipe. / 加入强化重力袋");
            GravBag.SelfWeight = Config.Bind("ReinforcedGravBag", "SelfWeight", 0.8f, "Weight of the bag itself. / 自重");
            GravBag.CapacityMult = Config.Bind("ReinforcedGravBag", "CapacityMultOfVanilla", 2f, "Capacity = vanilla grav bag capacity x this. / 容量为原版重力袋的倍数");
            GravBag.DrainMult = Config.Bind("ReinforcedGravBag", "BatteryLifeMult", 3f, "Battery lasts this many times longer than vanilla (3 = drains 3x slower). / 电池续航倍数（3 = 耗电慢 3 倍）");
            GravBag.SpawnFreq = Config.Bind("ReinforcedGravBag", "LootSpawnFrequency", 0.2f, "Loot pool weight (vanilla-like items use 1). Low = rare. 0 = craft only. / 地图刷出权重");
            GravBag.Explodes = Config.Bind("ReinforcedGravBag", "ExplodeWhenEmpty", true, "Explode like the vanilla grav bag when the battery runs out. / 没电时像原版一样爆炸");
            GravBag.Int = Config.Bind("ReinforcedGravBag", "RecipeINT", 15, "INT requirement of the recipe. / 配方智力要求");
            GravBag.GlowEnabled = Config.Bind("ReinforcedGravBag", "GlowWhenPowered", true, "Soft blue light while the battery has charge. / 通电时发出微弱蓝光");
            GravBag.GlowIntensity = Config.Bind("ReinforcedGravBag", "GlowIntensity", 0.45f, "Light intensity (flashlight is about 1). / 光照强度（手电筒约为 1）");
            GravBag.GlowRadius = Config.Bind("ReinforcedGravBag", "GlowRadius", 3f, "Light radius. / 光照半径");
            if (GravBag.Enabled.Value)
            {
                try { GravBag.Register(); } catch (Exception e) { Log.LogError("Reinforced Grav Bag registration failed: " + e); }
            }
            try { BandolierPlus.Register(Config); } catch (Exception e) { Log.LogError("Reinforced bandolier failed: " + e); }
            var h = new Harmony(Guid);
            h.PatchAll(typeof(Plugin).Assembly);
            LateHooks.Add(gameObject, () => QoLSortAmmo.Apply(h));
            Log.LogInfo("CU Reinforced Gear loaded.");
        }
    }

    // A powered grav bag cancels the weight of its contents.
    [HarmonyPatch(typeof(Container), "GetEncumberance")]
    internal static class GravEncumbrance
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Container __instance, ref float __result)
        {
            try
            {
                Item item = __instance.GetComponent<Item>();
                if (item == null || item.id != GravBag.Id) return;
                bool charged = item.battery != null && item.battery.hasCharge;
                __result = charged ? 0f : __instance.GetHoldingWeight();
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Recipes), "SetUpRecipes")]
    internal static class GearRecipesVisible
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try
            {
                GravBag.ApplyWeight();
                if (!Plugin.AlwaysShowRecipes.Value || Recipes.recipes == null) return;
                foreach (Recipe r in Recipes.recipes)
                    if (r != null && r.result != null && (r.result.id == GravBag.Id || r.result.id == BandolierPlus.Id)) r.specialKnown = true;
            }
            catch { }
        }
    }

    // Bandolier rules must be in place before anything is put in, also while a save loads.
    [HarmonyPatch(typeof(Container), "CanHoldItem")]
    internal static class BandolierBeforeCheck
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Container __instance)
        {
            try { Item o = __instance.GetComponent<Item>(); if (o != null && Ids.IsBandolier(o.id)) BandolierMags.Apply(__instance); } catch { }
        }
    }

    [HarmonyPatch(typeof(Item), "Start")]
    internal static class BandolierOnStart
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Item __instance)
        {
            try { if (__instance != null && Ids.IsBandolier(__instance.id)) { Container c = __instance.GetComponent<Container>(); if (c != null) BandolierMags.Apply(c); } } catch { }
        }
    }

    // ---------- Reinforced Grav Bag ----------
    internal static class GravBag
    {
        public const string Id = "reinforcedgravbag";
        internal static ConfigEntry<bool> Enabled, Explodes;
        internal static ConfigEntry<float> SelfWeight, CapacityMult, DrainMult, SpawnFreq;
        internal static ConfigEntry<int> Int;
        internal static ConfigEntry<bool> GlowEnabled;
        internal static ConfigEntry<float> GlowIntensity, GlowRadius;
        internal static CustomItemInfo Info;

        internal static bool Chinese { get { return Lang.Chinese; } }
        internal static string Name { get { return Chinese ? "强化重力袋" : "Reinforced Grav Bag"; } }
        internal static string Desc
        {
            get
            {
                return Chinese
                    ? "经过加固与电路改造的重力袋，容量更大、耗电更慢，可以手提也可以背在背上。通电时抵消内部物品的重量；电池将要耗尽时依旧有爆炸的风险。"
                    : "A reinforced, rewired grav bag with more room and a slower battery drain. Can be carried or worn on the back. Cancels the weight of its contents while powered, and still risks exploding when the battery runs dry.";
            }
        }

        internal static void Register()
        {
            float cap = 10f, perItem = 5f; float decay = 100f;
            BatteryItem.BatteryPreset preset = BatteryItem.BatteryPreset.Medium;
            GameObject prefab = Resources.Load<GameObject>("gravbag");
            if (prefab != null)
            {
                Container c = prefab.GetComponent<Container>();
                if (c != null) { cap = c.maxWeight; perItem = c.maxWeightPerItem; }
                BatteryItem b = prefab.GetComponent<BatteryItem>();
                if (b != null) preset = b.preset;
            }
            Plugin.Log.LogInfo("Vanilla grav bag: capacity " + cap + ", per item " + perItem + ", battery " + preset);
            // recoloured from the installed vanilla grav bag: cooler, steel-blue look
            SpriteRenderer vsr = prefab != null ? prefab.GetComponent<SpriteRenderer>() : null;
            Sprite icon = vsr != null ? Tint.Sprite(vsr.sprite, new Color(0.72f, 0.86f, 1.2f), new Color(0.02f, 0.03f, 0.08f), Id) : null;
            Info = new CustomItemInfo
            {
                fullName = "Reinforced Grav Bag",
                description = "A reinforced, rewired grav bag.",
                category = "container",
                slotRotation = -35f,
                wearable = true,
                wearableCanBeHeld = true,
                desiredWearLimb = "UpTorso",
                wearSlotId = "back",
                wearableVisualOffset = 5,
                weight = SelfWeight.Value,
                destroyAtZeroCondition = false,
                decayMinutes = decay * Mathf.Max(0.1f, DrainMult.Value),
                decayInfo = 17,
                value = 60,
                usable = false,
                usableOnLimb = false,
                rec = new Recognition(10),
                Icon = icon,
                WornSprite = icon,
                Container = new ContainerProperties
                {
                    Capacity = cap * CapacityMult.Value,
                    MaxWeightPerItem = perItem * CapacityMult.Value,
                    EncumbranceReduction = 0f
                },
                Battery = new BatteryProperties { Preset = preset, SpawnWithBattery = true },
                // soft deep-sea glow; CUCoreLib turns it on/off with the battery charge (and off inside containers)
                Light = GlowEnabled.Value ? new LightProperties
                {
                    Intensity = GlowIntensity.Value,
                    Color = new Color(0.35f, 0.55f, 1f),
                    PointLightOuterRadius = GlowRadius.Value,
                    PointLightInnerRadius = 0.4f,
                    FalloffIntensity = 0.65f
                } : null,
                MetamorphicDrop = false
            };
            if (SpawnFreq.Value > 0f) Info.FractionalSpawnFrequency = SpawnFreq.Value; else Info.SpawnFrequency = 0;
            Info.CustomData["lootTheme"] = "utility";
            ItemRegistry.Register(Id, Info);

            var items = new List<RecipeItem>();
            Action<string> add = id => items.Add(new RecipeItem(0f) { specific = true, specificId = id });
            add("gravbag");
            for (int i = 0; i < 5; i++) add("bundleofwires");
            add("titaniumsheet"); add("circuitboard"); add("processedcopper");
            RecipeRegistry.Register(new Recipe
            {
                INT = Int.Value,
                category = Recipes.RecipeCategory.Utilities,
                result = new RecipeResult { id = Id, amount = 1, isLiquid = false, resultCondition = 1f },
                items = items
            });
        }

        internal static void ApplyWeight()
        {
            ItemInfo info;
            if (Item.GlobalItems != null && Item.GlobalItems.TryGetValue(Id, out info) && info != null) info.weight = SelfWeight.Value;
        }

        internal static void RefreshText()
        {
            ItemInfo info;
            if (Item.GlobalItems != null && Item.GlobalItems.TryGetValue(Id, out info)) { info.fullName = Name; info.description = Desc; }
        }
    }

    [HarmonyPatch(typeof(Item), "SetupItems")]
    internal static class GravTextOnSetup
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix() { try { GravBag.RefreshText(); BandolierPlus.RefreshText(); GravBag.ApplyWeight(); } catch (Exception e) { Plugin.Log.LogError(e); } }
    }

    [HarmonyPatch(typeof(Locale), "LoadLanguage")]
    internal static class GravTextOnLanguage
    {
        private static void Postfix() { try { GravBag.RefreshText(); BandolierPlus.RefreshText(); } catch { } }
    }

    [HarmonyPatch(typeof(Locale), "GetItem")]
    internal static class GravLocalePatch
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(string str, ref string __result)
        {
            if (str == GravBag.Id) { __result = GravBag.Name; return false; }
            if (str == GravBag.Id + "dsc") { __result = GravBag.Desc; return false; }
            if (str == BandolierPlus.Id) { __result = BandolierPlus.Name; return false; }
            if (str == BandolierPlus.Id + "dsc") { __result = BandolierPlus.Desc; return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(Item), "Update")]
    internal static class GravUpdatePatch
    {
        private static void Postfix(Item __instance)
        {
            if (__instance == null || __instance.id != GravBag.Id) return;
            try
            {
                BatteryItem bat = __instance.battery;
                Container c = __instance.container;
                if (c != null) c.encumberanceMult = (bat != null && bat.hasCharge) ? 0f : 1f;
                if (GravBag.Explodes.Value && bat != null && bat.hasBattery && __instance.condition <= 0.005f
                    && WorldGeneration.world != null && WorldGeneration.world.biomeDepth != 11)
                {
                    WorldGeneration.CreateExplosion(new ExplosionParams { position = __instance.transform.position, disfigureChance = 0.15f });
                    UnityEngine.Object.Destroy(__instance.gameObject);
                }
            }
            catch { }
        }
    }

    // Bandolier: hold magazines (pistol/rifle mags, 12-gauge boxes) as well as loose rounds.
    internal static class BandolierMags
    {
        internal const string Tag = "magazine";
        private static bool tagged, logged;
        internal static bool IsMag(string id)
        {
            return id == "smallmagazine" || id == "riflemagazine" || id == "boxof12gauge"
                || (id.IndexOf("magazine", StringComparison.OrdinalIgnoreCase) >= 0 && id != "magazinebase");
        }
        private static void TagItems()
        {
            if (tagged || Item.GlobalItems == null) return;
            tagged = true;
            int n = 0;
            foreach (var kv in Item.GlobalItems)
            {
                if (kv.Value == null || !IsMag(kv.Key)) continue;
                string t = kv.Value.tags ?? "";
                if (Array.IndexOf(t.Split(','), Tag) >= 0) continue;
                kv.Value.tags = t.Length == 0 ? Tag : t + "," + Tag;
                kv.Value.SetTags(); n++;
            }
            Plugin.Log.LogInfo("[Bandolier] tagged " + n + " magazine types");
        }
        internal static void Apply(Container c)
        {
            if (!Plugin.BandolierMagazines.Value) return;
            TagItems();
            string[] r = c.tagRestriction;
            if (r != null && r.Length > 0 && Array.IndexOf(r, Tag) < 0)
            {
                var l = new List<string>(r); l.Add(Tag); c.tagRestriction = l.ToArray();
            }
            if (!logged) { logged = true; Plugin.Log.LogInfo("[Bandolier] max " + c.maxWeight + " kg, per item " + c.maxWeightPerItem + ", tags " + string.Join(",", c.tagRestriction ?? new string[0])); }
        }
    }

    // Per-item weight limit is sized for loose rounds; let magazines past it as long as the total still fits.
    [HarmonyPatch(typeof(Container), "CanHoldItem")]
    internal static class BandolierMagFit
    {
        private static void Postfix(Container __instance, Item item, ref bool __result)
        {
            try
            {
                if (__result || item == null || item.id == null || !Plugin.BandolierMagazines.Value || !BandolierMags.IsMag(item.id)) return;
                Item owner = __instance.GetComponent<Item>();
                if (owner == null || owner.id == null || owner.id.IndexOf("bandolier", StringComparison.OrdinalIgnoreCase) < 0) return;
                if (__instance.GetHoldingWeight() + item.totalWeight <= __instance.maxWeight) __result = true;
            }
            catch { }
        }
    }

    // Dragging a not-full magazine onto the bandolier fills it from the rounds inside the bandolier
    // instead of storing it; a full magazine (or one with no matching rounds there) is stored as usual.
    [HarmonyPatch(typeof(Container), "LoadItem")]
    internal static class BandolierFillMag
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Container __instance, Item item)
        {
            try
            {
                if (item == null || Plugin.BandolierFill == null || !Plugin.BandolierFill.Value) return true;
                PlayerCamera cam = PlayerCamera.main;
                if (cam == null || cam.dragItem != item) return true; // only a player drag, never save loading
                Item owner = __instance.GetComponent<Item>();
                if (owner == null || owner.id == null || owner.id.IndexOf("bandolier", StringComparison.OrdinalIgnoreCase) < 0) return true;
                AmmoScript mag = item.GetComponent<AmmoScript>();
                if (mag == null || mag.itemType != AmmoScript.AmmoItemType.Magazine || mag.rounds >= mag.maxRounds) return true;
                var rounds = new List<AmmoScript>();
                foreach (Transform t in __instance.transform)
                {
                    AmmoScript a = t.GetComponent<AmmoScript>();
                    if (a != null && a.itemType == AmmoScript.AmmoItemType.Round && a.ammoType == mag.ammoType && t.gameObject.activeSelf) rounds.Add(a);
                }
                if (rounds.Count == 0) return true;
                int n = 0;
                foreach (AmmoScript a in rounds)
                {
                    if (mag.rounds >= mag.maxRounds) break;
                    a.transform.SetParent(null, false);
                    a.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(a.gameObject);
                    mag.rounds++; n++;
                }
                Sound.Play("gunloadshell", item.transform.position);
                Plugin.Log.LogInfo("[Bandolier] loaded " + n + " rounds, magazine " + mag.rounds + "/" + mag.maxRounds);
                return item.transform.parent == null; // came loose (e.g. dragged out of the bandolier itself): put it back

            }
            catch (Exception e) { Plugin.Log.LogWarning("[Bandolier] fill: " + e.Message); return true; }
        }
    }

    // ---------- Reinforced bandolier ----------
    internal static class BandolierPlus
    {
        public const string Id = "reinforcedbandolier";
        internal static ConfigEntry<float> Capacity;
        internal static bool Chinese { get { return Lang.Chinese; } }
        internal static string Name { get { return Chinese ? "强化子弹带" : "Reinforced Bandolier"; } }
        internal static string Desc
        {
            get
            {
                return Chinese ? "加缝了帆布弹袋的子弹带，能装更多子弹和弹匣。"
                               : "A bandolier with extra canvas pockets sewn on. Holds more rounds and magazines.";
            }
        }

        internal static void Register(ConfigFile cfg)
        {
            Capacity = cfg.Bind("ReinforcedBandolier", "Capacity", 18f, "Capacity of the reinforced bandolier. / 强化子弹带容量");
            var en = cfg.Bind("ReinforcedBandolier", "Enabled", true, "Add the reinforced bandolier and its recipe. / 添加强化子弹带及配方");
            if (!en.Value) return;
            GameObject prefab = Resources.Load<GameObject>("bandolier");
            float perItem = 1f; string[] tags = new[] { "bullet" };
            Sprite icon = null; var worn = new Dictionary<string, Sprite>();
            Color tint = new Color(0.72f, 0.82f, 0.55f);
            if (prefab != null)
            {
                Container c = prefab.GetComponent<Container>();
                if (c != null)
                {
                    perItem = c.maxWeightPerItem;
                    if (c.tagRestriction != null && c.tagRestriction.Length > 0) tags = c.tagRestriction;
                    Plugin.Log.LogInfo("[Bandolier+] vanilla bandolier: max " + c.maxWeight + ", per item " + c.maxWeightPerItem + ", tags " + string.Join(",", tags));
                }
                SpriteRenderer sr = prefab.GetComponent<SpriteRenderer>();
                if (sr != null) icon = Tint.Sprite(sr.sprite, tint, Id);
                Wearable w = prefab.GetComponent<Wearable>();
                if (w != null && w.secondaryLimbs != null && w.secondaryLimbSprites != null)
                    for (int i = 0; i < Math.Min(w.secondaryLimbs.Length, w.secondaryLimbSprites.Length); i++)
                        if (!string.IsNullOrEmpty(w.secondaryLimbs[i]) && w.secondaryLimbSprites[i] != null)
                            worn[w.secondaryLimbs[i]] = Tint.Sprite(w.secondaryLimbSprites[i], tint, Id + "_" + w.secondaryLimbs[i]);
            }
            var tagList = new List<string>(tags); if (!tagList.Contains(BandolierMags.Tag)) tagList.Add(BandolierMags.Tag);
            var info = new CustomItemInfo
            {
                fullName = "Reinforced Bandolier",
                description = "A bandolier with extra canvas pockets sewn on.",
                category = "container",
                slotRotation = 0f,
                wearable = true,
                wearableCanBeHeld = true,
                desiredWearLimb = "UpTorso",
                wearSlotId = "bandolier",
                wearableVisualOffset = 8,
                weight = 0.35f,
                decayMinutes = 300f,
                decayInfo = 7,
                destroyAtZeroCondition = true,
                value = 30,
                usable = false,
                usableOnLimb = false,
                rec = new Recognition(8),
                Icon = icon,
                MultiWornSprites = worn,
                Container = new ContainerProperties
                {
                    Capacity = Capacity.Value,
                    MaxWeightPerItem = Mathf.Max(perItem, 0.05f),
                    EncumbranceReduction = 1f,
                    TagRestriction = tagList.ToArray()
                },
                SpawnFrequency = 0,
                MetamorphicDrop = false
            };
            info.CustomData["lootTheme"] = "utility";
            ItemRegistry.Register(Id, info);

            var items = new List<RecipeItem>();
            Action<string> add = id => items.Add(new RecipeItem(0f) { specific = true, specificId = id });
            add("bandolier"); add("canvas"); add("canvas"); add("rope");
            items.Add(new RecipeItem(0f) { quality = new CraftingQuality("cutting", 1f), destroyItem = false });
            RecipeRegistry.Register(new Recipe
            {
                INT = 8,
                category = Recipes.RecipeCategory.Utilities,
                result = new RecipeResult { id = Id, amount = 1, isLiquid = false, resultCondition = 1f },
                items = items
            });
            Plugin.Log.LogInfo("[Bandolier+] registered, capacity " + Capacity.Value);
        }

        internal static void RefreshText()
        {
            ItemInfo i;
            if (Item.GlobalItems != null && Item.GlobalItems.TryGetValue(Id, out i)) { i.fullName = Name; i.description = Desc; }
        }
    }

    // QoL Unknown's inventory sort and quick stash: send rounds and magazines to the bandolier first,
    // and keep everything else out of it.
    internal static class QoLSortAmmo
    {
        private static Type modelT, infoT;
        internal static void Apply(Harmony h)
        {
            try
            {
                Type outer = AccessTools.TypeByName("QoL_Unknown.InventorySortPatcher");
                modelT = outer == null ? null : AccessTools.Inner(outer, "InventoryModel");
                infoT = modelT == null ? null : AccessTools.Inner(modelT, "ContainerInfo");
                if (infoT == null) { Plugin.Log.LogInfo("[Sort] QoL inventory sort not found."); return; }
                h.Patch(AccessTools.Method(infoT, "CanFit"), postfix: new HarmonyMethod(typeof(QoLSortAmmo), nameof(CanFitPostfix)));
                h.Patch(AccessTools.Method(modelT, "BuildPlan"), postfix: new HarmonyMethod(typeof(QoLSortAmmo), nameof(PlanPostfix)));
                Type qs = AccessTools.TypeByName("QoL_Unknown.QuickStashPatcher");
                var sp = qs == null ? null : AccessTools.Method(qs, "StashPriority");
                if (sp != null) h.Patch(sp, postfix: new HarmonyMethod(typeof(QoLSortAmmo), nameof(StashPrioPostfix)));
                Plugin.Log.LogInfo("[Sort] QoL inventory sort hooked (ammo -> bandolier).");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Sort] hook failed: " + e.Message); }
        }
        private static bool IsBandolier(Container c)
        {
            if (c == null) return false;
            Item o = c.GetComponent<Item>();
            return o != null && o.id != null && o.id.IndexOf("bandolier", StringComparison.OrdinalIgnoreCase) >= 0;
        }
        private static bool IsAmmo(Item it) { return it != null && it.GetComponent<AmmoScript>() != null; }

        private static void StashPrioPostfix(Container container, ref int __result) { try { if (IsBandolier(container)) __result = 0; } catch { } }
        private static void CanFitPostfix(object __instance, Item item, ref bool __result)
        {
            try
            {
                var tr = Traverse.Create(__instance);
                Container c = tr.Property("Container").GetValue<Container>();
                if (!IsBandolier(c) || item == null) return;
                if (!IsAmmo(item)) { __result = false; return; }
                if (!__result) __result = tr.Property("RemainingWeight").GetValue<float>() >= item.totalWeight;
            }
            catch { }
        }
        private static void PlanPostfix(object __instance)
        {
            try
            {
                var tm = Traverse.Create(__instance);
                var infos = tm.Property("Containers").GetValue() as System.Collections.IList;
                var places = tm.Field("placements").GetValue() as System.Collections.IList;
                if (infos == null || places == null) return;
                object band = null;
                foreach (object i in infos) if (IsBandolier(Traverse.Create(i).Property("Container").GetValue<Container>())) { band = i; break; }
                if (band == null) return;
                Container bc = Traverse.Create(band).Property("Container").GetValue<Container>();
                MethodInfo canFit = AccessTools.Method(infoT, "CanFit");
                MethodInfo assign = AccessTools.Method(modelT, "Assign");
                MethodInfo infoFor = AccessTools.Method(modelT, "InfoFor");
                MethodInfo release = AccessTools.Method(infoT, "Release"), reserve = AccessTools.Method(infoT, "Reserve");
                int moved = 0;
                foreach (object p in places)
                {
                    var tp = Traverse.Create(p);
                    Item it = tp.Field("Item").GetValue<Item>();
                    if (!IsAmmo(it) || tp.Field("TargetContainer").GetValue<Container>() == bc) continue;
                    if (!(bool)canFit.Invoke(band, new object[] { it })) continue;
                    // undo the earlier assignment so the planner's bookkeeping stays right
                    Container src = tp.Field("SourceContainer").GetValue<Container>(), old = tp.Field("TargetContainer").GetValue<Container>();
                    int oldSlot = tp.Field("TargetSlot").GetValue<int>();
                    if (tp.Field("Assigned").GetValue<bool>() && (old != src || oldSlot != tp.Field("SourceSlot").GetValue<int>()))
                    {
                        object oi = infoFor.Invoke(__instance, new object[] { old }), si = infoFor.Invoke(__instance, new object[] { src });
                        if (oi != null) release.Invoke(oi, new object[] { it });
                        if (si != null) reserve.Invoke(si, new object[] { it });
                        var owners = tm.Field("slotOwner").GetValue() as object[];
                        if (owners != null && oldSlot >= 0 && oldSlot < owners.Length && owners[oldSlot] == p) owners[oldSlot] = null;
                    }
                    assign.Invoke(__instance, new object[] { p, band, -1 });
                    moved++;
                }
                if (moved > 0) Plugin.Log.LogInfo("[Sort] " + moved + " ammo items planned into the bandolier");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Sort] plan: " + e.Message); }
        }
    }

}
