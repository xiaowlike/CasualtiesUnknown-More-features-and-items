using System;
using System.Collections.Generic;
using System.IO;
using CUCoreLib.Data;
using CUCoreLib.Registries;
using HarmonyLib;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 救生舱里的 Exp 补给箱。
    ///
    ///   · 启用主菜单开关后，在第一层（biomeDepth 0）的出生救生舱里自动出现一次；
    ///   · 右键 Exp 打开容器；
    ///   · 容器里自动放一份本内容包所有自定义物品（uca_ / ucb_），拿走后 0.5 秒内补一份新的；
    ///   · 玩家不能往里面塞东西（Exp 只发不收）。
    ///
    /// 实现：
    ///   用 CUCoreLib 的 BuildingEntityRegistry 注册一个自定义建筑，挂 Container + UsableObject +
    ///   本文件的 ExpBoxBehaviour。右键走 UsableObject 的 OnUse。
    ///   物品用 Utils.Create 生成（CUCoreLib 已经 patch 过，自定义 id 也能生成），
    ///   然后手动挂到 Container 下，绕开 Container.LoadItem（它要求宿主本身是 Item）。
    /// </summary>
    internal static class ExpBox
    {
        internal const string Id = "uca_exp_box";

        private static bool registered;

        internal static void Register()
        {
            if (registered)
            {
                return;
            }

            registered = true;

            Sprite sprite = LoadSprite();
            if (sprite == null)
            {
                Plugin.Log?.LogWarning("[Exp箱] 贴图没加载上，跳过注册。");
                return;
            }

            var definition = new CustomBuildingEntityDefinition
            {
                Name = "Exp",
                Description = "它坐在救生舱里，像是在等你。右键打开补给箱。",
                Sprite = sprite,
                Scale = Vector3.one,
                SortingOrder = 5,
                Layer = LayerMask.NameToLayer("Ground"),
                Health = 9999f,
                CantHit = true,
                RequireGround = true,
                Placement = BuildingPlacementType.Floor,
                RenderReferenceId = "stoneplant",
                Components = new[]
                {
                    typeof(Container),
                    typeof(UsableObject),
                    typeof(ExpBoxBehaviour),
                },
                ConfigurePrefab = Configure,
                ConfigureInstance = Configure,
            };

            BuildingEntityRegistry.Register(Id, definition);
            Plugin.Log?.LogInfo("[Exp箱] 已注册（第一层救生舱，右键打开）");
        }

        private static void Configure(GameObject go)
        {
            // Components 数组正常会挂上这三个；这里再兜底一次，避免网络快照/热重载时丢组件。
            Container container = go.GetComponent<Container>();
            if (container == null)
            {
                container = go.AddComponent<Container>();
            }

            UsableObject usable = go.GetComponent<UsableObject>();
            if (usable == null)
            {
                usable = go.AddComponent<UsableObject>();
            }

            if (go.GetComponent<ExpBoxBehaviour>() == null)
            {
                go.AddComponent<ExpBoxBehaviour>();
            }

            // 无限负重：给一个够大的上限，且**绝不**按当前重量回填（以前那样做，
            // 一旦玩家拿走东西、上限没来得及刷新，界面就会认为箱子超重）。
            container.maxWeight = 999999f;
            container.maxWeightPerItem = 999999f;
            container.itemsVisible = false;
            container.encumberanceMult = 0f;

            usable.toggleString = LocalizedText.IsChinese() ? "打开" : "Open";
            usable.didLangString = true;
            usable.rangeMultiplier = 1f;

            // 注意：这里**不能**把碰撞体设成 isTrigger。
            // 游戏的交互是靠 Physics2D.OverlapPoint(mask: Descriptor + Ground) 命中的，
            // 改成触发器之后右键就点不到了（实测：不挡人了，但也用不了了）。
            // 去碰撞改在 ExpBoxBehaviour.Update 里用 Physics2D.IgnoreCollision 逐对忽略。
        }

        private static Sprite LoadSprite()
        {
            string configured = Plugin.ContentRoot.Value;
            string pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
            string root = Path.IsPathRooted(configured)
                ? configured
                : Path.GetFullPath(Path.Combine(pluginDir ?? ".", configured));

            string path = Path.Combine(root, "a", "textures", "uca_exp_box.png");

            // 原图 741x704；235 ppu → 约 3.15 x 3.00 世界单位，
            // 站着刚好到救生舱后面那块蓝色屏幕的顶端。
            return SpriteLoader.LoadPng(path, 235f, "Exp箱");
        }
    }

    [HarmonyPatch]
    internal static class ExpBoxSpawnAlias
    {
        private const string Alias = "Exp";

        [HarmonyPatch(typeof(ConsoleScript), "TryExecuteCommand")]
        [HarmonyPrefix]
        private static void ResolveAlias(ref string[] args)
        {
            if (args.Length >= 2 && string.Equals(args[0], "spawn", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(args[1], Alias, StringComparison.OrdinalIgnoreCase))
            {
                args = (string[])args.Clone();
                args[1] = ExpBox.Id;
            }
        }

        [HarmonyPatch(typeof(ConsoleScript), nameof(ConsoleScript.RegisterSpawnEntities))]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void AddAliasToSuggestions()
        {
            var suggestions = ConsoleScript.SearchExact("spawn")?.argAutofill;
            if (suggestions != null && suggestions.TryGetValue(0, out var ids) && !ids.Contains(Alias))
            {
                ids.Add(Alias);
            }
        }
    }

    /// <summary>
    /// Exp 箱包含自定义物品和少量原版补给。烤肉配方占位物品不进入补给箱。
    /// </summary>
    internal static class ExpBoxItems
    {
        /// <summary>原版重力袋。它的"电量"其实就是物品耐久（BatteryItem.hasCharge = condition > 0），
        /// 耐久满 → 容器 encumberanceMult = 0，拿在手里不占负重。</summary>
        internal const string GravBagId = "gravbag";

        /// <summary>火堆：带 heatsource 品质，配烤肉配方用。会自己烂（15 分钟），箱子里会不断补新的。</summary>
        internal const string CampfireId = "campfire";

        /// <summary>三种生肉，都是 rawmeat 品质，烤肉的原料。</summary>
        internal const string RawMeatAnimalId = "animalflesh";
        internal const string RawMeatBlobId = "blobflesh";
        internal const string RawMeatExperimentId = "experimentflesh";

        /// <summary>原版那个 1L 的瓶子（做药水用的），里面装什么由液体决定。</summary>
        internal const string BottleId = "craftingbottle";

        /// <summary>纯净水（原版 water 液体就是喝得干净的那种；groundwater 是脏水）。</summary>
        internal const string WaterLiquid = "water";

        /// <summary>钛合金多功能工具（原版物品，合并自 v110/111）。</summary>
        internal const string TitaniumMultitoolId = "titaniummultitool";

        /// <summary>金属废料（原版物品，合并自 v110/111）。</summary>
        internal const string ScrapMetalId = "scrapmetal";

        /// <summary>补给箱里的一样东西。带液体的是"装了东西的瓶子"。</summary>
        internal sealed class SupplyEntry
        {
            internal string Id;
            internal string LiquidId;

            internal string Key => string.IsNullOrEmpty(LiquidId) ? Id : Id + "|" + LiquidId;

            internal string Display => string.IsNullOrEmpty(LiquidId)
                ? Id
                : $"{Id}({LiquidId} 满)";
        }

        private static List<SupplyEntry> entries;
        private static readonly SortedSet<string> extraLiquids = new(System.StringComparer.Ordinal);

        internal static void AddSample(string liquidId)
        {
            if (!string.IsNullOrWhiteSpace(liquidId) && liquidId != WaterLiquid && extraLiquids.Add(liquidId))
                Invalidate();
        }

        internal static void Invalidate() => entries = null;

        internal static IReadOnlyList<SupplyEntry> Entries
        {
            get
            {
                if (entries != null)
                {
                    return entries;
                }

                entries = new List<SupplyEntry>();

                foreach (string id in ItemRegistry.GetRegisteredItemIds())
                {
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }

                    // 烤肉配方的占位物品：正常玩法里不会出现（配方会换成具体那种肉），
                    // 放进补给箱只会让人拿到一个没用的"烤肉"。
                    if (id == RoastRecipe.ResultId)
                    {
                        continue;
                    }

                    if (ContentPackLoader.IsPackItem(id) || id.StartsWith("uca_") || id.StartsWith("ucb_"))
                    {
                        entries.Add(new SupplyEntry { Id = id });
                    }
                }

                entries.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));

                // 额外几样原版物品（前缀筛选带不进来）。不想要哪一行就删哪一行。
                // 生火三件套：火堆（heatsource 20）+ 三种生肉，配着烤肉配方用。
                entries.Add(new SupplyEntry { Id = CampfireId });
                entries.Add(new SupplyEntry { Id = RawMeatAnimalId });
                entries.Add(new SupplyEntry { Id = RawMeatBlobId });
                entries.Add(new SupplyEntry { Id = RawMeatExperimentId });
                entries.Add(new SupplyEntry { Id = "ryeflour" });

                entries.Add(new SupplyEntry { Id = GravBagId });
                entries.Add(new SupplyEntry { Id = TitaniumMultitoolId });
                entries.Add(new SupplyEntry { Id = ScrapMetalId });
                entries.Add(new SupplyEntry { Id = BottleId, LiquidId = WaterLiquid });
                foreach (string liquidId in extraLiquids)
                    entries.Add(new SupplyEntry { Id = BottleId, LiquidId = liquidId });

                Plugin.Log?.LogInfo(
                    "[Exp箱] 补给清单：" + string.Join(", ", entries.ConvertAll(e => e.Display)));

                // B 侧的不死图腾（id 实际是 ucb_totem_b）合并后会被上面的前缀筛选自动带进来；
                // 没带进来时留个记录，免得以后忘了它应该在箱子里。
                bool hasBTotem = false;
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i].Id.StartsWith("ucb_totem"))
                    {
                        hasBTotem = true;
                        break;
                    }
                }

                if (!hasBTotem)
                {
                    Plugin.Log?.LogInfo("[Exp箱] 预留位置：ucb_totem_b（B 侧不死图腾，合并后自动补上）");
                }

                return entries;
            }
        }
    }

    /// <summary>挂在 Exp 建筑上：右键开容器、缺什么补什么。</summary>
    public sealed class ExpBoxBehaviour : MonoBehaviour
    {
        private Container container;
        private float nextCheck;

        private Collider2D[] _myColliders;
        private bool _loggedFill;

        /// <summary>刚打开容器时，强行让 radialOpen 多保持一会儿，避免右键松开那一帧被关掉。</summary>
        public float KeepOpenUntil;

        private void Awake()
        {
            container = GetComponent<Container>();
            if (container != null)
            {
                container.maxWeight = 999999f;
                container.maxWeightPerItem = 999999f;
                container.itemsVisible = false;
            }

            UsableObject usable = GetComponent<UsableObject>();
            if (usable != null)
            {
                usable.toggleString = LocalizedText.IsChinese() ? "打开" : "Open";
                usable.didLangString = true;
            }
        }

        private void Start()
        {
            Fill();
        }

        /// <summary>UsableObject 的右键入口。</summary>
        public void OnUse()
        {
            Plugin.Log?.LogInfo("[Exp箱] 收到右键（OnUse）");

            if (container == null)
            {
                container = GetComponent<Container>();
            }

            // 开箱前先补一遍，避免"刚打开时少几样、0.5 秒后才出现"。
            Fill();

            if (container != null && PlayerCamera.main != null)
            {
                // 容器菜单靠 radialOpen 维持；不打开背包环，HandleRadialMenu 会在同一帧把菜单关掉。
                // 右键松开时 HandleReleaseDragging 又会把它设回 false，所以再给 0.4 秒保护期。
                KeepOpenUntil = Time.unscaledTime + 0.4f;
                PlayerCamera.main.radialOpen = true;
                PlayerCamera.main.OpenContainer(container);
            }
            else
            {
                Plugin.Log?.LogWarning($"[Exp箱] 打开失败：container={container != null} camera={PlayerCamera.main != null}");
            }
        }

        private void Update()
        {
            if (Time.time < nextCheck)
            {
                return;
            }

            nextCheck = Time.time + 0.5f;
            Fill();
            IgnoreBodyCollisions();
        }

        /// <summary>
        /// 让玩家身体穿过箱子：保留正常碰撞体（右键靠它命中），
        /// 但逐对调用 Physics2D.IgnoreCollision 关掉和身体的物理接触。
        /// 每 0.5 秒补一次，新加入的玩家也会被覆盖。
        /// </summary>
        private void IgnoreBodyCollisions()
        {
            try
            {
                if (_myColliders == null || _myColliders.Length == 0)
                {
                    _myColliders = GetComponentsInChildren<Collider2D>(true);
                }

                if (_myColliders.Length == 0)
                {
                    return;
                }

                Body[] bodies = FindObjectsOfType<Body>();
                for (int i = 0; i < bodies.Length; i++)
                {
                    Collider2D[] theirs = bodies[i].GetComponentsInChildren<Collider2D>(true);
                    for (int a = 0; a < _myColliders.Length; a++)
                    {
                        if (_myColliders[a] == null)
                        {
                            continue;
                        }

                        for (int b = 0; b < theirs.Length; b++)
                        {
                            if (theirs[b] != null)
                            {
                                Physics2D.IgnoreCollision(_myColliders[a], theirs[b], true);
                            }
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning("[Exp箱] 关闭碰撞失败：" + ex.Message);
            }
        }

        private void Fill()
        {
            if (container == null)
            {
                return;
            }

            if (!NetSync.IsClient)
            {
                foreach (ExpBoxItems.SupplyEntry entry in ExpBoxItems.Entries)
                {
                    if (!string.IsNullOrEmpty(entry.LiquidId) &&
                        (Liquids.Registry == null || !Liquids.Registry.ContainsKey(entry.LiquidId)))
                    {
                        continue;
                    }

                    if (!HasItem(entry))
                    {
                        SpawnInto(entry);
                    }
                }
            }

            if (!_loggedFill)
            {
                _loggedFill = true;
                Plugin.Log?.LogInfo(
                    $"[Exp箱] 箱内 {container.itemCount} 件 / 清单 {ExpBoxItems.Entries.Count} 项");
            }

            // 以前这里把 maxWeight 设成"当前重量"，让重量条看起来是满的。
            // 副作用是玩家拿走东西后上限还停在旧值、补货那一刻就可能被判超重，
            // 物品因此时有时无。现在上限固定，重量条不再追求视觉满格。
        }

        /// <summary>箱子里已经有这一样了吗：普通物品按 id，瓶子按"id + 里面有没有那种液体"。</summary>
        private bool HasItem(ExpBoxItems.SupplyEntry entry)
        {
            for (int i = 0; i < container.transform.childCount; i++)
            {
                Item item = container.transform.GetChild(i).GetComponent<Item>();
                if (item == null || item.id != entry.Id)
                {
                    continue;
                }

                if (string.IsNullOrEmpty(entry.LiquidId))
                {
                    return true;
                }

                WaterContainerItem wc = item.GetComponent<WaterContainerItem>();
                if (wc != null && wc.AmountOf(entry.LiquidId) > 0f)
                {
                    return true;
                }
            }

            return false;
        }

        private void SpawnInto(ExpBoxItems.SupplyEntry entry)
        {
            GameObject go = Utils.Create(entry.Id, container.transform.position, 0f);
            if (go == null)
            {
                Plugin.Log?.LogWarning($"[Exp箱] 生成物品失败：{entry.Display}");
                return;
            }

            Item item = go.GetComponent<Item>();
            if (item == null)
            {
                Destroy(go);
                return;
            }

            // 装液体：先灌，再挂到容器里（灌的时候还带着自己的碰撞体，顺序无所谓）
            if (!string.IsNullOrEmpty(entry.LiquidId) && !FillLiquid(item, entry))
            {
                Destroy(go);
                return;
            }

            // 手动放进容器：Container.LoadItem 要求宿主自己也是 Item，建筑用不了。
            item.transform.SetParent(container.transform, false);
            item.transform.position = container.transform.position;

            if (item.rb != null)
            {
                item.rb.simulated = false;
            }

            SpriteRenderer renderer = item.GetComponent<SpriteRenderer>();
            if (renderer != null)
            {
                renderer.enabled = container.itemsVisible;
            }

            // 容器里的物品虽然看不见，但碰撞体还留在 Exp 身上，会把右键/悬停抢走。
            // 先关掉，玩家拿出来时再由 ExpBoxUnloadPatch 打开。
            Collider2D[] colliders = item.GetComponentsInChildren<Collider2D>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                colliders[i].enabled = false;
            }

            Container.UpdateItemLight(item.gameObject, true);

            // 重力袋要"满电"：它的电量就是耐久（BatteryItem.hasCharge = condition > 0），
            // 耐久满才会把容器负重减免开到 0。箱子补货时每次都会重设一遍。
            if (entry.Id == ExpBoxItems.GravBagId)
            {
                item.SetCondition(1f);
            }
        }

        /// <summary>把已注册的液体灌进瓶子。</summary>
        private static bool FillLiquid(Item item, ExpBoxItems.SupplyEntry entry)
        {
            WaterContainerItem wc = item.GetComponent<WaterContainerItem>();
            if (wc == null)
            {
                Plugin.Log?.LogWarning($"[Exp箱] {entry.Id} 不是液体容器，装不了 {entry.LiquidId}");
                return false;
            }

            if (Liquids.Registry == null || !Liquids.Registry.ContainsKey(entry.LiquidId))
            {
                Plugin.Log?.LogWarning($"[Exp箱] 液体 '{entry.LiquidId}' 没注册（B 侧功能没加载？），跳过这瓶");
                return false;
            }

            wc.AddLiquid(entry.LiquidId, wc.Capacity);
            return true;
        }
    }

    /// <summary>第一层世界生成完成后，把 Exp 放到出生点旁边。</summary>
    public sealed class ExpBoxSpawner : MonoBehaviour
    {
        private int lastWorldId;
        private bool spawned;

        private void Update()
        {
            if (!Plugin.AutoSpawnExpBox.Value) return;

            WorldGeneration world = WorldGeneration.world;
            if (world == null || !world.worldExists || world.generatingWorld || NetSync.IsClient)
            {
                return;
            }

            if (world.biomeDepth != 0 || world.biomeOverride != WorldGeneration.OverrideSceneType.None)
            {
                return;
            }

            int worldId = world.GetInstanceID();
            if (worldId != lastWorldId)
            {
                lastWorldId = worldId;
                spawned = false;
            }

            if (spawned)
            {
                return;
            }

            if (FindExisting() != null)
            {
                spawned = true;
                return;
            }

            Body body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
            if (body == null || !body.grounded)
            {
                return;
            }

            SpawnNextTo(body);
            spawned = true;
        }

        private static BuildingEntity FindExisting()
        {
            BuildingEntity[] all = FindObjectsOfType<BuildingEntity>();
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].id == ExpBox.Id)
                {
                    return all[i];
                }
            }

            return null;
        }

        private static void SpawnNextTo(Body body)
        {
            float x = body.transform.position.x + 2.2f;
            float y = body.transform.position.y;

            RaycastHit2D hit = Physics2D.Raycast(
                new Vector2(x, body.transform.position.y + 2f),
                Vector2.down,
                8f,
                LayerMask.GetMask("Ground", "Building"));

            if (hit.collider != null)
            {
                y = hit.point.y;
            }

            // 贴图约 3.0 单位高，pivot 在中心。
            var pos = new Vector3(x, y + 1.5f, 0f);
            GameObject go = BuildingEntityRegistry.Spawn(ExpBox.Id, pos);
            if (go != null)
            {
                UsableObject usable = go.GetComponent<UsableObject>();
                Container container = go.GetComponent<Container>();
                ExpBoxBehaviour behaviour = go.GetComponent<ExpBoxBehaviour>();
                Plugin.Log?.LogInfo(
                    $"[Exp箱] 已放在出生点旁边：{pos}；" +
                    $"Usable={usable != null} Container={container != null} Behaviour={behaviour != null} " +
                    $"layer={LayerMask.LayerToName(go.layer)}");
            }
        }
    }

    /// <summary>Exp 箱只发不收：挡住玩家往里面塞东西，避免 Container.LoadItem 的空引用。</summary>
    [HarmonyPatch(typeof(Container), "LoadItem")]
    internal static class ExpBoxContainerPatch
    {
        private static bool Prefix(Container __instance)
        {
            return __instance == null || __instance.GetComponent<ExpBoxBehaviour>() == null;
        }
    }

    /// <summary>从 Exp 箱里拿出来时，把在箱子里关掉的碰撞体重新打开，不然捡不起来。</summary>
    [HarmonyPatch(typeof(Container), "UnloadItem")]
    internal static class ExpBoxUnloadPatch
    {
        private static void Postfix(Container __instance, Item item)
        {
            if (__instance == null || item == null)
            {
                return;
            }

            if (__instance.GetComponent<ExpBoxBehaviour>() == null || item.transform.parent == __instance.transform)
            {
                return;
            }

            Collider2D[] colliders = item.GetComponentsInChildren<Collider2D>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                colliders[i].enabled = true;
            }
        }
    }

    /// <summary>
    /// 刚打开 Exp 容器时，右键松开会把 radialOpen 设回 false，菜单会在同一帧被关掉。
    /// 这里在 HandleRadialMenu 之前把 radialOpen 顶回去，保护期 0.4 秒；之后恢复正常关闭逻辑。
    /// </summary>
    [HarmonyPatch(typeof(PlayerCamera), "HandleRadialMenu")]
    internal static class ExpBoxKeepOpenPatch
    {
        private static void Prefix(PlayerCamera __instance)
        {
            if (__instance == null)
            {
                return;
            }

            Container current = __instance.currentContainer;
            if (current == null)
            {
                return;
            }

            ExpBoxBehaviour box = current.GetComponent<ExpBoxBehaviour>();
            if (box != null && Time.unscaledTime < box.KeepOpenUntil)
            {
                __instance.radialOpen = true;
            }
        }
    }
}
