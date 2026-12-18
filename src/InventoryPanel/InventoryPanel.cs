using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using YuCU.Shared;

namespace YuCU.InventoryPanel
{
    // Left-side inventory panel shown with the Tab inventory: worn gear by body part (overflow goes to
    // the bottom bar, scrolled linearly), all container contents by category or by container.
    internal class InvPanel : MonoBehaviour
    {
        internal static ConfigEntry<bool> Enabled;
        internal static bool Active;      // panel visible this frame (bottom bar is ours)
        internal static InvPanel Instance;

        private enum Tab { Wear, Category, Containers }
        private Tab tab = Tab.Wear;
        private readonly Dictionary<Tab, float> scroll = new Dictionary<Tab, float>();

        private PlayerCamera cam;
        private RectTransform root, viewport, content, tabBar;
        private readonly List<Button> tabButtons = new List<Button>();
        private readonly List<GameObject> cells = new List<GameObject>();
        private readonly List<GameObject> bottomCells = new List<GameObject>();
        private readonly Dictionary<GameObject, Item> takeable = new Dictionary<GameObject, Item>();
        private TMP_FontAsset font; private Material fontMat;
        private string lastSig = ""; private float sigTimer;
        private int bottomRow; private List<Item> overflow = new List<Item>();
        private bool wasActive;
        private Item pendingTake; private Vector2 downPos;
        private readonly HashSet<string> collapsed = new HashSet<string>();
        private readonly List<KeyValuePair<RectTransform, string>> headers = new List<KeyValuePair<RectTransform, string>>();
        private string pendingHeader;
        private bool forceRebuild, dragTracked, dragFromPanel;
        private readonly Dictionary<GameObject, List<Item>> stacks = new Dictionary<GameObject, List<Item>>();
        private RectTransform popup; private GameObject popupCell; private float popupLeft;
        private bool headerDiag;
        private readonly List<KeyValuePair<RectTransform, Container>> dropHeaders = new List<KeyValuePair<RectTransform, Container>>();

        private const float Pad = 8f, Cell = 66f, Gap = 6f, Header = 26f, TabH = 34f;

        internal static void Bind(ConfigFile cfg)
        {
            Enabled = cfg.Bind("InventoryPanel", "Enabled", true, "Show the left-side inventory panel when the Tab inventory is open. / 打开物品栏时在左侧显示分类面板");
        }

        private static bool Zh { get { return Lang.Chinese; } }

        private void Awake() { Instance = this; }

        // ---------------- visibility ----------------
        private bool ShouldShow()
        {
            if (!Enabled.Value) return false;
            cam = PlayerCamera.main;
            if (cam == null || cam.body == null || cam.mainCanvas == null || cam.radialMenu == null) return false;
            if (Trading) return tradeShow && (cam.containerMenu == null || !cam.containerMenu.activeSelf) && !PauseHandler.paused;
            if (!cam.radialOpen || cam.radialMenu.localScale.x < 0.5f) return false;
            if (cam.woundView != null && cam.woundView.activeSelf) return false;
            if (cam.craftingPanel != null && cam.craftingPanel.activeSelf) return false;
            if (PauseHandler.paused) return false;
            return true;
        }

        private bool Trading { get { return cam != null && cam.tradeMenu != null && cam.tradeMenu.activeSelf; } }
        private bool tradeShow;            // trade screen: panel shown in place of the radial
        private RectTransform tradeToggle; private TextMeshProUGUI tradeToggleText;
        private CanvasGroup radialGroup;

        private bool hooked;
        private void LateUpdate()
        {
            try { UpdateTradeToggle(); } catch (Exception e) { Plugin.Log.LogWarning("[InvPanel] trade toggle: " + e.Message); }
            if (!hooked && Plugin.HarmonyInst != null && Time.frameCount > 60) { hooked = true; QoLCarouselBlock.Apply(Plugin.HarmonyInst); }
            bool show;
            try { show = ShouldShow(); } catch { show = false; }
            Active = show;
            try
            {
                if (show)
                {
                    if (root == null) BuildFrame();
                    if (root == null) { Active = false; return; }
                    root.gameObject.SetActive(true);
                    LayoutFrame();
                    HandleInput();
                    sigTimer -= Time.unscaledDeltaTime;
                    if (sigTimer <= 0f || !wasActive)
                    {
                        sigTimer = 0.3f;
                        string sig = Signature();
                        if (sig != lastSig && (cam.dragItem == null || forceRebuild)) { lastSig = sig; forceRebuild = false; Rebuild(); }
                    }
                    ApplyScroll();
                    HideVanillaBottom();
                }
                else if (wasActive)
                {
                    if (root != null) root.gameObject.SetActive(false);
                    ClearBottom();
                    lastSig = "";
                    try { if (cam != null) cam.UpdateWearables(); } catch { }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[InvPanel] " + e); }
            try
            {
                // in trade, the panel replaces the radial: hide the radial without fighting the game's own layout code
                if (cam != null && cam.radialMenu != null)
                {
                    if (radialGroup == null) radialGroup = cam.radialMenu.GetComponent<CanvasGroup>() ?? cam.radialMenu.gameObject.AddComponent<CanvasGroup>();
                    bool hide = Active && Trading;
                    radialGroup.alpha = hide ? 0f : 1f;
                    radialGroup.blocksRaycasts = !hide;
                    radialGroup.interactable = !hide;
                }
            }
            catch { }
            wasActive = Active;
        }

        private Transform Branch(Transform t)
        {
            while (t != null && t.parent != null && t.parent != cam.mainCanvas.transform) t = t.parent;
            return t != null && t.parent == cam.mainCanvas.transform ? t : null;
        }

        // Tab view: just under the radial's branch (tooltips, drag icon stay above).
        // Trade view: just above the trade screen, whose dimmed backdrop would otherwise cover and block the panel.
        private void PlaceInHierarchy()
        {
            Transform anchor = Trading ? Branch(cam.tradeMenu.transform) : Branch(cam.radialMenu);
            if (anchor == null || anchor == root) return;
            int ai = anchor.GetSiblingIndex(), ri = root.GetSiblingIndex();
            if (Trading)
            {
                if (ri == ai + 1) return;
                root.SetSiblingIndex(ri < ai ? ai : ai + 1);   // ends up right after the trade screen
            }
            else
            {
                if (ri == ai - 1) return;
                root.SetSiblingIndex(ri < ai ? ai - 1 : ai);   // ends up right before the radial branch
            }
        }

        // ---------------- trade toggle button ----------------
        private void UpdateTradeToggle()
        {
            cam = PlayerCamera.main;
            bool want = Enabled.Value && cam != null && cam.mainCanvas != null && Trading && (cam.containerMenu == null || !cam.containerMenu.activeSelf);
            if (!want) { if (tradeToggle != null) tradeToggle.gameObject.SetActive(false); return; }
            if (tradeToggle == null)
            {
                if (font == null && cam.containerText != null) { font = cam.containerText.font; fontMat = cam.containerText.fontSharedMaterial; }
                tradeToggle = NewRect("YuTradeToggle", cam.mainCanvas.transform);
                var img = tradeToggle.gameObject.AddComponent<Image>(); img.color = new Color(0f, 0f, 0f, 0.55f);
                for (int e = 0; e < 4; e++)
                {
                    var edge = NewRect("Edge", tradeToggle);
                    var ei = edge.gameObject.AddComponent<Image>(); ei.color = Color.white; ei.raycastTarget = false;
                    edge.anchorMin = new Vector2(e == 1 ? 1f : 0f, e == 3 ? 1f : 0f);
                    edge.anchorMax = new Vector2(e == 0 ? 0f : 1f, e == 2 ? 0f : 1f);
                    edge.pivot = new Vector2(e == 1 ? 1f : 0f, e == 3 ? 1f : 0f);
                    edge.anchoredPosition = Vector2.zero;
                    edge.sizeDelta = (e < 2) ? new Vector2(3f, 0f) : new Vector2(0f, 3f);
                }
                var btn = tradeToggle.gameObject.AddComponent<Button>();
                btn.transition = Selectable.Transition.None;
                btn.onClick.AddListener(() =>
                {
                    tradeShow = !tradeShow; lastSig = ""; sigTimer = 0f;
                    try { cam.PlayUISound(PlayerCamera.UISoundType.Click); } catch { }
                });
                tradeToggleText = NewText(tradeToggle, "", 18f, TextAlignmentOptions.Center);
                tradeToggleText.overflowMode = TextOverflowModes.Overflow;
                tradeToggleText.rectTransform.anchorMin = Vector2.zero; tradeToggleText.rectTransform.anchorMax = Vector2.one; tradeToggleText.rectTransform.sizeDelta = Vector2.zero;
                tradeToggle.sizeDelta = new Vector2(150f, 40f);
            }
            tradeToggle.gameObject.SetActive(true);
            tradeToggle.SetAsLastSibling();
            tradeToggleText.text = tradeShow ? (Zh ? "返回轮盘" : "Radial") : (Zh ? "分类查看" : "Sorted view");
            // to the left of the weight box above the player's radial
            var cr = cam.mainCanvas.GetComponent<RectTransform>();
            Vector3 c = cr.InverseTransformPoint(cam.radialMenu.position);
            tradeToggle.anchorMin = tradeToggle.anchorMax = new Vector2(0.5f, 0.5f);
            tradeToggle.pivot = new Vector2(1f, 0.5f);
            Vector2 pos = new Vector2(c.x - 140f, 356f);
            if (cam.weightText != null)
            {
                RectTransform box = cam.weightText.rectTransform.parent as RectTransform ?? cam.weightText.rectTransform;
                var corners = new Vector3[4]; box.GetWorldCorners(corners);
                Vector3 left = cr.InverseTransformPoint((corners[0] + corners[1]) * 0.5f);
                if (cam.weightText.gameObject.activeInHierarchy) pos = new Vector2(left.x - 70f, left.y);
            }
            tradeToggle.anchoredPosition = pos;
        }

        // ---------------- frame ----------------
        private void BuildFrame()
        {
            var tmpl = cam.containerText;
            if (tmpl != null) { font = tmpl.font; fontMat = tmpl.fontSharedMaterial; }

            var go = new GameObject("YuInvPanel", typeof(RectTransform), typeof(Image));
            root = go.GetComponent<RectTransform>();
            root.SetParent(cam.mainCanvas.transform, false);
            // draw just below the inventory radial's top-level branch, so tooltips and the drag icon stay on top
            Transform branch = cam.radialMenu;
            while (branch != null && branch.parent != null && branch.parent != cam.mainCanvas.transform) branch = branch.parent;
            if (branch != null && branch.parent == cam.mainCanvas.transform) root.SetSiblingIndex(branch.GetSiblingIndex());
            else root.SetAsFirstSibling();
            root.anchorMin = root.anchorMax = new Vector2(0f, 1f);
            root.pivot = new Vector2(0f, 1f);
            var bg = go.GetComponent<Image>(); bg.color = new Color(0f, 0f, 0f, 0.55f);
            for (int e = 0; e < 4; e++)
            {
                var edge = NewRect("Edge" + e, root);
                var ei = edge.gameObject.AddComponent<Image>(); ei.color = Color.white; ei.raycastTarget = false;
                edge.anchorMin = new Vector2(e == 1 ? 1f : 0f, e == 3 ? 1f : 0f);
                edge.anchorMax = new Vector2(e == 0 ? 0f : 1f, e == 2 ? 0f : 1f);
                edge.pivot = new Vector2(e == 1 ? 1f : 0f, e == 3 ? 1f : 0f);
                edge.anchoredPosition = Vector2.zero;
                edge.sizeDelta = (e < 2) ? new Vector2(3f, 0f) : new Vector2(0f, 3f);
            }

            tabBar = NewRect("Tabs", root);
            tabBar.anchorMin = new Vector2(0f, 1f); tabBar.anchorMax = new Vector2(1f, 1f); tabBar.pivot = new Vector2(0.5f, 1f);
            tabBar.anchoredPosition = new Vector2(0f, -3f); tabBar.sizeDelta = new Vector2(-6f, TabH);
            string[] names = Zh ? new[] { "装备", "按类别", "按容器" } : new[] { "Gear", "By type", "By bag" };
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                var b = NewRect("Tab" + i, tabBar);
                b.anchorMin = new Vector2(i / 3f, 0f); b.anchorMax = new Vector2((i + 1) / 3f, 1f);
                b.offsetMin = Vector2.zero; b.offsetMax = Vector2.zero;
                var img = b.gameObject.AddComponent<Image>(); img.color = new Color(0f, 0f, 0f, 0f);
                var btn = b.gameObject.AddComponent<Button>();
                btn.transition = Selectable.Transition.None;
                btn.onClick.AddListener(() => { tab = (Tab)idx; lastSig = ""; sigTimer = 0f; try { cam.PlayUISound(PlayerCamera.UISoundType.Click); } catch { } });
                var t = NewText(b, names[i], 20f, TextAlignmentOptions.Center);
                t.rectTransform.anchorMin = Vector2.zero; t.rectTransform.anchorMax = Vector2.one; t.rectTransform.sizeDelta = Vector2.zero;
                if (i < 2) Line(b, new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(3f, 0f), new Vector2(1f, 0.5f));   // divider
                var under = Line(b, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 3f), new Vector2(0.5f, 0f)); // bottom edge, hidden on the open tab
                under.name = "Under";
                tabButtons.Add(btn);
            }

            viewport = NewRect("Viewport", root);
            viewport.anchorMin = Vector2.zero; viewport.anchorMax = Vector2.one;
            viewport.offsetMin = new Vector2(Pad, Pad); viewport.offsetMax = new Vector2(-Pad, -(Pad + 3f + TabH));
            viewport.gameObject.AddComponent<RectMask2D>();
            content = NewRect("Content", viewport);
            content.anchorMin = new Vector2(0f, 1f); content.anchorMax = new Vector2(1f, 1f); content.pivot = new Vector2(0.5f, 1f);
            content.anchoredPosition = Vector2.zero; content.sizeDelta = new Vector2(0f, 10f);
        }

        private void LayoutFrame()
        {
            var cr = cam.mainCanvas.GetComponent<RectTransform>();
            float h = cr != null ? cr.rect.height : 1080f;
            float w = cr != null ? cr.rect.width : 1920f;
            PlaceInHierarchy();
            if (Trading)
            {
                // where the radial was: centred on it, from just under the weight box down to the screen bottom
                Vector3 c = cr.InverseTransformPoint(cam.radialMenu.position);
                float topY = 330f;
                root.anchorMin = root.anchorMax = new Vector2(0.5f, 0.5f);
                root.pivot = new Vector2(0.5f, 1f);
                root.anchoredPosition = new Vector2(Mathf.Clamp(c.x, -w * 0.5f + 225f, w * 0.5f - 225f), topY);
                root.sizeDelta = new Vector2(430f, Mathf.Max(300f, topY + h * 0.5f - 16f));
            }
            else
            {
                float top = 108f, bottom = 196f;
                float width = Mathf.Clamp(w * 0.5f - 560f - 14f, 300f, 420f); // stays left of the centred 10-wide bottom bar
                root.anchorMin = root.anchorMax = new Vector2(0f, 1f);
                root.pivot = new Vector2(0f, 1f);
                root.anchoredPosition = new Vector2(12f, -top);
                root.sizeDelta = new Vector2(width, Mathf.Max(300f, h - top - bottom));
            }
            for (int i = 0; i < tabButtons.Count; i++)
            {
                bool on = (int)tab == i;
                tabButtons[i].GetComponent<Image>().color = on ? new Color(0f, 0f, 0f, 0f) : new Color(0f, 0f, 0f, 0.35f);
                var t = tabButtons[i].GetComponentInChildren<TextMeshProUGUI>();
                if (t != null) t.color = on ? Color.white : new Color(0.6f, 0.6f, 0.6f);
                var u = tabButtons[i].transform.Find("Under");
                if (u != null) u.gameObject.SetActive(!on);
            }
        }

        private RectTransform Line(Transform parent, Vector2 aMin, Vector2 aMax, Vector2 size, Vector2 pivot)
        {
            var rt = NewRect("Line", parent);
            var im = rt.gameObject.AddComponent<Image>(); im.color = Color.white; im.raycastTarget = false;
            rt.anchorMin = aMin; rt.anchorMax = aMax; rt.pivot = pivot; rt.anchoredPosition = Vector2.zero; rt.sizeDelta = size;
            return rt;
        }

        private RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            return rt;
        }

        private TextMeshProUGUI NewText(Transform parent, string text, float size, TextAlignmentOptions align)
        {
            var go = new GameObject("Text", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var t = go.AddComponent<TextMeshProUGUI>();
            if (font != null) t.font = font;
            if (fontMat != null) t.fontSharedMaterial = fontMat;
            t.text = text; t.fontSize = size; t.alignment = align; t.color = Color.white;
            t.raycastTarget = false; t.enableWordWrapping = false; t.overflowMode = TextOverflowModes.Ellipsis;
            return t;
        }

        // ---------------- data ----------------
        private static readonly string[][] Groups =
        {
            new[] { "hat", "eyes", "blindfold", "balaclava", "mouth" },
            new[] { "neck", "torso", "torsofront", "outertorso", "torsoarmor", "torsopump", "torsoliquid", "bandolier" },
            new[] { "arms", "hands", "wraps" },
            new[] { "back", "backjet", "backscuba" },
            new[] { "belt", "thigh", "thighback", "knees", "feet" },
            new[] { "tail", "tailclip", "tail_container", "tail_device", "tail_deco", "tail_crystal", "tail_light" },
        };
        private static string GroupName(int g)
        {
            string[] zh = { "头部与面部", "颈部与躯干", "手臂与手部", "背部", "腰、腿与脚", "尾巴", "其他" };
            string[] en = { "Head & face", "Neck & torso", "Arms & hands", "Back", "Waist, legs & feet", "Tail", "Other" };
            return Zh ? zh[g] : en[g];
        }
        private static int GroupOf(string slot, out int order)
        {
            for (int g = 0; g < Groups.Length; g++)
            {
                int i = Array.IndexOf(Groups[g], slot);
                if (i >= 0) { order = i; return g; }
            }
            order = 99; return Groups.Length;
        }

        private List<Item> OrderedWearables()
        {
            var list = cam.body.GetAllWearables().Where(w => w != null).ToList();
            return list.Select(w =>
            {
                int o; string s = w.Stats != null ? w.Stats.wearSlotId : null;
                int g = GroupOf(s, out o);
                return new { w, g, o, n = Name(w) };
            }).OrderBy(x => x.g).ThenBy(x => x.o).ThenBy(x => x.n, StringComparer.Ordinal).ThenBy(x => x.w.GetInstanceID())
              .Select(x => x.w).ToList();
        }

        // every container worn or held, then containers nested inside them
        private List<Container> BodyContainers()
        {
            var res = new List<Container>(); var seen = new HashSet<Container>();
            var roots = new List<Item>();
            roots.AddRange(OrderedWearables());
            for (int i = 0; i < cam.body.slots.Length; i++) { var it = cam.body.GetItem(i); if (it != null && !roots.Contains(it)) roots.Add(it); }
            var queue = new Queue<Item>(roots);
            while (queue.Count > 0)
            {
                Item it = queue.Dequeue();
                Container c = it.GetComponent<Container>();
                if (c == null || !seen.Add(c)) continue;
                res.Add(c);
                foreach (Item child in Contents(c)) if (child.GetComponent<Container>() != null) queue.Enqueue(child);
            }
            return res;
        }

        private static IEnumerable<Item> Contents(Container c)
        {
            for (int i = 0; i < c.transform.childCount; i++)
            {
                Item it = c.transform.GetChild(i).GetComponent<Item>();
                if (it != null) yield return it;
            }
        }

        private static string Name(Item it)
        {
            string n = null;
            try { n = Locale.GetItem(it.id); } catch { }
            if (string.IsNullOrEmpty(n) || n == it.id) n = it.Stats != null && !string.IsNullOrEmpty(it.Stats.fullName) ? it.Stats.fullName : it.id;
            return n;
        }

        // 0 医疗 1 食物饮料 2 材料 3 晶体碎片 4 工具与设备 5 容器 6 服装护具 7 其他
        // Items the generic rules can't place (most are filed under the game's catch-all "custom").
        private static readonly Dictionary<string, int> Fixed = new Dictionary<string, int>
        {
            {"neuralbooster",0},{"helluce",0},{"minifleshrebuilder",0},{"peglimb",0},{"steelprosthesis",0},{"peo",0},
            {"rosepod",1},{"bunchunk",1},{"stonefruitclosed",1},{"stonefruitopen",1},{"ryebulb",1},{"bloodsac",1},{"geofruit",1},
            {"frigiantfruit",1},{"popfruit",1},{"spicevineleaf",1},{"heatfernsponge",1},{"exposedcore",1},{"browncap",1},
            {"funguschunk",1},{"internalorgans",1},{"animalflesh",1},{"cookedanimalflesh",1},{"blobflesh",1},{"cactusflesh",1},{"mushpear",1},
            {"foliage",2},{"dryfoliage",2},{"venomgland",2},{"magazinebase",2},
            {"roselight",4},{"lighter",4},{"firestarter",4},{"drillrepairkit",4},{"liquidcentrifuge",4},{"cryogeniccore",4},{"epda",4},{"campfire",4},
            {"jetpack",6},{"scubadivinggear",6},
            {"plushie",7},{"blueprint",7},
        };

        private static int CategoryOf(Item it)
        {
            ItemInfo s = it.Stats;
            string cat = s != null ? (s.category ?? "") : "";
            if (it.id.IndexOf("crystalshard", StringComparison.OrdinalIgnoreCase) >= 0) return 3;
            int fixedCat;
            if (Fixed.TryGetValue(it.id, out fixedCat)) return fixedCat;
            if (cat == "medical" || cat == "drug" || (s != null && (s.HasTag("medicine") || s.HasTag("dressing")))) return 0;
            if (it.GetComponent<Container>() != null) return 5;
            if (cat == "food" || cat == "water" || (s != null && s.HasTag("fruit")) || it.GetComponent<WaterContainerItem>() != null) return 1;
            if (s != null && s.HasTag("material")) return 2;
            if (cat == "tool" || (s != null && (s.HasTag("tool") || s.HasTag("gun") || s.HasTag("bullet") || s.HasTag("battery") || s.HasTag("belttool")))) return 4;
            if (s != null && s.wearable) return 6;
            if (cat == "utility") return 4;
            if (s != null && s.usableOnLimb) return 0;      // last resort only: tools and materials can also be used on limbs (prosthetic repair)
            return 7;
        }
        private static string CategoryName(int c)
        {
            string[] zh = { "医疗", "食物饮料", "材料", "晶体碎片", "工具与设备", "容器", "服装护具", "其他" };
            string[] en = { "Medical", "Food & drink", "Materials", "Crystal shards", "Tools & gadgets", "Containers", "Clothing & armour", "Other" };
            return Zh ? zh[c] : en[c];
        }

        private string Signature()
        {
            var sb = new StringBuilder();
            sb.Append((int)tab).Append('|').Append(Screen.width).Append('x').Append(Screen.height).Append('|');
            foreach (var w in cam.body.GetAllWearables()) if (w != null) sb.Append(w.GetInstanceID()).Append(',');
            sb.Append('|');
            if (tab != Tab.Wear)
                foreach (var c in BodyContainers())
                {
                    sb.Append(c.GetInstanceID()).Append(':');
                    foreach (var it in Contents(c)) sb.Append(it.GetInstanceID()).Append('.').Append(Mathf.RoundToInt(it.condition * 20f)).Append(',');
                    sb.Append(';');
                }
            return sb.ToString();
        }

        // ---------------- build ----------------
        private void ClearCells()
        {
            ClosePopup();
            stacks.Clear();
            foreach (var g in cells) if (g != null) Destroy(g);
            cells.Clear(); takeable.Clear(); headers.Clear(); dropHeaders.Clear();
        }

        private void Rebuild()
        {
            ClearCells();
            float width = viewport.rect.width;
            int cols = Mathf.Max(1, Mathf.FloorToInt((width + Gap) / (Cell + Gap)));
            float y = 0f;
            overflow = new List<Item>();
            if (tab == Tab.Wear)
            {
                float maxH = viewport.rect.height;
                var wear = OrderedWearables();
                int i = 0;
                while (i < wear.Count)
                {
                    int o; int g = GroupOf(wear[i].Stats != null ? wear[i].Stats.wearSlotId : null, out o);
                    var group = new List<Item>();
                    while (i < wear.Count && GroupOf(wear[i].Stats != null ? wear[i].Stats.wearSlotId : null, out o) == g) group.Add(wear[i++]);
                    if (overflow.Count > 0 || y + Header > maxH) { overflow.AddRange(group); continue; }
                    if (!AddHeader(GroupName(g) + "（" + group.Count + "）", "g" + g, ref y)) continue;
                    int col = 0;
                    foreach (var w in group)
                    {
                        if (col == cols) { col = 0; y += Cell + Gap; }
                        if (y + Cell > maxH) { overflow.Add(w); continue; }
                        AddItem(w, col, y, true, 0);
                        col++;
                    }
                    y += Cell + Gap;
                }
            }
            else
            {
                overflow = OrderedWearables();
                var conts = BodyContainers();
                if (tab == Tab.Category)
                {
                    var byCat = new SortedDictionary<int, List<List<Item>>>();
                    var all = conts.SelectMany(c => Contents(c)).ToList();
                    foreach (var grp in all.GroupBy(it => it.id).OrderBy(g => Name(g.First()), StringComparer.Ordinal))
                    {
                        int cat = CategoryOf(grp.First());
                        List<List<Item>> l;
                        if (!byCat.TryGetValue(cat, out l)) byCat[cat] = l = new List<List<Item>>();
                        l.Add(grp.OrderBy(x => x.condition).ToList());
                    }
                    if (byCat.Count == 0) AddHeader(Zh ? "容器里没有东西" : "Your bags are empty", ref y);
                    foreach (var kv in byCat)
                    {
                        int total = kv.Value.Sum(l => l.Count);
                        if (!AddHeader(CategoryName(kv.Key) + "（" + total + "）", "c" + kv.Key, ref y)) continue;
                        int col = 0;
                        foreach (var l in kv.Value)
                        {
                            if (col == cols) { col = 0; y += Cell + Gap; }
                            var cellGo = AddItem(l[0], col, y, false, l.Count);
                            if (cellGo != null && l.Count > 1) stacks[cellGo] = l;
                            col++;
                        }
                        y += Cell + Gap;
                    }
                }
                else
                {
                    if (conts.Count == 0) AddHeader(Zh ? "身上没有容器" : "No bags", ref y);
                    foreach (var c in conts)
                    {
                        Item owner = c.GetComponent<Item>();
                        string head = (owner != null ? Name(owner) : "?") + "  " + c.GetHoldingWeight().ToString("0.##") + "/" + c.maxWeight.ToString("0.##") + "u";
                        bool open = AddHeader(head, "b" + c.GetInstanceID(), ref y);
                        if (headers.Count > 0) dropHeaders.Add(new KeyValuePair<RectTransform, Container>(headers[headers.Count - 1].Key, c));
                        if (!open) continue;
                        int col = 0; bool any = false;
                        foreach (var it in Contents(c))
                        {
                            if (col == cols) { col = 0; y += Cell + Gap; }
                            AddItem(it, col, y, false, 0);
                            col++; any = true;
                        }
                        if (!any) { var t = NewText(content, Zh ? "（空）" : "(empty)", 17f, TextAlignmentOptions.Left); Place(t.rectTransform, 4f, y, width, 22f); cells.Add(t.gameObject); y += 24f; }
                        else y += Cell + Gap;
                    }
                }
            }
            content.sizeDelta = new Vector2(0f, y + Pad);
            RebuildBottom();
        }

        private void Place(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f); rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -y); rt.sizeDelta = new Vector2(w, h);
        }

        private void AddHeader(string text, ref float y) { AddHeader(text, null, ref y); }

        // key != null: clickable, collapses/expands that section. Returns true when the section is expanded.
        private bool AddHeader(string text, string key, ref float y)
        {
            bool open = key == null || !collapsed.Contains((int)tab + ":" + key);
            if (y > 0f) y += 10f;   // breathing room between sections
            var t = NewText(content, (key == null ? "" : (open ? "- " : "+ ")) + text, 17f, TextAlignmentOptions.MidlineLeft);
            t.overflowMode = TextOverflowModes.Overflow;
            t.color = new Color(0.75f, 0.9f, 1f, 1f);
            Place(t.rectTransform, 2f, y, viewport.rect.width - 4f, Header);
            cells.Add(t.gameObject);
            if (!headerDiag)
            {
                headerDiag = true;
                try
                {
                    t.ForceMeshUpdate();
                    Plugin.Log.LogInfo("[InvPanel] header diag: text='" + t.text + "' chars=" + t.textInfo.characterCount + " visible=" + t.textInfo.characterCount
                        + " rect=" + t.rectTransform.rect + " font=" + (t.font != null ? t.font.name : "null") + " mat=" + (t.fontSharedMaterial != null ? t.fontSharedMaterial.name : "null")
                        + " color=" + t.color + " active=" + t.gameObject.activeInHierarchy + " enabled=" + t.enabled + " canvasAlpha=" + t.canvasRenderer.GetAlpha());
                }
                catch (Exception e) { Plugin.Log.LogInfo("[InvPanel] header diag failed: " + e.Message); }
            }
            if (key != null) headers.Add(new KeyValuePair<RectTransform, string>(t.rectTransform, (int)tab + ":" + key));
            y += Header + 4f;
            return open;
        }

        private GameObject AddItem(Item it, int col, float y, bool worn, int count)
        {
            var cell = NewRect("Cell", content);
            Place(cell, col * (Cell + Gap), y, Cell, Cell);
            cells.Add(cell.gameObject);
            MakeButton(cell, it, worn);
            if (count > 1)
            {
                var t = NewText(cell, "×" + count, 17f, TextAlignmentOptions.TopRight);
                t.rectTransform.anchorMin = Vector2.zero; t.rectTransform.anchorMax = Vector2.one;
                t.rectTransform.offsetMin = new Vector2(2f, 2f); t.rectTransform.offsetMax = new Vector2(-3f, -1f);
                t.fontStyle = FontStyles.Bold;
            }
            return cell.gameObject;
        }

        private void MakeButton(RectTransform cell, Item it, bool worn)
        {
            GameObject b = Instantiate(Resources.Load(worn ? "GraphicWearDropButton" : "ContainerItem")) as GameObject;
            if (b == null) return;
            var brt = b.GetComponent<RectTransform>();
            var holder = NewRect("Scale", cell);
            holder.anchorMin = holder.anchorMax = new Vector2(0.5f, 0.5f); holder.anchoredPosition = Vector2.zero;
            b.transform.SetParent(holder, false);
            float native = Mathf.Max(brt.rect.width, brt.rect.height, 1f);
            holder.localScale = Vector3.one * (Cell / native);
            brt.anchorMin = brt.anchorMax = new Vector2(0.5f, 0.5f); brt.pivot = new Vector2(0.5f, 0.5f); brt.anchoredPosition = Vector2.zero;
            var ib = b.GetComponent<InvButton>();
            ib.refItem = it; ib.UpdateRefs(); ib.UpdateGraphic();
            if (!worn) takeable[b] = it;
        }

        // ---------------- stack pop-out (hover a ×N cell to pick a specific one) ----------------
        private void ClosePopup()
        {
            if (popup != null)
            {
                foreach (var b in popup.GetComponentsInChildren<InvButton>(true)) takeable.Remove(b.gameObject);
                Destroy(popup.gameObject);
            }
            popup = null; popupCell = null;
        }

        private void OpenPopup(GameObject cellGo, List<Item> items)
        {
            ClosePopup();
            var cellRt = cellGo.GetComponent<RectTransform>();
            int cols = Mathf.Min(items.Count, 5);
            int rows = Mathf.CeilToInt(items.Count / (float)cols);
            popup = NewRect("StackPopup", root);
            popup.SetAsLastSibling();
            popup.anchorMin = popup.anchorMax = new Vector2(0f, 1f); popup.pivot = new Vector2(0f, 1f);
            var bgi = popup.gameObject.AddComponent<Image>(); bgi.color = new Color(0f, 0f, 0f, 0.9f);
            for (int e = 0; e < 4; e++)
            {
                var edge = NewRect("Edge", popup);
                var ei = edge.gameObject.AddComponent<Image>(); ei.color = Color.white; ei.raycastTarget = false;
                edge.anchorMin = new Vector2(e == 1 ? 1f : 0f, e == 3 ? 1f : 0f);
                edge.anchorMax = new Vector2(e == 0 ? 0f : 1f, e == 2 ? 0f : 1f);
                edge.pivot = new Vector2(e == 1 ? 1f : 0f, e == 3 ? 1f : 0f);
                edge.anchoredPosition = Vector2.zero;
                edge.sizeDelta = (e < 2) ? new Vector2(2f, 0f) : new Vector2(0f, 2f);
            }
            float w = cols * (Cell + Gap) - Gap + 8f, h = rows * (Cell + Gap) - Gap + 8f;
            popup.sizeDelta = new Vector2(w, h);
            // top-left of the pop-out sits on the stacked cell, so its first item is where the stack was
            Vector3 cellTopLeft = cellRt.TransformPoint(new Vector3(cellRt.rect.xMin, cellRt.rect.yMax, 0f));
            popup.position = cellTopLeft;
            popup.anchoredPosition += new Vector2(-4f, 4f);
            for (int i = 0; i < items.Count; i++)
            {
                var c = NewRect("PopCell", popup);
                c.anchorMin = c.anchorMax = new Vector2(0f, 1f); c.pivot = new Vector2(0f, 1f);
                c.anchoredPosition = new Vector2(4f + (i % cols) * (Cell + Gap), -4f - (i / cols) * (Cell + Gap));
                c.sizeDelta = new Vector2(Cell, Cell);
                MakeButton(c, items[i], false);
            }
            popupCell = cellGo; popupLeft = 0f;
        }

        private void UpdatePopup()
        {
            if (cam.dragItem != null) return;                 // never pull it away mid-drag
            bool overPopup = popup != null && Over(popup);
            GameObject hoverCell = null;
            if (!overPopup)
                foreach (var kv in stacks)
                    if (kv.Key != null && Over(kv.Key.GetComponent<RectTransform>()) && Over(viewport)) { hoverCell = kv.Key; break; }
            if (hoverCell != null && hoverCell != popupCell) { OpenPopup(hoverCell, stacks[hoverCell].Where(x => x != null).OrderBy(x => x.condition).ToList()); return; }
            if (popup != null)
            {
                if (overPopup || hoverCell == popupCell) popupLeft = 0f;
                else { popupLeft += Time.unscaledDeltaTime; if (popupLeft > 0.35f) ClosePopup(); }
            }
        }

        // ---------------- bottom bar (overflow, linear scroll) ----------------
        private void ClearBottom()
        {
            foreach (var g in bottomCells) if (g != null) Destroy(g);
            bottomCells.Clear();
        }

        private void RebuildBottom()
        {
            ClearBottom();
            if (cam.wearPopulate == null) return;
            int rows = Mathf.CeilToInt(overflow.Count / 10f);
            bottomRow = Mathf.Clamp(bottomRow, 0, Mathf.Max(0, rows - 2));
            int start = bottomRow * 10, end = Mathf.Min(overflow.Count, start + 20);
            for (int i = start; i < end; i++)
            {
                GameObject b = Instantiate(Resources.Load("GraphicWearDropButton"), cam.wearPopulate.transform) as GameObject;
                if (b == null) continue;
                int k = i - start, row = k / 10, inRow = Mathf.Min(10, (end - start) - row * 10);
                b.GetComponent<RectTransform>().anchoredPosition = new Vector2((k % 10) * 110f - (inRow - 1f) * 55f, -row * 110f);
                var ib = b.GetComponent<InvButton>(); ib.refItem = overflow[i]; ib.UpdateRefs(); ib.UpdateGraphic();
                bottomCells.Add(b);
            }
        }

        private void HideVanillaBottom()
        {
            if (cam.unwearButtons == null) return;
            foreach (var g in cam.unwearButtons) if (g != null && g.activeSelf) g.SetActive(false);
        }

        // ---------------- drag & drop support ----------------
        internal bool MouseOverPanel() { return root != null && root.gameObject.activeInHierarchy && Over(root); }

        internal bool MouseOverCell()
        {
            if (popup != null && Over(popup)) return true;
            foreach (var g in cells) if (g != null && g.name == "Cell" && Over(g.GetComponent<RectTransform>())) return true;
            return false;
        }

        internal Container HeaderUnderMouse()
        {
            foreach (var h in dropHeaders) if (h.Key != null && h.Value != null && OverInList(h.Key)) return h.Value;
            return null;
        }

        // Somewhere sensible on the body for an item dropped on the panel: materials prefer material pouches.
        internal Container AutoTarget(Item it)
        {
            bool mat = it.Stats != null && it.Stats.HasTag("material");
            var conts = BodyContainers().Where(c => c != null && c.GetComponent<Item>() != it && !c.transform.IsChildOf(it.transform) && c.CanHoldItem(it)).ToList();
            Func<Container, bool> isMat = c => { var o = c.GetComponent<Item>(); return o != null && o.id.IndexOf("materialpouch", StringComparison.OrdinalIgnoreCase) >= 0; };
            var pick = conts.FirstOrDefault(c => isMat(c) == mat);
            return pick ?? conts.FirstOrDefault();
        }

        // ---------------- input ----------------
        private Camera UiCam { get { return cam.mainCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : cam.mainCanvas.worldCamera; } }

        private bool Over(RectTransform rt) { return rt != null && rt.gameObject.activeInHierarchy && RectTransformUtility.RectangleContainsScreenPoint(rt, Input.mousePosition, UiCam); }
        // entries scrolled out of the visible list keep their rects (only hidden by the mask): require the cursor inside the viewport too
        private bool OverInList(RectTransform rt) { return Over(rt) && Over(viewport); }

        private void HandleInput()
        {
            UpdatePopup();
            if (cam.dragItem != null)
            {
                if (!dragTracked) { dragTracked = true; dragFromPanel = MouseOverPanel(); }
                if (!dragFromPanel && tab != Tab.Wear && MouseOverPanel())
                {
                    tab = Tab.Wear; lastSig = ""; sigTimer = 0f; forceRebuild = true;
                }
            }
            else dragTracked = false;
            float wheel = Input.mouseScrollDelta.y;
            if (Mathf.Abs(wheel) > 0.01f)
            {
                if (Over(viewport) && tab != Tab.Wear)
                {
                    float s; scroll.TryGetValue(tab, out s);
                    scroll[tab] = s - wheel * 80f;
                    ClosePopup();
                }
                else if (bottomCells.Any(g => g != null && Over(g.GetComponent<RectTransform>())))
                {
                    int rows = Mathf.CeilToInt(overflow.Count / 10f);
                    int nb = Mathf.Clamp(bottomRow + (wheel > 0 ? -1 : 1), 0, Mathf.Max(0, rows - 2));
                    if (nb != bottomRow) { bottomRow = nb; RebuildBottom(); }
                }
            }
            if (Input.GetMouseButtonDown(0))
            {
                pendingHeader = null;
                foreach (var h in headers) if (h.Key != null && OverInList(h.Key)) { pendingHeader = h.Value; downPos = Input.mousePosition; break; }
                pendingTake = null;
                foreach (var kv in takeable)
                    if (kv.Key != null && OverInList(kv.Key.GetComponent<RectTransform>())) { pendingTake = kv.Value; downPos = Input.mousePosition; break; }
            }
            if (Input.GetMouseButtonUp(0) && pendingHeader != null)
            {
                string k = pendingHeader; pendingHeader = null;
                if (Vector2.Distance(downPos, Input.mousePosition) < 10f)
                {
                    if (!collapsed.Remove(k)) collapsed.Add(k);
                    lastSig = ""; sigTimer = 0f;
                    try { cam.PlayUISound(PlayerCamera.UISoundType.Click); } catch { }
                }
            }
            if (Input.GetMouseButtonUp(0) && pendingTake != null)
            {
                Item it = pendingTake; pendingTake = null;
                if (it != null && Vector2.Distance(downPos, Input.mousePosition) < 10f && it.GetComponent<Container>() == null)
                {
                    Container parent;
                    if (it.TryGetParentContainer(out parent)) TakeToHand(it);
                }
            }
        }

        private void TakeToHand(Item it)
        {
            Body body = cam.body;
            int slot = -1;
            for (int i = 0; i < body.slots.Length; i++)
                if (body.slots[i] != null && body.slots[i].isHand && !body.HoldingItem(i) && body.slots[i].canPickUp) { if (slot < 0 || body.slots[i].isMainHand) slot = i; }
            if (slot < 0) { cam.DoAlert(Zh ? "手上没空" : "Your hands are full"); return; }
            body.PickUpItem(it, slot);
            if (body.HoldingItem(it)) { lastSig = ""; sigTimer = 0f; try { cam.RepopulateContainer(); } catch { } }
        }

        private void ApplyScroll()
        {
            float s; scroll.TryGetValue(tab, out s);
            float max = Mathf.Max(0f, content.sizeDelta.y - viewport.rect.height);
            s = tab == Tab.Wear ? 0f : Mathf.Clamp(s, 0f, max);
            scroll[tab] = s;
            content.anchoredPosition = new Vector2(0f, s);
        }
    }

    // QoL Unknown turns the bottom gear bar into a wrap-around carousel; while our panel owns that bar, skip it.
    internal static class QoLCarouselBlock
    {
        internal static void Apply(Harmony h)
        {
            try
            {
                Type t = AccessTools.TypeByName("QoL_Unknown.WearableCarouselPatcher");
                var m = t == null ? null : AccessTools.Method(t, "ApplyAnimatedWearableLayout");
                if (m == null) { Plugin.Log.LogInfo("[InvPanel] QoL carousel not found (fine if QoL is not installed)."); return; }
                h.Patch(m, prefix: new HarmonyMethod(typeof(QoLCarouselBlock), nameof(Prefix)));
                Plugin.Log.LogInfo("[InvPanel] QoL wrap-around gear bar handed over to the panel.");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[InvPanel] QoL hook failed: " + e.Message); }
        }
        private static bool Prefix() { return !InvPanel.Active; }
    }
}

namespace YuCU.InventoryPanel
{
    // While something is dragged, the game closes the inventory once the cursor is ~600 units from the radial,
    // which is exactly where the panel sits. Keep it open over the panel, and keep the "pour out" box from
    // draining by accident when the cursor merely passes over it on the way.
    [HarmonyPatch(typeof(PlayerCamera), "HandleWhileDragging")]
    internal static class InvPanelDragPatch
    {
        private static float drainHover;
        private static void Prefix(PlayerCamera __instance, List<UnityEngine.EventSystems.RaycastResult> uiCasts, out bool __state)
        {
            __state = __instance.radialOpen;
            try
            {
                if (!InvPanel.Enabled.Value || uiCasts == null || __instance.liquidDrainObject == null) return;
                bool over = false;
                for (int i = 0; i < uiCasts.Count; i++) if (uiCasts[i].gameObject == __instance.liquidDrainObject) { over = true; break; }
                drainHover = over ? drainHover + Time.unscaledDeltaTime : 0f;
                if (over && drainHover < 0.6f) uiCasts.RemoveAll(r => r.gameObject == __instance.liquidDrainObject);
            }
            catch { }
        }
        private static void Postfix(PlayerCamera __instance, bool __state)
        {
            try
            {
                var p = InvPanel.Instance;
                if (__state && !__instance.radialOpen && p != null && InvPanel.Active && __instance.body != null && __instance.body.consciousness >= 20f && p.MouseOverPanel())
                    __instance.radialOpen = true;
            }
            catch { }
        }
    }

    // Dropping something on the panel (not on an item button) stores it: into the bag whose header is under the
    // cursor in the "by bag" view, otherwise into a bag that can take it. Never drops it into the world.
    [HarmonyPatch(typeof(PlayerCamera), "HandleReleaseDragging")]
    internal static class InvPanelDropPatch
    {
        private static bool Prefix(PlayerCamera __instance)
        {
            try
            {
                var p = InvPanel.Instance;
                Item it = __instance.dragItem;
                if (it == null || p == null || !InvPanel.Active || !p.MouseOverPanel() || p.MouseOverCell()) return true;
                Body body = __instance.body;
                bool zh = Lang.Chinese;
                Container header = p.HeaderUnderMouse();
                Container current;
                if (header == null && it.TryGetParentContainer(out current) && current != null)
                {
                    // already in a bag and dropped on empty panel space: leave it where it is
                    ((Behaviour)__instance.dragImage).enabled = false;
                    __instance.dragItem = null;
                    return false;
                }
                Container target = header ?? p.AutoTarget(it);
                if (target != null && (target.GetComponent<Item>() == it || target.transform.IsChildOf(it.transform))) target = null;
                if (target != null && !target.CanHoldItem(it))
                {
                    __instance.DoAlert(zh ? "这个包装不下它" : "That bag can't hold it");
                    target = null;
                }
                else if (target == null)
                    __instance.DoAlert(zh ? "身上没有能装下它的包" : "No bag on you can hold it");
                if (target != null)
                {
                    if (body.HoldingItem(it)) body.DropItem(it);
                    if (it.Stats.wearable && body.GetWearable(it.id) == it) body.DropWearable(it);
                    Container from;
                    if (it.TryGetParentContainer(out from) && from != null && from != target) from.UnloadItem(it);
                    target.UnloadItem(it);
                    target.LoadItem(it);
                    __instance.PlayBackpackSound();
                }
                ((Behaviour)__instance.dragImage).enabled = false;
                __instance.dragItem = null;
                __instance.UpdateWearables();
                try { __instance.RepopulateContainer(); } catch { }
                return false;
            }
            catch (Exception e) { Plugin.Log.LogWarning("[InvPanel] drop: " + e.Message); return true; }
        }
    }
}

namespace YuCU.InventoryPanel
{
    [BepInEx.BepInPlugin(Guid, "CU Inventory Panel", "1.0.0")]
    [BepInEx.BepInDependency("org.bepinex.plugins.qol_unknown", BepInEx.BepInDependency.DependencyFlags.SoftDependency)]
    [BepInEx.BepInProcess("CasualtiesUnknown.exe")]
    public class Plugin : BepInEx.BaseUnityPlugin
    {
        public const string Guid = "yu.cu.inventorypanel";
        internal static BepInEx.Logging.ManualLogSource Log;
        internal static Harmony HarmonyInst;

        private void Awake()
        {
            Log = Logger;
            InvPanel.Bind(Config);
            gameObject.AddComponent<InvPanel>();
            HarmonyInst = new Harmony(Guid);
            HarmonyInst.PatchAll(typeof(Plugin).Assembly);
            Log.LogInfo("CU Inventory Panel loaded.");
        }
    }
}
