using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace YuCU.CrystalGearDecay
{
    [BepInPlugin(Guid, "CU Crystal Gear Decay", "1.0.0")]
    [BepInProcess("CasualtiesUnknown.exe")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "yu.cu.crystalgeardecay";
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("CrystalGear", "OnlyDecayWhenInUse", true,
                "Tail crystal belts decay only while worn, advanced scuba gear only while worn underwater, lanterns not while in a bag. / 晶体制品只在使用时掉耐久");
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
            Log.LogInfo("CU Crystal Gear Decay loaded.");
        }
    }

    // Crystal-powered gear only wears down while it is actually in use:
    //  - tail crystal belts (Tails Trinkets): only while worn on the tail
    //  - advanced scuba gear (oxygen crystal): only while worn AND underwater
    //  - lantern (emissive crystal): not while packed away in a bag
    [HarmonyPatch(typeof(Item), "HandleDecay")]
    internal static class CrystalGearDecayPatch
    {
        private static bool Prefix(Item __instance)
        {
            try
            {
                if (!Plugin.Enabled.Value) return true;
                string id = __instance.id;
                if (string.IsNullOrEmpty(id)) return true;
                bool tailCrystal = id.StartsWith("tailbelt", StringComparison.Ordinal) && id.EndsWith("crystalshard", StringComparison.Ordinal);
                bool scuba = id == "scubadivinggear";
                bool lantern = id == "lantern";
                if (!tailCrystal && !scuba && !lantern) return true;
                if (lantern) return __instance.ParentContainer() == null;
                Body body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
                bool worn = body != null && body.HasWearable(__instance);
                if (tailCrystal) return worn;
                return worn && body.inWater;
            }
            catch { return true; }
        }
    }
}
