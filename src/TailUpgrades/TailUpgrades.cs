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

namespace YuCU.TailUpgrades
{
    [BepInPlugin(Guid, "CU Tail Upgrades", "1.0.0")]
    [BepInDependency("net.cucorelib", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("com.gouxi.tailstrinkets", BepInDependency.DependencyFlags.HardDependency)]
    [BepInProcess("CasualtiesUnknown.exe")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "yu.cu.tailupgrades";
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> AlwaysShowRecipes;

        private void Awake()
        {
            Log = Logger;
            Tint.Log = Logger;
            TailUpgrades.Bind(Config);
            AlwaysShowRecipes = Config.Bind("TailUpgrades", "RecipesAlwaysVisible", true, "Always list the advanced tail recipes in the crafting menu, whatever your INT. / 高级尾巴配方无视智力始终显示");
            if (TailUpgrades.Enabled.Value)
            {
                try { TailUpgrades.Register(); } catch (Exception e) { Log.LogError("Tail upgrades registration failed: " + e); }
            }
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
            Log.LogInfo("CU Tail Upgrades loaded.");
        }
    }

    [HarmonyPatch(typeof(Item), "SetupItems")]
    internal static class TailTextOnSetup
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix() { try { TailUpgrades.RefreshText(); } catch { } }
    }

    [HarmonyPatch(typeof(Locale), "LoadLanguage")]
    internal static class TailTextOnLanguage
    {
        private static void Postfix() { try { TailUpgrades.RefreshText(); } catch { } }
    }

    [HarmonyPatch(typeof(Locale), "GetItem")]
    internal static class TailLocalePatch
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(string str, ref string __result)
        {
            string t;
            if (TailUpgrades.TryText(str, out t)) { __result = t; return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(Recipes), "SetUpRecipes")]
    internal static class TailRecipesVisible
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try
            {
                if (!Plugin.AlwaysShowRecipes.Value || Recipes.recipes == null) return;
                foreach (Recipe r in Recipes.recipes)
                    if (r != null && r.result != null && TailUpgrades.Ids.Contains(r.result.id)) r.specialKnown = true;
            }
            catch { }
        }
    }

    // The advanced tail grav bag: no weight while powered, and it can blow up when the battery dies.
    [HarmonyPatch(typeof(Container), "GetEncumberance")]
    internal static class TailGravEncumbrance
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Container __instance, ref float __result)
        {
            try
            {
                Item item = __instance.GetComponent<Item>();
                if (item == null || item.id != TailUpgrades.GravId) return;
                bool charged = item.battery != null && item.battery.hasCharge;
                __result = charged ? 0f : __instance.GetHoldingWeight();
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Item), "Update")]
    internal static class TailGravUpdate
    {
        private static void Postfix(Item __instance)
        {
            if (__instance == null || __instance.id != TailUpgrades.GravId) return;
            try
            {
                BatteryItem bat = __instance.battery;
                Container c = __instance.container;
                if (c != null) c.encumberanceMult = (bat != null && bat.hasCharge) ? 0f : 1f;
                if (bat != null && bat.hasBattery && __instance.condition <= 0.005f && WorldGeneration.world != null && WorldGeneration.world.biomeDepth != 11)
                {
                    WorldGeneration.CreateExplosion(new ExplosionParams { position = __instance.transform.position, disfigureChance = 0.15f });
                    UnityEngine.Object.Destroy(__instance.gameObject);
                }
            }
            catch { }
        }
    }

    // =====================================================================
    // Advanced tail containers
    // =====================================================================
    internal static class TailUpgrades
    {
        public const string GravId = "advtailbeltgravbag";
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> CapMult, GravLifeMult, SpawnFreq;
        internal static readonly HashSet<string> Ids = new HashSet<string>();
        private static readonly Dictionary<string, string[]> Text = new Dictionary<string, string[]>(); // id -> zhName, enName, zhDesc, enDesc
        internal static readonly HashSet<string> CharmIds = new HashSet<string>();

        internal static void Bind(ConfigFile cfg)
        {
            Enabled = cfg.Bind("TailUpgrades", "Enabled", true, "Add advanced versions of the Tails Trinkets containers. / 加入高级尾巴容器");
            CapMult = cfg.Bind("TailUpgrades", "CapacityMult", 3f, "Capacity multiplier over the original tail container. / 容量为原版尾巴容器的倍数");
            GravLifeMult = cfg.Bind("TailUpgrades", "GravBagBatteryLifeMult", 3f, "Advanced tail grav bag battery lasts this many times longer than the Tails Trinkets one. / 高级尾巴重力袋续航为模组尾巴重力袋的倍数");
            SpawnFreq = cfg.Bind("TailUpgrades", "LootSpawnFrequency", 0f, "Loot weight for advanced tail items (0 = craft only). / 地图刷出权重，0 为只能制作");
        }

        // Advanced versions are recoloured at runtime from the installed Tails Trinkets art (steel-blue look).
        internal static readonly Color Mul = new Color(0.7f, 0.85f, 1.15f), Add = new Color(0.02f, 0.03f, 0.08f);
        internal static Sprite Recolour(Sprite s, string name) { return s == null ? null : Tint.Sprite(s, Mul, Add, name); }

        private static readonly MethodInfo CloneM = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);
        private static T Clone<T>(T o) where T : class { return o == null ? null : (T)CloneM.Invoke(o, null); }

        private static RecipeItem Spec(string id) { return new RecipeItem(0f) { specific = true, specificId = id }; }
        private static RecipeItem Tool(string q) { return new RecipeItem(0f) { quality = new CraftingQuality(q, 1f), destroyItem = false }; }
        private static RecipeItem Liquid(string id, float ml) { return new RecipeItem(ml) { specific = true, specificId = id, isLiquid = true }; }

        private static void Make(string baseId, string newId, string zh, string en, string zhDsc, string enDsc,
            bool charm, int INT, List<RecipeItem> items, Action<CustomItemInfo> tweak)
        {
            CustomItemInfo b;
            if (!ItemRegistry.TryGetCustomInfo(baseId, out b) || b == null) { Plugin.Log.LogWarning("Tail base item not found: " + baseId); return; }
            CustomItemInfo n = Clone(b);
            n.fullName = en; n.description = enDsc;
            n.Container = Clone(b.Container);
            n.Battery = Clone(b.Battery);
            n.CustomData = b.CustomData == null ? new Dictionary<string, object>() : new Dictionary<string, object>(b.CustomData);
            n.SpawnComponents = b.SpawnComponents == null ? new List<string>() : new List<string>(b.SpawnComponents);
            n.MultiWornSprites = b.MultiWornSprites == null ? new Dictionary<string, Sprite>() : new Dictionary<string, Sprite>(b.MultiWornSprites);
            n.weight = b.weight * 1.25f;
            n.value = (int)(b.value * 2.5f);
            n.wearSlotId = b.wearSlotId;   // CU Slot Tweaks moves these to its tail_container slot when installed
            if (SpawnFreq.Value > 0f) n.FractionalSpawnFrequency = SpawnFreq.Value; else n.SpawnFrequency = 0;
            n.MetamorphicDrop = false;
            if (n.Container != null)
            {
                n.Container.Capacity = b.Container.Capacity * CapMult.Value;
                n.Container.MaxWeightPerItem = b.Container.MaxWeightPerItem * 2f;
            }
            Sprite ic = Recolour(b.Icon, newId); if (ic != null) n.Icon = ic;
            Sprite ws = Recolour(b.WornSprite, newId + "_worn"); if (ws != null) n.WornSprite = ws;
            if (b.MultiWornSprites != null)
                foreach (var kv in b.MultiWornSprites) { Sprite m = Recolour(kv.Value, newId + "_" + kv.Key); if (m != null) n.MultiWornSprites[kv.Key] = m; }
            if (charm) CharmIds.Add(newId);
            if (tweak != null) tweak(n);
            ItemRegistry.Register(newId, n);
            Ids.Add(newId);
            Text[newId] = new[] { zh, en, zhDsc, enDsc };
            items.Insert(0, Spec(baseId));
            RecipeRegistry.Register(new Recipe
            {
                INT = INT,
                category = Recipes.RecipeCategory.Utilities,
                result = new RecipeResult { id = newId, amount = 1, isLiquid = false, resultCondition = 1f },
                items = items
            });
        }

        private static List<RecipeItem> L(params RecipeItem[] a) { return new List<RecipeItem>(a); }
        private static RecipeItem[] N(int n, string id) { var a = new RecipeItem[n]; for (int i = 0; i < n; i++) a[i] = Spec(id); return a; }
        private static List<RecipeItem> Join(params object[] parts)
        {
            var l = new List<RecipeItem>();
            foreach (var p in parts) { if (p is RecipeItem) l.Add((RecipeItem)p); else l.AddRange((RecipeItem[])p); }
            return l;
        }

        internal static void Register()
        {
            const string up = "经过加固改良的版本，容量更大。";
            const string upEn = "An improved, reinforced version with much more room.";
            Make("tailpouch", "advtailpouch", "高级尾巴小袋", "advanced tail pouch", "加固过的尾巴小袋。" + up, "A reinforced tail pouch. " + upEn,
                false, 11,
                Join(Spec("rope"), N(2, "canvas"), Spec("scraptube"), N(2, "string"), Tool("cutting")), null);
            Make("tailmaterialpouch", "advtailmaterialpouch", "高级尾巴材料袋", "advanced tail material pouch", "加固过的尾巴材料袋。" + up, "A reinforced tail material pouch. " + upEn,
                false, 11,
                Join(Spec("canvas"), Spec("rope"), N(2, "woodpanel"), N(2, "string"), Tool("nails"), Tool("hammering")), null);
            Make("tailbelt", "advtailbelt", "高级尾巴工具带", "advanced tail belt", "加固过的尾巴工具带。" + up, "A reinforced tail belt. " + upEn,
                false, 11,
                Join(N(2, "rope"), Spec("woodpanel"), Spec("scraptube"), N(2, "string"), Tool("cutting")), null);
            Make("tailtourniquetmedkit", "advtailtourniquetmedkit", "高级尾巴急救包", "advanced tail medkit", "加固过的尾巴急救包。" + up, "A reinforced tail medkit. " + upEn,
                true, 12,
                Join(N(2, "plasticchunk"), Spec("canvas"), N(2, "string"), Tool("cutting")), null);
            Make("tailfoodbox", "advtailfoodbox", "高级尾巴饭盒", "advanced tail food box", "加固过的尾巴饭盒。" + up, "A reinforced tail food box. " + upEn,
                true, 10,
                Join(N(2, "plasticchunk"), Spec("scrappanel"), Spec("string")), null);
            Make("tailwaterbottle", "advtailwaterbottle", "高级尾巴水瓶", "advanced tail waterbottle", "加固过的尾巴水瓶，能装更多液体。", "A reinforced tail waterbottle that holds a lot more.",
                false, 12,
                Join(N(2, "plasticchunk"), N(2, "string"), Liquid("biochem", 25f)),
                n => { FieldInfo f = AccessTools.Field(n.GetType(), "capacity"); if (f != null) f.SetValue(n, (float)f.GetValue(n) * CapMult.Value); });
            Make("tailbeltgravbag", GravId, "高级尾巴重力袋", "advanced tail grav bag",
                "经过加固与电路改造的尾巴重力袋，容量更大、耗电更慢。通电时抵消内部物品的重量；电池将要耗尽时依旧有爆炸的风险。",
                "A reinforced, rewired tail grav bag with more room and a slower battery drain. Cancels the weight of its contents while powered, and still risks exploding when the battery dies.",
                true, 15,
                Join(N(3, "bundleofwires"), Spec("titaniumsheet"), Spec("circuitboard"), Spec("processedcopper")),
                n => { n.decayMinutes = n.decayMinutes * Mathf.Max(0.1f, GravLifeMult.Value); if (n.Container != null) n.Container.EncumbranceReduction = 0f; });
            Plugin.Log.LogInfo("Registered " + Ids.Count + " advanced tail containers.");
        }

        internal static bool Chinese { get { return Lang.Chinese; } }

        internal static bool TryText(string key, out string text)
        {
            text = null;
            if (key == null) return false;
            bool dsc = key.EndsWith("dsc");
            string id = dsc ? key.Substring(0, key.Length - 3) : key;
            string[] t;
            if (!Text.TryGetValue(id, out t)) return false;
            text = Chinese ? (dsc ? t[2] : t[0]) : (dsc ? t[3] : t[1]);
            return true;
        }

        internal static void RefreshText()
        {
            if (Item.GlobalItems == null) return;
            foreach (var kv in Text)
            {
                ItemInfo info;
                if (Item.GlobalItems.TryGetValue(kv.Key, out info))
                {
                    info.fullName = Chinese ? kv.Value[0] : kv.Value[1];
                    info.description = Chinese ? kv.Value[2] : kv.Value[3];
                }
            }
        }
    }

    // Recolour the charm after Tails Trinkets has built its charm mesh.
    // Never Harmony-patch a Tails Trinkets method: CUCoreLib's AssetLoader finds embedded sprites through the
    // calling assembly, and a patched method makes that lookup land in the wrong assembly (white squares).
    internal static class CharmSwap
    {
        private static Type attachType;
        private static bool looked;
        private static readonly HashSet<int> done = new HashSet<int>();

        private static readonly Dictionary<Texture, Texture2D> tinted = new Dictionary<Texture, Texture2D>();

        internal static void TryApply(Item item)
        {
            if (item == null || TailUpgrades.CharmIds.Count == 0 || !TailUpgrades.CharmIds.Contains(item.id)) return;
            int key = item.GetInstanceID();
            if (done.Contains(key)) return;
            if (!looked) { looked = true; attachType = AccessTools.TypeByName("TailWearableattachmentScript"); }
            if (attachType == null) { done.Add(key); return; }
            var comp = item.GetComponent(attachType);
            if (comp == null) { done.Add(key); return; }
            var mr = AccessTools.Field(attachType, "meshRenderer")?.GetValue(comp) as MeshRenderer;
            if (mr == null || mr.sharedMaterial == null || mr.sharedMaterial.mainTexture == null) return; // not built yet, try again next frame
            Texture orig = mr.sharedMaterial.mainTexture;
            Texture2D tex;
            if (!tinted.TryGetValue(orig, out tex))
            {
                tex = Tint.Texture(orig, TailUpgrades.Mul, TailUpgrades.Add, "adv_charm_" + orig.name);
                if (tex != null) { tex.filterMode = FilterMode.Point; tex.wrapMode = TextureWrapMode.Repeat; }
                tinted[orig] = tex;
            }
            if (tex != null) mr.material.mainTexture = tex;   // instance material: the plain charm keeps its look
            done.Add(key);
        }
    }

    [HarmonyPatch(typeof(Item), "Update")]
    internal static class CharmSwapOnUpdate
    {
        private static void Postfix(Item __instance)
        {
            try { CharmSwap.TryApply(__instance); } catch { }
        }
    }
}
