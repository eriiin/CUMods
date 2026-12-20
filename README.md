# CU Mods — small BepInEx mods for *Casualties: Unknown*

Nine independent mods. Install only the ones you want: each is a single DLL.
九个相互独立的小模组，想用哪个装哪个，每个都只有一个 DLL。

Tested on game version 1.1 with BepInEx 5.4.23.
在游戏 1.1 版、BepInEx 5.4.23 下测试。

## Mods / 模组列表

| Mod | What it does | 功能 | Needs 依赖 |
|---|---|---|---|
| **CU Inventory Panel** | A panel left of the Tab inventory: worn gear by body part, everything you carry by category or by bag, stacked duplicates with a hover list, click to take, drag onto the panel to store. On the trade screen a button swaps the radial for the panel. | 物品栏左侧的分类面板：按部位看装备，按类别或按包看所有物品，同类物品合并并可悬停挑选，点击取出，拖到面板上收纳；交易界面可切换成面板查看。 | — (QoL Unknown optional) |
| **CU Bag Weight** | Configurable lighter bag contents for bags, material pouches, trauma rig, bandolier and medkits (vanilla by default; set the multipliers in the config), material pouch capacity ×1.8, lighter Tails Trinkets items and grav bags, capacity overrides for Upgradable Storage Packs, QoL Unknown's sort uses the real weights. | 可调的包内物品减重（普通包、材料袋、战术胸挂、子弹带、医疗箱；默认为原版数值，在配置文件里自行设置），材料袋容量 ×1.8，尾巴饰品和重力袋自重减半，覆盖升级包模组的容量，QoL 整理按真实减重计算。 | CUCoreLib |
| **CU Reinforced Gear** | Reinforced Grav Bag (2× capacity, 3× battery life, soft glow) and Reinforced Bandolier (18 capacity). Bandolier also holds magazines; drop a partly empty magazine on it to refill from the rounds inside; QoL Unknown's sort and quick-stash put ammo in the bandolier first. | 强化重力袋（2 倍容量、3 倍续航、通电微光）和强化子弹带（容量 18）；子弹带能放弹匣，把未满的弹匣拖上去会用带内子弹装满；QoL 整理和快速收纳优先把弹药放进子弹带。 | CUCoreLib |
| **CU Jetpack Tweaks** | Refuel recipe (jetpack + crude oil, only the missing fuel is used, pouch contents kept), on/off key (J), lighter jetpack, bigger pouch. Fixes QoL Unknown's ✗ on the refuel recipe. | 喷气背包加油配方（只扣缺的油量，口袋里的东西保留）、开关键（J）、更轻、口袋更大；修正 QoL 制作面板对加油配方显示 ✗ 的问题。 | CUCoreLib |
| **CU Slot Tweaks** | Jetpack, scuba gear and a backpack at once; belly armor with a chest bag; extra liquid pouch; auto pump in its own slot; tail gear split into 5 slots. Crafted gear never knocks worn gear off. | 喷气背包、潜水装备、背包可同时穿；腹甲可配胸前包；额外水袋位；自动泵独立栏位；尾巴装备分成 5 个栏位；制作出的装备不会顶掉身上的装备。 | — |
| **CU Gear Visibility** | F8 window: hide the gear drawn on any body part (worn or carried) without taking it off. | F8 窗口：按部位隐藏身上装备的显示，不用脱下。 | — |
| **CU Tail Upgrades** | Advanced versions of seven Tails Trinkets containers (3× capacity). Their look is recoloured at runtime from the Tails Trinkets art you have installed. | 七种尾巴容器的高级版（3 倍容量），外观在运行时由你已安装的 Tails Trinkets 原图改色生成。 | CUCoreLib, Tails Trinkets |
| **CU Mending Plus** | Lasea's Mending Kit thread spool can repair every bag and worn clothing/armour. | 线卷能修所有包类容器和头盔、护甲、手套等穿戴装备。 | Lasea's Mending Kit |
| **CU Crystal Gear Decay** | Tail crystal belts wear down only while worn, scuba gear only while worn underwater, lanterns not while in a bag. | 尾巴晶体只在佩戴时掉耐久，潜水装备只在水下佩戴时掉，提灯放在包里不掉。 | — |

All settings are in `BepInEx\config\yu.cu.<mod>.cfg` (created on first launch).
所有设置在 `BepInEx\config\yu.cu.<模组>.cfg`，首次启动后生成。

## Install / 安装

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (x64) into the game folder, and the dependencies listed above.
   先安装 BepInEx 5（x64）和上表中的依赖模组。
2. Download the DLLs you want from the Releases page and put each into its own folder under `BepInEx\plugins\`.
   从 Releases 下载需要的 DLL，各自放进 `BepInEx\plugins\` 下的一个文件夹。

Upgrading from the old all-in-one **CU Storage Tweaks**: delete `BepInEx\plugins\CU Storage Tweaks`. Item ids are unchanged, so saves keep their reinforced and advanced items. Old settings are not moved automatically.
从旧的合并版 CU Storage Tweaks 升级：删除 `BepInEx\plugins\CU Storage Tweaks`。物品 ID 没变，存档里的强化和高级物品都会保留；旧设置不会自动迁移。

## Build / 编译

Needs the .NET SDK (6 or newer) and a game install with BepInEx and CUCoreLib.
需要 .NET SDK（6 或更新）以及装好 BepInEx 和 CUCoreLib 的游戏。

```
dotnet build CUMods.sln -c Release -p:GamePath="D:\Steam\steamapps\common\Casualties Unknown"
```

The DLLs land in `build\`. No game or third-party files are included in this repository; they are referenced from your own install.
生成的 DLL 在 `build\`。本仓库不包含任何游戏或第三方文件，编译时引用你本机的安装。

## License / 许可

MIT. *Casualties: Unknown* and the mods these depend on belong to their authors.
