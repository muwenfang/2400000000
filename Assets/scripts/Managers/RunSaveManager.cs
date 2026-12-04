using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

/// <summary>
/// 局内运行存档管理器（静态类，无需挂载到场景）。
///
/// 职责：
///  1. 在"返回主菜单 / 退出游戏"时，把当前局状态序列化为单一存档文件；
///  2. 结算动画期间退出 → 使用"结算检查点"（骰子/递增已定格的状态），
///     继续游戏时按"已结算"无动画补完结算并进入商店；
///  3. 主菜单"继续游戏"时校验并恢复整局状态；
///  4. 防作弊：载荷 XOR 混淆 + SHA-256 完整性校验 + 关键数值冗余比对 + 不变量验证。
///
/// 注意：单机离线游戏无法绝对防作弊（内存修改/反编译不可防），
/// 本方案的目标是阻止"直接改存档文件"这一最廉价的作弊途径。
/// </summary>
public static class RunSaveManager
{
    /// <summary>
    /// 存档结构版本。
    /// v1：卡牌以 SO.name 作唯一标识（运行时卡库的 name 恒为空 → 买到库卡后整档作废）。
    /// v2：卡牌改为结构快照，自包含重建（见 RunSaveData 顶部说明）。
    /// </summary>
    private const int SaveVersion = 2;

    /// <summary>存档文件名（保存在 Application.persistentDataPath）</summary>
    private const string SaveFileName = "runsave.dat";

    /// <summary>文件魔数（快速识别 + 版本隔离）</summary>
    private const string FileMagic = "RB24RUN1";

    /// <summary>
    /// 混淆/校验密钥。改动后所有旧存档立即失效（相当于版本重置）。
    /// </summary>
    private const string SecretKey = "24e8|RunSave|v1|do-not-edit|salt";

    /// <summary>点数冗余校验的异或掩码（防"只改一个字段"的简单篡改）</summary>
    private static readonly BigInteger PointsShadowMask = new BigInteger(0x5A17B00B5L);

    /// <summary>结算检查点：点击结算后（骰子/递增已定格）抓取的快照</summary>
    private static RunSaveData settlementCheckpoint;

    private static string SavePath
    {
        get { return Application.persistentDataPath + "/" + SaveFileName; }
    }

    #region 保存入口

    /// <summary>
    /// 保存当前局。由"返回主菜单"与"退出游戏"调用。
    /// 状态分派：
    ///  - 玩家回合（未结算）→ 保留本次抽到的手牌/公式卡；
    ///  - 商店 → 保留本次刷新出的商品；
    ///  - 结算动画期间 → 写入结算检查点（按"已结算"处理）；
    ///  - 主菜单/胜负界面 → 不保存。
    /// </summary>
    public static void SaveRun()
    {
        GameManager gm = GameManager.Instance;
        if (gm == null) return;

        // 保存链路任何一步异常都不能让"退出流程"整个崩掉：
        // 异常时保持旧档不动（总比丢档后无处继续强）。
        try
        {
            switch (gm.currentState)
            {
                case GameManager.GameState.PlayerTurn:
                    WriteFile(BuildSnapshot(0));
                    break;

                case GameManager.GameState.Shop:
                    WriteFile(BuildSnapshot(1));
                    break;

                case GameManager.GameState.Calculation:
                    // 优先使用结算检查点（骰子已定格）；检查点缺失（极早期的同帧退出）时
                    // 退化为普通未结算存档，下一回合重新抽卡。
                    if (settlementCheckpoint != null)
                    {
                        WriteFile(settlementCheckpoint);
                    }
                    else
                    {
                        WriteFile(BuildSnapshot(0));
                    }
                    break;

                default:
                    // MainMenu / GameOver / GameLose：无进行中的局，不保存
                    break;
            }
        }
        catch (Exception e)
        {
            Debug.LogError($"[RunSave] 保存局内进度异常，本次未写档（旧档保留）：{e.Message}\n{e.StackTrace}");
        }
    }

    /// <summary>
    /// 结算进行中退出、且已当场静默补完结算（商店已生成）时调用：
    /// 直接写"商店界面"快照（sceneState=1）。继续游戏时也就是走商店恢复分支，
    /// 商品、价格、售出标记全部原样保留，不会重新抽一次。
    /// </summary>
    public static void SaveSettledRun()
    {
        if (GameManager.Instance == null) return;
        WriteFile(BuildSnapshot(1));
        settlementCheckpoint = null;
    }

    /// <summary>
    /// 结算检查点抓取入口：由 GameManager 在 PrepareCardsForCalculation 之后调用。
    /// 此刻骰子、递增、流星/慈爱星等"结算判定"已全部完成且不可更改，
    /// 此后任何时刻退出都按"结算完成"处理（防止退出重投骰子/逃避负分结算）。
    /// </summary>
    public static void CaptureSettlementCheckpoint()
    {
        if (GameManager.Instance == null) return;
        settlementCheckpoint = BuildSnapshot(2);
    }

    /// <summary>清除内存中的结算检查点（新回合开始时调用，防止跨回合误用）</summary>
    public static void ClearSettlementCheckpoint()
    {
        settlementCheckpoint = null;
    }

    /// <summary>开启新游戏时调用：删除局内存档（普通/内卷开新局作废旧档）。对局结束不清档。</summary>
    public static void ClearSave()
    {
        settlementCheckpoint = null;
        try
        {
            if (System.IO.File.Exists(SavePath))
            {
                System.IO.File.Delete(SavePath);
                Debug.Log("[RunSave] 局内存档已清除");
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[RunSave] 清除存档失败：{e.Message}");
        }
    }

    /// <summary>主菜单查询：是否存在可继续的局内存档</summary>
    public static bool HasValidSave()
    {
        return TryLoadValidated() != null;
    }

    /// <summary>主菜单"继续游戏"按钮入口</summary>
    public static void ContinueRun()
    {
        GameManager gm = GameManager.Instance;
        if (gm == null) return;

        if (gm.currentState != GameManager.GameState.MainMenu)
        {
            Debug.LogWarning("[RunSave] 只有在主菜单才能继续游戏");
            return;
        }

        RunSaveData data = TryLoadValidated();
        if (data == null)
        {
            // 区分"没有存档"与"存档存在但校验不通过"，避免只看到一句含糊提示
            if (!System.IO.File.Exists(SavePath))
            {
                Debug.Log("[RunSave] 没有局内存档文件：" + SavePath);
            }
            else
            {
                Debug.LogWarning("[RunSave] 存档存在但未通过校验，已取消继续游戏（详见上一条警告）；文件未被删除");
            }
            return;
        }

        if (ApplyRun(data))
        {
            Debug.Log($"[RunSave] 继续游戏成功：第{data.currentRound}回合，状态={data.sceneState}");
        }
    }

    #endregion

    #region 快照构建

    /// <summary>
    /// 抓取当前局快照。各管理器自带 CaptureToSave，本方法只做编排。
    /// </summary>
    private static RunSaveData BuildSnapshot(int sceneState)
    {
        // 资产索引可能因编辑器热重载/新加载资产而失效，保存前重建一次
        InvalidateAssetIndex();

        // 任何管理器缺席都说明快照会不完整（重进必坏档）——此时保留旧档、不覆盖。
        if (PlayerCardInventory.Instance == null || CardManager.Instance == null ||
            GameManager.Instance == null || BlessingManager.Instance == null ||
            ShopManager.Instance == null)
        {
            Debug.LogError("[RunSave] 管理器未就绪，本次不写档（旧档保留）");
            return null;
        }

        RunSaveData d = new RunSaveData();
        d.saveVersion = SaveVersion;
        d.sceneState = sceneState;

        // 先抓库存（手牌/祝福/ GameManager 都以库存索引做引用）
        PlayerCardInventory.Instance.CaptureToSave(d);
        CardManager.Instance.CaptureToSave(d);
        GameManager.Instance.CaptureToSave(d);
        BlessingManager.Instance.CaptureToSave(d);
        ShopManager.Instance.CaptureToSave(d);

        if (DifficultySettingsManager.Instance != null)
        {
            d.diffOneMoreCard = DifficultySettingsManager.oneMoreCard;
            d.diffHigherCost = DifficultySettingsManager.higherCost;
        }

        // 防作弊冗余：点数异或掩码副本
        d.pointsShadow = (SavingData.StringToBigInteger(d.currentPoints) ^ PointsShadowMask).ToString();

        return d;
    }

    #endregion

    #region 恢复

    /// <summary>
    /// 应用存档：恢复各管理器状态并按 sceneState 恢复界面。
    /// 返回 false 表示恢复失败（存档文件保留，便于修复后重试）。
    /// </summary>
    private static bool ApplyRun(RunSaveData d)
    {
        if (d == null) return false;

        // 1. 难度开关
        DifficultySettingsManager.oneMoreCard = d.diffOneMoreCard;
        DifficultySettingsManager.higherCost = d.diffHigherCost;

        // 2. 库存（数字卡/填空卡实例）
        if (!PlayerCardInventory.Instance.RestoreFromSave(d))
        {
            Invalidate("玩家卡牌库存恢复失败");
            return false;
        }

        // 3. 手牌 / 公式区 / 槽位（数据层）
        if (!CardManager.Instance.RestoreFromSave(d))
        {
            Invalidate("手牌恢复失败");
            return false;
        }

        // 4. 祝福系统
        if (!BlessingManager.Instance.RestoreFromSave(d))
        {
            Invalidate("祝福恢复失败");
            return false;
        }

        // 5. 全局进度
        GameManager.Instance.RestoreFromSave(d);

        // 6. 按场景状态恢复界面
        //    必须先切面板、再重建手牌/公式卡内容——UI 面板处于未激活状态时
        //    重建布局组会算错尺寸，卡牌视觉会挤在一起。
        switch (d.sceneState)
        {
            case 0:
                // 游戏界面（未结算）：本回合抽到的全部数字卡重新在手牌区生成，公式槽位留空
                GameManager.Instance.ChangeState(GameManager.GameState.PlayerTurn);
                GameManager.Instance.RestoreTurnUI(false);
                break;

            case 1:
                // 商店界面：保留本次刷新出的商品
                if (!ShopManager.Instance.RestoreFromSave(d))
                {
                    Invalidate("商店恢复失败");
                    return false;
                }
                GameManager.Instance.ChangeState(GameManager.GameState.Shop);
                UIManager.Instance.RefreshShopUI();
                break;

            case 2:
                // 已点击结算、动画期间退出：按"结算完成"处理 → 无动画补完结算，直接进商店
                // 该状态不走 ChangeState（结算状态不切面板），需显式显示游戏面板
                UIManager.Instance.ShowPanel(UIManager.Instance.gameUIPanel);
                GameManager.Instance.RestoreTurnUI(true);
                GameManager.Instance.ResumePendingSettlement();
                break;

            default:
                Invalidate($"未知场景状态 {d.sceneState}");
                return false;
        }

        settlementCheckpoint = null;
        return true;
    }

    /// <summary>
    /// 恢复失败：保留存档文件，仅记录原因并留在主菜单。
    /// 不再删档——校验阶段（ValidateRunSave）已经拦下篡改/损坏的存档，
    /// 这里的失败通常是"资产缺失/管理器未就绪"这类可修复问题，
    /// 直接删掉会连带销毁玩家的整局进度。
    /// </summary>
    private static void Invalidate(string reason)
    {
        Debug.LogWarning($"[RunSave] 存档恢复失败（{reason}），已保留存档文件，请检查资产配置后重试");
    }

    /// <summary>
    /// 恢复"已拖入公式槽位"的卡牌视觉位置：
    /// ShowHandCards/ShowFormulaCard 重建 UI 后，把对应手牌视图移回槽位内。
    /// 只处理表现层，数据层已在 CardManager.RestoreFromSave 中恢复。
    /// </summary>
    public static void RestorePlacedCardsVisual()
    {
        CardManager cardMgr = CardManager.Instance;
        UIManager ui = UIManager.Instance;
        if (cardMgr == null || ui == null || ui.formulaArea == null || ui.handArea == null) return;

        FormulaCardUI formulaUI = ui.formulaArea.GetComponentInChildren<FormulaCardUI>(true);
        if (formulaUI == null || cardMgr.selectedNumberCards == null) return;

        var slots = formulaUI.Slots;
        for (int i = 0; i < slots.Count && i < cardMgr.selectedNumberCards.Count; i++)
        {
            NumberCardInstance card = cardMgr.selectedNumberCards[i];
            FormulaSlot slot = slots[i];
            if (card == null || slot == null) continue;

            // 在手牌区找到绑定该实例的卡牌视图
            PlayerController controller = FindHandCardController(ui.handArea, card);
            if (controller == null)
            {
                Debug.LogWarning($"[RunSave] 槽位 {i} 的卡牌 {card.cardData.cardName} 在手牌区找不到视图，跳过视觉恢复");
                continue;
            }

            controller.transform.SetParent(slot.transform);
            controller.transform.localPosition = UnityEngine.Vector3.zero;
            controller.transform.localScale = UnityEngine.Vector3.one;

            RectTransform rt = controller.GetComponent<RectTransform>();
            if (rt != null)
            {
                rt.anchorMin = new UnityEngine.Vector2(0.5f, 0.5f);
                rt.anchorMax = new UnityEngine.Vector2(0.5f, 0.5f);
                rt.pivot = new UnityEngine.Vector2(0.5f, 0.5f);
                rt.anchoredPosition = UnityEngine.Vector2.zero;
            }

            controller.isPlacedInSlot = true;
            controller.currentSlot = slot;

            NumberCardLayoutView view = controller.GetComponent<NumberCardLayoutView>();
            if (view != null) view.BindInstance(card);

            slot.currentCard = card;
            slot.filledNumberCardCount++;
        }
    }

    private static PlayerController FindHandCardController(Transform handArea, NumberCardInstance card)
    {
        foreach (Transform child in handArea)
        {
            PlayerController pc = child.GetComponent<PlayerController>();
            if (pc != null && pc.BoundCard == card)
            {
                return pc;
            }
        }
        return null;
    }

    #endregion

    #region 卡牌快照 / 重建（v2：结构自包含，不依赖资产名）

    /// <summary>把数字卡实例抓成结构快照（结构 + 实例动态数值）</summary>
    public static SavedNumberCard CaptureNumberCard(NumberCardInstance instance)
    {
        SavedNumberCard s = new SavedNumberCard();
        s.partA = new SavedNumberComponent();
        s.partB = new SavedNumberComponent();

        if (instance == null)
        {
            s.card = "";
            s.cardName = "";
            return s;
        }

        NumberCardData data = instance.cardData;
        if (data != null)
        {
            // 存图鉴身份（有资产名用资产名，运行时卡用结构指纹）：
            // 恢复时写回 SO.name，图鉴 key 与保存前严格一致，不会因"无名"而丢失收录。
            s.card = CardCodexManager.GetNumberCardCodexKey(data) ?? "";
            s.cardName = data.cardName;
            s.logicalType = (int)data.logicalType;
            s.layoutType = (int)data.layoutType;
            s.hasPartB = data.partB != null;
            s.partA = CaptureComponent(data.partA);
            s.partB = CaptureComponent(data.partB);
        }
        else
        {
            s.card = "";
            s.cardName = "";
        }

        s.valueA = instance.currentA;
        s.valueB = instance.currentB;
        s.diceSidesA = instance.currentDiceSidesA;
        s.diceSidesB = instance.currentDiceSidesB;
        return s;
    }

    /// <summary>
    /// 按结构快照重建 NumberCardData。
    /// 一律 CreateInstance 生成实例专属副本：既不依赖卡库/资产名，
    /// 也不会影响商店里共享的库资产。
    /// </summary>
    public static NumberCardData BuildNumberCardData(SavedNumberCard s)
    {
        if (s == null) return null;

        NumberCardData data = ScriptableObject.CreateInstance<NumberCardData>();
        // 保留原始身份（资产名或结构指纹），图鉴 key 与保存前口径一致
        data.name = string.IsNullOrEmpty(s.card) ? "" : s.card;
        // 卡面文本只取 cardName：s.card 可能是指纹（"#num:..."），不能当显示名用
        data.cardName = s.cardName ?? "";
        data.logicalType = (NumberCardData.LogicalType)Mathf.Clamp(s.logicalType, 0, 3);
        data.layoutType = (NumberCardLayoutType)Mathf.Clamp(s.layoutType, 0, 3);

        data.partA = BuildComponent(s.partA);
        if (data.partA == null) data.partA = new NumberComponent();

        data.partB = s.hasPartB ? BuildComponent(s.partB) : null;
        if (s.hasPartB && data.partB == null) data.partB = new NumberComponent();

        return data;
    }

    /// <summary>按结构快照重建数字卡实例（数值优先取实例动态值）</summary>
    public static NumberCardInstance BuildNumberCardInstance(SavedNumberCard s)
    {
        NumberCardData data = BuildNumberCardData(s);
        if (data == null) return null;

        NumberCardInstance instance = new NumberCardInstance(data);
        instance.currentA = s.valueA;
        instance.currentB = s.valueB;
        instance.currentDiceSidesA = s.diceSidesA;
        instance.currentDiceSidesB = s.diceSidesB;
        return instance;
    }

    private static SavedNumberComponent CaptureComponent(NumberComponent c)
    {
        if (c == null) return new SavedNumberComponent();
        return new SavedNumberComponent
        {
            isDice = c.isDice,
            isIncremental = c.isIncremental,
            isGolden = c.isGolden,
            value = c.value,
            diceSides = c.diceSides
        };
    }

    private static NumberComponent BuildComponent(SavedNumberComponent c)
    {
        if (c == null) return null;
        return new NumberComponent
        {
            isDice = c.isDice,
            isIncremental = c.isIncremental,
            isGolden = c.isGolden,
            value = c.value,
            diceSides = c.diceSides
        };
    }

    /// <summary>抓取填空卡结构快照</summary>
    public static SavedFormulaCard CaptureFormulaCard(FormulaCardData card)
    {
        SavedFormulaCard s = new SavedFormulaCard();
        if (card == null) return s;

        s.name = card.name;
        s.id = card.FormulaCardId;
        s.pattern = card.Pattern;
        s.requiredCount = card.RequiredCount;
        s.price = card.CardPrice;
        return s;
    }

    /// <summary>快照是否代表"无公式卡"</summary>
    public static bool IsEmptyFormula(SavedFormulaCard s)
    {
        return s == null ||
               (string.IsNullOrEmpty(s.name) && string.IsNullOrEmpty(s.pattern) && s.id == 0);
    }

    /// <summary>
    /// 解析填空卡：真资产名 → 卡库 id（运行时卡）→ 已加载同类资产 → 按结构重建。
    /// 四级依次兜底，任何一级命中即可恢复；不会再因"卡是运行时对象"而整档作废。
    /// </summary>
    public static FormulaCardData ResolveFormulaCard(SavedFormulaCard s)
    {
        if (IsEmptyFormula(s)) return null;

        // 1. 真资产（如 starterFormulaCards 里的 .asset）
        if (!string.IsNullOrEmpty(s.name))
        {
            FormulaCardData byName = FindFormulaCardData(s.name);
            if (byName != null) return byName;
        }

        // 2. 运行时卡库：FormulaCardId 唯一
        CardManager cm = CardManager.Instance;
        if (cm != null && cm.formulaCardLibrary != null && s.id != 0)
        {
            FormulaCardData byId = cm.formulaCardLibrary.GetCardById(s.id);
            if (byId != null) return byId;
        }

        // 3. 已加载的同类资产（覆盖未挂进卡库的资产）
        FormulaCardData[] loaded = Resources.FindObjectsOfTypeAll<FormulaCardData>();
        for (int i = 0; i < loaded.Length; i++)
        {
            FormulaCardData candidate = loaded[i];
            if (candidate != null && s.id != 0 && candidate.FormulaCardId == s.id)
            {
                return candidate;
            }
        }

        // 4. 结构重建兜底（卡库被改动/资产被删时不至于丢整档）
        if (!string.IsNullOrEmpty(s.pattern))
        {
            FormulaCardData rebuild = ScriptableObject.CreateInstance<FormulaCardData>();
            rebuild.name = string.IsNullOrEmpty(s.name) ? s.pattern : s.name;
            rebuild.Name = s.pattern;
            rebuild.Pattern = s.pattern;
            rebuild.RequiredCount = s.requiredCount > 0 ? s.requiredCount : 1;
            rebuild.CardPrice = s.price;
            rebuild.FormulaCardId = s.id;
            return rebuild;
        }

        return null;
    }

    #endregion

    #region 资产查找

    // 存档以 ScriptableObject.name（资产文件名）作为持久化标识。
    // 关键约束：卡库（NumberCardLibrary / FormulaCardLibrary）只用于商店抽卡，
    // "起始牌组"里的初始卡牌并不在卡库中（例：Library/2.asset、~6~、InitialFormula），
    // 因此资产解析必须覆盖「卡库 ∪ 起始牌组 ∪ 当前已加载的全部同类资产」，
    // 否则初始卡牌会解析失败，导致整份存档被判定无效（历史缺陷）。
    private static Dictionary<string, NumberCardData> numberCardIndex;
    private static Dictionary<string, FormulaCardData> formulaCardIndex;

    /// <summary>清除资产索引缓存（保存/加载前调用，确保新建或新加载的资产能被解析）</summary>
    public static void InvalidateAssetIndex()
    {
        numberCardIndex = null;
        formulaCardIndex = null;
    }

    /// <summary>按资产名（SO.name）查找数字卡数据</summary>
    public static NumberCardData FindNumberCardData(string assetName)
    {
        if (string.IsNullOrEmpty(assetName)) return null;

        Dictionary<string, NumberCardData> index = GetNumberCardIndex();
        if (index == null) return null;

        NumberCardData data;
        return index.TryGetValue(assetName, out data) ? data : null;
    }

    /// <summary>按资产名（SO.name）查找填空卡数据</summary>
    public static FormulaCardData FindFormulaCardData(string assetName)
    {
        if (string.IsNullOrEmpty(assetName)) return null;

        Dictionary<string, FormulaCardData> index = GetFormulaCardIndex();
        if (index == null) return null;

        FormulaCardData data;
        return index.TryGetValue(assetName, out data) ? data : null;
    }

    private static Dictionary<string, NumberCardData> GetNumberCardIndex()
    {
        if (numberCardIndex != null) return numberCardIndex;

        CardManager cm = CardManager.Instance;
        if (cm == null) return null; // 管理器尚未就绪：暂不建缓存，下次调用再建

        Dictionary<string, NumberCardData> index =
            new Dictionary<string, NumberCardData>(StringComparer.Ordinal);

        // 1. 商店卡库
        if (cm.numberCardLibrary != null)
        {
            AppendNumberCards(index, cm.numberCardLibrary.allCards);
        }

        // 2. 起始牌组（初始卡牌的唯一可靠来源）
        AppendNumberCards(index, cm.starterNumberCards);

        // 3. 库存自己引用的卡库（可能与 CardManager 上的是同一份，去重由 TryAdd 处理）
        PlayerCardInventory inv = PlayerCardInventory.Instance;
        if (inv != null && inv.numberCardLibrary != null)
        {
            AppendNumberCards(index, inv.numberCardLibrary.allCards);
        }

        // 4. 兜底：当前已加载的全部数字卡资产（覆盖未挂进任何列表的资产）
        AppendNumberCards(index, Resources.FindObjectsOfTypeAll<NumberCardData>());

        numberCardIndex = index;
        return index;
    }

    private static Dictionary<string, FormulaCardData> GetFormulaCardIndex()
    {
        if (formulaCardIndex != null) return formulaCardIndex;

        CardManager cm = CardManager.Instance;
        if (cm == null) return null;

        Dictionary<string, FormulaCardData> index =
            new Dictionary<string, FormulaCardData>(StringComparer.Ordinal);

        if (cm.formulaCardLibrary != null)
        {
            AppendFormulaCards(index, cm.formulaCardLibrary.allCards);
        }

        // 起始公式卡同样可能不在卡库中（例：StarterCards/InitialFormula.asset）
        AppendFormulaCards(index, cm.starterFormulaCards);

        AppendFormulaCards(index, Resources.FindObjectsOfTypeAll<FormulaCardData>());

        formulaCardIndex = index;
        return index;
    }

    private static void AppendNumberCards(Dictionary<string, NumberCardData> index,
                                          IList<NumberCardData> cards)
    {
        if (index == null || cards == null) return;

        for (int i = 0; i < cards.Count; i++)
        {
            NumberCardData card = cards[i];
            if (card == null) continue;

            string key = card.name;
            if (string.IsNullOrEmpty(key)) continue; // 运行时 CreateInstance 的临时资产没有资产名

            if (!index.ContainsKey(key))
            {
                index.Add(key, card);
            }
        }
    }

    private static void AppendFormulaCards(Dictionary<string, FormulaCardData> index,
                                           IList<FormulaCardData> cards)
    {
        if (index == null || cards == null) return;

        for (int i = 0; i < cards.Count; i++)
        {
            FormulaCardData card = cards[i];
            if (card == null) continue;

            string key = card.name;
            if (string.IsNullOrEmpty(key)) continue;

            if (!index.ContainsKey(key))
            {
                index.Add(key, card);
            }
        }
    }

    /// <summary>按 id 查找祝福数据</summary>
    public static BlessingData FindBlessingData(int blessingId)
    {
        if (BlessingManager.Instance == null || BlessingManager.Instance.blessingLibrary == null) return null;
        return BlessingManager.Instance.blessingLibrary.GetBlessingById(blessingId);
    }

    #endregion

    #region 文件读写 / 混淆 / 校验

    private static void WriteFile(RunSaveData data)
    {
        if (data == null) return;
        try
        {
            string json = JsonUtility.ToJson(data);
            string payload = Obfuscate(json);
            string checksum = ComputeChecksum(json);
            string content = FileMagic + "|" + payload + "|" + checksum;
            System.IO.File.WriteAllText(SavePath, content);
            Debug.Log($"[RunSave] 局内存档已保存：{SavePath}");
        }
        catch (Exception e)
        {
            Debug.LogError($"[RunSave] 存档保存失败：{e.Message}\n{e.StackTrace}");
        }
    }

    /// <summary>读取 + 校验存档；任何一步失败返回 null（不删除文件，但视为不可用）</summary>
    private static RunSaveData TryLoadValidated()
    {
        try
        {
            if (!System.IO.File.Exists(SavePath)) return null;

            // 说明：资产索引不在此处重建。HasValidSave 会被主菜单按钮反复查询，
            // 每次重建要扫描全部已加载资产；索引改动只在保存时（BuildSnapshot）重建一次即可，
            // 跨会话时静态字段本来就会随进程/域重载清空。
            string content = System.IO.File.ReadAllText(SavePath);
            string[] parts = content.Split('|');
            if (parts.Length != 3 || parts[0] != FileMagic)
            {
                Debug.LogWarning("[RunSave] 存档格式不识别，视为无效");
                return null;
            }

            string json = Deobfuscate(parts[1]);

            // 完整性校验：任何篡改都会导致哈希不一致
            if (ComputeChecksum(json) != parts[2])
            {
                Debug.LogWarning("[RunSave] 存档校验失败（可能被篡改或损坏），视为无效");
                return null;
            }

            RunSaveData data = JsonUtility.FromJson<RunSaveData>(json);
            if (data == null)
            {
                Debug.LogWarning("[RunSave] 存档反序列化失败");
                return null;
            }

            if (!ValidateRunSave(data))
            {
                return null;
            }

            return data;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[RunSave] 存档读取失败：{e.Message}");
            return null;
        }
    }

    /// <summary>XOR + Base64 混淆（阻止直接用文本编辑器改档）</summary>
    private static string Obfuscate(string json)
    {
        byte[] raw = Encoding.UTF8.GetBytes(json);
        byte[] key = Encoding.UTF8.GetBytes(SecretKey);
        for (int i = 0; i < raw.Length; i++)
        {
            raw[i] ^= key[i % key.Length];
        }
        return Convert.ToBase64String(raw);
    }

    private static string Deobfuscate(string payload)
    {
        byte[] raw = Convert.FromBase64String(payload);
        byte[] key = Encoding.UTF8.GetBytes(SecretKey);
        for (int i = 0; i < raw.Length; i++)
        {
            raw[i] ^= key[i % key.Length];
        }
        return Encoding.UTF8.GetString(raw);
    }

    /// <summary>SHA-256(payloadJson + SecretKey) 的十六进制串</summary>
    private static string ComputeChecksum(string json)
    {
        using (SHA256 sha = SHA256.Create())
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json + SecretKey);
            byte[] hash = sha.ComputeHash(bytes);

            StringBuilder sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }

    #endregion

    #region 不变量验证（防作弊第二道关卡）

    /// <summary>骰子面数上限：游戏内最高 20（赌场专员），留足余量只用来拦住明显被改过的值</summary>
    private const int MaxDiceSides = 100000;
    /// <summary>
    /// 数字组件/实例数值上限：字段本身是 int，任何 int 都是可表示值；
    /// 上限只用于拦住明显被改过的值。取 int.MaxValue 避免长局（无尽模式）里
    /// 数值正常增长后被误判成篡改导致整档作废。
    /// </summary>
    private const int MaxCardComponentValue = int.MaxValue;
    /// <summary>单个祝福的层数上限（无尽模式可叠很高，只拦明显异常值）</summary>
    private const int MaxBlessingStack = 100000;

    /// <summary>校验单个数字组件快照是否合法</summary>
    private static bool IsValidComponent(SavedNumberComponent c)
    {
        if (c == null) return false;
        if (c.diceSides < 0 || c.diceSides > MaxDiceSides) return false;
        if (c.value < -MaxCardComponentValue || c.value > MaxCardComponentValue) return false;

        // 骰子必须有面数；非骰子不应带面数（赌具升级/赌场专员只改实例字段，不动结构）
        if (c.isDice && c.diceSides <= 0) return false;
        return true;
    }

    /// <summary>校验数字卡结构快照（库存与商店共用）</summary>
    private static bool IsValidNumberCardSnapshot(SavedNumberCard s)
    {
        if (s == null) return false;
        if (s.logicalType < 0 || s.logicalType > 3) return false;
        if (s.layoutType < 0 || s.layoutType > 3) return false;
        if (!IsValidComponent(s.partA)) return false;
        if (s.hasPartB && !IsValidComponent(s.partB)) return false;

        if (s.diceSidesA < 0 || s.diceSidesA > MaxDiceSides) return false;
        if (s.diceSidesB < 0 || s.diceSidesB > MaxDiceSides) return false;
        if (s.valueA < -MaxCardComponentValue || s.valueA > MaxCardComponentValue) return false;
        if (s.valueB < -MaxCardComponentValue || s.valueB > MaxCardComponentValue) return false;

        // 必须至少有一种可识别的身份：资产名 / 显示名 / 结构（partA 已在上面校验）
        return true;
    }

    /// <summary>
    /// 对解析后的存档做业务不变量验证。
    /// 即使攻击者同时改写哈希（拿到密钥），逻辑上不可能的数值也会在这里被拒绝。
    /// </summary>
    private static bool ValidateRunSave(RunSaveData d)
    {
        if (d.saveVersion != SaveVersion)
        {
            Debug.LogWarning($"[RunSave] 存档版本不匹配：{d.saveVersion} ≠ {SaveVersion}");
            return false;
        }

        if (d.sceneState < 0 || d.sceneState > 2) return false;
        if (d.gameMode < 0 || d.gameMode > 2) return false;

        // 点数必须可解析，且与异或掩码副本一致
        BigInteger points = SavingData.StringToBigInteger(d.currentPoints);
        if (d.pointsShadow != (points ^ PointsShadowMask).ToString())
        {
            Debug.LogWarning("[RunSave] 点数冗余校验不一致，存档无效");
            return false;
        }

        // 回合范围（防御性放宽到十万回合，无尽模式理论上可无限）
        if (d.currentRound < 1 || d.currentRound > 100000) return false;

        // 库存（数量下限取 Inspector 配置；玩家库存实例尚未就绪时按 1 兜底，
        // 避免"主菜单刷新早于 Awake"这类时序问题把好档误判成废档）
        int minNumberCount = PlayerCardInventory.Instance != null
            ? PlayerCardInventory.Instance.minNumberCardCount : 1;
        int minFormulaCount = PlayerCardInventory.Instance != null
            ? PlayerCardInventory.Instance.minFormulaCardCount : 1;

        if (d.numberCards == null || d.numberCards.Count < minNumberCount)
        {
            Debug.LogWarning("[RunSave] 数字卡数量低于下限");
            return false;
        }
        if (d.numberCards.Count > 10000) return false;
        for (int i = 0; i < d.numberCards.Count; i++)
        {
            SavedNumberCard saved = d.numberCards[i];
            if (!IsValidNumberCardSnapshot(saved))
            {
                Debug.LogWarning($"[RunSave] 数字卡结构非法（第 {i} 张）：" +
                                 $"{(saved == null ? "<空记录>" : saved.cardName)}");
                return false;
            }
        }

        // 填空卡（同样按结构快照校验，不再要求资产存在）
        if (d.formulaCards == null || d.formulaCards.Count < minFormulaCount)
        {
            Debug.LogWarning("[RunSave] 填空卡数量低于下限");
            return false;
        }
        if (d.formulaCards.Count > 10000) return false;
        for (int i = 0; i < d.formulaCards.Count; i++)
        {
            SavedFormulaCard saved = d.formulaCards[i];
            if (IsEmptyFormula(saved) || string.IsNullOrEmpty(saved.pattern))
            {
                Debug.LogWarning($"[RunSave] 填空卡结构缺失（第 {i} 张）");
                return false;
            }
            if (saved.requiredCount < 1 || saved.requiredCount > 20)
            {
                Debug.LogWarning($"[RunSave] 填空卡所需数量非法：{saved.requiredCount}");
                return false;
            }
        }

        // 手牌引用
        if (d.handInventoryIndices == null) return false;
        foreach (int idx in d.handInventoryIndices)
        {
            if (idx < 0 || idx >= d.numberCards.Count) return false;
        }

        // 公式槽位（当前公式卡同样按结构快照校验）
        int requiredCount = 0;
        bool hasFormula = !IsEmptyFormula(d.currentFormula);
        if (hasFormula)
        {
            if (string.IsNullOrEmpty(d.currentFormula.pattern) ||
                d.currentFormula.requiredCount < 1 || d.currentFormula.requiredCount > 20)
            {
                Debug.LogWarning("[RunSave] 当前公式卡结构非法");
                return false;
            }
            requiredCount = d.currentFormula.requiredCount;
        }

        if (d.selectedSlotHandIndices == null) return false;
        if (!hasFormula && d.selectedSlotHandIndices.Count > 0) return false;

        // 未结算时允许"一张都还没放"（列表为空）或"放了一部分"，
        // 只要不超过槽位总数即为合法——旧实现要求数量必须恰好等于 RequiredCount，
        // 导致"抽完牌还没摆就退出"的存档被误判作废。
        if (hasFormula && d.selectedSlotHandIndices.Count > requiredCount) return false;

        HashSet<int> usedHand = new HashSet<int>();
        foreach (int slotIdx in d.selectedSlotHandIndices)
        {
            if (slotIdx >= 0)
            {
                if (slotIdx >= d.handInventoryIndices.Count) return false;
                if (!usedHand.Add(slotIdx)) return false; // 同一张手牌不能占两个槽位
            }
        }

        // 结算待完成状态下必须已填满所有槽位（否则无法复算本次结算）
        if (d.sceneState == 2)
        {
            if (!hasFormula) return false;
            if (d.selectedSlotHandIndices.Count != requiredCount) return false;
            foreach (int slotIdx in d.selectedSlotHandIndices)
            {
                if (slotIdx < 0) return false;
            }
        }

        // 祝福
        if (d.ownedBlessings == null || d.blessingsEverPurchased == null) return false;

        // 同一祝福出现多条记录是合法状态（旧版本按"每次获得一条实例"写档），
        // 这里按 id 累加层数校验，不再因"同一 id 出现多次"整档作废。
        Dictionary<int, int> blessingTotals = new Dictionary<int, int>();
        foreach (SavedIntPair pair in d.ownedBlessings)
        {
            if (pair == null) return false;
            if (pair.v < 1 || pair.v > MaxBlessingStack) return false;
            if (FindBlessingData(pair.k) == null)
            {
                Debug.LogWarning($"[RunSave] 祝福 id 不存在：{pair.k}");
                return false;
            }

            int total;
            blessingTotals.TryGetValue(pair.k, out total);
            total += pair.v;
            if (total > MaxBlessingStack) return false;
            blessingTotals[pair.k] = total;
        }
        foreach (int id in d.blessingsEverPurchased)
        {
            if (FindBlessingData(id) == null) return false;
        }

        // 商店商品（数字卡/填空卡按结构快照校验；空槽位 card 为空串属正常）
        if (d.shopNumberCards == null || d.shopFormulaCards == null || d.shopBlessings == null) return false;
        foreach (SavedShopNumberItem item in d.shopNumberCards)
        {
            if (item == null) return false;
            if (!string.IsNullOrEmpty(item.card) || !string.IsNullOrEmpty(item.cardName))
            {
                if (item.partA == null) return false;
                if (item.logicalType < 0 || item.logicalType > 3) return false;
                if (item.layoutType < 0 || item.layoutType > 3) return false;
                if (!IsValidComponent(item.partA)) return false;
                if (item.hasPartB && !IsValidComponent(item.partB)) return false;
                if (item.diceSidesA < 0 || item.diceSidesA > MaxDiceSides) return false;
                if (item.diceSidesB < 0 || item.diceSidesB > MaxDiceSides) return false;
            }
            if (!IsNonNegativeIntegerString(item.price)) return false;
        }
        foreach (SavedShopFormulaItem item in d.shopFormulaCards)
        {
            if (item == null) return false;
            if (!string.IsNullOrEmpty(item.card) || !string.IsNullOrEmpty(item.pattern))
            {
                if (string.IsNullOrEmpty(item.pattern)) return false;
                if (item.requiredCount < 1 || item.requiredCount > 20) return false;
            }
            if (!IsNonNegativeIntegerString(item.price)) return false;
        }
        foreach (SavedShopBlessingItem item in d.shopBlessings)
        {
            if (item == null) return false;
            if (item.blessingId != 0 && FindBlessingData(item.blessingId) == null) return false;
            // 祝福价格是 BigInteger（24 亿经济体系下很容易超过 long），必须按大整数解析。
            // 允许负数：暗箱操作的祝福按"原价相反数的 2 倍"在售，负价是合法状态。
            if (!IsIntegerString(item.price)) return false;
        }

        // 槽位数与解锁次数的合理性
        if (d.numberCardCount < 0 || d.formulaCardCount < 0 || d.blessingCardCount < 0) return false;
        if (d.refreshCount < 0 || d.shopRefreshCount < 0) return false;
        if (d.totalRemovedNumberCards < 0 || d.totalRemovedFormulaCards < 0) return false;

        return true;
    }

    /// <summary>严格校验"十进制非负整数字符串"（用于价格等 BigInteger 字段）</summary>
    private static bool IsNonNegativeIntegerString(string value)
    {
        BigInteger parsed;
        if (!IsIntegerString(value, out parsed)) return false;
        return parsed >= BigInteger.Zero;
    }

    /// <summary>严格校验"十进制整数字符串"（允许负号：暗箱操作的负价祝福）</summary>
    private static bool IsIntegerString(string value)
    {
        BigInteger parsed;
        return IsIntegerString(value, out parsed);
    }

    private static bool IsIntegerString(string value, out BigInteger parsed)
    {
        parsed = BigInteger.Zero;
        if (string.IsNullOrEmpty(value)) return false;
        return BigInteger.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed);
    }

    #endregion
}
