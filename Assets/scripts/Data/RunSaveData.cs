using System.Collections.Generic;

/// <summary>
/// 局内运行存档（Run Save）数据结构。
/// 与 SavingData（历史最高纪录/难度设置等元数据）相互独立，只保存"当前这一局"的进行中状态。
/// 全部使用 JsonUtility 可序列化的扁平字段：
///  - BigInteger 一律转 string 存储（与 SavingData 同一口径）
///  - Dictionary 一律转 List&lt;SavedIntPair&gt; 存储
///
/// 【v2 卡牌持久化口径】
///   NumberCardLibrary / FormulaLibrary 里的卡**全部**是运行时 ScriptableObject.CreateInstance
///   生成的（CreatePreset / CreateCard 都不设 SO.name），SO.name 恒为空字符串；
///   "狂赌之渊 / 赌具升级"还会再克隆出新的运行时卡。v1 用 SO.name 当唯一标识，
///   于是玩家一旦买到库卡，存档里就写入空标识，读取时被判"资产不存在"→ 整份存档作废
///   （表现为"继续游戏"按钮消失，只能重开）。
///   v2 起每张卡都把**结构本身**写进存档（显示名 / 逻辑类型 / 布局 / 两个数字组件 /
///   实例动态数值），读取时按快照重建，不再依赖资产名或资产是否已加载。
/// </summary>
[System.Serializable]
public class RunSaveData
{
    // ============ 头部 ============
    /// <summary>存档格式版本（结构不兼容时递增，旧档校验失败作废）</summary>
    public int saveVersion;

    /// <summary>保存时的场景状态：0=游戏界面(未结算) 1=商店界面 2=已点击结算、动画期间退出</summary>
    public int sceneState;

    // ============ 全局进度 ============
    public int gameMode;              // GameManager.GameMode
    public bool isInvolutionMode;     // 内卷模式（静态标记，必须保存）
    public bool isEndlessMode;        // 无尽模式（静态标记，必须保存）

    /// <summary>当前点数（BigInteger 字符串）</summary>
    public string currentPoints;
    /// <summary>防作弊冗余：currentPoints 的异或掩码副本，加载时交叉比对</summary>
    public string pointsShadow;

    public int currentRound;
    public string stageRequirement;

    /// <summary>本局统计数据（用于通关时写入历史纪录）</summary>
    public string roundMaxNumberCardValue;
    public long roundMaxMultiplier;
    public string roundMaxCalculationValue;

    /// <summary>经验主义祝福引用的"上一回合最大数字卡"（库存索引，-1 表示无）</summary>
    public int lastRoundMaxInventoryIndex = -1;

    // 难度开关（DifficultySettingsManager 的静态标记）
    public bool diffOneMoreCard;
    public bool diffHigherCost;

    // ============ 玩家库存 ============
    /// <summary>拥有的数字卡实例（含结构快照与实例级动态数值）</summary>
    public List<SavedNumberCard> numberCards = new List<SavedNumberCard>();
    /// <summary>拥有的填空卡（结构快照，顺序即购买顺序）</summary>
    public List<SavedFormulaCard> formulaCards = new List<SavedFormulaCard>();

    // ============ 手牌 / 公式区 ============
    /// <summary>本回合手牌（库存索引列表；商店状态时为上一回合的手牌，照常保存）</summary>
    public List<int> handInventoryIndices = new List<int>();
    /// <summary>当前公式卡结构快照（name/id/pattern 全空 = 未选公式卡）</summary>
    public SavedFormulaCard currentFormula = new SavedFormulaCard();
    /// <summary>公式槽位 → 手牌索引（-1 = 空）</summary>
    public List<int> selectedSlotHandIndices = new List<int>();
    /// <summary>嗜赌如命/爱财如命的本回合抽卡标记</summary>
    public bool drewDiceCardThisRound;
    public bool drewGoldenCardThisRound;
    /// <summary>慈爱星"已应用计数"（CardManager 私有镜像）</summary>
    public int lastAppliedCompassionStarCount;

    // ============ 祝福系统 ============
    /// <summary>拥有的祝福：id → 层数（按获得顺序保存）</summary>
    public List<SavedIntPair> ownedBlessings = new List<SavedIntPair>();
    /// <summary>永久购买记录（NeverRefresh 判定用）</summary>
    public List<int> blessingsEverPurchased = new List<int>();

    // —— 累积效果数值（购买时叠加，无法由祝福列表重新推导，必须原样保存）——
    public long totalMultiplierBonus;
    public List<SavedIntPair> idealismDiceResults = new List<SavedIntPair>();   // 唯心主义
    public List<SavedDelayRecord> delayRecords = new List<SavedDelayRecord>();  // 延迟满足
    public List<SavedRuminationRecord> ruminationRecords = new List<SavedRuminationRecord>(); // 反刍
    public List<int> morningStarTargets = new List<int>();                      // 启明星锁定卡（库存索引）

    public int totalDialecticalCount;
    public int allGodsCount;
    public int luckTurnsCount;
    public int cardMasterCount;
    public int hasRichTreasure;
    public int wishCoinPurchaseCount;
    public int nihilismCount;
    public int darkBoxPurchaseCount;
    /// <summary>暗箱操作的 2 倍扣点是否已执行（目标祝福跨刷新留在商店里时只扣一次）</summary>
    public bool darkBoxPenaltyApplied;
    public int pureVesselPendingCharges;
    public bool hasLeadingCharge;
    public bool hasGambleToWin;
    public int hasEnergySpread;
    public int hasRisingUp;
    public int hasTemperlance;
    public bool hasIdealism;
    public float dialecticalPricePercent;
    public int applyPragmatism;
    public bool hasGodOfGambler;
    public float globalPriceDiscountPercent;
    public float blessDiscountPerBlessing;
    public int shortSightCount;
    public int reverse;
    public bool hasYinYang;
    public bool hasFall;
    public int hasUnstoppable;
    public int hasLoanWallet;
    public string loanPoints = "0";          // 贷款金额（BigInteger）
    public int minimalismMultiplier;
    public int minimalismCount;
    public int pragmatismDeleteCount;
    public int dayAfterDayCount;
    public int hasHastyAppreciation;
    public int hastyAppreciationBonus;
    public int bigSuccessCount;
    public bool hasJustice;
    public int luckyStarCount;
    public int fortuneStarCount;
    public int meteorCount;
    public int meteorPendingCharges;
    public int wealthStarCount;
    public int wealthStarPendingCharges;
    public int disasterStarCount;
    public int morningsStarCount;
    public int compassionStarCount;
    public int bigSevenStarCount;
    public bool hasFinancialExpert;
    public bool hasCasinoCommissioner;
    public int luxuriant;
    public int sellOff;
    public bool hasAddictedtoGambling;
    public bool hasLovingWealth;
    public int spiritGodRealm;
    public bool hasKingOfTheBoard;
    public string kingBoardGain = "0";       // BigInteger
    public int antimatterNucleus;
    public int colorful;
    public int antimatterCloud;
    public bool hasRumination;
    public int risingUpStepbyStep;
    public long risingUpStepbyStepBonus;
    public int eightWaysToWealth;

    /// <summary>许愿币目标祝福 id（0 = 无）</summary>
    public int wishCoinTargetBlessingId;
    /// <summary>暗箱操作目标祝福 id（0 = 无）</summary>
    public int darkBoxTargetBlessingId;
    /// <summary>好事成双"上一个可叠加祝福"id（0 = 无）</summary>
    public int lastObtainedStackableBlessingId;

    // ============ 商店 ============
    public int refreshCount;              // 全局累计刷新次数（走马观花）
    public int shopRefreshCount;          // 本商店刷新次数（刷新费公式）
    public int totalRemovedNumberCards;
    public int totalRemovedFormulaCards;
    public int numberCardCount;           // 当前可见/已解锁槽位数
    public int formulaCardCount;
    public int blessingCardCount;
    public int numberSlotUnlockTimes;
    public int formulaSlotUnlockTimes;
    public int blessingSlotUnlockTimes;

    /// <summary>本次刷新出的商品（含 sold 标记与当时锁定的价格 → 满足"商店退出保留本次商品"）</summary>
    public List<SavedShopNumberItem> shopNumberCards = new List<SavedShopNumberItem>();
    public List<SavedShopFormulaItem> shopFormulaCards = new List<SavedShopFormulaItem>();
    public List<SavedShopBlessingItem> shopBlessings = new List<SavedShopBlessingItem>();

    /// <summary>AlwaysRefresh 保底权重统计（private 字典，随局保存）</summary>
    public List<SavedIntPair> alwaysRefreshMissStreak = new List<SavedIntPair>();
    public List<SavedIntPair> alwaysRefreshAppearanceCount = new List<SavedIntPair>();
    /// <summary>本回合已购买祝福（CurrentRoundOnly 排除用）</summary>
    public List<int> currentRoundPurchasedBlessings = new List<int>();
    /// <summary>本商店访问中被排除的祝福（祸星）</summary>
    public List<int> blessingsExcludedFromRefresh = new List<int>();
}

// ==================== 子结构 ====================

/// <summary>单个数字组件快照（骰子/递增/黄金/基础数值/面数）</summary>
[System.Serializable]
public class SavedNumberComponent
{
    public bool isDice;
    public bool isIncremental;
    public bool isGolden;
    public int value;
    public int diceSides;
}

/// <summary>数字卡结构快照（库存与商店通用）：
/// 结构字段用于重建卡面，valueA/valueB/diceSidesA/diceSidesB 是实例级动态数值。</summary>
[System.Serializable]
public class SavedNumberCard
{
    public string card;       // 来源资产名（可为空：卡库/克隆卡都是运行时对象）
    public string cardName;   // 显示名（cardData.cardName）
    public int logicalType;   // NumberCardData.LogicalType
    public int layoutType;    // NumberCardLayoutType
    public bool hasPartB;
    public SavedNumberComponent partA = new SavedNumberComponent();
    public SavedNumberComponent partB = new SavedNumberComponent();

    public int valueA;        // 实例 currentA
    public int valueB;        // 实例 currentB
    public int diceSidesA;    // 实例 currentDiceSidesA（赌场专员/赌具升级后可能高于库值）
    public int diceSidesB;    // 实例 currentDiceSidesB
}

/// <summary>填空卡结构快照：id 为卡库内 FormulaCardId，name 为资产名（两者至少一个可解析）；
/// pattern/requiredCount/price 作为卡库被改动时的重建兜底。</summary>
[System.Serializable]
public class SavedFormulaCard
{
    public string name;
    public int id;
    public string pattern;
    public int requiredCount;
    public long price;
}

[System.Serializable]
public class SavedIntPair
{
    public int k;
    public int v;

    public SavedIntPair() { }
    public SavedIntPair(int key, int value) { k = key; v = value; }
}

[System.Serializable]
public class SavedShopNumberItem
{
    public string card;       // 来源资产名（可为空）
    public string cardName;
    public int logicalType;
    public int layoutType;
    public bool hasPartB;
    public SavedNumberComponent partA = new SavedNumberComponent();
    public SavedNumberComponent partB = new SavedNumberComponent();

    public int valueA;
    public int valueB;
    public int diceSidesA;
    public int diceSidesB;

    public string price = "0";   // BigInteger
    public bool sold;
}

[System.Serializable]
public class SavedShopFormulaItem
{
    public string card;          // 资产名（可为空）
    public int formulaId;        // 卡库内 FormulaCardId
    public string pattern;       // 兜底重建用
    public int requiredCount;
    public string price = "0";
    public bool sold;
}

[System.Serializable]
public class SavedShopBlessingItem
{
    public int blessingId;
    public string price = "0";
    public bool sold;
}

[System.Serializable]
public class SavedDelayRecord
{
    public int remainTurn;
    public int rewardMul;
}

[System.Serializable]
public class SavedRuminationRecord
{
    public int remainTurn;
    public string recordedPoints = "0";  // BigInteger（负数）
}
