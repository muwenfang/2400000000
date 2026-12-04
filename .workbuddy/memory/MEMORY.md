# 24亿 项目长期备忘

## 工程校验（改完脚本必跑）
- `cd D:\unity\hc_check && PROGRAMDATA="C:/ProgramData" APPDATA="C:/Users/Muwen/AppData/Roaming" ALLUSERSPROFILE="C:/ProgramData" dotnet build --no-restore && dotnet bin/Debug/net10.0/hc_check.dll`
- 只认 net10.0；禁止 --restore / msbuild / csc，只能 dotnet build。Program.cs 反射跑回归。
- 假 MonoBehaviour/SO：GetUninitializedObject + m_CachedPtr≠0；互相比较的假对象 m_InstanceID 各非 0 且不同（离线 == 比 InstanceID）。
- Debug.Log*/Random.Range 离线抛 SecurityException；含 Debug 的方法包 try/catch 后断言副作用。
- 同一消息对同一文件发多个 Edit 只有最后一个落盘——串行改，改完 grep 确认。
- 报 CS1069(Unity.Burst.Intrinsics.X86)/CS0234(Unity.VisualScripting) 时不是代码问题：ScriptAssemblies 缺这两个包的程序集，根因是无用 using 残留，删掉 NumberCardFactory 的 `using static Unity.Burst.Intrinsics.X86.Avx;` 与 SingleCardView 的 `using Unity.VisualScripting;` 即可编译。
- hc_check 里 MethodBody(code, "签名串") 完全按源码文本匹配：改方法签名（含默认参数）必须同步更新 Program.cs 里的签名串与调用断言。

## 数据体系
- 祝福资产 Assets/prefabs/Blessing/*.asset + BlessingLibrary.allBlessings 引用列表（漏引用=永不出现）；资产 ID≠代码库 ID，跨 ID 逻辑按 blessingType 匹配。
- 卡牌权威数值=实例 currentA/currentB（未序列化）；库资产 partA.value 只作初始值+商店显示，绝不写 cardData。
- 卡牌持久标识=SO.name（资产文件名，唯一）；cardName 有重复（123/124、118/120）勿当 key。
- 颜色唯一入口 NumberCardColors + NumberCardColorPalette.asset；优先级 黄金>骰子>递增>普通。SO 类必须与文件名同名才能序列化。

## 用户约定
- Unity UI 优先 Inspector 手工拖引用，避免代码生成 UI。
- 价格公式四步：带符号期望（X=|整体|，禁止提前 Abs）→ 倍率修正 → 黄金 100y(y+1) → 舍入 5 倍数+3 有效位；幂用 SignedPow；价格链 ToLongSaturated/SaturatingAdd 防溢出。

## 商店
- 刷新费 i²×2^(n-1)，n=shopRefreshCount（OpenShop 清零）；refreshCount 全局累计。
- 刷新费再乘 shopRefreshPriceDifficultyMultiplier（十分位整数运算四舍五入）；该倍率**只**作用于刷新费，商品价格不得再乘它。
- 祝福池 refreshBehavior 0=总是/1=永不/2=本回合；"出现"只认可见槽位 index<blessingCardCount；统计只在开新局重置；祸星在 OpenShop 首次生成后排除。
- 祸星（DisasterStar）：`GenerateBlessings(preserveDisasterStar)`，RefreshShop/FreeRefreshShop 传 true → FindDisplayedDisasterStar 定位可见未售出的祸星 → 少抽一个后 Insert 回原槽位；OpenShop 传 false 并在此后 MarkDisasterStarExcluded。
- 商品价格换算统一 `ShopManager.ScalePriceSaturated(long, float)`：无尽后期基础价已饱和到 long.MaxValue，直接 `(long)(long×float)` 会溢出成负价 → 存档校验判成篡改整档作废。

## 祝福
- 唯一入口 BlessingManager.AcquireBlessing（记录更新在触发效果之前）。
- "下一回合生效"：xxxPendingCharges 购买累加 → 下回合结算入口消费；移除层同步扣减。
- 纯粹容器=容器顶替付款（ResolvePurchasePayment 扣费前决定）；标价统一 GetEffectiveBlessingPrice。
- 暗箱操作：目标祝福负价在售 = `GetDarkBoxPrice` = −2×原价（标价/实扣同口径）；2 倍扣点在 GenerateBlessings 里只执行一次（darkBoxPenaltyApplied 入档），买回后 ConsumeDarkBox 清目标+标记；负价商品不校验点数门槛（`price > 0 &&`）。存档校验祝福价格用 `IsIntegerString`（允许负数）。
- 实用主义入口 PlayerCardInventory.AddFormulaCard；直接改 formulaCards 后必须 NotifyCardValueChanged()。
- 变卖（id63）：六张不含黄金数数字卡为门槛 → 失去全部含黄金数数字卡 → 永久倍率 += 黄金数总和×3，换算走纯函数 `ComputeSellOffMultiplierGain`（饱和）。
- 阴阳（id47）：StartPlayerTurn 里点数取反；商店"每回合初始"由 `GenerateBlessings(false, isShopInitial=true)` 强制插入一个翻转（槽位 0），付费/免费刷新不强制；强制项必须计入 `MaxBlessingCardCount - wishAdded - darkBoxAdded - yinYangAdded` 并从随机池去重。虚无主义分支提前 return，优先级最高。

## 无尽模式
- GetEndlessRoundCost = 24亿×10^(round-61)（<61 按 61）；EnterEndlessMode 只设标记+round=61 不做初始化，并在切回合后立刻 SaveRun（否则中途退出退回进入无尽前的存档）。
- 无尽退出丢档的真根因：ownedBlessingInstance 每买一层追加一条 → 存档出现同 id 多条 → ValidateRunSave 旧"重复 id"判定整档作废。现捕获按 id 聚合（capturedIds），校验按 id 累加层数（blessingTotals），恢复时按 blessingOrder 合并。

## 局内存档
- RunSaveData + RunSaveManager（静态类），runsave.dat 单档。清档只在普通/内卷开新游戏入口；胜负/无尽入口不清档。
- sceneState 0=未结算留手牌 1=商店留商品 2=结算动画中退出；保存时机 ReturnStartMenu/OnApplicationQuit + 每个结算完成点。
- 继续游戏 GameManager.ContinueRun()；未结算走 ResumePendingSettlement 补完（同一确定性计算，防逃避负分）；sceneState≠2 一律退回手牌（RestoreTurnUI(false)）。
- 资产解析三源合并：卡库 ∪ starterNumberCards/starterFormulaCards ∪ Resources.FindObjectsOfTypeAll，按 SO.name；按名查卡不许只扫卡库。
- **卡牌持久化 v2（结构快照，勿回退）**：卡库全是运行时 CreateInstance（SO.name 恒空），故断不能用 name 当标识。
  数字卡存 SavedNumberCard（cardName/logicalType/layoutType/hasPartB/partA/partB + valueA/B + diceSidesA/B），
  公式卡存 SavedFormulaCard（name/id/pattern/requiredCount/price）；恢复走 RunSaveManager.BuildNumberCardInstance /
  ResolveFormulaCard（name→FormulaCardId→已加载资产→按结构重建）。校验只查结构，不查资产存在。SaveVersion=2。
- 校验已修误杀点：槽位≤RequiredCount；祝福价 BigInteger 解析；ApplyRun 失败保留文件不删档；管理器缺席时 SaveRun 不覆盖旧档。

## 结算时序（务必保持）
- ComputeSettlementScore + AddSettlementPoints + FinishSettlementAfterPoints 三层，幂等保护 settlementComputed/Applied/Finished。
- 骰子定格统一入口 SettleDiceAndLastRoundMax（重复调用会二次投骰）；协程每个等待点后 if(settlementAborted) yield break。
- 退出处于 Calculation → FinishSettlementOnExit()：补完结算→进商店→SaveSettledRun(sceneState=1)；仅 currentState==Shop 时写档。

## 图鉴（获得即解锁 + cardcodex.json 永不重置）
- 唯一入口 PlayerCardInventory.AddNumberCard/AddFormulaCard 与 BlessingManager.AcquireBlessing；解锁调用放在功能性副作用之后，异常绝不中断主流程。
- 初始牌组豁免 unlockCodex:false；祝福用 blessingId；SavingData.unlocked* 仅作旧版迁移源。
- **卡牌身份统一用 CardCodexManager.GetNumberCardCodexKey / GetFormulaCardCodexKey**（列表/解锁/查询三处共用）：有 SO.name 用资产名；运行时卡数字卡用结构指纹 "#num:逻辑_组件/组件"、公式卡用 "#id"。禁止再按 SO.name 直接判断（运行时对象 name 恒空）。
- 克隆必须继承源卡 name（BlessingManager 狂赌之渊/赌具升级）；运行时卡库 CreatePreset/CreateCard 自带 name（num_{id}/formula_{id}）；存档 s.card 写 codex key。
- 面板 CardCodexPanelUI 三段独立 SectionRefs；未激活页签 LateUpdate 补建。
- 预制体根节点 0 缩放陷阱：Instantiate 后必须 SetActive(true)+localScale=Vector3.one（0 尺寸根另用挂点尺寸兜底），别当冗余删。

## 成就（2026-11-16 建，19 项 + achievements.json 永不重置）
- id =《成就.xlsx》表格行序（0 起）；解锁唯一出口 UnlockAchievement（幂等+立即落盘+级联"感谢陪伴"）。
- 普通模式通关检测（WinGame(true) 且 !isInvolution&&!isEndless，快照在切状态前采集）：0 感谢游玩/1 难度≥50/2 难度≥100/9 零祝福/10 虚无≥50/11 全填空卡各一张/14 暗箱/15 数字卡≥50/16 祝福≥100/17 全含~20~。
- 全程记录：3 普通失败≥3（无尽/内卷失败不计）/4 无尽(源自普通)≥75 回合（StartPlayerTurn 检测，续档可补判）/5 内卷开局≥5/6 连续两次纯粹容器（AcquireBlessing 6.5 步）/7 许愿币选中许愿币/8 获得 cardName '{114}*{514}'（资产 083）/12 一回合刷新商店≥50（shopRefreshCount）/13 理财大师≥50。
- 关键口径：暗箱价格用 GetEffectiveBlessingPrice（0 价纯粹容器顶替全部祝福才能凑 30 个非正价）；空想主义种类 = FormulaCardLibrary ∪ starterFormulaCards（含 InitialFormula）每种恰 1。
- InitializeGame 现已设置 currentGameMode（此前从未赋值）；InitializeGame_invol 计 RecordInvolutionPlay。
- 持久化镜像 CardCodexManager：AchievementProgressData.cs（纯 C#）+ achievements.json + ioUnavailable 兜底；hc_check TestAchievements 85 项（总 393）。
- 解锁提示（2026-11-23）：AchievementToastManager（toastPrefab+toastContainer 拖引用，队列 spawnInterval 逐条、maxVisible 背压、有 LayoutGroup 交布局组、无则 BuildStackOffsets 手工堆叠）+ AchievementToastUI（单条，仅填 nameText，弹入→停留→淡出走 unscaledTime，播完回调销毁）。

## 引擎与包（Unity 6000.6.11f1，2026-12-04 迁移完成）
- manifest 只保留真正用到的包：URP 17.6.0 / ugui 2.6.0 / TMP 5.0.0(占位，实现在 ugui) / test-framework 1.8.0 /
  timeline 6.6.0 / feature.2d 2.0.2 / 2d.sprite / 2d.tilemap / ide.rider / ide.visualstudio。
  已删除（零引用且 Unity 6.6 编译不过）：ai.navigation、xr.legacyinputhelpers、collab-proxy、
  visualscripting、ads、analytics、purchasing、ide.vscode；`com.unity.modules.vr` 已被引擎移除，勿再写回。
- 引擎把 `GetInstanceID()`/`EntityId` 转换升为 error，且有 UAC0005/UAC0006 分析器错误——凡是调用这些 API 的
  第三方包在 6.6 下必然编译失败，除非是引擎配套版本。新增包前先确认其支持 6.6。
- 代码里禁止 `using Unity.VisualScripting;`（包已移除）；`using static Unity.Burst.Intrinsics.X86.Avx;` 也是垃圾行。
- 严禁手写 `ProjectVersion.txt` 来"升级"：ProjectSettings/packages-lock 由编辑器重写，manifest 必须同步，
  否则半升级态会导致编译全红。正确做法是改 manifest + 用编辑器实跑一次全量导入。
- 资源完整性校验：`.workbuddy/check_asset_integrity.py`（扫 m_Script 与资源 GUID，输出 Missing Script/Asset）。
- Unity 6 会把 emoji 文件名规范化（`12老💰千 → 12老千`），GUID 不变，属安全重命名。
- meta 文件里绝不能留 Git 冲突标记（`<<<<<<<`），否则 GUID 解析失败 → 资产引用丢失，且日志只有一行 warning。
