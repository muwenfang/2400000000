using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 图鉴（收集）系统。
///
/// 展示规则（固定顺序，由本类统一给出）：
///  1. 数字卡：按资产编号升序（资产名 "002" → 2）；
///  2. 公式卡：按 FormulaCardId 升序；
///  3. 祝福：先按刷新行为分组（总是刷新 → 本回合限购 → 永不刷新），组内按 blessingId 升序。
///
/// 解锁规则：
///  · "获得即解锁"：所有获得通路都会点亮图鉴——
///    商店购买（ShopManager.TryBuy*）、卡牌包/多多益善（PlayerCardInventory.AddNumberCard）、
///    空想主义/神灯/好事成双（PlayerCardInventory.AddFormulaCard / BlessingManager.AcquireBlessing）；
///  · 唯一例外是"初始牌组"：开新局时白送的起手牌不解锁（调用方传 unlockCodex:false），
///    否则每开一局都会白点几张；
///  · 解锁是永久进度，写入独立文件 cardcodex.json，跨局、跨启动保留，
///    不受"重置玩家数据"、开新局、胜负结算影响（图鉴永不重置）。
///
/// 未解锁条目由 UI 显示上锁图标与"未解锁"。
///
/// 身份（codex key）规则——列表、解锁、查询三处必须共用同一函数：
///  · 有 SO.name（Assets 里的 .asset）→ 直接用资产名，与旧存档完全兼容；
///  · 运行时 CreateInstance 出来的卡（克隆、存档重建、运行时卡库）→ 数字卡用
///    「逻辑类型 + 组件结构指纹」（#num:...），公式卡用「#id」。
///    这样"没有资产名"不再等于"不入图鉴"，也不会出现列表有条目却永远点不亮。
/// </summary>
public static class CardCodexManager
{
    /// <summary>未解锁条目上显示的文本（Inspector 中 Text 的初始内容可与之保持一致）</summary>
    public const string LockedText = "未解锁";

    /// <summary>
    /// 祝福分组的展示顺序。
    /// 注意：不能直接用 BlessingData.RefreshBehavior 的枚举值排序——
    /// 它在代码里的声明顺序是 AlwaysRefresh(0) / NeverRefresh(1) / CurrentRoundOnly(2)，
    /// 而需求要求 CurrentRoundOnly 排在 NeverRefresh 之前。
    /// </summary>
    public enum BlessingGroup
    {
        AlwaysRefresh = 0,      // 总是刷新：可反复购买
        CurrentRoundOnly = 1,   // 本回合限购：本次商店最多出现一个
        NeverRefresh = 2        // 永不刷新：只能购买一次
    }

    /// <summary>一个祝福分组（分组标题 + 已排好序的祝福列表）</summary>
    public class BlessingGroupData
    {
        public BlessingGroup group;
        public BlessingData.RefreshBehavior behavior;
        public string title;
        public readonly List<BlessingData> blessings = new List<BlessingData>();

        public int Count { get { return blessings.Count; } }
    }

    private const int GroupCount = 3;

    #region 进度缓存与独立存档

    /// <summary>图鉴独立存档文件名（放在 Application.persistentDataPath 下）</summary>
    public const string SaveFileName = "cardcodex.json";

    // 图鉴以 cardcodex.json 为唯一权威来源；这里缓存它的内存视图。
    // 与 playerdata.json（玩家存档）完全解耦：玩家数据怎么重置都不会影响图鉴。
    private static CardCodexProgress cachedProgress;

    // 受限环境（离线回归/无写权限）下读写会抛异常，标记一次后不再重试，避免每次访问都抛
    private static bool ioUnavailable;

    /// <summary>丢弃进度缓存（下次访问时从磁盘重新载入）</summary>
    public static void InvalidateCache()
    {
        cachedProgress = null;
    }

    /// <summary>图鉴存档的完整路径；无法取得可写目录时返回 null</summary>
    public static string SaveFilePath
    {
        get
        {
            if (ioUnavailable) return null;

            try
            {
                return System.IO.Path.Combine(Application.persistentDataPath, SaveFileName);
            }
            catch (Exception)
            {
                ioUnavailable = true;
                return null;
            }
        }
    }

    private static CardCodexProgress Progress
    {
        get
        {
            if (cachedProgress == null) cachedProgress = LoadProgress();
            return cachedProgress;
        }
    }

    /// <summary>
    /// 载入进度：
    ///  1. 有 cardcodex.json → 直接读；
    ///  2. 没有 → 尝试从旧版 playerdata.json 的三张表迁移（只发生一次）；
    ///  3. 都没有 → 全新进度。
    /// </summary>
    private static CardCodexProgress LoadProgress()
    {
        string path = SaveFilePath;
        if (path != null && System.IO.File.Exists(path))
        {
            try
            {
                string json = System.IO.File.ReadAllText(path);
                CardCodexSaveData data = JsonUtility.FromJson<CardCodexSaveData>(json);
                if (data != null) return CardCodexProgress.FromData(data);
            }
            catch (Exception)
            {
                // 文件损坏：先备份再按空进度继续，绝不静默丢掉玩家的收集记录
                TryBackupBrokenFile(path);
                TryLogWarning("[图鉴] cardcodex.json 读取失败（文件可能损坏），已备份为 .bak，本次按空进度处理。");
            }
        }

        CardCodexProgress migrated = TryMigrateFromLegacySave();
        if (migrated != null)
        {
            SaveProgress(migrated);
            return migrated;
        }

        return new CardCodexProgress();
    }

    /// <summary>旧版把图鉴存在 playerdata.json；只在 cardcodex.json 尚不存在时迁移一次</summary>
    private static CardCodexProgress TryMigrateFromLegacySave()
    {
        try
        {
            DataSavingManager saving = DataSavingManager.Instance;
            if (saving == null) return null;

            saving.EnsureLoaded();
            CardCodexProgress legacy = CardCodexProgress.FromLegacy(saving.GetCurrentData());
            if (legacy.TotalCount == 0) return null;

            // 迁移成功后清掉旧字段：避免以后删掉 cardcodex.json 又"复活"一份过期快照
            ClearLegacyLists(saving.GetCurrentData());
            saving.SaveNow();

            return legacy;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void ClearLegacyLists(SavingData legacy)
    {
        if (legacy == null) return;
        if (legacy.unlockedNumberCards != null) legacy.unlockedNumberCards.Clear();
        if (legacy.unlockedFormulaCards != null) legacy.unlockedFormulaCards.Clear();
        if (legacy.unlockedBlessings != null) legacy.unlockedBlessings.Clear();
    }

    /// <summary>把内存进度写到 cardcodex.json（每次解锁立即调用，不等通关/退出）</summary>
    private static void SaveProgress(CardCodexProgress progress)
    {
        if (progress == null) return;

        string path = SaveFilePath;
        if (path == null) return;

        try
        {
            CardCodexSaveData data = new CardCodexSaveData();
            progress.WriteTo(data);
            System.IO.File.WriteAllText(path, JsonUtility.ToJson(data, true));
        }
        catch (Exception)
        {
            ioUnavailable = true;
            TryLogWarning("[图鉴] 写入 cardcodex.json 失败，本次会话的解锁可能不会保留。");
        }
    }

    /// <summary>离线回归里 Debug.Log 会抛异常，日志本身也必须兜住</summary>
    private static void TryLogWarning(string message)
    {
        try { Debug.LogWarning(message); } catch (Exception) { /* 仅日志，忽略 */ }
    }

    /// <summary>把损坏的图鉴文件另存为 .bak（保留证据，避免被后续写入直接覆盖）</summary>
    private static void TryBackupBrokenFile(string path)
    {
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            if (!System.IO.File.Exists(path)) return;
            System.IO.File.Copy(path, path + ".bak", true);
        }
        catch (Exception)
        {
            // 备份失败不影响主流程
        }
    }

    #endregion

    #region 解锁（由各"获得"入口调用）

    /// <summary>解锁一张数字卡。返回 true 表示本次才解锁</summary>
    public static bool UnlockNumberCard(NumberCardData card)
    {
        string codexKey = GetNumberCardCodexKey(card);
        if (string.IsNullOrEmpty(codexKey)) return false;

        return ApplyUnlock(delegate (CardCodexProgress p) { return p.UnlockNumberCard(codexKey); });
    }

    /// <summary>解锁一张公式卡。返回 true 表示本次才解锁</summary>
    public static bool UnlockFormulaCard(FormulaCardData card)
    {
        string codexKey = GetFormulaCardCodexKey(card);
        if (string.IsNullOrEmpty(codexKey)) return false;

        return ApplyUnlock(delegate (CardCodexProgress p) { return p.UnlockFormulaCard(codexKey); });
    }

    #endregion

    #region 图鉴身份（codex key）

    /// <summary>
    /// 数字卡的图鉴身份：
    ///  1. 有资产名（正常 .asset）→ 直接用资产名，与旧存档的 key 完全一致；
    ///  2. 运行时 CreateInstance 出来的卡（狂赌之渊/赌具升级克隆、存档重建、卡库运行时生成）
    ///     没有资产名 → 用「逻辑类型 + 两个组件的结构指纹」当 key。
    /// 关键点：图鉴列表与解锁必须用同一个函数，否则会出现"列表里有这张卡但永远点不亮"。
    /// </summary>
    public static string GetNumberCardCodexKey(NumberCardData card)
    {
        if (card == null) return null;

        string assetName = SafeReadName(card);
        if (!string.IsNullOrEmpty(assetName)) return assetName;

        return BuildNumberCardStructuralKey(card.logicalType, card.partA, card.partB);
    }

    /// <summary>
    /// 结构指纹（纯函数，可离线回归）：同一张卡的同一结构 → 同一 key。
    /// 不使用 cardName：它本身有重复（如 123/124、118/120），不能当唯一标识。
    /// </summary>
    public static string BuildNumberCardStructuralKey(NumberCardData.LogicalType logicalType,
        NumberComponent a, NumberComponent b)
    {
        return "#num:" + (int)logicalType + ":" + DescribeComponent(a) + "/" + DescribeComponent(b);
    }

    /// <summary>组件描述：类型 + 数值 + 黄金标记 + 骰子面数（只用于拼 key，不参与运算）</summary>
    private static string DescribeComponent(NumberComponent c)
    {
        if (c == null) return "-";

        string kind = c.isDice ? "d" : (c.isIncremental ? "i" : "v");
        string golden = c.isGolden ? "g" : "";
        string sides = c.isDice ? "s" + c.diceSides : "";
        return kind + c.value + golden + sides;
    }

    /// <summary>公式卡的图鉴身份：有资产名用资产名，运行时对象退化为 "#id"（与列表旧口径一致）</summary>
    public static string GetFormulaCardCodexKey(FormulaCardData card)
    {
        if (card == null) return null;

        string assetName = SafeReadName(card);
        if (!string.IsNullOrEmpty(assetName)) return assetName;

        return "#" + card.FormulaCardId.ToString();
    }

    /// <summary>
    /// 读取资产名。图鉴只是附加记录：受限环境（离线回归）下访问 name 可能抛异常，
    /// 这里兜住异常并返回 null，交给结构指纹兜底，绝不让"获得卡牌"主流程中断。
    /// </summary>
    private static string SafeReadName(UnityEngine.Object asset)
    {
        if (asset == null) return null;

        try
        {
            return asset.name;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>解锁一个祝福（按 blessingId 记录）。返回 true 表示本次才解锁</summary>
    public static bool UnlockBlessing(BlessingData blessing)
    {
        if (blessing == null) return false;

        int blessingId = blessing.blessingId;
        return ApplyUnlock(delegate (CardCodexProgress p) { return p.UnlockBlessing(blessingId); });
    }

    /// <summary>执行解锁并立即落盘（图鉴是跨局进度，不能等胜利/退出时才保存）</summary>
    private static bool ApplyUnlock(Func<CardCodexProgress, bool> unlock)
    {
        if (unlock == null) return false;

        CardCodexProgress progress = Progress;
        if (!unlock(progress)) return false;

        SaveProgress(progress);
        return true;
    }

    #endregion

    #region 查询

    public static bool IsNumberCardUnlocked(NumberCardData card)
    {
        string codexKey = GetNumberCardCodexKey(card);
        if (codexKey == null) return false;
        return Progress.IsNumberCardUnlocked(codexKey);
    }

    public static bool IsFormulaCardUnlocked(FormulaCardData card)
    {
        string codexKey = GetFormulaCardCodexKey(card);
        if (codexKey == null) return false;
        return Progress.IsFormulaCardUnlocked(codexKey);
    }

    public static bool IsBlessingUnlocked(BlessingData blessing)
    {
        if (blessing == null) return false;
        return Progress.IsBlessingUnlocked(blessing.blessingId);
    }

    #endregion

    #region 展示列表（固定顺序）

    /// <summary>
    /// 全部数字卡，按资产编号升序。
    /// 来源是商店卡库（NumberCardLibrary），即"能被买到的卡"；
    /// 资产名重复（同一资产被引用两次）时只保留第一次出现的那张。
    /// </summary>
    public static List<NumberCardData> GetOrderedNumberCards()
    {
        List<NumberCardData> result = new List<NumberCardData>();

        NumberCardLibrary library = FindNumberCardLibrary();
        if (library == null || library.allCards == null)
        {
            Debug.LogWarning("[图鉴] 找不到数字卡库（NumberCardLibrary），图鉴的数字卡列表为空。");
            return result;
        }

        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        List<NumberCardSortEntry> entries = new List<NumberCardSortEntry>(library.allCards.Count);

        for (int i = 0; i < library.allCards.Count; i++)
        {
            NumberCardData card = library.allCards[i];
            if (card == null) continue;

            // partA 缺失的资产属于未配置完整的卡（买不到、也显示不出卡面），不进图鉴
            if (card.partA == null) continue;

            // 用统一的 codex key 去重：有资产名用资产名，运行时卡用结构指纹。
            // 不能因为"运行时对象没有 name"就跳过——那会让图鉴缺条目、
            // 且与 UnlockNumberCard 的口径不一致（列表里有、却永远点不亮）。
            string codexKey = GetNumberCardCodexKey(card);
            if (string.IsNullOrEmpty(codexKey)) continue;
            if (!seen.Add(codexKey)) continue;

            entries.Add(new NumberCardSortEntry
            {
                card = card,
                assetName = codexKey,
                sortId = ParseNumberCardSortId(codexKey)
            });
        }

        // 预先算好名字与序号：比较函数里反复访问 SO.name 每次都会走一次原生调用
        entries.Sort(delegate (NumberCardSortEntry a, NumberCardSortEntry b)
        {
            return CompareNumberCardSortKey(a.assetName, a.sortId, b.assetName, b.sortId);
        });

        for (int i = 0; i < entries.Count; i++) result.Add(entries[i].card);
        return result;
    }

    /// <summary>全部公式卡，按 FormulaCardId 升序</summary>
    public static List<FormulaCardData> GetOrderedFormulaCards()
    {
        List<FormulaCardData> result = new List<FormulaCardData>();

        FormulaCardLibrary library = FindFormulaCardLibrary();
        if (library == null || library.allCards == null)
        {
            Debug.LogWarning("[图鉴] 找不到公式卡库（FormulaCardLibrary），图鉴的公式卡列表为空。");
            return result;
        }

        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        List<FormulaCardSortEntry> entries = new List<FormulaCardSortEntry>(library.allCards.Count);

        for (int i = 0; i < library.allCards.Count; i++)
        {
            FormulaCardData card = library.allCards[i];
            if (card == null) continue;

            // 统一身份：有资产名用资产名，运行时卡退化为 "#id"（与解锁口径一致）
            string key = GetFormulaCardCodexKey(card);
            if (string.IsNullOrEmpty(key)) continue;
            if (!seen.Add(key)) continue;

            entries.Add(new FormulaCardSortEntry
            {
                card = card,
                assetName = key,
                sortId = card.FormulaCardId
            });
        }

        entries.Sort(delegate (FormulaCardSortEntry a, FormulaCardSortEntry b)
        {
            return CompareFormulaCardSortKey(a.sortId, a.assetName, b.sortId, b.assetName);
        });

        for (int i = 0; i < entries.Count; i++) result.Add(entries[i].card);
        return result;
    }

    /// <summary>
    /// 全部祝福，按"总是刷新 → 本回合限购 → 永不刷新"分三组，组内按 blessingId 升序。
    /// 固定返回 3 个分组（某组为空时 Count 为 0），调用方可直接按顺序铺 UI。
    /// </summary>
    public static List<BlessingGroupData> GetOrderedBlessingGroups()
    {
        List<BlessingData> all = new List<BlessingData>();

        BlessingLibrary library = FindBlessingLibrary();
        if (library != null && library.allBlessings != null)
        {
            all.AddRange(library.allBlessings);
        }
        else
        {
            Debug.LogWarning("[图鉴] 找不到祝福库（BlessingLibrary），图鉴的祝福列表为空。");
        }

        return BuildBlessingGroups(all);
    }

    /// <summary>纯逻辑：分组 + 去重 + 组内排序（不访问 Unity API，可离线回归）</summary>
    public static List<BlessingGroupData> BuildBlessingGroups(IEnumerable<BlessingData> source)
    {
        List<BlessingGroupData> groups = new List<BlessingGroupData>(GroupCount);
        for (int i = 0; i < GroupCount; i++)
        {
            BlessingGroup group = (BlessingGroup)i;
            groups.Add(new BlessingGroupData
            {
                group = group,
                behavior = ToRefreshBehavior(group),
                title = GetBlessingGroupTitle(group)
            });
        }

        HashSet<int> seenIds = new HashSet<int>();
        if (source != null)
        {
            foreach (BlessingData data in source)
            {
                if (data == null) continue;
                // blessingId 是祝福的图鉴身份；同一 id 被库引用两次时只显示一次
                if (!seenIds.Add(data.blessingId)) continue;

                int index = (int)GetBlessingGroup(data.refreshBehavior);
                if (index < 0 || index >= groups.Count) index = 0;
                groups[index].blessings.Add(data);
            }
        }

        for (int i = 0; i < groups.Count; i++)
        {
            groups[i].blessings.Sort(CompareBlessing);
        }

        return groups;
    }

    #endregion

    #region 排序 / 分组（纯函数，离线可测）

    private class NumberCardSortEntry
    {
        public NumberCardData card;
        public string assetName;
        public int sortId;
    }

    private class FormulaCardSortEntry
    {
        public FormulaCardData card;
        public string assetName;
        public int sortId;
    }

    /// <summary>
    /// 从数字卡资产名解析图鉴序号：工程内数字卡资产名形如 "002" / "123"（纯数字）。
    /// 解析失败（如 "{0}"、空名）返回 int.MaxValue，让这类条目排到最后，再由资产名做稳定排序。
    /// 必须按数值而不是字符串排序："10" 的字符串序在 "2" 之前，会让图鉴顺序错乱。
    /// </summary>
    public static int ParseNumberCardSortId(string assetName)
    {
        if (string.IsNullOrEmpty(assetName)) return int.MaxValue;

        string trimmed = assetName.Trim();

        int value;
        if (int.TryParse(trimmed, out value)) return value;

        // 运行时卡库（NumberCardLibrary.InitializeDefaultCards）生成的卡名形如 "num_12"，
        // 与 Assets 里的 "012" 是同一编号体系；不解析前缀会让它们全部排到末尾、顺序错乱。
        const string RuntimePrefix = "num_";
        if (trimmed.StartsWith(RuntimePrefix, StringComparison.Ordinal) &&
            int.TryParse(trimmed.Substring(RuntimePrefix.Length), out value))
        {
            return value;
        }

        return int.MaxValue;
    }

    /// <summary>数字卡排序比较：序号升序，序号相同按资产名字典序</summary>
    public static int CompareNumberCardSortKey(string assetNameA, int sortIdA, string assetNameB, int sortIdB)
    {
        int byId = sortIdA.CompareTo(sortIdB);
        if (byId != 0) return byId;
        return string.CompareOrdinal(assetNameA ?? string.Empty, assetNameB ?? string.Empty);
    }

    /// <summary>公式卡排序比较：FormulaCardId 升序，id 相同按资产名字典序（兜底稳定）</summary>
    public static int CompareFormulaCardSortKey(int sortIdA, string assetNameA, int sortIdB, string assetNameB)
    {
        int byId = sortIdA.CompareTo(sortIdB);
        if (byId != 0) return byId;
        return string.CompareOrdinal(assetNameA ?? string.Empty, assetNameB ?? string.Empty);
    }

    /// <summary>祝福组内排序：blessingId 升序</summary>
    public static int CompareBlessing(BlessingData a, BlessingData b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a == null) return -1;
        if (b == null) return 1;
        return a.blessingId.CompareTo(b.blessingId);
    }

    /// <summary>把刷新行为映射到展示分组（总是刷新 → 本回合限购 → 永不刷新）</summary>
    public static BlessingGroup GetBlessingGroup(BlessingData.RefreshBehavior behavior)
    {
        switch (behavior)
        {
            case BlessingData.RefreshBehavior.CurrentRoundOnly:
                return BlessingGroup.CurrentRoundOnly;
            case BlessingData.RefreshBehavior.NeverRefresh:
                return BlessingGroup.NeverRefresh;
            default:
                return BlessingGroup.AlwaysRefresh;
        }
    }

    /// <summary>分组 → 刷新行为（与 GetBlessingGroup 互为逆映射）</summary>
    public static BlessingData.RefreshBehavior ToRefreshBehavior(BlessingGroup group)
    {
        switch (group)
        {
            case BlessingGroup.CurrentRoundOnly:
                return BlessingData.RefreshBehavior.CurrentRoundOnly;
            case BlessingGroup.NeverRefresh:
                return BlessingData.RefreshBehavior.NeverRefresh;
            default:
                return BlessingData.RefreshBehavior.AlwaysRefresh;
        }
    }

    /// <summary>分组标题（面板分组头直接用这个字符串）</summary>
    public static string GetBlessingGroupTitle(BlessingGroup group)
    {
        switch (group)
        {
            case BlessingGroup.CurrentRoundOnly:
                return "本回合限购";
            case BlessingGroup.NeverRefresh:
                return "永不刷新";
            default:
                return "总是刷新";
        }
    }

    #endregion

    #region 资产来源

    private static NumberCardLibrary FindNumberCardLibrary()
    {
        CardManager cardManager = CardManager.Instance;
        if (cardManager != null && cardManager.numberCardLibrary != null)
            return cardManager.numberCardLibrary;

        PlayerCardInventory inventory = PlayerCardInventory.Instance;
        if (inventory != null && inventory.numberCardLibrary != null)
            return inventory.numberCardLibrary;

        NumberCardLibrary[] found = Resources.FindObjectsOfTypeAll<NumberCardLibrary>();
        if (found != null && found.Length > 0) return found[0];

        return null;
    }

    private static FormulaCardLibrary FindFormulaCardLibrary()
    {
        CardManager cardManager = CardManager.Instance;
        if (cardManager != null && cardManager.formulaCardLibrary != null)
            return cardManager.formulaCardLibrary;

        FormulaCardLibrary[] found = Resources.FindObjectsOfTypeAll<FormulaCardLibrary>();
        if (found != null && found.Length > 0) return found[0];

        return null;
    }

    private static BlessingLibrary FindBlessingLibrary()
    {
        BlessingManager blessingManager = BlessingManager.Instance;
        if (blessingManager != null && blessingManager.blessingLibrary != null)
            return blessingManager.blessingLibrary;

        BlessingLibrary[] found = Resources.FindObjectsOfTypeAll<BlessingLibrary>();
        if (found != null && found.Length > 0) return found[0];

        return null;
    }

    #endregion
}
