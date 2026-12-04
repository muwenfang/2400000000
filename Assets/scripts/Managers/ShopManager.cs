using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Random = UnityEngine.Random; // 明确指定使用 UnityEngine.Random
using System.Numerics;
/// <summary>
/// 商店系统。读取database中的商品信息，读取玩家信息，处理购买逻辑Buy
/// </summary>


//商店购买系统
[System.Serializable]
public class ShopItem<T>
{
    public T cardData;
    public BigInteger price;
    public bool sold;

    public ShopItem(T data, BigInteger price)
    {
        this.cardData = data;
        this.price = price;
        this.sold = false;
    }
}
//商店抽卡与展示
public class ShopManager : MonoBehaviour
{
    public static ShopManager Instance;
    public Text refreshCostText;

    void Awake()
    {
        Instance = this;
    }

    [Header("配置")]
    // 最大能购买的数量
    public int MaxnumberCardCount = 6;
    public int MaxformulaCardCount = 2;
    public int MaxBlessingCardCount = 4;
    // 当前能购买的数量
    public int numberCardCount = 3;
    public int formulaCardCount = 1;
    public int blessingCardCount = 2;

    //刷新次数（全局累计，供"走马观花"等按累计次数结算的祝福使用）
    public int refreshCount = 0;

    //本商店（本回合）的刷新次数——仅用于刷新费用公式 i² × 2^(n-1)，每次进入商店时清零
    public int shopRefreshCount = 0;

    //删除卡牌相关配置
    [Header("删除功能配置")]
    public Button deleteCardButton;          // 删除卡牌按钮
    public Text deleteCardCostText;          // 显示删除消耗的文本CalculatePrice
    public GameObject deleteCostPanel;
    public int totalRemovedNumberCards = 0;
    public int totalRemovedFormulaCards = 0;

    [Header("槽位解锁配置")]
    public int blessingSlotUnlockTimes = 0;
    public int numberSlotUnlockTimes = 0; // 数字卡已解锁次数
    public int formulaSlotUnlockTimes = 0; // 公式卡已解锁次数

    [Header("冷却配置")]
    [SerializeField] private float unlockCooldown = 0.1f;      // 解锁冷却
    [SerializeField] private float cardDeletionCooldown = 0.06f;     // 删卡冷却

    [Tooltip("公式卡库 - 拖入 FormulaCardLibrary 资源")]
    public FormulaCardLibrary formulaCardLibrary;

    [Header("卡牌库引用")]
    public NumberCardLibrary numberCardLibrary; // 数字卡库的引用

    [Header("祝福系统")]
    [Tooltip("祝福卡库 - 拖入 BlessingLibrary 资源")]
    public BlessingLibrary blessingLibrary;

    public ShowMyFormula showFormula;
    public ShowMyNumberCard showNumberCard;

    [Header("本次商店商品")]
    public List<ShopItem<NumberCardInstance>> shopNumberCards = new();
    public List<ShopItem<FormulaCardData>> shopFormulaCards = new();
    public List<ShopItem<BlessingData>> shopBlessings = new();

    // 当前是否处于删卡模式
    public bool isDeletionMode = false;

    [Header("祝福出现权重（仅 AlwaysRefresh）")]
    [Tooltip("是否启用权重/保底系统；关闭后回到完全均匀抽取")]
    public bool enableAlwaysRefreshPity = true;

    [Tooltip("连续多少次商店刷新都未出现后，开始提升该祝福的出现权重")]
    public int alwaysRefreshPityThreshold = 6;

    [Tooltip("超过阈值后，每多一次未出现所增加的权重（1 = 正常概率，2 = 双倍概率）")]
    public float alwaysRefreshPityWeightPerMiss = 1f;

    [Tooltip("单个祝福的权重上限，避免长期未出现的祝福吃掉全部概率")]
    public float alwaysRefreshMaxWeight = 30f;

    [Tooltip("勾选后，每次生成商店祝福都在 Console 打印一条权重统计摘要（测试用）")]
    public bool logAlwaysRefreshTracking = false;

    /// <summary> blessingId → 连续未在商店出现的次数（一旦出现即清零） </summary>
    private readonly Dictionary<int, int> alwaysRefreshMissStreak = new Dictionary<int, int>();

    /// <summary> blessingId → 在商店中累计出现的次数（与是否购买、拥有层数无关） </summary>
    private readonly Dictionary<int, int> alwaysRefreshAppearanceCount = new Dictionary<int, int>();

    /// <summary> 本次游戏内累计生成商店祝福的次数（仅用于日志/排查，不参与结算） </summary>
    private int alwaysRefreshShopGeneration = 0;


    /// <summary>
    /// 本回合已在当前商店刷新中显示过的祝福ID（用于CurrentRoundOnly类型）
    /// </summary>
    private HashSet<int> currentRoundPurchasedBlessings = new HashSet<int>();


        /// <summary>
        /// 在当前商店访问中被排除在刷新之外的祝福ID（如祸星，仅在首次生成时可能出现，后续刷新不再出现）
        /// </summary>
        private HashSet<int> blessingsExcludedFromRefresh = new HashSet<int>();

    public void OpenShop()
    {
        // 清除上次商店访问的排除列表（新回合/新进入商店时重置）
        blessingsExcludedFromRefresh.Clear();

        // 新回合进入商店时重置"本回合已购买祝福"记录。
        // 注意：RefreshShop/FreeRefreshShop（同回合内的刷新）绝不能重置它，
        // 否则 CurrentRoundOnly（黄色）祝福买过之后同回合刷新还会再出现。
        ResetCurrentRoundBlessings();

        // 刷新费用的叠加倍率按回合清零：每次进入商店重新从 i² × 2^0 开始
        shopRefreshCount = 0;

        GenerateNumberCards();
        GenerateFormulaCards();
        GenerateBlessings(false, true);   // 本回合商店初始生成（阴阳：必定出现一个"翻转"）

        // 祸星：本回合第一次生成（刚进商店）时仍可能出现在商店里
        MarkDisasterStarExcluded();

        InitializeDeletionUI();
        InitializeRefreshCost();


        // ---通知 UI 刷新 ---
        UIManager.Instance.RefreshShopUI();
    }
    /// <summary>
    /// 免费刷新商店（幸运星触发，不扣费、不增加刷新次数）
    /// </summary>
    public void FreeRefreshShop()
    {
        // 重新生成商品（不扣费、不增加刷新次数）
        // 注意：这里不能 ResetCurrentRoundBlessings——同回合内购买过的
        // CurrentRoundOnly（黄色）祝福必须继续保持排除（重置在 OpenShop 中进行）
        GenerateNumberCards();
        GenerateFormulaCards();
        GenerateBlessings(true);   // 祸星：主动刷新时原地保留

        // 刷新 UI
        UIManager.Instance.RefreshShopUI();
    }

    public void InitializeRefreshCost()
    {
        if (refreshCostText == null) return;

        // 丰盈宝库：本商店的第一次刷新显示“免费”，之后显示实际费用
        if (BlessingManager.Instance != null && BlessingManager.Instance.HasRichTreasure == 1
            && shopRefreshCount == 0)
        {
            refreshCostText.text = "免费";
            return;
        }

        BigInteger refreshCost = CalculateRefreshCost();
        refreshCostText.text = "$ " + FormatBigNumber(refreshCost);
    }

    public void InitializeShop()
    {
        numberSlotUnlockTimes = 0; // 数字卡已解锁次数
        formulaSlotUnlockTimes = 0; // 公式卡已解锁次数
        blessingSlotUnlockTimes = 0;
        refreshCount = 0; // 重置刷新次数
        shopRefreshCount = 0; // 重置本商店刷新次数（刷新费用倍率）

        totalRemovedFormulaCards = 0;
        totalRemovedNumberCards = 0;

        numberCardCount = 3;
        formulaCardCount = 1;
        blessingCardCount = 2;

        isDeletionMode = false;

        // 新一局开始：清空 AlwaysRefresh 祝福的出现次数 / 未出现连击统计
        ResetAlwaysRefreshTracking();

        ResetCurrentRoundBlessings();
        OpenShop();
    }
    /// <summary>
    /// 生成数字卡商品
    /// </summary>
    void GenerateNumberCards()
    {
        shopNumberCards.Clear();

        // 验证库是否存在
        if (numberCardLibrary == null || numberCardLibrary.allCards == null || numberCardLibrary.allCards.Count == 0)
        {
            Debug.LogError("NumberCardLibrary 未设置或为空！");
            return;
        }

        // 获取价格乘数（如果有祝福影响价格的话）
        float priceMultiplier = GetCurrentNumberCardPriceMultiplier();

        // 创建临时池，抽到后移除，避免同一批商品重复
        List<NumberCardData> tempPool = new List<NumberCardData>(numberCardLibrary.allCards);

        // 生成所有槽位（包括锁定的）
        for (int i = 0; i < MaxnumberCardCount; i++)
        {
            NumberCardData randomCard = DrawNumberCardFromPool(tempPool);
            shopNumberCards.Add(CreateNumberShopItem(randomCard, priceMultiplier));
        }
    }
    /// <summary>
    /// 根据卡牌的逻辑类型推断布局类型
    /// </summary>
    private NumberCardLayoutType InferLayoutType(NumberCardData card)
    {
        switch (card.logicalType)
        {
            case NumberCardData.LogicalType.Normal:
                return NumberCardLayoutType.Single;

            case NumberCardData.LogicalType.Addition:
                return NumberCardLayoutType.Add_AB;

            case NumberCardData.LogicalType.Multiplication:
                return NumberCardLayoutType.Multiply_AB;

            case NumberCardData.LogicalType.Power:
                return NumberCardLayoutType.Composite_AB;

            default:
                return NumberCardLayoutType.Single;
        }
    }

    #region 抽卡
    private NumberCardData DrawNumberCardFromPool(List<NumberCardData> pool)
    {
        if (pool == null || pool.Count == 0)
        {
            Debug.LogWarning("[ShopManager] 可用数字卡不足，无法继续生成不重复商品");
            return null;
        }

        int randomIndex = Random.Range(0, pool.Count);
        NumberCardData card = pool[randomIndex];
        pool.RemoveAt(randomIndex);
        return card;
    }

    private FormulaCardData DrawFormulaCardFromPool(List<FormulaCardData> pool)
    {
        if (pool == null || pool.Count == 0)
        {
            Debug.LogWarning("[ShopManager] 可用公式卡不足，无法继续生成不重复商品");
            return null;
        }

        int randomIndex = Random.Range(0, pool.Count);
        FormulaCardData card = pool[randomIndex];
        pool.RemoveAt(randomIndex);
        return card;
    }

    private BlessingData DrawBlessingFromPool(List<BlessingData> pool)
    {
        if (pool == null || pool.Count == 0)
        {
            Debug.LogWarning("[ShopManager] 可用祝福不足，无法继续生成不重复商品");
            return null;
        }

        int randomIndex = Random.Range(0, pool.Count);
        BlessingData blessing = pool[randomIndex];
        pool.RemoveAt(randomIndex);
        return blessing;
    }

    private ShopItem<NumberCardInstance> CreateNumberShopItem(NumberCardData card, float priceMultiplier)
    {
        if (card == null)
        {
            return new ShopItem<NumberCardInstance>(null, 0);
        }

        card.layoutType = InferLayoutType(card);
        NumberCardInstance instance = new NumberCardInstance(card);
        long price = ScalePriceSaturated(instance.GetNumberCardPrice(card), priceMultiplier);
        return new ShopItem<NumberCardInstance>(instance, price);
    }

    private ShopItem<FormulaCardData> CreateFormulaShopItem(FormulaCardData card, float priceMultiplier)
    {
        if (card == null)
        {
            return new ShopItem<FormulaCardData>(null, 0);
        }

        long finalPrice = ScalePriceSaturated(card.CardPrice, priceMultiplier);
        return new ShopItem<FormulaCardData>(card, finalPrice);
    }

    /// <summary>
    /// 基础价 × 难度倍率，结果在 long 内饱和。
    /// 直接写 (long)(long * float) 在数值超过 long 上限时（无尽模式后期的基础价本就会被
    /// GetNumberCardPrice 饱和到 long.MaxValue，再乘 1.0x 以上的倍率即越界）会溢出成
    /// 负数：商店出现负价商品，进而在保存时被"价格必须为非负整数"的校验判成篡改，
    /// 整份局内存档作废（表现为"无尽模式下退出后无法继续"）。
    /// </summary>
    private static long ScalePriceSaturated(long basePrice, float multiplier)
    {
        if (basePrice <= 0 || multiplier <= 0f) return 0;

        double scaled = basePrice * (double)multiplier;
        if (double.IsNaN(scaled) || scaled <= 0) return 0;
        if (scaled >= long.MaxValue) return long.MaxValue;

        return (long)scaled;
    }

    private ShopItem<BlessingData> CreateBlessingShopItem(BlessingData blessing, float priceMultiplier)
    {
        if (blessing == null)
        {
            return new ShopItem<BlessingData>(null, 0);
        }

        // 与 TryBuyBlessing 同一口径：持有纯粹容器时按纯粹容器的价格显示（容器顶替付款）
        BigInteger price = BlessingManager.Instance != null
            ? BlessingManager.Instance.GetEffectiveBlessingPrice(blessing, priceMultiplier)
            : (BigInteger)blessing.CalculatePrice(
                BlessingManager.Instance != null ? BlessingManager.Instance.GetBlessingCount(blessing.blessingId) : 0,
                priceMultiplier);
        return new ShopItem<BlessingData>(blessing, price);
    }

    private List<NumberCardData> BuildAvailableNumberCardPool(int ignoredSlotIndex = -1)
    {
        List<NumberCardData> pool = new List<NumberCardData>(numberCardLibrary.allCards);

        for (int i = 0; i < shopNumberCards.Count; i++)
        {
            if (i == ignoredSlotIndex) continue;

            if (shopNumberCards[i] == null) continue;

            NumberCardInstance instance = shopNumberCards[i].cardData;
            if (instance != null && instance.cardData != null)
            {
                RemoveNumberCardFromPool(pool, instance.cardData);
            }
        }

        return pool;
    }

    private List<FormulaCardData> BuildAvailableFormulaCardPool(int ignoredSlotIndex = -1)
    {
        List<FormulaCardData> pool = new List<FormulaCardData>(formulaCardLibrary.allCards);

        for (int i = 0; i < shopFormulaCards.Count; i++)
        {
            if (i == ignoredSlotIndex) continue;

            if (shopFormulaCards[i] == null) continue;

            FormulaCardData card = shopFormulaCards[i].cardData;
            if (card != null)
            {
                RemoveFormulaCardFromPool(pool, card);
            }
        }

        return pool;
    }

    /// <summary>
    /// 从可用池中剔除“上一次商店已展示过”的祝福，使每次刷新尽可能换一批新祝福。
    /// 安全保护：仅当剔除后池内祝福数量仍不少于 neededSlots 时才真正剔除；
    /// 否则（可选祝福本就稀少时）保持原池不变，避免因剔除导致空槽位。
    /// </summary>
    private void RemoveDisplayedBlessingsFromPool(List<BlessingData> pool, List<BlessingData> displayed, int neededSlots)
    {
        if (pool == null || displayed == null || displayed.Count == 0)
            return;

        List<BlessingData> filtered = new List<BlessingData>(pool);
        foreach (var blessing in displayed)
        {
            if (blessing != null)
                RemoveBlessingFromPool(filtered, blessing);
        }

        if (filtered.Count >= neededSlots)
        {
            pool.Clear();
            pool.AddRange(filtered);
        }
    }

    private void RemoveNumberCardFromPool(List<NumberCardData> pool, NumberCardData card)
    {
        for (int i = pool.Count - 1; i >= 0; i--)
        {
            if (pool[i] == card)
            {
                pool.RemoveAt(i);
            }
        }
    }

    private void RemoveFormulaCardFromPool(List<FormulaCardData> pool, FormulaCardData card)
    {
        for (int i = pool.Count - 1; i >= 0; i--)
        {
            if (pool[i] == card || pool[i].FormulaCardId == card.FormulaCardId)
            {
                pool.RemoveAt(i);
            }
        }
    }

    private void RemoveBlessingFromPool(List<BlessingData> pool, BlessingData blessing)
    {
        for (int i = pool.Count - 1; i >= 0; i--)
        {
            if (pool[i] == blessing || pool[i].blessingId == blessing.blessingId)
            {
                pool.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// 生成公式卡商品
    /// </summary>
    void GenerateFormulaCards()
    {
        shopFormulaCards.Clear();

        // 验证库是否存在
        if (formulaCardLibrary == null || formulaCardLibrary.allCards == null || formulaCardLibrary.allCards.Count == 0)
        {
            Debug.LogError("FormulaCardLibrary 未设置或为空！");
            return;
        }

        // 获取价格乘数（如果有祝福影响价格的话）
        float priceMultiplier = GetCurrentFormulaCardPriceMultiplier();

        // 创建临时池，避免重复抽取
        List<FormulaCardData> tempPool = new List<FormulaCardData>(formulaCardLibrary.allCards);

        // 生成所有槽位
        for (int i = 0; i < MaxformulaCardCount; i++)
        {
            FormulaCardData randomCard = DrawFormulaCardFromPool(tempPool);
            shopFormulaCards.Add(CreateFormulaShopItem(randomCard, priceMultiplier));
        }
    }

    /// <summary>
    /// 生成祝福商品
    /// </summary>
    /// <param name="preserveDisasterStar">主动刷新时是否原地保留祸星</param>
    /// <param name="isShopInitial">
    /// 是否为"每回合进入商店的首次生成"（OpenShop）。仅此一次会为阴阳祝福强制放入一个"翻转"；
    /// 同回合内的付费刷新/免费刷新不算，避免刷新即可无限获得"翻转"。
    /// </param>
    void GenerateBlessings(bool preserveDisasterStar = false, bool isShopInitial = false)
    {
        // 先快照“本次生成前正在展示的祝福”，用于刷新时尽量换一批。
        // 必须在 shopBlessings.Clear() 之前取快照，否则剔除逻辑会因列表已清空而成为空操作。
        List<BlessingData> previouslyDisplayed = new List<BlessingData>();
        if (shopBlessings != null)
        {
            foreach (var item in shopBlessings)
            {
                if (item != null && item.cardData != null)
                    previouslyDisplayed.Add(item.cardData);
            }
        }

        // 祸星：不会随"主动的商店刷新"被刷新掉——把当前展示中（玩家可见、未售出）的
        // 那一个原样留下，刷新后仍占同一个槽位。只有进入新一次商店（OpenShop）才重新抽。
        ShopItem<BlessingData> preservedDisasterStar = null;
        int preservedDisasterSlot = -1;
        if (preserveDisasterStar)
        {
            preservedDisasterStar = FindDisplayedDisasterStar(out preservedDisasterSlot);
        }

        shopBlessings.Clear();

        // 获取价格乘数（如果有祝福影响价格的话）
        float priceMultiplier = GetCurrentBlessingPriceMultiplier();

        bool forceNihilism = false;
        int nihilismCount = BlessingManager.Instance.nihilismCount;
        float nihilismChance = nihilismCount * 0.02f;
        
        BlessingData wishBlessing = BlessingManager.Instance.GetWishCoinTargetBlessing();//许愿币效果
        int wishAdded = 0;
        
        if (nihilismCount > 0 && UnityEngine.Random.value < nihilismChance)
        {
            forceNihilism = true;
            Debug.Log($"【虚无主义触发】概率：{nihilismChance*100}% → 全部刷新为虚无主义！");
        }
        
        if (forceNihilism)
        {
            shopBlessings.Clear(); // 清空

            BlessingData nihilism = blessingLibrary.GetBlessingByType(BlessingData.BlessingType.Nihilism);
            // 与实扣同口径（持有纯粹容器时按容器价）
            BigInteger price = BlessingManager.Instance != null
                ? BlessingManager.Instance.GetEffectiveBlessingPrice(nihilism, priceMultiplier)
                : (BigInteger)nihilism.CalculatePrice(BlessingManager.Instance.GetBlessingCount(nihilism.blessingId), priceMultiplier);

            // 固定生成 4 个
            for (int i = 0; i < 4; i++)
            {
                shopBlessings.Add(new ShopItem<BlessingData>(nihilism, price));
            }

            // 消耗许愿币
            if (wishBlessing != null)
                BlessingManager.Instance.ConsumeWishCoin();

            // 虚无主义占满了全部槽位，本次没有任何 AlwaysRefresh 祝福出现——权重统计照常记一次
            UpdateAlwaysRefreshAppearanceTracking();
            return;
        }
        
        // 阴阳：每回合商店初始生成时，强制放入一个"翻转"（占用最前面的槽位，保证玩家可见）
        int yinYangAdded = 0;
        if (isShopInitial && BlessingManager.Instance != null && BlessingManager.Instance.hasYinYang
            && blessingLibrary != null)
        {
            BlessingData reverseBlessing = blessingLibrary.GetBlessingByType(BlessingData.BlessingType.Reverse);
            if (reverseBlessing != null)
            {
                priceMultiplier = GetCurrentBlessingPriceMultiplier();
                shopBlessings.Add(CreateBlessingShopItem(reverseBlessing, priceMultiplier));
                yinYangAdded = 1;
                Debug.Log("阴阳生效：本回合商店初始必定出现【翻转】");
            }
            else
            {
                Debug.LogWarning("阴阳：未在祝福库中找到【翻转】，本回合无法强制出现");
            }
        }

        if (wishBlessing != null)
        {
            // 强制加入本次商品（阴阳的"翻转"之后，占用下一个槽位）
            priceMultiplier = GetCurrentBlessingPriceMultiplier();
            // 与实扣同口径（持有纯粹容器时按容器价）
            BigInteger price = BlessingManager.Instance.GetEffectiveBlessingPrice(wishBlessing, priceMultiplier);

            shopBlessings.Add(new ShopItem<BlessingData>(wishBlessing, price));
            Debug.Log($"许愿币生效：强制刷新出【{wishBlessing.blessingName}】");

            // 消耗许愿币
            BlessingManager.Instance.ConsumeWishCoin();
             wishAdded = 1; // 标记已占用1个位置
        }

        // 暗箱操作：强制加入目标祝福，价格为其原价的相反数的 2 倍（负价在售）
        BlessingData darkBoxBlessing = BlessingManager.Instance.GetDarkBoxTargetBlessing();
        int darkBoxAdded = 0;
        if (darkBoxBlessing != null)
        {
            priceMultiplier = GetCurrentBlessingPriceMultiplier();
            int currentCount = BlessingManager.Instance.GetBlessingCount(darkBoxBlessing.blessingId);
            BigInteger originalPrice = darkBoxBlessing.CalculatePrice(currentCount, priceMultiplier);

            // 购买暗箱操作时先扣 2 倍原价（只在第一次生成目标时扣，之后刷新不重复扣）；
            // 之后玩家以 -2 倍原价买回，等于拿回这 2 倍点数。
            if (!BlessingManager.Instance.HasAppliedDarkBoxPenalty())
            {
                BigInteger penaltyPoints = originalPrice * 2;
                GameManager.Instance.AddPoints(-penaltyPoints);
                BlessingManager.Instance.MarkDarkBoxPenaltyApplied();
                Debug.Log($"暗箱操作生效：预先扣除 {penaltyPoints} 点数，商店出现【{darkBoxBlessing.blessingName}】" +
                          $"（价格 {BlessingManager.Instance.GetDarkBoxPrice(darkBoxBlessing, priceMultiplier)}）");
            }

            // 负价加入商店（买下时才结算返点，因此这里不能 ConsumeDarkBox）
            shopBlessings.Add(new ShopItem<BlessingData>(darkBoxBlessing,
                BlessingManager.Instance.GetEffectiveBlessingPrice(darkBoxBlessing, priceMultiplier)));

            darkBoxAdded = 1;
        }
        

        if (blessingLibrary == null || blessingLibrary.GetAllBlessings().Count == 0)
        {
            Debug.LogError("BlessingLibrary 未设置或为空！");
            return;
        }

        // 构建可用祝福池（根据刷新行为过滤）
        List<BlessingData> availableBlessings = BuildAvailableBlessingPool();

        // 琳琅满目：下次商店刷新的所有祝福均为未拥有的祝福
        if (BlessingManager.Instance != null && BlessingManager.Instance.luxuriant > 0)
        {
            List<BlessingData> unownedPool = availableBlessings.FindAll(b =>
                BlessingManager.Instance.GetBlessingCount(b.blessingId) <= 0);

            if (unownedPool.Count > 0)
            {
                availableBlessings = unownedPool;
                BlessingManager.Instance.luxuriant--;
                Debug.Log($"琳琅满目生效：本次刷新祝福均为未拥有（剩余次数：{BlessingManager.Instance.luxuriant}）");
            }
            else
            {
                Debug.LogWarning("琳琅满目：当前没有未拥有的祝福，本次刷新不生效");
            }
        }

        int remainingSlots = MaxBlessingCardCount - wishAdded - darkBoxAdded - yinYangAdded;//减去阴阳/许愿币/暗箱操作占位

        // 阴阳已经强制放入一个"翻转"，本次生成不再从随机池里重复抽到它
        if (yinYangAdded > 0)
        {
            BlessingData reverseForDedup = blessingLibrary.GetBlessingByType(BlessingData.BlessingType.Reverse);
            if (reverseForDedup != null)
                availableBlessings.RemoveAll(b => b != null && b.blessingId == reverseForDedup.blessingId);
        }

        // 祸星要占回刷新前的那个槽位，因此实际只需要再抽 remainingSlots - 1 个
        int slotsToDraw = remainingSlots;
        if (preservedDisasterStar != null) slotsToDraw = Mathf.Max(0, remainingSlots - 1);

        // 剔除上一次展示过的祝福：刷新时尽量换一批全新祝福（仅在可选池充足时执行，防止空槽位）
        RemoveDisplayedBlessingsFromPool(availableBlessings, previouslyDisplayed, slotsToDraw);

        // 生成所有槽位（包括锁定的）。
        // 锁定槽位同样填充真实祝福数据，锁定状态由 UI 层通过 blessingCardCount 判断，
        // 这样解锁槽位后无需重新生成商品即可正常显示（与数字卡/公式卡行为一致）。
        for (int i = 0; i < slotsToDraw; i++)
        {
            int slotIndex = i + wishAdded + darkBoxAdded + yinYangAdded;

            // 从可用池中选择祝福
            if (availableBlessings.Count > 0)
            {
                BlessingData selectedBlessing = DrawWeightedBlessingFromPool(availableBlessings);
                ShopItem<BlessingData> item = CreateBlessingShopItem(selectedBlessing, priceMultiplier);

                shopBlessings.Add(item);

            }
            else
            {
                // 可用祝福不足，添加空槽位
                shopBlessings.Add(new ShopItem<BlessingData>(null, 0));
                Debug.LogWarning($"[ShopManager] 可用祝福不足！槽位{slotIndex}无法填充");
            }
        }

        // 把刷新前的祸星插回原槽位（不覆盖许愿币/暗箱操作强制放入的祝福，只做插入）
        if (preservedDisasterStar != null)
        {
            int insertAt = Mathf.Clamp(preservedDisasterSlot, 0, shopBlessings.Count);
            shopBlessings.Insert(insertAt, CreateBlessingShopItem(preservedDisasterStar.cardData, priceMultiplier));
            Debug.Log($"祸星生效：本次刷新保留【{preservedDisasterStar.cardData.blessingName}】（槽位 {insertAt} 不被刷新）");
        }

        // 记录本次商店中 AlwaysRefresh 祝福的出现情况（出现 → 计数+1、未出现连击清零；未出现 → 连击+1）
        UpdateAlwaysRefreshAppearanceTracking();
    }

    /// <summary>
    /// 在本次商店列表中找出"玩家可见且未售出"的祸星（刷新时要原地保留的那一个）。
    /// 只认可见槽位（index &lt; blessingCardCount）：锁定槽位里的祝福玩家既看不到也买不到，
    /// 没有"不被刷新"的意义。
    /// </summary>
    private ShopItem<BlessingData> FindDisplayedDisasterStar(out int slotIndex)
    {
        slotIndex = -1;
        if (shopBlessings == null) return null;

        int visibleSlots = blessingCardCount > 0
            ? Mathf.Min(shopBlessings.Count, blessingCardCount)
            : shopBlessings.Count;

        for (int i = 0; i < visibleSlots; i++)
        {
            ShopItem<BlessingData> item = shopBlessings[i];
            if (item == null || item.cardData == null || item.sold) continue;

            if (item.cardData.blessingType == BlessingData.BlessingType.DisasterStar)
            {
                slotIndex = i;
                return item;
            }
        }

        return null;
    }

    /// <summary>
    /// 构建可用祝福池 - 根据刷新行为和购买历史过滤
    /// </summary>
    private List<BlessingData> BuildAvailableBlessingPool()
    {
        List<BlessingData> availableBlessings = new List<BlessingData>();
        List<BlessingData> allBlessings = blessingLibrary.GetAllBlessings();

        foreach (var blessing in allBlessings)
        {
            if (blessing == null) continue;

            // 检查是否在当前商店访问中被排除（如祸星仅在首次生成可用）
            if (blessingsExcludedFromRefresh.Contains(blessing.blessingId))
                continue;

            bool isAvailable = false;

            switch (blessing.refreshBehavior)
            {
                case BlessingData.RefreshBehavior.AlwaysRefresh:
                    // 总是可用
                    isAvailable = true;
                    break;

                case BlessingData.RefreshBehavior.NeverRefresh:
                    // 从未购买过 → 可用
                    if (!BlessingManager.Instance.HasBlessingEverBeenPurchased(blessing.blessingId))
                        isAvailable = true;
                    break;

                case BlessingData.RefreshBehavior.CurrentRoundOnly:
                    // 本回合还未显示过 → 可用
                    if (!currentRoundPurchasedBlessings.Contains(blessing.blessingId))
                        isAvailable = true;
                    break;
            }

            if (isAvailable)
            {
                availableBlessings.Add(blessing);
            }
        }

        return availableBlessings;
    }

    /// <summary>
    /// 重置本回合已购买的祝福记录（新回合开始时调用）
    /// </summary>
    public void ResetCurrentRoundBlessings()
    {
        currentRoundPurchasedBlessings.Clear();
    }

    /// <summary>
    /// 记录已购买的祝福（在当前商店刷新中）
    /// </summary>
    public void MarkBlessingAsPurchased(int blessingId)
    {
        currentRoundPurchasedBlessings.Add(blessingId);
    }

    /// <summary>
    /// 把祸星加入"本次进入商店的刷新排除列表"。
    /// 调用时机必须是 OpenShop 的 GenerateBlessings() <b>之后</b>：
    /// 放在之前（或用全局 refreshCount 判断）会让祸星在整局里都不出现。
    /// </summary>
    private void MarkDisasterStarExcluded()
    {
        if (blessingLibrary == null || blessingsExcludedFromRefresh == null) return;

        BlessingData disasterStar = blessingLibrary.GetBlessingByType(BlessingData.BlessingType.DisasterStar);
        if (disasterStar != null)
            blessingsExcludedFromRefresh.Add(disasterStar.blessingId);
    }

    #endregion

    #region AlwaysRefresh 祝福出现权重（保底）系统
    // ─────────────────────────────────────
    //       权重逐次累加，直到真正出现后恢复为正常值。
    //
    //   · 每次生成商店祝福（OpenShop / RefreshShop / FreeRefreshShop）都算一次抽取机会；
    //     例外：祸星在 OpenShop 首次生成后即被排除出本回合刷新池，
    //           因此它每回合只有首次生成那一次机会，之后既不出现也不累计连击。
    //   · 「出现」只认玩家可见槽位（index < blessingCardCount）：
    //     锁定槽位里也填了真实祝福，但玩家看不到，不能算出现（否则连击会被悄悄清零）；
    //   · 许愿币 / 暗箱操作强制放入商店的祝福同样算「出现」；
    //   · 统计只在开新局时清零：InitializeShop（普通/内卷）与 EnterEndlessMode（无尽）。
    //     OpenShop / RefreshShop / FreeRefreshShop 一律不重置，连击跨回合持续累加。
    //
    // 权重公式（基准权重 1 = 均匀抽取时的相对概率）：
    //   streak <  threshold → weight = 1
    //   streak >= threshold → weight = 1 + (streak - threshold + 1) × perMiss
    //   最终 weight 不超过 maxWeight
    //   若某祝福通过「祝福效果」改写了权重，则效果优先并覆盖保底权重
    //   （见 GetBlessingEffectWeightMultiplier）。
    //
    // 关闭 enableAlwaysRefreshPity 即完全回到旧的均匀抽取行为。
    // ─────────────────────────────────────

    /// <summary>
    /// 是否是需要参与权重统计的祝福（仅 AlwaysRefresh 类型）
    /// </summary>
    private static bool IsAlwaysRefreshWeightTracked(BlessingData blessing)
    {
        return blessing != null && blessing.refreshBehavior == BlessingData.RefreshBehavior.AlwaysRefresh;
    }

    /// <summary>
    /// 查询某祝福连续多少次商店刷新都未出现
    /// </summary>
    public int GetAlwaysRefreshMissStreak(int blessingId)
    {
        return alwaysRefreshMissStreak.TryGetValue(blessingId, out int streak) ? streak : 0;
    }

    /// <summary>
    /// 查询某祝福在商店中累计出现的次数（购买与否、拥有层数均不影响该值）
    /// </summary>
    public int GetAlwaysRefreshAppearanceCount(int blessingId)
    {
        return alwaysRefreshAppearanceCount.TryGetValue(blessingId, out int count) ? count : 0;
    }

    /// <summary>
    /// 清空 AlwaysRefresh 权重统计（新开一局时调用）
    /// </summary>
    public void ResetAlwaysRefreshTracking()
    {
        alwaysRefreshMissStreak.Clear();
        alwaysRefreshAppearanceCount.Clear();
        alwaysRefreshShopGeneration = 0;
    }

    /// <summary>
    /// 计算某祝福当前的抽取权重。非 AlwaysRefresh 祝福恒为 1（保持均匀抽取）。
    /// </summary>
    public float GetBlessingDrawWeight(BlessingData blessing)
    {
        if (blessing == null) return 1f;

        float weight = 1f;

        if (enableAlwaysRefreshPity && IsAlwaysRefreshWeightTracked(blessing))
        {
            int threshold = Mathf.Max(1, alwaysRefreshPityThreshold);
            int streak = GetAlwaysRefreshMissStreak(blessing.blessingId);

            if (streak >= threshold)
            {
                // 超过阈值后逐次累加：第 threshold 次未出现 → 1 + perMiss，之后每多一次再 +perMiss
                weight = 1f + (streak - threshold + 1) * Mathf.Max(0f, alwaysRefreshPityWeightPerMiss);
            }

            weight = Mathf.Clamp(weight, 0f, Mathf.Max(1f, alwaysRefreshMaxWeight));
        }

        // 祝福效果优先：一旦效果给出非 1 的权重，就覆盖保底权重（保底不再叠加）
        float effectMultiplier = GetBlessingEffectWeightMultiplier(blessing);
        if (!Mathf.Approximately(effectMultiplier, 1f))
        {
            weight = Mathf.Max(0f, effectMultiplier);
        }

        return weight;
    }

    /// <summary>
    /// 祝福效果对出现权重的影响入口。默认返回 1（无影响）。
    /// 后续若新增「让某类祝福更常出现」的祝福，在此按 blessingType 返回倍率即可：
    /// 返回值 ≠ 1 时，该祝福的权重完全由效果决定（效果优先于保底权重）。
    /// </summary>
    private float GetBlessingEffectWeightMultiplier(BlessingData blessing)
    {
        return 1f;
    }

    /// <summary>
    /// 按权重从祝福池中抽取一个祝福（抽到后从池中移除，保证同一批商品不重复）。
    /// 权重仅对 AlwaysRefresh 祝福生效，其它类型权重恒为 1，等价于均匀抽取。
    /// </summary>
    private BlessingData DrawWeightedBlessingFromPool(List<BlessingData> pool)
    {
        if (pool == null || pool.Count == 0)
        {
            Debug.LogWarning("[ShopManager] 可用祝福不足，无法继续生成不重复商品");
            return null;
        }

        // 未启用权重系统 → 完全走旧的均匀抽取
        if (!enableAlwaysRefreshPity)
            return DrawBlessingFromPool(pool);

        float totalWeight = 0f;
        for (int i = 0; i < pool.Count; i++)
            totalWeight += Mathf.Max(0f, GetBlessingDrawWeight(pool[i]));

        // 全池权重为 0（被祝福效果压到 0）时退回均匀抽取，避免抽不出商品
        if (totalWeight <= 0f)
            return DrawBlessingFromPool(pool);

        float roll = Random.value * totalWeight;

        for (int i = 0; i < pool.Count; i++)
        {
            float weight = Mathf.Max(0f, GetBlessingDrawWeight(pool[i]));
            if (weight <= 0f) continue;

            roll -= weight;
            if (roll <= 0f)
            {
                BlessingData blessing = pool[i];
                pool.RemoveAt(i);
                return blessing;
            }
        }

        // 浮点误差兜底：取池中最后一个仍有权重的祝福
        for (int i = pool.Count - 1; i >= 0; i--)
        {
            if (GetBlessingDrawWeight(pool[i]) > 0f)
            {
                BlessingData blessing = pool[i];
                pool.RemoveAt(i);
                return blessing;
            }
        }

        return DrawBlessingFromPool(pool);
    }

    /// <summary>
    /// 统计本次商店（shopBlessings 已生成完毕）中 AlwaysRefresh 祝福的出现情况：
    /// 出现 → 出现次数 +1、未出现连击清零；未出现 → 未出现连击 +1。
    /// 「出现」只认玩家真正能看到的槽位（index &lt; blessingCardCount）——
    /// 锁定槽位虽然也填了真实祝福数据（供解锁后直接显示，避免重新生成），
    /// 但玩家既看不到也买不到，若计入「出现」会把该祝福的连击悄悄清零，
    /// 导致保底永远攒不起来（这正是「某个祝福怎么都抽不到」的主因之一）。
    /// 「未出现」不计入已被排除出本回合刷新池的祝福（祸星）：它每回合只有
    /// 刚进商店那一次抽取机会，之后刷新本就不该出现，不能算作"又错过一次"。
    /// </summary>
    private void UpdateAlwaysRefreshAppearanceTracking()
    {
        if (blessingLibrary == null) return;

        List<BlessingData> allBlessings = blessingLibrary.GetAllBlessings();
        if (allBlessings == null || allBlessings.Count == 0) return;

        // 本次商店玩家可见的祝福 ID（含许愿币 / 暗箱操作强制放入的祝福）
        HashSet<int> displayedIds = new HashSet<int>();
        if (shopBlessings != null)
        {
            // blessingCardCount <= 0 属异常状态（InitializeShop 会置 2），此时不裁剪，保持旧行为
            int visibleSlots = blessingCardCount > 0
                ? Mathf.Min(shopBlessings.Count, blessingCardCount)
                : shopBlessings.Count;

            for (int i = 0; i < visibleSlots; i++)
            {
                var item = shopBlessings[i];
                if (item != null && item.cardData != null)
                    displayedIds.Add(item.cardData.blessingId);
            }
        }

        foreach (var blessing in allBlessings)
        {
            if (!IsAlwaysRefreshWeightTracked(blessing)) continue;

            int id = blessing.blessingId;

            if (displayedIds.Contains(id))
            {
                alwaysRefreshAppearanceCount.TryGetValue(id, out int count);
                alwaysRefreshAppearanceCount[id] = count + 1;
                alwaysRefreshMissStreak[id] = 0;   // 出现过 → 恢复正常权重
            }
            else
            {
                // 已被排除出本回合刷新池（祸星：只在本回合首次生成时可能出现）→ 未出现不累计。
                // 否则一次进商店 + N 次刷新会给它凭空累出 N 次"未出现"，权重失真。
                if (blessingsExcludedFromRefresh != null && blessingsExcludedFromRefresh.Contains(id))
                    continue;

                alwaysRefreshMissStreak.TryGetValue(id, out int streak);
                alwaysRefreshMissStreak[id] = streak + 1;
            }
        }

        alwaysRefreshShopGeneration++;

        if (logAlwaysRefreshTracking)
            LogAlwaysRefreshTrackingSummary(displayedIds);
    }

    /// <summary>
    /// 生成商店祝福后的权重摘要日志（仅 logAlwaysRefreshTracking 勾选时输出）。
    /// 用途：直接确认「每回合进入商店是否真的在更新连击」。
    /// </summary>
    private void LogAlwaysRefreshTrackingSummary(HashSet<int> displayedIds)
    {
        List<BlessingData> tracked = new List<BlessingData>();
        foreach (var b in blessingLibrary.GetAllBlessings())
        {
            if (IsAlwaysRefreshWeightTracked(b))
                tracked.Add(b);
        }

        if (tracked.Count == 0) return;

        int boosted = 0;
        float maxWeight = 1f;
        BlessingData top = null;
        for (int i = 0; i < tracked.Count; i++)
        {
            float w = GetBlessingDrawWeight(tracked[i]);
            if (w > 1f + 1e-4f) boosted++;
            if (w > maxWeight)
            {
                maxWeight = w;
                top = tracked[i];
            }
        }

        string topInfo = top != null
            ? $"最高={top.blessingName} 权重{maxWeight:F2} 连续未出现{GetAlwaysRefreshMissStreak(top.blessingId)}次"
            : "全部处于基础权重";

        Debug.Log($"[祝福权重] 第{alwaysRefreshShopGeneration}次生成商店 | 可见祝福槽位{(displayedIds != null ? displayedIds.Count : 0)}/{blessingCardCount} | " +
                  $"AlwaysRefresh {tracked.Count} 个，已加权 {boosted} 个 | {topInfo}");
    }

    /// <summary>
    /// 调试用：在组件右键菜单打印当前所有 AlwaysRefresh 祝福的权重统计（按权重降序）
    /// </summary>
    [ContextMenu("打印 AlwaysRefresh 祝福权重统计")]
    public void DebugLogAlwaysRefreshWeights()
    {
        if (blessingLibrary == null)
        {
            Debug.LogWarning("[祝福权重] blessingLibrary 未设置");
            return;
        }

        List<BlessingData> allBlessings = blessingLibrary.GetAllBlessings();
        if (allBlessings == null) return;

        List<BlessingData> tracked = new List<BlessingData>();
        foreach (var b in allBlessings)
        {
            if (IsAlwaysRefreshWeightTracked(b))
                tracked.Add(b);
        }

        tracked.Sort((a, b) => GetBlessingDrawWeight(b).CompareTo(GetBlessingDrawWeight(a)));

        Debug.Log($"[祝福权重] 启用={enableAlwaysRefreshPity} 阈值={alwaysRefreshPityThreshold} 每级+{alwaysRefreshPityWeightPerMiss} 上限={alwaysRefreshMaxWeight}，AlwaysRefresh 祝福共 {tracked.Count} 个");

        foreach (var b in tracked)
        {
            Debug.Log($"[祝福权重] {b.blessingName}(id={b.blessingId}) 权重={GetBlessingDrawWeight(b):F2} 出现次数={GetAlwaysRefreshAppearanceCount(b.blessingId)} 连续未出现={GetAlwaysRefreshMissStreak(b.blessingId)}");
        }
    }
    #endregion

    #region 刷新商店
    /// <summary>
    /// 刷新商店
    /// </summary>
    public void RefreshShop()
    {
        // 计算刷新费用（丰盈宝库：本商店第一次刷新时返回 0）
        BigInteger refreshCost = CalculateRefreshCost();

        // 检查点数是否足够
        if (GameManager.Instance.currentPoints < refreshCost)
        {
            Debug.Log("点数不足，无法刷新商店");
            return;
        }

        // 扣除刷新费用（丰盈宝库第一次刷新时 refreshCost 为 0，天然免费）
        GameManager.Instance.AddPoints(-refreshCost);

        refreshCount++;
        shopRefreshCount++;

        // 成就"真·走马观花"：一回合内（本次商店）刷新 50 次
        AchievementManager.OnShopRefreshedInCurrentShop(shopRefreshCount);

        // 更新刷新费用显示
        InitializeRefreshCost();

        // 重新生成商品
        // 注意：这里不能 ResetCurrentRoundBlessings——同回合内购买过的
        // CurrentRoundOnly（黄色）祝福必须继续保持排除，否则买完一刷新又出现。
        // 记录的重置时机在 OpenShop（新回合进入商店）中。
        GenerateNumberCards();
        GenerateFormulaCards();
        GenerateBlessings(true);   // 祸星：主动刷新时原地保留

        // 刷新 UI
        UIManager.Instance.RefreshShopUI();
    }

    /// <summary>
    /// 计算刷新费用
    /// </summary>
    BigInteger CalculateRefreshCost()
    {
        // 丰盈宝库：每次进入商店后的第一次刷新免费（shopRefreshCount 在 OpenShop 时清零）
        if (BlessingManager.Instance != null && BlessingManager.Instance.HasRichTreasure == 1
            && shopRefreshCount == 0)
        {
            return 0;
        }

        // 公式: i² × 2^(n-1)，i=当前回合数，n=本次商店的刷新次数(第1次刷新时n=1)
        // 注意：使用 shopRefreshCount（每次进入商店清零），而不是全局累计的 refreshCount，
        // 否则倍率会跨回合叠加，刷新费用指数膨胀。
        int currentRound = GameManager.Instance != null ? GameManager.Instance.currentRound : 1;
        BigInteger roundSquared = (BigInteger)currentRound * currentRound;
        BigInteger refreshMultiplier = BigInteger.Pow(2, shopRefreshCount); // shopRefreshCount=0时 2^0=1
        BigInteger baseCost = roundSquared * refreshMultiplier;

        return ApplyRefreshDifficultyMultiplier(baseCost);
    }

    /// <summary>
    /// 应用难度设置中的“商店刷新价格”系数：最终刷新费用 = 原价 × 该处倍率。
    /// 倍率为 0.5 步进（1.0x~10.0x），用十分位整数做精确 BigInteger 运算并四舍五入，
    /// 避免 float 误差在超大刷新费上被放大。
    /// </summary>
    private static BigInteger ApplyRefreshDifficultyMultiplier(BigInteger baseCost)
    {
        if (DataSavingManager.Instance == null)
            return baseCost;

        float multiplier = DataSavingManager.Instance.GetDifficultyMultiplier(DifficultySettingType.ShopRefreshPrice);
        if (multiplier <= 0f)
            return baseCost;

        int tenths = Mathf.RoundToInt(multiplier * 10f); // 1.0x~10.0x → 10~100
        if (tenths <= 0 || tenths == 10)
            return baseCost; // 1.0x 不改变原价

        // 四舍五入到整数点数
        BigInteger scaled = baseCost * tenths;
        BigInteger result = (scaled + 5) / 10;
        return result > 0 ? result : 1;
    }

    /// <summary>
    /// 格式化大数字显示
    /// </summary>
    public string FormatBigNumber(BigInteger number)
    {
        return NumberDisplayFormatter.Format(number);
    }

    /// <summary>
    /// 初始化删除卡牌 UI
    /// </summary>
    public void InitializeDeletionUI()
    {
        if (deleteCardButton == null) return;

        RefreshDeleteCostText();

        // 设置删除按钮事件
        deleteCardButton.onClick.RemoveAllListeners();
        deleteCardButton.onClick.AddListener(() =>
        {
            if (CooldownManager.Instance != null &&
                CooldownManager.Instance.IsInCooldown(CooldownManager.CooldownType.CardDeletion))
            {
                Debug.LogWarning($"[ShopManager] 卡牌删除操作在冷却中（冷却时间：{CooldownManager.Instance.GetRemainingTime(CooldownManager.CooldownType.CardDeletion):F1}秒）");
                return;
            }

            // 开始冷却
            if (CooldownManager.Instance != null)
            {
                CooldownManager.Instance.StartCooldown(
                    CooldownManager.CooldownType.CardDeletion,
                    cardDeletionCooldown
                );
            }

            // 启动删除流程
            StartDeletion();
        });
    }

    /// <summary>
    /// 计算删除卡牌消耗（无参版本 = 数字卡删除费用，兼容旧调用）
    /// </summary>
    public BigInteger CalculateDeletionCost()
    {
        return GetNextNumberCardDeletionCost();
    }

    /// <summary>
    /// 获取下一张数字卡删除费用：10 × 5^(已删数字卡数)
    /// 即 n = 已删除卡牌数（本次为第 n 次删除）时为 10 × 5^(n-1)：10、50、250、1250…
    /// </summary>
    public BigInteger GetNextNumberCardDeletionCost()
    {
        BigInteger cost = 10;
        for (int i = 0; i < totalRemovedNumberCards; i++) cost *= 5;
        return ApplyDeletionDifficultyMultiplier(cost);
    }

    /// <summary>
    /// 获取下一张填空卡（公式卡）删除费用：200 × 5^(已删填空卡数)
    /// 即 200 × 5^(n-1)：200、1000、5000、25000…
    /// </summary>
    public BigInteger GetNextFormulaCardDeletionCost()
    {
        BigInteger cost = 200;
        for (int i = 0; i < totalRemovedFormulaCards; i++) cost *= 5;
        return ApplyDeletionDifficultyMultiplier(cost);
    }

    /// <summary>
    /// 应用难度设置中的"删卡价格"系数（默认 1.0x，即不改变结果）
    /// </summary>
    private BigInteger ApplyDeletionDifficultyMultiplier(BigInteger cost)
    {
        if (DataSavingManager.Instance == null)
            return cost;

        float multiplier = DataSavingManager.Instance.GetDifficultyMultiplier(DifficultySettingType.CardDeletionPrice);
        if (multiplier <= 0f)
            return cost;

        return cost * (BigInteger)(multiplier * 100f) / 100;
    }

    /// <summary>
    /// 计算删除卡牌消耗（带参数版本，数字卡与无参版本一致）
    /// </summary>
    public BigInteger CalculateDeletionCost(NumberCardInstance card)
    {
        return GetNextNumberCardDeletionCost();
    }

    /// <summary>
    /// 当前显示的卡牌库界面类型，用于决定删卡费用提示文案。
    /// </summary>
    private enum DeckView { None, Number, Formula, Blessing }

    /// <summary>
    /// 判断当前显示的是数字卡库、公式卡库还是祝福库。
    /// 删卡界面会同时激活多个面板，此时以显示在最前（层级最高）的面板为准。
    /// </summary>
    private DeckView GetCurrentDeckView()
    {
        if (UIManager.Instance == null) return DeckView.None;

        DeckView best = DeckView.None;
        int bestIndex = int.MinValue;

        ConsiderPanel(UIManager.Instance.myNumberCardPanel, DeckView.Number, ref best, ref bestIndex);
        ConsiderPanel(UIManager.Instance.myFormulaCardPanel, DeckView.Formula, ref best, ref bestIndex);
        ConsiderPanel(UIManager.Instance.myBlessPanel, DeckView.Blessing, ref best, ref bestIndex);

        return best;
    }

    /// <summary>
    /// 在候洗面板中记录层级最高（最靠前显示）的那个。
    /// </summary>
    private static void ConsiderPanel(GameObject panel, DeckView view, ref DeckView best, ref int bestIndex)
    {
        if (panel == null || !panel.activeInHierarchy) return;

        int index = panel.transform.GetSiblingIndex();
        if (index >= bestIndex)
        {
            bestIndex = index;
            best = view;
        }
    }

    /// <summary>
    /// 刷新删卡费用提示面板的显示状态与文本（唯一数据源）。
    /// 删卡模式下切到祝福界面时，也会显示该面板并提示“无法在该界面删除”。
    /// </summary>
    public void RefreshDeletionCostUI()
    {
        bool shouldShow = isDeletionMode && GetCurrentDeckView() != DeckView.None;

        if (deleteCostPanel != null)
        {
            deleteCostPanel.SetActive(shouldShow);

            if (shouldShow)
            {
                deleteCostPanel.transform.SetAsLastSibling();
            }
        }

        if (shouldShow)
        {
            RefreshDeleteCostText();
        }
    }

    /// <summary>
    /// 刷新删卡费用提示文本（唯一数据源）。
    /// 数字卡界面显示“至少保留六张”，公式卡界面显示“至少保留一张”，祝福界面提示无法删除。
    /// 数字卡/公式卡面板不再各自写入文本，统一调用此方法，避免相互覆盖。
    /// </summary>
    public void RefreshDeleteCostText()
    {
        if (deleteCardCostText == null) return;

        switch (GetCurrentDeckView())
        {
            case DeckView.Number:
                deleteCardCostText.text = "至少保留六张     $" + FormatBigNumber(GetNextNumberCardDeletionCost());
                break;
            case DeckView.Formula:
                deleteCardCostText.text = "至少保留一张     $" + FormatBigNumber(GetNextFormulaCardDeletionCost());
                break;
            case DeckView.Blessing:
                deleteCardCostText.text = "无法在该界面删除";
                break;
            default:
                deleteCardCostText.text = "  " + FormatBigNumber(GetNextNumberCardDeletionCost());
                break;
        }
    }

    /// <summary>
    /// 退出删卡模式，并隐藏所有删卡费用提示。
    /// </summary>
    public void ExitDeletionMode()
    {
        isDeletionMode = false;

        if (CardSelectionManager.Instance != null &&
            CardSelectionManager.Instance.GetCurrentMode() == CardSelectionManager.SelectionMode.RemoveCard)
        {
            CardSelectionManager.Instance.EndCardSelection();
        }

        if (deleteCostPanel != null)
        {
            deleteCostPanel.SetActive(false);
        }

        if (showNumberCard != null)
        {
            showNumberCard.HideDeletionCostUI();
        }

        if (showFormula != null)
        {
            showFormula.HideDeletionCostUI();
        }

         // 隐藏祝福界面的"无法在此界面删除"提示
         if (UIManager.Instance != null && UIManager.Instance.myBlessPanel != null)
         {
             var blessView = UIManager.Instance.myBlessPanel.GetComponent<ShowMyBlessings>();
             if (blessView != null)
             {
                 blessView.SetDeletionUnavailableHintVisible(false);
             }
         }
    }

    /// <summary>
    /// 卡牌删除回调 - 检查点数、冷却，执行扣除
    /// </summary>
    public bool OnCardDeleted(NumberCardInstance cardToDelete)
    {
        // 检查冷却
        if (CooldownManager.Instance != null &&
            CooldownManager.Instance.IsInCooldown(CooldownManager.CooldownType.CardDeletion))
        {
            Debug.LogWarning("[ShopManager] 卡牌删除操作在冷却中");
            return false;
        }

        // 计算删除费用（数字卡：10 × 5^(已删数字卡数)）
        BigInteger deleteCost = GetNextNumberCardDeletionCost();
        if (GameManager.Instance.currentPoints < deleteCost)
        {
            Debug.Log("点数不足，无法删除卡牌");
            return false;
        }
        // 扣除点数
        GameManager.Instance.AddPoints(-deleteCost);

        // 增加删除计数
        totalRemovedNumberCards++;

        // 开始冷却
        if (CooldownManager.Instance != null)
        {
            CooldownManager.Instance.StartCooldown(
                CooldownManager.CooldownType.CardDeletion,
                cardDeletionCooldown
            );
        }

        // 刷新 UI
        InitializeDeletionUI();
        return true;
    }

    /// <summary>
    /// 开始删除卡牌
    /// </summary>
    void StartDeletion()
    {
        isDeletionMode = true;
        RefreshDeleteCostText();
        CardSelectionManager.Instance.StartCardSelection(
            CardSelectionManager.SelectionMode.RemoveCard,
            OnCardSelectedForDeletion
        );
    }

    /// <summary>
    /// 删除卡牌选择回调
    /// </summary>
    void OnCardSelectedForDeletion(object selectedObject)
    {
         // 删卡模式需要持续存在，以便用户连续删除多张卡并实时刷新价格。
         // 实际删除由 CardClickHandler → ShowMyXxx → OnCardDeleted / OnFormulaCardDeleted 处理，
         // 删除完成后 RefreshAllCards 会刷新价格面板。
         // 删卡模式仅在用户点击"退出删除"(Back)时由 CloseCardDeck → ExitDeletionMode 结束。
    }
    #endregion

    #region 获取价格乘数
    /// <summary>
    /// 获取数字卡价格乘数
    /// </summary>
    public float GetCurrentNumberCardPriceMultiplier()
    {
        float multiplier = 1.0f;

        if (DataSavingManager.Instance != null)
        {
            multiplier *= DataSavingManager.Instance.GetDifficultyMultiplier(DifficultySettingType.NumberCardPrice);
        }

        // 眷顾/友情折扣/辩证主义等祝福价格修正（此前未接入，导致眷顾全程未生效）
        if (BlessingManager.Instance != null)
        {
            multiplier *= BlessingManager.Instance.GetCurrentPriceMultiplier();
        }

        return multiplier;
    }

    /// <summary>
    /// 获取公式卡价格乘数
    /// </summary>
    public float GetCurrentFormulaCardPriceMultiplier()
    {
        float multiplier = 1.0f;

        if (DataSavingManager.Instance != null)
        {
            multiplier *= DataSavingManager.Instance.GetDifficultyMultiplier(DifficultySettingType.FormulaCardPrice);
        }

        // 眷顾/友情折扣/辩证主义等祝福价格修正
        if (BlessingManager.Instance != null)
        {
            multiplier *= BlessingManager.Instance.GetCurrentPriceMultiplier();
        }

        return multiplier;
    }

    /// <summary>
    /// 获取祝福价格乘数
    /// </summary>
    public float GetCurrentBlessingPriceMultiplier()
    {
        float multiplier = 1.0f;

        if (DataSavingManager.Instance != null)
        {
            multiplier *= DataSavingManager.Instance.GetDifficultyMultiplier(DifficultySettingType.BlessingPrice);
        }

        // 眷顾/友情折扣/辩证主义等祝福价格修正
        if (BlessingManager.Instance != null)
        {
            multiplier *= BlessingManager.Instance.GetCurrentPriceMultiplier();
        }

        return multiplier;
    }
    #endregion

    #region 购买逻辑
    /// <summary>
    /// 尝试购买数字卡
    /// </summary>
    public bool TryBuyNumberCard(ShopItem<NumberCardInstance> item)
    {
        if (item == null || item.sold)
        {
            Debug.LogWarning("[ShopManager] 数字卡无效或已售出");
            return false;
        }

        // 检查点数
        if (GameManager.Instance.currentPoints < item.price)
        {
            Debug.Log("点数不足，无法购买数字卡");
            return false;
        }

        // 扣除点数
        GameManager.Instance.AddPoints(-item.price);

        // 将卡牌添加到玩家库存（图鉴解锁在库存入口统一处理，见 PlayerCardInventory.AddNumberCard）
        PlayerCardInventory.Instance.AddNumberCard(item.cardData.cardData);
        Debug.Log($"成功购买数字卡：{item.cardData.cardData.cardName}，价格：{item.price}");

        // 标记为已售
        item.sold = true;

        // 刷新 UI
        UIManager.Instance.RefreshShopUI();

        return true;
    }
    
    /// <summary>
    /// 公式卡删除回调 - 检查点数、冷却，执行扣除
    /// </summary>
    public bool OnFormulaCardDeleted(FormulaCardData formulaCardToDelete)
    {
        // 检查冷却
        if (CooldownManager.Instance != null &&
            CooldownManager.Instance.IsInCooldown(CooldownManager.CooldownType.CardDeletion))
        {
            Debug.LogWarning("[ShopManager] 卡牌删除操作在冷却中");
            return false;
        }
    
        // 计算删除费用（填空卡：200 × 5^(已删填空卡数)）
        BigInteger deleteCost = GetNextFormulaCardDeletionCost();
        if (GameManager.Instance.currentPoints < deleteCost)
        {
            Debug.Log("点数不足，无法删除公式卡");
            return false;
        }
    
        // 扣除点数
        GameManager.Instance.AddPoints(-deleteCost);
    
        // 增加删除计数
        totalRemovedFormulaCards++;
    
        // 开始冷却
        if (CooldownManager.Instance != null)
        {
            CooldownManager.Instance.StartCooldown(
                CooldownManager.CooldownType.CardDeletion,
                cardDeletionCooldown
            );
        }
    
        // 刷新 UI
        InitializeDeletionUI();
        return true;
    }

    /// <summary>
    /// 尝试购买公式卡
    /// </summary>
    public bool TryBuyFormulaCard(ShopItem<FormulaCardData> item)
    {
        if (item == null || item.sold)
        {
            Debug.LogWarning("[ShopManager] 公式卡无效或已售出");
            return false;
        }

        // 检查点数
        if (GameManager.Instance.currentPoints < item.price)
        {
            Debug.Log("点数不足，无法购买公式卡");
            return false;
        }

        // 扣除点数
        GameManager.Instance.AddPoints(-item.price);

        // 将卡牌添加到玩家库存（图鉴解锁在库存入口统一处理）
        PlayerCardInventory.Instance.AddFormulaCard(item.cardData);
        Debug.Log($"成功购买公式卡：{item.cardData.Name}，价格：{item.price}");

        // 标记为已售
        item.sold = true;

        // 刷新 UI
        UIManager.Instance.RefreshShopUI();

        return true;
    }

    /// <summary>
    /// 尝试购买祝福
    /// </summary>
    public bool TryBuyBlessing(ShopItem<BlessingData> item)
    {
        if (item == null || item.sold)
        {
            Debug.LogWarning("[ShopManager] 祝福无效或已售出");
            return false;
        }

        // 检查点数（预检查；实际扣费由 BlessingManager.TryBuyBlessing 统一执行，避免双重扣费）
        // 负价（暗箱操作）不需要点数门槛：买入会返点。
        if (item.price > 0 && GameManager.Instance.currentPoints < item.price)
        {
            Debug.Log("点数不足，无法购买祝福");
            return false;
        }

        // 应用祝福效果（内部按当前折扣重新计价并扣费）
        if (BlessingManager.Instance != null)
        {
            if (!BlessingManager.Instance.TryBuyBlessing(item.cardData))
            {
                return false;
            }
        }

        // 暗箱操作：买下的正是被锁定为负价的目标祝福 → 本次暗箱操作结束
        if (BlessingManager.Instance != null && BlessingManager.Instance.IsDarkBoxPriceActive(item.cardData))
        {
            BlessingManager.Instance.ConsumeDarkBox();
            Debug.Log($"暗箱操作已结算：{item.cardData.blessingName} 按负价买回");
        }

        // 记录本回合已购买
        MarkBlessingAsPurchased(item.cardData.blessingId);

        // 图鉴解锁在 BlessingManager.AcquireBlessing 统一处理（购买/神灯/好事成双同一入口）

        Debug.Log($"成功购买祝福：{item.cardData.blessingName}，价格：{item.price}");

        // 标记为已售
        item.sold = true;

        // 刷新 UI
        UIManager.Instance.RefreshShopUI();

        return true;
    }
    #endregion

    #region 槽位解锁
    /// <summary>
    /// 尝试解锁数字卡槽位（含冷却检查）
    /// </summary>
    public bool TryUnlockNumberSlot()
    {
        if (CooldownManager.Instance != null &&
            CooldownManager.Instance.IsInCooldown(CooldownManager.CooldownType.SlotUnlock))
        {
            Debug.LogWarning("[ShopManager] 解锁操作在冷却中");
            return false;
        }

        if (numberCardCount >= MaxnumberCardCount)
            return false;

        BigInteger cost = CalculateNumberSlotUnlockCost();
        if (GameManager.Instance.currentPoints < cost)
            return false;

        if (CooldownManager.Instance != null)
            CooldownManager.Instance.StartCooldown(CooldownManager.CooldownType.SlotUnlock, unlockCooldown);

        UnlockNumberSlot();
        return true;
    }

    /// <summary>
    /// 尝试解锁公式卡槽位（含冷却检查）
    /// </summary>
    public bool TryUnlockFormulaSlot()
    {
        if (CooldownManager.Instance != null &&
            CooldownManager.Instance.IsInCooldown(CooldownManager.CooldownType.SlotUnlock))
        {
            Debug.LogWarning("[ShopManager] 解锁操作在冷却中");
            return false;
        }

        if (formulaCardCount >= MaxformulaCardCount)
            return false;

        BigInteger cost = CalculateFormulaSlotUnlockCost();
        if (GameManager.Instance.currentPoints < cost)
            return false;

        if (CooldownManager.Instance != null)
            CooldownManager.Instance.StartCooldown(CooldownManager.CooldownType.SlotUnlock, unlockCooldown);

        UnlockFormulaSlot();
        return true;
    }

    /// <summary>
    /// 尝试解锁祝福槽位（含冷却检查）
    /// </summary>
    public bool TryUnlockBlessingSlot()
    {
        if (CooldownManager.Instance != null &&
            CooldownManager.Instance.IsInCooldown(CooldownManager.CooldownType.SlotUnlock))
        {
            Debug.LogWarning("[ShopManager] 解锁操作在冷却中");
            return false;
        }

        if (blessingCardCount >= MaxBlessingCardCount)
            return false;

        BigInteger cost = CalculateBlessingSlotUnlockCost();
        if (GameManager.Instance.currentPoints < cost)
            return false;

        if (CooldownManager.Instance != null)
            CooldownManager.Instance.StartCooldown(CooldownManager.CooldownType.SlotUnlock, unlockCooldown);

        UnlockBlessingSlot();
        return true;
    }

    /// <summary>
    /// 解锁数字卡槽位
    /// </summary>
    public void UnlockNumberSlot()
    {
        if (numberCardCount >= MaxnumberCardCount)
        {
            Debug.Log("数字卡槽位已达上限");
            return;
        }

        BigInteger unlockCost = CalculateNumberSlotUnlockCost();

        if (GameManager.Instance.currentPoints < unlockCost)
        {
            Debug.Log("点数不足，无法解锁数字卡槽位");
            return;
        }

        GameManager.Instance.AddPoints(-unlockCost);
        numberCardCount++;
        numberSlotUnlockTimes++;

        InitializeRefreshCost();
        UIManager.Instance.RefreshShopUI();
    }

    /// <summary>
    /// 刷新解锁费用显示（不重新生成商品，仅更新解锁按钮上的价格文本）
    /// </summary>
    public void RefreshUnlockCostDisplay()
    {
        if (UIManager.Instance != null)
        {
            UIManager.Instance.RefreshShopUI();
        }
    }

    /// <summary>
    /// 解锁公式卡槽位
    /// </summary>
    public void UnlockFormulaSlot()
    {
        if (formulaCardCount >= MaxformulaCardCount)
        {
            Debug.Log("公式卡槽位已达上限");
            return;
        }

        BigInteger unlockCost = CalculateFormulaSlotUnlockCost();

        if (GameManager.Instance.currentPoints < unlockCost)
        {
            Debug.Log("点数不足，无法解锁公式卡槽位");
            return;
        }

        GameManager.Instance.AddPoints(-unlockCost);
        formulaCardCount++;
        formulaSlotUnlockTimes++;

        InitializeRefreshCost();
        UIManager.Instance.RefreshShopUI();
    }

    /// <summary>
    /// 解锁祝福槽位
    /// </summary>
    public void UnlockBlessingSlot()
    {
        if (blessingCardCount >= MaxBlessingCardCount)
        {
            Debug.Log("祝福槽位已达上限");
            return;
        }

        BigInteger unlockCost = CalculateBlessingSlotUnlockCost();

        if (GameManager.Instance.currentPoints < unlockCost)
        {
            Debug.Log("点数不足，无法解锁祝福槽位");
            return;
        }

        GameManager.Instance.AddPoints(-unlockCost);
        blessingCardCount++;
        blessingSlotUnlockTimes++;

        InitializeRefreshCost();
        UIManager.Instance.RefreshShopUI();
    }

    /// <summary>
    /// 计算数字卡槽位解锁费用
    /// </summary>
    public BigInteger CalculateNumberSlotUnlockCost()
    {
        if (DifficultySettingsManager.higherCost)
        {
            if (numberSlotUnlockTimes == 0)
            {
                return 50;
            }
            else if (numberSlotUnlockTimes == 1)
            {
                return 2000;
            }
            else if (numberSlotUnlockTimes == 2)
            {
                return 50000;
            }
        }
        if (numberSlotUnlockTimes == 0)
        {
            return 20;
        }
        else if (numberSlotUnlockTimes == 1)
        {
            return 5000;
        }

        return 10000;
        
    }

    /// <summary>
    /// 计算公式卡槽位解锁费用
    /// </summary>
    public BigInteger CalculateFormulaSlotUnlockCost()
    {
        if (DifficultySettingsManager.higherCost) 
        {
            return 30000;
        }

        return 5000;
    }

    /// <summary>
    /// 计算祝福槽位解锁费用
    /// </summary>
    public BigInteger CalculateBlessingSlotUnlockCost()
    {
        if (DifficultySettingsManager.higherCost)
        {
            if(blessingSlotUnlockTimes == 0)
            {
                return 10000;
            }
            else if (blessingSlotUnlockTimes == 1)
            {
                return 500000;
            }
        }
        if(blessingSlotUnlockTimes == 0)
        {
            return 2000;
        }
        return 50000;
    }
    #endregion

    #region 局内存档（RunSave）

    /// <summary>捕获商店状态：本次刷新出的商品（含价格与售出标记）、计数器与保底权重统计。
    /// 由 RunSaveManager 编排调用。</summary>
    public void CaptureToSave(RunSaveData d)
    {
        d.refreshCount = refreshCount;
        d.shopRefreshCount = shopRefreshCount;
        d.totalRemovedNumberCards = totalRemovedNumberCards;
        d.totalRemovedFormulaCards = totalRemovedFormulaCards;
        d.numberCardCount = numberCardCount;
        d.formulaCardCount = formulaCardCount;
        d.blessingCardCount = blessingCardCount;
        d.numberSlotUnlockTimes = numberSlotUnlockTimes;
        d.formulaSlotUnlockTimes = formulaSlotUnlockTimes;
        d.blessingSlotUnlockTimes = blessingSlotUnlockTimes;

        d.shopNumberCards.Clear();
        foreach (var item in shopNumberCards)
        {
            SavedShopNumberItem s = new SavedShopNumberItem();
            s.partA = new SavedNumberComponent();
            s.partB = new SavedNumberComponent();

            if (item != null && item.cardData != null && item.cardData.cardData != null)
            {
                SavedNumberCard snapshot = RunSaveManager.CaptureNumberCard(item.cardData);
                s.card = snapshot.card;
                s.cardName = snapshot.cardName;
                s.logicalType = snapshot.logicalType;
                s.layoutType = snapshot.layoutType;
                s.hasPartB = snapshot.hasPartB;
                s.partA = snapshot.partA;
                s.partB = snapshot.partB;
                s.valueA = snapshot.valueA;
                s.valueB = snapshot.valueB;
                s.diceSidesA = snapshot.diceSidesA;
                s.diceSidesB = snapshot.diceSidesB;
            }
            else
            {
                s.card = "";
                s.cardName = "";
            }

            s.price = item != null ? item.price.ToString() : "0";
            s.sold = item != null && item.sold;
            d.shopNumberCards.Add(s);
        }

        d.shopFormulaCards.Clear();
        foreach (var item in shopFormulaCards)
        {
            SavedShopFormulaItem s = new SavedShopFormulaItem();
            FormulaCardData formula = item != null ? item.cardData : null;
            s.card = formula != null ? formula.name : "";
            s.formulaId = formula != null ? formula.FormulaCardId : 0;
            s.pattern = formula != null ? formula.Pattern : "";
            s.requiredCount = formula != null ? formula.RequiredCount : 0;
            s.price = item != null ? item.price.ToString() : "0";
            s.sold = item != null && item.sold;
            d.shopFormulaCards.Add(s);
        }

        d.shopBlessings.Clear();
        foreach (var item in shopBlessings)
        {
            SavedShopBlessingItem s = new SavedShopBlessingItem();
            s.blessingId = item != null && item.cardData != null ? item.cardData.blessingId : 0;
            s.price = item != null ? item.price.ToString() : "0";
            s.sold = item != null && item.sold;
            d.shopBlessings.Add(s);
        }

        // AlwaysRefresh 保底权重统计
        d.alwaysRefreshMissStreak.Clear();
        foreach (var kvp in alwaysRefreshMissStreak)
            d.alwaysRefreshMissStreak.Add(new SavedIntPair(kvp.Key, kvp.Value));

        d.alwaysRefreshAppearanceCount.Clear();
        foreach (var kvp in alwaysRefreshAppearanceCount)
            d.alwaysRefreshAppearanceCount.Add(new SavedIntPair(kvp.Key, kvp.Value));

        d.currentRoundPurchasedBlessings.Clear();
        d.currentRoundPurchasedBlessings.AddRange(currentRoundPurchasedBlessings);

        d.blessingsExcludedFromRefresh.Clear();
        d.blessingsExcludedFromRefresh.AddRange(blessingsExcludedFromRefresh);
    }

    /// <summary>
    /// 从存档恢复商店状态：直接填充商品列表（不重新抽卡！），
    /// 保证"商店界面退出 → 保留该次刷新出来的商品"。
    /// 失败返回 false。
    /// </summary>
    public bool RestoreFromSave(RunSaveData d)
    {
        refreshCount = d.refreshCount;
        shopRefreshCount = d.shopRefreshCount;
        totalRemovedNumberCards = d.totalRemovedNumberCards;
        totalRemovedFormulaCards = d.totalRemovedFormulaCards;
        numberCardCount = d.numberCardCount;
        formulaCardCount = d.formulaCardCount;
        blessingCardCount = d.blessingCardCount;
        numberSlotUnlockTimes = d.numberSlotUnlockTimes;
        formulaSlotUnlockTimes = d.formulaSlotUnlockTimes;
        blessingSlotUnlockTimes = d.blessingSlotUnlockTimes;

        isDeletionMode = false;

        // —— 数字卡商品（含实例动态数值与售出标记）——
        shopNumberCards.Clear();
        foreach (SavedShopNumberItem s in d.shopNumberCards)
        {
            if (s == null) continue;

            bool emptySlot = string.IsNullOrEmpty(s.card) && string.IsNullOrEmpty(s.cardName);
            if (emptySlot)
            {
                shopNumberCards.Add(new ShopItem<NumberCardInstance>(null, 0));
                continue;
            }

            // 商店商品同样按结构快照重建：卡库里的卡是运行时对象（SO.name 为空），
            // 按资产名解析会直接失败。
            SavedNumberCard snapshot = new SavedNumberCard();
            snapshot.card = s.card;
            snapshot.cardName = s.cardName;
            snapshot.logicalType = s.logicalType;
            snapshot.layoutType = s.layoutType;
            snapshot.hasPartB = s.hasPartB;
            snapshot.partA = s.partA;
            snapshot.partB = s.partB;
            snapshot.valueA = s.valueA;
            snapshot.valueB = s.valueB;
            snapshot.diceSidesA = s.diceSidesA;
            snapshot.diceSidesB = s.diceSidesB;

            NumberCardInstance instance = RunSaveManager.BuildNumberCardInstance(snapshot);
            if (instance == null)
            {
                Debug.LogError($"[RunSave] 商店数字卡结构无法重建：{s.cardName}");
                return false;
            }

            ShopItem<NumberCardInstance> item = new ShopItem<NumberCardInstance>(instance, 0);
            item.price = SavingData.StringToBigInteger(s.price);
            item.sold = s.sold;
            shopNumberCards.Add(item);
        }

        // —— 填空卡商品 ——
        shopFormulaCards.Clear();
        foreach (SavedShopFormulaItem s in d.shopFormulaCards)
        {
            if (s == null) continue;

            if (string.IsNullOrEmpty(s.card) && string.IsNullOrEmpty(s.pattern))
            {
                shopFormulaCards.Add(new ShopItem<FormulaCardData>(null, 0));
                continue;
            }

            SavedFormulaCard snapshot = new SavedFormulaCard();
            snapshot.name = s.card;
            snapshot.id = s.formulaId;
            snapshot.pattern = s.pattern;
            snapshot.requiredCount = s.requiredCount;

            FormulaCardData data = RunSaveManager.ResolveFormulaCard(snapshot);
            if (data == null)
            {
                Debug.LogError($"[RunSave] 商店填空卡无法解析：id={s.formulaId} pattern={s.pattern}");
                return false;
            }

            ShopItem<FormulaCardData> item = new ShopItem<FormulaCardData>(data, SavingData.StringToBigInteger(s.price));
            item.sold = s.sold;
            shopFormulaCards.Add(item);
        }

        // —— 祝福商品 ——
        shopBlessings.Clear();
        foreach (SavedShopBlessingItem s in d.shopBlessings)
        {
            if (s.blessingId == 0)
            {
                shopBlessings.Add(new ShopItem<BlessingData>(null, 0));
                continue;
            }

            BlessingData data = RunSaveManager.FindBlessingData(s.blessingId);
            if (data == null)
            {
                Debug.LogError($"[RunSave] 商店祝福 id 不存在：{s.blessingId}");
                return false;
            }

            ShopItem<BlessingData> item = new ShopItem<BlessingData>(data, SavingData.StringToBigInteger(s.price));
            item.sold = s.sold;
            shopBlessings.Add(item);
        }

        // —— AlwaysRefresh 保底权重统计（跨回合累积，不能清零）——
        alwaysRefreshMissStreak.Clear();
        foreach (var pair in d.alwaysRefreshMissStreak)
            alwaysRefreshMissStreak[pair.k] = pair.v;

        alwaysRefreshAppearanceCount.Clear();
        foreach (var pair in d.alwaysRefreshAppearanceCount)
            alwaysRefreshAppearanceCount[pair.k] = pair.v;

        currentRoundPurchasedBlessings = new HashSet<int>(d.currentRoundPurchasedBlessings);
        blessingsExcludedFromRefresh = new HashSet<int>(d.blessingsExcludedFromRefresh);

        // 删卡/刷新费用显示
        InitializeDeletionUI();
        InitializeRefreshCost();
        return true;
    }

    #endregion

    #region 商店开关和难度设置
    /// <summary>
    /// 关闭商店
    /// </summary>
    public void CloseShop()
    {
        // 如果处于删卡模式，先结束选择模式以通知面板关闭点击行为
        if (isDeletionMode && CardSelectionManager.Instance != null)
        {
            CardSelectionManager.Instance.EndCardSelection();
            isDeletionMode = false;
        }

        if (UIManager.Instance != null)
            UIManager.Instance.CloseShop();
    }

    /// <summary>
    /// 应用难度设置 / 价格修正
    /// </summary>
    public void ApplyDifficultySettings()
    {
        // 难度设置只能在主菜单修改，无需重置商店状态
        // 倍率信息已通过 DataSavingManager 持久化，商店下次打开时自动应用
        // higherCost 即时生效（槽位解锁费用方法实时读取）
        // 友情折扣/眷顾等祝福购买后会立即改变价格乘数：重算当前商店商品价格，
        // 使商店价格在购买后立刻跟着变化（调用方随后的 RefreshShopUI 会显示新价格）。
        RefreshShopPrices();
        // 「商店刷新价格」倍率也会影响刷新费本身，改动后同步刷新费用文本
        InitializeRefreshCost();
    }

    /// <summary>
    /// 按当前难度/祝福价格乘数重算当前商店所有商品的缓存价格（不重新抽卡）。
    /// 用于购买会影响价格的祝福（友情折扣、眷顾等）后即时刷新价格显示。
    /// </summary>
    public void RefreshShopPrices()
    {
        // 数字卡
        float numberMultiplier = GetCurrentNumberCardPriceMultiplier();
        if (shopNumberCards != null)
        {
            foreach (var item in shopNumberCards)
            {
                if (item == null || item.cardData == null || item.cardData.cardData == null) continue;
                item.price = ScalePriceSaturated(item.cardData.GetNumberCardPrice(item.cardData.cardData), numberMultiplier);
            }
        }

        // 公式卡
        float formulaMultiplier = GetCurrentFormulaCardPriceMultiplier();
        if (shopFormulaCards != null)
        {
            foreach (var item in shopFormulaCards)
            {
                if (item == null || item.cardData == null) continue;
                item.price = ScalePriceSaturated(item.cardData.CardPrice, formulaMultiplier);
            }
        }

        // 祝福
        float blessingMultiplier = GetCurrentBlessingPriceMultiplier();
        if (shopBlessings != null)
        {
            foreach (var item in shopBlessings)
            {
                if (item == null || item.cardData == null) continue;
                // 与实扣同口径：持有纯粹容器时按容器价显示（容器顶替付款）
                item.price = BlessingManager.Instance != null
                    ? BlessingManager.Instance.GetEffectiveBlessingPrice(item.cardData, blessingMultiplier)
                    : (BigInteger)item.cardData.CalculatePrice(0, blessingMultiplier);
            }
        }
    }
    #endregion
}
