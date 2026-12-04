using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 卡牌事件（抽卡，展示，储存玩家卡牌库）
/// </summary>
public class CardManager : MonoBehaviour
{
    //单例模式实现的一部分，确保全局只有一个 CardManager 实例，并提供全局访问点
    public static CardManager Instance { get; private set; }

    [Header("卡牌库")]
    public List<NumberCardData> numberCardDeck = new List<NumberCardData>();//数字卡牌库
    public List<FormulaCardData> formulaCardDeck = new List<FormulaCardData>();//填空卡牌库
    public Transform handCardParent;///建立手牌的父对象,作为后续给卡牌排版的容器

    [Header("卡牌库引用")]
    [Tooltip("数字卡库 - 拖入 NumberCardLibrary 资源")]
    public NumberCardLibrary numberCardLibrary;

    [Tooltip("公式卡库 - 拖入 FormulaCardLibrary 资源")]
    public FormulaCardLibrary formulaCardLibrary;

    // 添加 CardContent 字段并初始化为 handCardParent
    private Transform CardContent => handCardParent;

    [Header("起始牌组")]
    public List<NumberCardData> starterNumberCards = new();
    public List<FormulaCardData> starterFormulaCards = new();

    [Header("当前手牌")]
    public List<NumberCardInstance> currentNumberCards = new();
    public FormulaCardData currentFormulaCard;

    // 嗜赌如命祝福：记录本回合抽卡时是否抽到含有骰子的数字卡
    public bool drewDiceCardThisRound = false;
    // 爱财如命祝福：记录本回合抽卡时是否抽到含有黄金数的数字卡
    public bool drewGoldenCardThisRound = false;

    [Header("当前填入公式的数字卡")]
    public List<NumberCardInstance> selectedNumberCards = new();
    public int filledNumber = 0;   

    // 慈爱星：追踪已应用的次数，用于检测增量
    private int lastAppliedCompassionStarCount = 0;

    /// <summary>存档访问器：慈爱星已应用计数（RunSave 恢复用）</summary>
    public int LastAppliedCompassionStarCount
    {
        get { return lastAppliedCompassionStarCount; }
        set { lastAppliedCompassionStarCount = value; }
    }

    #region 局内存档（RunSave）

    /// <summary>捕获手牌/公式区状态（由 RunSaveManager 编排调用）</summary>
    public void CaptureToSave(RunSaveData d)
    {
        d.handInventoryIndices.Clear();
        var inventory = PlayerCardInventory.Instance != null ? PlayerCardInventory.Instance.numberCards : null;
        foreach (var card in currentNumberCards)
        {
            d.handInventoryIndices.Add(inventory != null ? inventory.IndexOf(card) : -1);
        }

        d.currentFormula = RunSaveManager.CaptureFormulaCard(currentFormulaCard);

        d.selectedSlotHandIndices.Clear();
        foreach (var card in selectedNumberCards)
        {
            if (card == null)
            {
                d.selectedSlotHandIndices.Add(-1);
            }
            else
            {
                // 槽位里的卡牌一定是本回合手牌之一
                d.selectedSlotHandIndices.Add(currentNumberCards.IndexOf(card));
            }
        }

        d.drewDiceCardThisRound = drewDiceCardThisRound;
        d.drewGoldenCardThisRound = drewGoldenCardThisRound;
        d.lastAppliedCompassionStarCount = lastAppliedCompassionStarCount;
    }

    /// <summary>从存档恢复手牌/公式区数据层。失败返回 false。</summary>
    public bool RestoreFromSave(RunSaveData d)
    {
        var inventory = PlayerCardInventory.Instance != null ? PlayerCardInventory.Instance.numberCards : null;
        if (inventory == null)
        {
            Debug.LogError("[RunSave] 恢复手牌失败：玩家库存为空");
            return false;
        }

        currentNumberCards.Clear();
        foreach (int idx in d.handInventoryIndices)
        {
            if (idx < 0 || idx >= inventory.Count)
            {
                Debug.LogError($"[RunSave] 手牌索引越界：{idx}");
                return false;
            }
            currentNumberCards.Add(inventory[idx]);
        }

        currentFormulaCard = null;
        if (!RunSaveManager.IsEmptyFormula(d.currentFormula))
        {
            currentFormulaCard = RunSaveManager.ResolveFormulaCard(d.currentFormula);
            if (currentFormulaCard == null)
            {
                Debug.LogError($"[RunSave] 当前公式卡无法解析：id={d.currentFormula.id} pattern={d.currentFormula.pattern}");
                return false;
            }
        }

        // 槽位：先按公式需求建立 null 占位。
        selectedNumberCards.Clear();
        int required = currentFormulaCard != null ? currentFormulaCard.RequiredCount : d.selectedSlotHandIndices.Count;
        for (int i = 0; i < required; i++)
        {
            selectedNumberCards.Add(null);
        }

        // 未结算的存档（sceneState=0/1）不还原槽位：
        // 本回合抽到的全部数字卡一律退回手牌区，公式槽位保持为空，由玩家重进后自行摆放。
        // 只有 sceneState=2（点击结算后、动画期间退出，按"已结算"处理）才还原槽位——
        // 补完结算必须使用当时填入公式的那几张卡，否则得分会变。
        if (d.sceneState == 2)
        {
            for (int i = 0; i < d.selectedSlotHandIndices.Count && i < selectedNumberCards.Count; i++)
            {
                int handIdx = d.selectedSlotHandIndices[i];
                if (handIdx < 0) continue;
                if (handIdx >= currentNumberCards.Count)
                {
                    Debug.LogError($"[RunSave] 槽位 {i} 引用的手牌索引越界：{handIdx}");
                    return false;
                }
                selectedNumberCards[i] = currentNumberCards[handIdx];
            }
        }

        filledNumber = 0;
        foreach (var c in selectedNumberCards)
        {
            if (c != null) filledNumber++;
        }

        drewDiceCardThisRound = d.drewDiceCardThisRound;
        drewGoldenCardThisRound = d.drewGoldenCardThisRound;
        lastAppliedCompassionStarCount = d.lastAppliedCompassionStarCount;

        // 牌堆与库存同步（数字卡/公式卡牌堆是库存的投影，无需单独保存）
        SyncDeckFromInventory();
        return true;
    }

    #endregion

    public void InitializeStarterDeck()
    {   
        // 初始化玩家的起始卡组
        PlayerCardInventory.Instance.ClearAll();
        // 同步到当前牌堆
        SyncDeckFromInventory();

        foreach (var card in starterNumberCards)
        {
            // 如果 NumberCardData 是 ScriptableObject，就不需要 Instantiate
            // 如果它是普通 class，需要 new
            // 初始牌组是白送的起手牌，不计入图鉴（unlockCodex:false）
            PlayerCardInventory.Instance.AddNumberCard(card, unlockCodex: false);
        }

        foreach (var card in starterFormulaCards)
        {
            PlayerCardInventory.Instance.AddFormulaCard(card, unlockCodex: false);
        }
        numberCardDeck = new List<NumberCardData>(starterNumberCards);
        formulaCardDeck = new List<FormulaCardData>(starterFormulaCards);

    }

    /// <summary>
    /// 从玩家库存同步当前牌堆
    /// </summary>
    public void SyncDeckFromInventory()
    {
        numberCardDeck.Clear();
        foreach (var instance in PlayerCardInventory.Instance.GetAllNumberCards())
        {
            if (instance != null && instance.cardData != null)
            {
                numberCardDeck.Add(instance.cardData);
            }
        }

        formulaCardDeck = new List<FormulaCardData>(PlayerCardInventory.Instance.GetAllFormulaCards());
    }
    public void DrawCardsForTurn()// 抽取当前回合手牌
    {
        ClearHand();

        // 嗜赌如命祝福：重置本回合“是否抽到含骰子数字卡”的标记
        drewDiceCardThisRound = false;
        // 爱财如命祝福：重置本回合“是否抽到含黄金数数字卡”的标记
        drewGoldenCardThisRound = false;

        if (numberCardDeck == null || numberCardDeck.Count == 0)
        {
            Debug.LogError("数字卡库为空！");
            return;
        }
        if (formulaCardDeck == null || formulaCardDeck.Count == 0)
        {
            Debug.LogWarning("公式卡库为空！无法抽卡。");
            return;
        }  

        // 先执行抽卡
        DrawFormulaCards();

        if (currentFormulaCard == null)
        {
            Debug.LogError("严重错误：本回合未能抽到公式卡！停止发牌。");
        }
        DrawNumberCards(currentFormulaCard.RequiredCount);

        // 通知UI管理器更新显示
        UIManager.Instance.ShowHandCards(currentNumberCards);
        UIManager.Instance.ShowFormulaCard(currentFormulaCard);

    }
    void ClearHand()// 清空当前手牌
    {
        currentNumberCards.Clear();
        currentFormulaCard = null;

        // 清空上一回合填入的卡牌
        selectedNumberCards.Clear();

        foreach (Transform child in CardContent)
        {
            Destroy(child.gameObject);
        }
    }


    void DrawNumberCards(int count)
    {
        //从库存中获取实例
        var inventoryInstances = PlayerCardInventory.Instance.GetAllNumberCards();

        // 创建临时池（使用库存中的实例）
        List<NumberCardInstance> tempPool = new List<NumberCardInstance>(inventoryInstances);

        currentNumberCards.Clear(); // 确保手牌清空

        // 启明星祝福：购买后锁定的数字卡，下一回合必抽
        if (BlessingManager.Instance != null && BlessingManager.Instance.morningStarTargetCards.Count > 0)
        {
            foreach (var target in BlessingManager.Instance.morningStarTargetCards)
            {
                if (currentNumberCards.Count >= count) break;
                if (target != null && tempPool.Contains(target))
                {
                    tempPool.Remove(target);
                    target.OnDrawn();
                    currentNumberCards.Add(target);
                    MarkDiceCardIfNeeded(target);
                    MarkGoldenCardIfNeeded(target);
                    Debug.Log("[启明星]必抽到: " + target.cardData.cardName);
                }
            }
            // 启明星为一次性效果，抽完后清空
            BlessingManager.Instance.morningStarTargetCards.Clear();
        }

        // 经验主义祝福
        if (BlessingManager.Instance.GetBlessingTypeCount(BlessingData.BlessingType.Empiricism) == 1)
        {
            if (tempPool.Count == 0)
            {
                Debug.LogWarning($"卡牌不足！只抽到 0 张");
                return;
            }

            NumberCardInstance selectedInstance = GameManager.Instance.lastRoundMaxCard;

            // 只有这张卡还在池子里才优先抽
            if (selectedInstance != null && tempPool.Contains(selectedInstance))
            {
                // 关键修复：抽完立刻从池里删掉，防止重复
                tempPool.Remove(selectedInstance);

                selectedInstance.OnDrawn();
                currentNumberCards.Add(selectedInstance);
                MarkDiceCardIfNeeded(selectedInstance);
                MarkGoldenCardIfNeeded(selectedInstance);
                Debug.Log("[经验主义]优先抽到: " + selectedInstance.cardData.cardName);
            }
            else
            {
                Debug.Log("[经验主义]上回合最大卡不存在，正常抽卡");
            }

            // 统一补齐剩余数量
            int start = currentNumberCards.Count;
            for (int i = start; i < count; i++)
            {
                if (tempPool.Count == 0)
                {
                    Debug.LogWarning($"卡牌不足！只抽到 {i} 张");
                    break;
                }

                int randomIndex = Random.Range(0, tempPool.Count);
                selectedInstance = tempPool[randomIndex];
                tempPool.RemoveAt(randomIndex);

                selectedInstance.OnDrawn();
                currentNumberCards.Add(selectedInstance);
                MarkDiceCardIfNeeded(selectedInstance);
                MarkGoldenCardIfNeeded(selectedInstance);

                Debug.Log($"抽到卡牌: {selectedInstance.cardData.cardName}, 当前值: A={selectedInstance.currentA}, B={selectedInstance.currentB}");
            }
        }
        // ================= 正常抽卡（没有经验主义时） =================
        else
        {
            for (int i = currentNumberCards.Count; i < count; i++)
            {
                if (tempPool.Count == 0)
                {
                    Debug.LogWarning($"卡牌不足！只抽到 {i} 张");
                    break;
                }

                int randomIndex = Random.Range(0, tempPool.Count);
                NumberCardInstance card = tempPool[randomIndex];
                tempPool.RemoveAt(randomIndex);

                card.OnDrawn();
                currentNumberCards.Add(card);
                MarkDiceCardIfNeeded(card);
                MarkGoldenCardIfNeeded(card);
            }
        }
    }

    /// <summary>
    /// 嗜赌如命祝福：抽到含有骰子的数字卡时，标记本回合已抽到骰子
    /// </summary>
    private void MarkDiceCardIfNeeded(NumberCardInstance card)
    {
        if (card == null || card.cardData == null) return;
        if (card.cardData.partA.isDice || (card.cardData.partB != null && card.cardData.partB.isDice))
        {
            drewDiceCardThisRound = true;
        }
    }

    /// <summary>
    /// 爱财如命祝福：抽到含有黄金数的数字卡时，标记本回合已抽到黄金数
    /// </summary>
    private void MarkGoldenCardIfNeeded(NumberCardInstance card)
    {
        if (card == null || card.cardData == null) return;
        if (card.cardData.partA.isGolden || (card.cardData.partB != null && card.cardData.partB.isGolden))
        {
            drewGoldenCardThisRound = true;
        }
    }
    
    public void DrawFormulaCards()
    {   
        if (formulaCardDeck == null || formulaCardDeck.Count == 0)
        {
            Debug.LogError("公式卡库为空，无法抽取公式卡！");
            return;
        }

        int index = Random.Range(0, formulaCardDeck.Count);
        currentFormulaCard = formulaCardDeck[index];

    }

    public NumberCardInstance PrepareCardsForCalculation()
    {
        //实现保存上一回合最大值的功能，供经验主义祝福使用
        BigInteger maxValue = 0;
        NumberCardInstance lastRoundMaxCard = null;

        if (selectedNumberCards == null) 
        {return null;}

        // 慈爱星：购买后的下一回合结算时，参与计算的绿色数字中最小的一个额外+1
        // 严格"下一回合一次性消费"：无论本回合是否有绿色数字，效果都在本次结算后消耗
        if (BlessingManager.Instance != null && BlessingManager.Instance.compassionStarCount > lastAppliedCompassionStarCount)
        {
            int pendingBonus = BlessingManager.Instance.compassionStarCount - lastAppliedCompassionStarCount;
            NumberCardInstance minGreenCard = null;
            int minGreenValue = int.MaxValue;
            bool isPartA = true;

            for (int i = 0; i < selectedNumberCards.Count; i++)
            {
                var card = selectedNumberCards[i];
                if (card == null) continue;

                if (card.cardData.partA.isIncremental && card.currentA < minGreenValue)
                {
                    minGreenValue = card.currentA;
                    minGreenCard = card;
                    isPartA = true;
                }
                if (card.cardData.partB != null && card.cardData.partB.isIncremental && card.currentB < minGreenValue)
                {
                    minGreenValue = card.currentB;
                    minGreenCard = card;
                    isPartA = false;
                }
            }

            // 无论是否找到绿色数字，都标记为已消费（严格下一回合生效）
            lastAppliedCompassionStarCount = BlessingManager.Instance.compassionStarCount;

            if (minGreenCard != null)
            {
                if (isPartA)
                    minGreenCard.currentA += pendingBonus;
                else
                    minGreenCard.currentB += pendingBonus;

                Debug.Log($"慈爱星触发：{minGreenCard.cardData.cardName} 的最小绿色数字 +{pendingBonus}");
            }
            else
            {
                Debug.Log("慈爱星：本回合参与计算的卡牌中没有绿色数字，效果未能生效（已消耗）");
            }
        }

        // 流星：购买后的"下一回合"，参与计算的骰子至少有一个直接判定为最大值。
        // 严格"下一回合一次性消费"：无论本回合是否有骰子参与计算，都在本次结算后消耗。
        if (BlessingManager.Instance != null)
        {
            int meteorCharges = BlessingManager.Instance.ConsumeMeteorCharges();
            if (meteorCharges > 0)
            {
                int marked = 0;
                for (int i = 0; i < selectedNumberCards.Count && marked < meteorCharges; i++)
                {
                    var card = selectedNumberCards[i];
                    if (card == null || !card.HasDice) continue;

                    card.forceMaxDiceOnce = true;
                    marked++;
                    Debug.Log($"流星：{card.cardData.cardName} 的骰子本回合直接判定为最大值");
                }

                if (marked == 0)
                {
                    Debug.Log($"流星：本回合参与计算的卡牌中没有骰子，效果未能生效（已消耗 {meteorCharges} 次）");
                }
            }
        }

        for (int i = 0; i < selectedNumberCards.Count; i++)
        {
            if (selectedNumberCards[i] != null)
            {
                // 计算骰子和递增后数值
                selectedNumberCards[i].PrepareForCalculation();

                // 经验主义祝福：记录本回合填入的数字卡中数值最大的卡牌
                if (selectedNumberCards[i].GetOutPutValue() > maxValue)
                {
                maxValue = selectedNumberCards[i].GetOutPutValue();
                lastRoundMaxCard = selectedNumberCards[i];
                }
             }
         }

        // 步步高升祝福：数字卡在算式里的判定点数（输出值 GetOutPutValue）从左往右严格递增时，
        // 本回合获得 100×数量 临时倍率（可叠加，倍率=100×数量）。每次结算前都会重新判定。
        long risingUpBonus = 0;
        if (BlessingManager.Instance != null && BlessingManager.Instance.RisingUpStepbyStep > 0)
        {
            bool isAscending = true;
            bool hasPrevious = false;
            BigInteger previousValue = BigInteger.Zero;
            for (int i = 0; i < selectedNumberCards.Count; i++)
            {
                var card = selectedNumberCards[i];
                if (card == null) { isAscending = false; break; }
                BigInteger value = card.GetOutPutValue();
                if (hasPrevious && value <= previousValue) { isAscending = false; break; }
                previousValue = value;
                hasPrevious = true;
            }

            if (isAscending)
            {
                risingUpBonus = 100L * BlessingManager.Instance.RisingUpStepbyStep;
                Debug.Log($"步步高升：判定点数从左到右严格递增！");
            }
            else
            {
                Debug.Log("步步高升：判定点数未从左到右严格递增，本回合不触发");
            }
        }
        if (BlessingManager.Instance != null)
        {
            BlessingManager.Instance.risingUpStepbyStepBonus = risingUpBonus;
        }

        return lastRoundMaxCard;
    }

    /// <summary>
    /// 检查是否所有槽位都填入了有效的卡牌（没有null值）
    /// </summary>
    public bool HasAllSlotsFilled()
    {
        if (currentFormulaCard == null)
        {
            Debug.LogWarning("[CardManager] 没有公式卡，无法检查槽位");
            return false;
        }

        int requiredCount = currentFormulaCard.RequiredCount;

        // 检查selectedNumberCards的长度
        if (selectedNumberCards == null || selectedNumberCards.Count != requiredCount)
        {
            Debug.LogWarning($"[CardManager] 卡牌列表长度不符。期望: {requiredCount}，实际: {(selectedNumberCards?.Count ?? 0)}");
            return false;
        }

        // 检查是否存在null值
        for (int i = 0; i < selectedNumberCards.Count; i++)
        {
            if (selectedNumberCards[i] == null)
            {
                Debug.LogWarning($"[CardManager] 槽位 {i} 为空（null）");
                return false;
            }
        }

        return true;
    }
    public BigInteger CalculateResult()
    {
        if (currentFormulaCard == null)
        {
            Debug.LogWarning("没有公式卡");
            return 0;
        }

        // 不仅要检查列表长度，还要检查是否存在null值
        if (!HasAllSlotsFilled())
        {
            Debug.LogWarning("卡牌槽位未全部填入，无法结算");
            return 0;
        }

        BigInteger result = FormulaCalculator.Calculate(currentFormulaCard, selectedNumberCards);

        return result;
    }
    // 按槽位索引插入（保证顺序）
    public void AddNumberCardToFormula(NumberCardInstance card, int index)
    {
        if (currentFormulaCard == null)
        {
            Debug.LogWarning("还没有公式卡");
            return;
        }

        int required = currentFormulaCard.RequiredCount;
        if (index < 0 || index >= required)
        {
            Debug.LogError($"无效槽位索引 {index}（范围 0..{required - 1}）");
            return;
        }

        if (selectedNumberCards == null) selectedNumberCards = new List<NumberCardInstance>();

        // 扩展到 required 长度，使用 null 占位
        while (selectedNumberCards.Count < required)
        {
            filledNumber = selectedNumberCards.Count; // 更新 filledNumber
            selectedNumberCards.Add(null);
        }


        // 若卡牌已经在其他位置，先清除（置 null）
        for (int i = 0; i < selectedNumberCards.Count; i++)
        {
            if (selectedNumberCards[i] == card)
            {
                selectedNumberCards[i] = null;
            }
        }

        selectedNumberCards[index] = card;
    }

    /// <summary>
    /// 从公式中移除数字卡（支持退回）
    /// </summary>
    public void RemoveNumberCardFromFormula(NumberCardInstance card)
    {
        if (selectedNumberCards == null) return;
        bool found = false;
        for (int i = 0; i < selectedNumberCards.Count; i++)
        {
            if (selectedNumberCards[i] == card)
            {
                selectedNumberCards[i] = null; // 置 null 保持索引
                found = true;
                Debug.Log($"移除卡牌（置空）: {card.cardData.cardName} at {i}");
                // 不 break，防止重复实例（一般只会有一个）
            }
        }
        if (!found)
            Debug.LogWarning($"尝试移除不存在的卡牌: {card.cardData.cardName}");
    }

    // 按索引移除（FormulaSlot 点击或 ClearSlot 使用）
    public void RemoveNumberCardFromFormulaAtIndex(int index)
    {
        if (selectedNumberCards == null) return;
        if (index < 0 || index >= selectedNumberCards.Count) return;
        if (selectedNumberCards[index] != null)
        {
            selectedNumberCards[index] = null;
        }
    }
    /// <summary>
    /// 检查卡牌是否在公式中
    /// </summary>
    public bool IsCardInFormula(NumberCardInstance card)
    {
        return selectedNumberCards.Contains(card);
    }


    private void Awake()
    {
        if (Instance == null)
        {
            Instance = this;
        }
        else if (Instance != this)
        {
            Destroy(gameObject);
        }
    }
}

