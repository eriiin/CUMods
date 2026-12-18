using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using YuCU.Shared;

namespace YuCU.GearVisibility
{
    [BepInPlugin(Guid, "CU Gear Visibility", "1.0.0")]
    [BepInProcess("CasualtiesUnknown.exe")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "yu.cu.gearvisibility";
        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            Visibility.Bind(Config);
            gameObject.AddComponent<Visibility>();
            Log.LogInfo("CU Gear Visibility loaded.");
        }
    }

    // =====================================================================
    // Equipment visibility (F8 window)
    // =====================================================================
    internal class Visibility : MonoBehaviour
    {
        internal static ConfigEntry<KeyboardShortcut> Key;
        internal static ConfigEntry<string> Hidden;        // hidden body parts (wear:<slot> / carry:<slot index>)
        internal static ConfigEntry<string> LegacyHidden;  // old per-item list, converted once
        private static HashSet<string> hiddenSet = new HashSet<string>();
        private static HashSet<string> legacySet = new HashSet<string>();
        private readonly Dictionary<Renderer, bool> disabled = new Dictionary<Renderer, bool>();
        private bool show;
        private Rect win = new Rect(60, 60, 430, 440);
        private Vector2 scroll;

        internal static void Bind(ConfigFile cfg)
        {
            Key = cfg.Bind("Display", "ToggleWindowKey", new KeyboardShortcut(KeyCode.F8), "Open/close the equipment display window. / 打开或关闭装备显示窗口的按键");
            Hidden = cfg.Bind("Display", "HiddenParts", "", "Body parts whose gear is not drawn (comma separated, e.g. wear:back, carry:0). / 隐藏装备的部位（逗号分隔）");
            LegacyHidden = cfg.Bind("Display", "HiddenItems", "", "Old per-item list from earlier versions; converted to parts automatically. / 旧版按物品隐藏的列表，会自动转换为部位");
            Load();
            foreach (var p in (LegacyHidden.Value ?? "").Split(',')) { var t = p.Trim(); if (t.Length > 0) legacySet.Add(t); }
        }

        private static void Load()
        {
            hiddenSet = new HashSet<string>();
            foreach (var p in (Hidden.Value ?? "").Split(',')) { var t = p.Trim(); if (t.Length > 0) hiddenSet.Add(t); }
        }

        private static void Save() { Hidden.Value = string.Join(",", new List<string>(hiddenSet).ToArray()); }

        private int lastToggleFrame = -1;
        private bool guiArmed = true;
        private int toggleLogs;

        private void Toggle(string via)
        {
            if (lastToggleFrame == Time.frameCount) return;
            lastToggleFrame = Time.frameCount;
            show = !show;
            if (toggleLogs++ < 20) Plugin.Log.LogInfo("[Display] window " + (show ? "opened" : "closed") + " via " + via);
        }

        private void Update()
        {
            try
            {
                // plain key check (ignores held Shift/Ctrl/Alt, unlike KeyboardShortcut.IsDown)
                KeyCode k = Key.Value.MainKey;
                if (k != KeyCode.None && Input.GetKeyDown(k)) Toggle("Input");
            }
            catch (Exception e) { if (toggleLogs++ < 20) Plugin.Log.LogWarning("[Display] key check failed: " + e.Message); }
        }

        // Only touch extra objects that belong to the item: wearable extensions on limbs, or free-floating
        // mod meshes (charms/chains). Never anything that is or contains a body, limb or another item.
        private static bool SafeExtra(GameObject go)
        {
            if (go.GetComponent<WearableExtension>() != null) return go.GetComponentInChildren<Limb>(true) == null && go.GetComponentInChildren<Item>(true) == null;
            if (go.GetComponentInParent<Body>() != null || go.GetComponentInParent<Limb>() != null) return false;
            if (go.GetComponentInChildren<Body>(true) != null || go.GetComponentInChildren<Limb>(true) != null || go.GetComponentInChildren<Item>(true) != null) return false;
            return true;
        }

        private readonly Dictionary<Item, List<Renderer>> cache = new Dictionary<Item, List<Renderer>>();
        private float cacheTime;

        private List<Renderer> Cached(Item it)
        {
            List<Renderer> l;
            if (!cache.TryGetValue(it, out l))
            {
                l = new List<Renderer>();
                try { foreach (var r in RenderersOf(it)) if (r != null && !l.Contains(r)) l.Add(r); } catch { }
                cache[it] = l;
            }
            return l;
        }

        private static IEnumerable<Renderer> RenderersOf(Item item)
        {
            foreach (var r in item.GetComponentsInChildren<Renderer>(true)) yield return r;
            // renderers held by mod scripts outside the item hierarchy (e.g. Tails Trinkets charms / chains)
            foreach (var mb in item.GetComponents<MonoBehaviour>())
            {
                if (mb == null) continue;
                foreach (var f in mb.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    Type ft = f.FieldType;
                    if (typeof(Renderer).IsAssignableFrom(ft))
                    {
                        var r = f.GetValue(mb) as Renderer; if (r != null) yield return r;
                    }
                    else if (ft == typeof(GameObject))
                    {
                        var go = f.GetValue(mb) as GameObject;
                        if (go != null && !go.transform.IsChildOf(item.transform) && SafeExtra(go)) foreach (var r in go.GetComponentsInChildren<Renderer>(true)) yield return r;
                    }
                    else if (ft == typeof(GameObject[]))   // e.g. Wearable.secondaryObjects: extra sprites on other limbs (scuba mask, hoodie sleeves...)
                    {
                        var arr = f.GetValue(mb) as GameObject[];
                        if (arr != null) foreach (var go in arr) if (go != null && SafeExtra(go)) foreach (var r in go.GetComponentsInChildren<Renderer>(true)) yield return r;
                    }
                    else if (ft.IsArray && typeof(Renderer).IsAssignableFrom(ft.GetElementType()))
                    {
                        var arr = f.GetValue(mb) as Renderer[];
                        if (arr != null) foreach (var r in arr) if (r != null) yield return r;
                    }
                }
            }
        }

        internal struct Part { public string Key; public string Label; public Item Item; public bool Worn; }

        private static readonly Dictionary<string, string> WearNames = new Dictionary<string, string>
        {
            {"hat","头部"},{"eyes","眼部"},{"blindfold","眼罩"},{"balaclava","面罩"},{"mouth","嘴部（穿戴）"},{"neck","颈部"},
            {"torso","上身"},{"torsofront","胸前"},{"outertorso","外套"},{"torsoarmor","胸甲"},{"torsopump","自动泵"},{"torsoliquid","胸前水袋"},
            {"arms","手臂"},{"hands","手部"},{"wraps","裹布"},{"belt","腰带"},{"bandolier","子弹带"},
            {"thigh","大腿"},{"thighback","大腿后侧"},{"knees","膝盖"},{"feet","脚部"},
            {"back","背部（容器）"},{"backjet","背部（喷气背包）"},{"backscuba","背部（潜水装备）"},
            {"tail","尾巴"},{"tailclip","尾夹"},{"tail_container","尾巴·容器"},{"tail_device","尾巴·仪器"},
            {"tail_deco","尾巴·装饰"},{"tail_crystal","尾巴·水晶"},{"tail_light","尾巴·灯"},
        };

        private static string WearLabel(string slot, bool zh)
        {
            string n;
            if (zh && slot != null && WearNames.TryGetValue(slot, out n)) return n;
            return string.IsNullOrEmpty(slot) ? "?" : slot;
        }

        // One entry per body part: each worn slot, then each carrying slot (hands, mouth, back).
        private static List<Part> Parts(Body body, bool zh)
        {
            var list = new List<Part>();
            if (body == null) return list;
            var used = new HashSet<string>();
            try
            {
                foreach (Item w in body.GetAllWearables())
                {
                    if (w == null) continue;
                    string slot = w.Stats != null ? w.Stats.wearSlotId : null;
                    string key = "wear:" + (slot ?? w.id), k = key; int n = 2;
                    while (!used.Add(k)) k = key + "#" + (n++);
                    list.Add(new Part { Key = k, Label = WearLabel(slot, zh), Item = w, Worn = true });
                }
            }
            catch { }
            try
            {
                int back = 0;
                for (int i = 0; i < body.slots.Length; i++)
                {
                    InventorySlot s = body.slots[i];
                    string label;
                    if (s != null && s.isHand) label = zh ? (s.isMainHand ? "主手" : "副手") : (s.isMainHand ? "Main hand" : "Off hand");
                    else if (s != null && s.limb != null && s.limb.isHead) label = zh ? "嘴" : "Mouth";
                    else { back++; label = zh ? ("背部携带 " + back) : ("Back " + back); }
                    Item it = body.GetItem(i);
                    if (it == null) continue;
                    bool dup = false; foreach (var p in list) if (p.Item == it) { dup = true; break; }
                    if (dup) continue;
                    list.Add(new Part { Key = "carry:" + i, Label = label, Item = it, Worn = false });
                }
            }
            catch { }
            return list;
        }

        private void LateUpdate()
        {
            if (hiddenSet.Count == 0 && disabled.Count == 0 && legacySet.Count == 0) return;
            if (Time.unscaledTime - cacheTime > 0.5f) { cache.Clear(); cacheTime = Time.unscaledTime; } // re-scan at most twice a second
            Body body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
            var keep = new HashSet<Renderer>();
            List<Part> parts = body != null ? Parts(body, true) : null;
            if (parts != null && parts.Count > 0 && legacySet.Count > 0)
            {
                // one-time conversion of the old per-item list to the parts currently holding those items
                foreach (var p in parts) if (legacySet.Contains(p.Item.id)) hiddenSet.Add(p.Key);
                legacySet.Clear(); LegacyHidden.Value = ""; Save();
            }
            if (parts != null && hiddenSet.Count > 0)
            {
                    foreach (var p in parts)
                    {
                        Item it = p.Item;
                        if (it == null || !hiddenSet.Contains(p.Key)) continue;
                        foreach (var r in Cached(it))
                        {
                            if (r == null) continue;
                            if (r.enabled) { r.enabled = false; if (!disabled.ContainsKey(r)) disabled[r] = true; }
                            if (disabled.ContainsKey(r)) keep.Add(r);
                        }
                    }
            }
            if (disabled.Count > 0)
            {
                var drop = new List<Renderer>();
                foreach (var r in disabled.Keys) if (!keep.Contains(r)) drop.Add(r);
                foreach (var r in drop) { if (r != null && !StoredAway(r)) r.enabled = true; disabled.Remove(r); }
            }
        }

        // True if the renderer belongs to an item that now sits inside a container whose contents are not drawn.
        private static bool StoredAway(Renderer r)
        {
            try
            {
                Item it = r.GetComponentInParent<Item>();
                if (it == null) return false;
                Transform p = it.transform.parent;
                Container c = p != null ? p.GetComponent<Container>() : null;
                return c != null && !c.itemsVisible;
            }
            catch { return false; }
        }

        private static string NameOf(Item it)
        {
            string n = null;
            try { n = Locale.GetItem(it.id); } catch { }
            if (string.IsNullOrEmpty(n) || n == it.id) n = it.Stats != null ? it.Stats.fullName : it.id;
            return n;
        }

        private void OnGUI()
        {
            // backup path: IMGUI keyboard event, in case the legacy Input API misses the key
            Event ev = Event.current;
            if (ev != null && ev.keyCode != KeyCode.None && ev.keyCode == Key.Value.MainKey)
            {
                if (ev.type == EventType.KeyUp) guiArmed = true;               // ignore OS key-repeat while held
                else if (ev.type == EventType.KeyDown && guiArmed) { guiArmed = false; Toggle("GUI"); }
            }
            if (!show) return;
            win = GUILayout.Window(0x5A17, win, Draw, Lang.Chinese ? "装备显示（F8 关闭）" : "Equipment display (F8 to close)");
        }

        private void Draw(int id)
        {
            bool zh = Lang.Chinese;
            Body body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
            List<Part> parts = Parts(body, zh);
            scroll = GUILayout.BeginScrollView(scroll);
            if (parts.Count == 0) GUILayout.Label(zh ? "身上没有装备" : "Nothing worn or carried");
            else
            {
                bool wornHeader = false, carryHeader = false;
                foreach (var p in parts)
                {
                    if (p.Worn && !wornHeader) { wornHeader = true; GUILayout.Label(zh ? "— 穿戴部位 —" : "— Worn —"); }
                    if (!p.Worn && !carryHeader) { carryHeader = true; GUILayout.Label(zh ? "— 手上、嘴上和背部携带 —" : "— Carried (hands, mouth, back) —"); }
                    bool hidden = hiddenSet.Contains(p.Key);
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(p.Label + "：" + NameOf(p.Item), GUILayout.Width(290));
                    if (GUILayout.Button(hidden ? (zh ? "已隐藏" : "Hidden") : (zh ? "显示中" : "Shown"), GUILayout.Width(90)))
                    {
                        if (hidden) hiddenSet.Remove(p.Key); else hiddenSet.Add(p.Key);
                        Save();
                    }
                    GUILayout.EndHorizontal();
                }
            }
            GUILayout.EndScrollView();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(zh ? "全部隐藏" : "Hide all"))
            {
                foreach (var p in parts) hiddenSet.Add(p.Key);
                Save();
            }
            if (GUILayout.Button(zh ? "全部显示" : "Show all")) { hiddenSet.Clear(); Save(); }
            GUILayout.EndHorizontal();
            GUI.DragWindow();
        }
    }
}
