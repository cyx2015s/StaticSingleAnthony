# StaticSingleAnthony SSA IR 与语句规范（Public Reference）

本文档说明 `StaticSingleAnthony.IR` 对外提供的 Typed Region-SSA 指令集、结构化生成句式（含条件分支 `if / else`）、角色频率配置与 Mod 接管 API。

---

## 1. 控制流与区域结构（包含 `if / else` 条件分支）

`StaticSingleAnthony.IR` 基于词法作用域 `SsaRegion` 与显式 SSA Def-Use 值流构建，对外提供以下完整控制流与事件原语（详见 [SsaNodes.cs](file:///F:/AnthonyLexNinja/StaticSingleAnthony/src/StaticSingleAnthony.IR/SsaNodes.cs)）：

| 控制流语句 | 类型定义 | 语义说明 |
| :--- | :--- | :--- |
| **`if / else` 条件分支** | `IfOp(Condition, Then, Else?, Result?)` | 根据 `Bool` 类型 SSA 寄存器执行 `Then`（成立）与可选 `Else`（反之）子区域；可选通过 `YieldOp` 返回条件结果值，并由抽象解释估价器按分支概率加权定价。 |
| 固定/表达式次数循环 | `RepeatOp(Times, Body)` | 重复执行 `Body` 子区域指定次数（常量或运行时 SSA `IntExpr`）。 |
| 集合遍历 | `ForEachOp(Items, Body)` | 遍历 `CardBag` 中的每张牌（如消耗牌堆/手牌集合），对绑定的 `CardRef` 执行 `Body`。 |
| 延迟事件监听 / 能力状态机 | `OnEventOp(EventId, Lifetime, Body, ...)` | 在回合/战斗周期监听事件，支持 `Algebra`（可加群能力 `AdditiveGroup` vs 独立实例化 `InstancedStateful`）及每实例持久化状态槽 `StateSlots`（配合 `ReadStateOp` / `WriteStateOp` / `RemoveSelfPowerOp`）。 |
| 出牌前置条件与开销 | `RequireGateOp` / `SpendAllResourceOp` / `TrySpendResourceOp` | 在 `Prelude` 区域声明打出条件（例如空抽牌堆限制、X 费/可选资源门控、自动打出旁路判定）。 |
| 可复用代码片段与自定义指令 | `CallSnippetOp` / `CustomOp` | 第三方 Mod 声明式宏指令与非降级原语扩展点。 |

### 关于生成句式中的 `ResourceIfElse`（假想 `if / else`）

- **`ResourceIfElse` 与 `IfOp` 始终作为一等能力保留在 IR、校验器、估价器、双语渲染器与游戏内执行器中**：任何第三方 Mod 卡牌、手动构建的原生还原卡或显式调高权重的 `CharacterFrequencyConfig`（如未来高随机混沌模式、Mod 自定义机械资源阈值判断）均可直接使用 `IfOp` 与 `SsaPatternKind.ResourceIfElse`。
- **原版默认部署行为**：由于《杀戮尖塔 2》原版基础卡池并不以“若某资源大于阈值则 A，否则 B”的通用假想 `if / else` 句式作为常规卡池主体，所有 7 个内置原版预设池（`Ironclad`、`Silent`、`Defect`、`Necrobinder`、`Regent`、`Fool`、`Colorless`）及 `CharacterFrequencyConfig.Default` 默认将 `ResourceIfElse` 权重设为 `0.0`，常规原版卡池生成不会主动产出该句式；需要开启时只需在传入的 `CharacterFrequencyConfig` 中提高 `AttackPatternWeights[SsaPatternKind.ResourceIfElse]` / `SkillPatternWeights[SsaPatternKind.ResourceIfElse]` 即可。

---

## 2. 内置 SSA 原语分类总览

### 纯值查询与计算（`IsPure == true`，支持文本内联）
- **数值与状态查询**：`QueryStatOp`、`QueryResourceOp`、`QueryPowerOp`、`QueryCounterOp`、`QueryPlayFlagOp`、`HasOrbOp`、`RatioScaleOp`、`AddIntOp`、`CompareIntOp`、`RequireResourceOp`、`BoolConstOp`、`BoolCombineOp`
- **区域与卡牌操作数生成**：`FilterZoneOp`、`SelectCardsOp`、`SampleZoneOp`、`PeekZoneOp`、`SamplePoolOp`、`InstantiateTokenOp`、`CloneCardOp`、`CheckCardOp`、`CountBagOp`

### 副作用执行语句（`Effect Ops`）
- **战斗结算**：`DealDamageOp`（含 `FatalCountResult`）、`GainBlockOp`、`ModifyPowerOp`、`ChannelOrbOp`
- **牌堆与卡牌修改**：`DrawCardsOp`、`DrawUntilOp`、`DiscardCardsOp`、`ExhaustCardsOp`、`MoveCardsOp`、`UpgradeCardsOp`、`TransformCardsOp`、`ModifyCardOp`、`AutoPlayOp`、`ReplayCardOp`
- **资源与规则**：`GainResourceOp`、`SpendResourceOp`、`ApplyRuleOp`（保留用于 `keep_block_next_turn`、`retain_block_between_turns` 等全局特例规则）、`ModifyCardCostRuleOp`（按卡牌谓词/次数/生命周期改写耗能）、`DamageMultiplierRuleOp`（按受击/施伤双方、目标/攻击者谓词及生命周期修正伤害倍率）、`TurnActionLimitOp`（限制本回合/每回合可继续抽牌或打出的张数）、`TurnCardMultiplierOp`（每回合前 N 张匹配牌的伤害或格挡倍率加成）

---

## 3. 角色频率配置（`CharacterFrequencyConfig`）与第三方 Mod 接管 API（`SsaCharacterModApi`）

- **频率配置**（[CharacterFrequencyConfig.cs](file:///F:/AnthonyLexNinja/StaticSingleAnthony/src/StaticSingleAnthony.Core/CharacterFrequencyConfig.cs) / [CharacterPoolProfile.cs](file:///F:/AnthonyLexNinja/StaticSingleAnthony/src/StaticSingleAnthony.Core/CharacterPoolProfile.cs)）：
  - `AttackPatternWeights` / `SkillPatternWeights` / `PowerPatternWeights`：按卡牌类型分别控制 `Direct`、`RepeatOrRatio`、`ResourceIfElse`、`EventTrigger`、`ExhaustForEach` 出现比例（未来混沌模式本质即替换此权重配置）。
  - `ActionFamilyWeights`：`damage`、`block`、`token`、`power_buff`、`power_debuff`、`resource`、`orb`、`status_draw`、`draw`、`discard`、`sample_pool`、`clone`。
  - 按 ID 细粒度倍率/禁用表：`TokenWeights`、`PowerWeights`、`ResourceWeights`、`OrbWeights`、`EventWeights`、`PredicateWeights`、`KeywordWeights`（任一项设为 `0.0` 即从随机候选中彻底抑制）。
### Mod Integration API

`VanillaCatalogRegistry.AllEntries` 与 v0.115.0 原版百科中的角色牌和无色牌对应，共 611 张。六名角色共有 22 张初始牌、511 张奖励牌和 12 张先古牌，商店无色池有 66 张。`TryGetByModelEntry` 接受原版模型 ID，`TryGetAtUpgradeLevel(entry.Card, level, out card)` 可以取出每张牌的基础定义（0）或升级定义（1）。

`SynthesisEntries` 提供单人可用的 568 张参考牌，包含每个角色的两张先古牌。其余 43 张多人专属牌也有 SSA 定义，多人效果的 `native_reference` 操作可以表达队友作用域与共享计数，实战由原版卡牌执行。

在 Core 中可用 `registry.RegisterReferenceCatalog(characterId, cards)` 注册或替换某个角色的合成参考库。宿主接入会从 `SsaCharacterRegistration.ReferenceCards` 完成注册。`CharacterPoolProfile.UsesStarCosts` 控制常规合成时的蓝星费用。`StatDescriptor` 和 `CounterDescriptor` 的 `Scaling` 可提供按数量或分组递增的双语措辞，`PowerDescriptor.IsPersistent` 和 `RuleDescriptor.IsPersistent` 则供估价和分句识别持续效果。

游戏宿主通过 `SsaCharacterModApi.RegisterPower<TPower>(id)` 绑定原生能力。无头模拟器可从同一 ID 的 `PowerDescriptor` 读取触发效果。`OwnerTurnStartPowerLoss` 指定角色回合开始时按层数扣减的能力，`BeforeCardPlayResourceGain` 指定出牌前按层数获得的资源。例如「偏差认知」扣减集中，「封印王座」在牌的效果开始前给予蓝星。

仅用于图鉴或原生流程的卡可以设置 `CardShell.ExcludeFromSynthesis`。即使调用方传入整个图鉴，生成器也会跳过这些牌。对可参与合成的能力，`PowerDescriptor.AllowAsSlotMutationSource` 与 `AllowAsSlotMutationTarget` 分别控制它能否被替换、能否作为替换目标。

第三方角色 Mod 在初始化阶段向 `SsaCharacterModApi.ExtensionRegistry` 注册专属词条和运行时绑定，再调用 `SsaCharacterModApi.RegisterCharacter(...)` 提交角色及参考卡。宿主负责生成和接管卡池，并提供选牌池、图鉴和初始卡组的接入点。 [查看 SsaCharacterModApi 接口](../src/StaticSingleAnthony.Mod/SsaCharacterModApi.cs)

### 扩展组卡准入与数值搜索

适配器可在初始化阶段通过 `SsaCharacterModApi.RegisterSynthesisCandidateFilter(id, filter)` 注册准入条件。建议使用带 Mod 命名空间的 ID。回调会收到目标角色、生成模式、候选牌和可选的升级前卡牌。返回 `false` 会跳过候选，生成器会继续尝试其他升级或重新组卡。回调应保持只读且确定，对作用域以外的卡牌返回 `true`。

```csharp
SsaCharacterModApi.RegisterSynthesisCandidateFilter("my_mod:no_ancient_power",
    candidate => candidate.CharacterId != "my_character"
        || candidate.Candidate.Shell.Rarity != CardRarity.Ancient
        || candidate.Candidate.Shell.Type != CardType.Power);
```

准入条件在宿主完成候选检查后执行，协同补位卡牌也会经过同一条件。它只作用于生成流程，参考卡和已保存的卡牌仍由各自流程处理。请确保规则给每种卡位和对应升级留下可用候选。

`CustomIntArgSpec` 可通过初始化属性单独关闭宿主自动预算缩放（`AllowBudgetScaling`）或自动数值升级（`AllowAutomaticUpgrade`）。`AllowMultiStepUpgrade` 控制估价图是否沿同一参数重复前进，单步与组合升级仍可参与筛选。显式实现的 `TryScaleForBudget` 和 `GenerateUpgrades` 仍由操作处理器管理。
