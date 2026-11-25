using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public enum DerivedCardCategory
{
    CombatToken,
    Minion,
    Status
}

public sealed record ResourceDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    int ValuePerPoint,
    double ExpectedPoolAmount,
    bool IsSpendableCost = false,
    bool AllowRandomGain = true,
    bool AllowRandomThreshold = true,
    IReadOnlyList<string>? AllowedCharacters = null);

public sealed record CounterDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    double ExpectedValue,
    IReadOnlyList<string>? AllowedCharacters = null);

public sealed record TokenDescriptor(
    string Id,
    string ChineseName,
    string EnglishSingular,
    string EnglishPlural,
    int BaseValue,
    int UpgradedValue,
    bool CanBeEnchanted = true,
    bool IsAttack = false,
    bool CanTargetEnemy = false,
    bool AllowInRandomTokenSlot = true,
    DerivedCardCategory Category = DerivedCardCategory.CombatToken,
    IReadOnlyList<string>? AllowedCharacters = null);

public sealed record EnchantDescriptor(
    string Id,
    string ChinesePrefix,
    string EnglishPrefix,
    double ValueMultiplier);

public sealed record PowerDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    int ValuePerStack,
    bool IsDebuff = false,
    bool DiminishingDuration = false,
    string ChineseUnit = "层",
    IReadOnlyList<string>? AllowedCharacters = null,
    PowerAlgebraKind Algebra = PowerAlgebraKind.AdditiveGroup,
    IReadOnlyList<string>? ExtraStateKeys = null);

public sealed record OrbDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    int ChannelValue,
    IReadOnlyList<string>? AllowedCharacters = null);

public sealed record CardPredicateDescriptor(
    string Id,
    string ChineseAdjective,
    string EnglishAdjective,
    double ExpectedZoneFraction,
    IReadOnlyList<string>? AllowedCharacters = null);

public sealed record EventDescriptor(
    string Id,
    string ChineseClause,
    string EnglishClause,
    IReadOnlyList<SsaValue> PayloadParameters,
    double ExpectedTriggersPerCombat,
    double ExpectedTriggersThisTurn,
    bool SupportsPlayerChoice = true,
    bool ImplicitTargetIsEventActor = false,
    bool AllowInRandomEventSlot = true,
    IReadOnlyList<string>? AllowedCharacters = null);

public sealed record RuleDescriptor(
    string Id,
    string ChineseTemplate,
    string EnglishTemplate,
    int BaseValue,
    int ValuePerStack = 0,
    IReadOnlyList<string>? AllowedCharacters = null);

public sealed record CustomKeywordDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    int MinEnergyCost = 0,
    double EfficiencyAdjustment = 0,
    IReadOnlyList<string>? AllowedCharacters = null);

public enum SnippetRole
{
    Statement,
    GuardWrapper,
    PreludeGate
}

public sealed record SnippetUpgrade(
    string RewriteKind,
    string Description,
    CallSnippetOp Rewritten);

public interface ISnippetHandler
{
    string Namespace { get; }
    string Opcode { get; }
    SnippetRole Role { get; }
    bool CanLower { get; }
    IReadOnlyList<string>? AllowedCharacters => null;
    IReadOnlyList<SsaOp> LowerToSsa(CallSnippetOp op, Func<string, SsaType, SsaValue> freshVar, SsaExtensionRegistry registry);
    double EvaluateCost(CallSnippetOp op, SsaExtensionRegistry registry, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt);
    IEnumerable<SnippetUpgrade> GenerateUpgrades(CallSnippetOp op);
    CallSnippetOp? TryScaleForBudget(CallSnippetOp op, double factor);
    CallSnippetOp CreateSynthesized(Random rng, SsaRegion? wrappedRegion);
    string RenderChinese(CallSnippetOp op, SsaExtensionRegistry registry, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion);
    string RenderEnglish(CallSnippetOp op, SsaExtensionRegistry registry, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion);
}

public interface ICustomOpHandler
{
    double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt);
    string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion);
    string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion);
}

/// <summary>
/// Unified, open registry shared by built-in STS2 primitives and third-party Mod extensions (e.g. LexNinja).
/// No closed internal switches: adding a Token, Resource, Event, Predicate or CustomOp works identically for all consumers.
/// </summary>
public sealed class SsaExtensionRegistry
{
    public Dictionary<string, ResourceDescriptor> Resources { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, TokenDescriptor> Tokens { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, EnchantDescriptor> Enchants { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, PowerDescriptor> Powers { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, OrbDescriptor> Orbs { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, CardPredicateDescriptor> Predicates { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, EventDescriptor> Events { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, RuleDescriptor> Rules { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, CustomKeywordDescriptor> CustomKeywords { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, CounterDescriptor> Counters { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, ISnippetHandler> Snippets { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, ICustomOpHandler> CustomOps { get; } = new(StringComparer.Ordinal);

    public static SsaExtensionRegistry CreateWithBuiltIns()
    {
        var reg = new SsaExtensionRegistry();

        // Resources
        reg.RegisterResource(new("energy", "能量", "Energy", ValuePerPoint: 650, ExpectedPoolAmount: 3.0, IsSpendableCost: true));
        reg.RegisterResource(new("star", "蓝星", "Star", ValuePerPoint: 240, ExpectedPoolAmount: 3.0, IsSpendableCost: true, AllowedCharacters: ["regent"]));
        reg.RegisterResource(new("forge", "锻造", "Forge", ValuePerPoint: 165, ExpectedPoolAmount: 10.0, AllowRandomGain: true, AllowRandomThreshold: false, AllowedCharacters: ["regent"]));
        reg.RegisterResource(new("arrow_slot", "箭矢槽位", "Arrow Slot", ValuePerPoint: 650, ExpectedPoolAmount: 1.0, AllowRandomGain: true, AllowRandomThreshold: false, AllowedCharacters: ["fool"]));
        reg.RegisterResource(new("orb_slot", "充能球栏位", "Orb Slot", ValuePerPoint: 580, ExpectedPoolAmount: 3.0, AllowRandomGain: true, AllowRandomThreshold: false, AllowedCharacters: ["defect"]));
        reg.RegisterResource(new("osty_summon", "奥斯提", "Osty", ValuePerPoint: 230, ExpectedPoolAmount: 5.0, AllowRandomGain: true, AllowRandomThreshold: false, AllowedCharacters: ["necrobinder"]));
        reg.RegisterResource(new("gold", "金币", "Gold", ValuePerPoint: 50, ExpectedPoolAmount: 150.0, AllowRandomGain: false));
        reg.RegisterResource(new("hp", "生命", "HP", ValuePerPoint: 220, ExpectedPoolAmount: 65.0, AllowRandomGain: false, AllowRandomThreshold: false));
        reg.RegisterResource(new("max_hp", "最大生命", "Max HP", ValuePerPoint: 450, ExpectedPoolAmount: 80.0, AllowRandomGain: false, AllowRandomThreshold: false));

        // Counters (unified combat/turn counters for QueryCounterOp)
        reg.RegisterCounter(new("cards_exhausted_this_turn", "本回合消耗牌数", "cards Exhausted this turn", ExpectedValue: 0.7, AllowedCharacters: ["ironclad", "silent", "necrobinder"]));
        reg.RegisterCounter(new("hp_loss_events_this_turn", "本回合失去生命次数", "times you lost HP this turn", ExpectedValue: 0.45, AllowedCharacters: ["ironclad"]));
        reg.RegisterCounter(new("hp_loss_events_combat", "本场战斗失去生命次数", "times you lost HP this combat", ExpectedValue: 2.2, AllowedCharacters: ["ironclad"]));
        reg.RegisterCounter(new("cards_with_strike_tag_or_name", "牌组中“打击”牌数量", "cards containing Strike", ExpectedValue: 4.5, AllowedCharacters: ["ironclad"]));
        reg.RegisterCounter(new("cards_played_this_turn", "本回合已打出牌数", "cards played this turn", ExpectedValue: 2.5));
        reg.RegisterCounter(new("attacks_played_this_turn", "本回合已打出攻击牌数", "Attacks played this turn", ExpectedValue: 1.55));
        reg.RegisterCounter(new("melody_wah_played_this_turn", "本回合已打出“哇”牌数", "Wah cards played this turn", ExpectedValue: 0.6, AllowedCharacters: ["fool"]));
        reg.RegisterCounter(new("melody_cho_played_this_turn", "本回合已打出“乔”牌数", "Cho cards played this turn", ExpectedValue: 0.6, AllowedCharacters: ["fool"]));
        reg.RegisterCounter(new("melody_ki_played_this_turn", "本回合已打出“奇”牌数", "Ki cards played this turn", ExpectedValue: 0.6, AllowedCharacters: ["fool"]));

        // Built-in Derived Cards: CombatTokens, Minions, and Statuses (uniformly open to third-party mods via TokenDescriptor)
        reg.RegisterToken(new("giant_rock", "巨石", "Giant Rock", "Giant Rocks", BaseValue: 700, UpgradedValue: 950,
            IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["ironclad"]));
        reg.RegisterToken(new("shiv", "小刀", "Shiv", "Shivs", BaseValue: 540, UpgradedValue: 740,
            IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["silent"]));
        reg.RegisterToken(new("soul", "灵魂", "Soul", "Souls", BaseValue: 810, UpgradedValue: 1050,
            AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["necrobinder"]));
        reg.RegisterToken(new("sweeping_gaze", "扫荡凝视", "Sweeping Gaze", "Sweeping Gazes", BaseValue: 760, UpgradedValue: 1010,
            IsAttack: true, CanTargetEnemy: false, AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["necrobinder"]));
        reg.RegisterToken(new("fuel", "燃料", "Fuel", "Fuels", BaseValue: 650, UpgradedValue: 900,
            AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["defect"]));
        reg.RegisterToken(new("luminesce", "流明", "Luminesce", "Luminesces", BaseValue: 920, UpgradedValue: 1180,
            AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["regent"]));
        reg.RegisterToken(new("sovereign_blade", "君王之剑", "Sovereign Blade", "Sovereign Blades", BaseValue: 900, UpgradedValue: 1150,
            IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["regent"]));
        reg.RegisterToken(new("joy", "愉悦", "Joy", "Joys", BaseValue: 820, UpgradedValue: 1050,
            AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["fool"]));
        reg.RegisterToken(new("the_shot", "那一箭", "The Shot", "The Shots", BaseValue: 860, UpgradedValue: 1100,
            IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["fool"]));

        // Regent Minion cards (CardTag.Minion)
        reg.RegisterToken(new("minion_strike", "仆从打击", "Minion Strike", "Minion Strikes", BaseValue: 750, UpgradedValue: 900,
            IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: true, Category: DerivedCardCategory.Minion, AllowedCharacters: ["regent"]));
        reg.RegisterToken(new("minion_dive_bomb", "仆从俯冲轰炸", "Minion Dive Bomb", "Minion Dive Bombs", BaseValue: 760, UpgradedValue: 880,
            IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: true, Category: DerivedCardCategory.Minion, AllowedCharacters: ["regent"]));
        reg.RegisterToken(new("minion_sacrifice", "仆从献祭", "Minion Sacrifice", "Minion Sacrifices", BaseValue: 550, UpgradedValue: 720,
            AllowInRandomTokenSlot: true, Category: DerivedCardCategory.Minion, AllowedCharacters: ["regent"]));

        // Status cards (StatusCardPool, Defect Status archetype, Regent Debris, Fool Sadness)
        reg.RegisterToken(new("wound", "伤口", "Wound", "Wounds", BaseValue: -350, UpgradedValue: -350,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["ironclad"]));
        reg.RegisterToken(new("burn", "灼伤", "Burn", "Burns", BaseValue: -360, UpgradedValue: -360,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["defect", "ironclad"]));
        reg.RegisterToken(new("dazed", "晕眩", "Dazed", "Dazeds", BaseValue: -280, UpgradedValue: -280,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["defect"]));
        reg.RegisterToken(new("void", "虚空", "Void", "Voids", BaseValue: -420, UpgradedValue: -420,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["defect"]));
        reg.RegisterToken(new("slimed", "黏液", "Slimed", "Slimeds", BaseValue: -380, UpgradedValue: -380,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["defect"]));
        reg.RegisterToken(new("debris", "碎片", "Debris", "Debris", BaseValue: -350, UpgradedValue: -350,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["regent"]));
        reg.RegisterToken(new("sadness", "悲伤", "Sadness", "Sadnesses", BaseValue: -300, UpgradedValue: -300,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["fool"]));

        // Watcher (deferred character token)
        reg.RegisterToken(new("miracle", "奇迹", "Miracle", "Miracles", BaseValue: 680, UpgradedValue: 680,
            AllowInRandomTokenSlot: false, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["watcher"]));

        reg.RegisterEnchant(new("sharp", "锋利", "Sharp", 1.35));
        reg.RegisterEnchant(new("glam", "华丽", "Glam", 2.50));
        reg.RegisterEnchant(new("sown", "播撒", "Sown", 2.20));

        // Built-in Powers (explicitly distinguishing AdditiveGroup vs InstancedStateful)
        reg.RegisterPower(new("strength", "力量", "Strength", ValuePerStack: 525, ChineseUnit: "点", Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("strength_this_turn", "本回合力量", "Strength this turn", ValuePerStack: 210, ChineseUnit: "点", Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("strength_gain", "获得力量", "Strength Gain", ValuePerStack: 525, ChineseUnit: "点", Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("strength_loss_this_turn", "失去力量", "Strength loss this turn", ValuePerStack: 180, IsDebuff: true, ChineseUnit: "点", Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("vigor", "活力", "Vigor", ValuePerStack: 185, ChineseUnit: "点", Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("dexterity", "敏捷", "Dexterity", ValuePerStack: 525, ChineseUnit: "点", Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("thorns", "荆棘", "Thorns", ValuePerStack: 420, ChineseUnit: "点", AllowedCharacters: ["silent", "fool", "ironclad"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("artifact", "人工制品", "Artifact", ValuePerStack: 520, ChineseUnit: "层", Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("focus", "集中", "Focus", ValuePerStack: 620, ChineseUnit: "点", AllowedCharacters: ["defect"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("plating", "覆甲", "Plating", ValuePerStack: 320, ChineseUnit: "层", Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("intangible", "无实体", "Intangible", ValuePerStack: 1050, ChineseUnit: "层", Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("energy_next_turn", "下回合能量", "Energy next turn", ValuePerStack: 480, ChineseUnit: "点", AllowedCharacters: ["defect", "necrobinder", "regent", "fool"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("draw_next_turn", "下回合抽牌", "Draw Next Turn", ValuePerStack: 380, ChineseUnit: "张", AllowedCharacters: ["silent", "regent", "colorless"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("block_next_turn", "下回合格挡", "Block Next Turn", ValuePerStack: 170, ChineseUnit: "点", AllowedCharacters: ["silent", "colorless"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("stretch", "伸展", "Stretch", ValuePerStack: 190, ChineseUnit: "点", AllowedCharacters: ["fool"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("aim", "瞄准", "Aim", ValuePerStack: 210, ChineseUnit: "点", AllowedCharacters: ["fool"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("poison", "中毒", "Poison", ValuePerStack: 200, IsDebuff: true, AllowedCharacters: ["silent"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("doom", "末日", "Doom", ValuePerStack: 145, IsDebuff: true, ChineseUnit: "层", AllowedCharacters: ["necrobinder"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("impaled", "穿刺", "Impaled", ValuePerStack: 180, IsDebuff: true, ChineseUnit: "层", AllowedCharacters: ["fool"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("vulnerable", "易伤", "Vulnerable", ValuePerStack: 550, IsDebuff: true, DiminishingDuration: true, Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("weak", "虚弱", "Weak", ValuePerStack: 470, IsDebuff: true, DiminishingDuration: true, Algebra: PowerAlgebraKind.AdditiveGroup));

        // Built-in Orbs (Defect)
        reg.RegisterOrb(new("lightning", "闪电", "Lightning", ChannelValue: 500, AllowedCharacters: ["defect"]));
        reg.RegisterOrb(new("frost", "冰霜", "Frost", ChannelValue: 520, AllowedCharacters: ["defect"]));
        reg.RegisterOrb(new("dark", "黑暗", "Dark", ChannelValue: 600, AllowedCharacters: ["defect"]));
        reg.RegisterOrb(new("plasma", "等离子", "Plasma", ChannelValue: 900, AllowedCharacters: ["defect"]));
        reg.RegisterOrb(new("glass", "玻璃", "Glass", ChannelValue: 540, AllowedCharacters: ["defect"]));

        // Built-in Predicates
        reg.RegisterPredicate(new("any", "", "", 1.0));
        reg.RegisterPredicate(new("attack", "攻击", "Attack", 0.45));
        reg.RegisterPredicate(new("skill", "技能", "Skill", 0.40));
        reg.RegisterPredicate(new("power", "能力", "Power", 0.15));
        reg.RegisterPredicate(new("non_attack", "非攻击", "non-Attack", 0.55));
        reg.RegisterPredicate(new("gains_block", "提供格挡的", "Block", 0.40));
        reg.RegisterPredicate(new("strike", "名称含“打击”的", "containing \"Strike\"", 0.25, AllowedCharacters: ["ironclad"]));
        reg.RegisterPredicate(new("shiv", "小刀", "Shiv", 0.25, AllowedCharacters: ["silent"]));
        reg.RegisterPredicate(new("status", "状态", "Status", 0.20, AllowedCharacters: ["defect", "ironclad", "regent", "fool"]));
        reg.RegisterPredicate(new("minion", "仆从", "Minion", 0.25, AllowedCharacters: ["regent"]));
        reg.RegisterPredicate(new("wah", "“哇”", "Wah", 0.22, AllowedCharacters: ["fool"]));
        reg.RegisterPredicate(new("cho", "“乔”", "Cho", 0.22, AllowedCharacters: ["fool"]));
        reg.RegisterPredicate(new("ki", "“奇”", "Ki", 0.22, AllowedCharacters: ["fool"]));
        reg.RegisterPredicate(new("shoot", "射击", "Shoot", 0.25, AllowedCharacters: ["fool"]));

        // Built-in Events (explicitly declaring payload SSA variables and cadence)
        reg.RegisterEvent(new("turn_start", "在你的回合开始时", "At the start of your turn",
            [], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 0.0));
        reg.RegisterEvent(new("turn_end", "在你的回合结束时", "At the end of your turn",
            [], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0));
        reg.RegisterEvent(new("card_drawn", "每当你抽到一张牌时", "Whenever you draw a card",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 14.4, ExpectedTriggersThisTurn: 4.8));
        reg.RegisterEvent(new("card_played", "每当你打出一张牌时", "Whenever you play a card",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 9.6, ExpectedTriggersThisTurn: 3.2));
        reg.RegisterEvent(new("card_generated", "每当你生成一张牌时", "Whenever you create a card",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0, SupportsPlayerChoice: false));
        reg.RegisterEvent(new("attack_received", "每当你受到一次攻击时", "Whenever you are attacked",
            [new("%ev_actor", SsaType.Actor)], ExpectedTriggersPerCombat: 3.5, ExpectedTriggersThisTurn: 1.2, ImplicitTargetIsEventActor: true));
        reg.RegisterEvent(new("card_exhausted", "每当有一张牌被消耗时", "Whenever a card is Exhausted",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0, AllowedCharacters: ["ironclad", "silent", "necrobinder"]));
        reg.RegisterEvent(new("owner_hp_lost_during_turn", "每当你在回合内失去生命时", "Whenever you lose HP during your turn",
            [], ExpectedTriggersPerCombat: 2.2, ExpectedTriggersThisTurn: 0.7, AllowedCharacters: ["ironclad"]));
        reg.RegisterEvent(new("block_gained", "每当你获得格挡时", "Whenever you gain Block",
            [], ExpectedTriggersPerCombat: 4.5, ExpectedTriggersThisTurn: 1.5));
        reg.RegisterEvent(new("vulnerable_applied", "每当你施加易伤时", "Whenever you apply Vulnerable",
            [], ExpectedTriggersPerCombat: 2.0, ExpectedTriggersThisTurn: 0.6, AllowedCharacters: ["ironclad"]));
        reg.RegisterEvent(new("self_drawn", "抽到这张牌时", "When you draw this card",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 1.35, ExpectedTriggersThisTurn: 0.0, AllowInRandomEventSlot: false));
        reg.RegisterEvent(new("self_exhausted", "这张牌被消耗时", "When this card is Exhausted",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 0.9, ExpectedTriggersThisTurn: 0.3, AllowInRandomEventSlot: false));
        reg.RegisterEvent(new("fatal", "斩杀时", "If Fatal",
            [], ExpectedTriggersPerCombat: 0.55, ExpectedTriggersThisTurn: 0.55, AllowInRandomEventSlot: false));

        // Built-in Rules (only truly special-case global flags that cannot be decomposed further)
        reg.RegisterRule(new("keep_block_next_turn",
            "你的下一回合开始时格挡不会消失。",
            "Block is not removed at the start of your next turn.",
            BaseValue: 450));
        reg.RegisterRule(new("retain_block_between_turns",
            "格挡不再在你的回合开始时消失。",
            "Block is no longer removed at the start of your turn.",
            BaseValue: 1850));

        return reg;
    }

    public void RegisterResource(ResourceDescriptor d) => Resources[d.Id] = d;
    public void RegisterToken(TokenDescriptor d) => Tokens[d.Id] = d;
    public void RegisterEnchant(EnchantDescriptor d) => Enchants[d.Id] = d;
    public void RegisterPower(PowerDescriptor d) => Powers[d.Id] = d;
    public void RegisterOrb(OrbDescriptor d) => Orbs[d.Id] = d;
    public void RegisterPredicate(CardPredicateDescriptor d) => Predicates[d.Id] = d;
    public void RegisterEvent(EventDescriptor d) => Events[d.Id] = d;
    public void RegisterRule(RuleDescriptor d) => Rules[d.Id] = d;
    public void RegisterCustomKeyword(CustomKeywordDescriptor d) => CustomKeywords[d.Id] = d;
    public void RegisterCounter(CounterDescriptor d) => Counters[d.Id] = d;
    public void RegisterSnippet(ISnippetHandler handler) =>
        Snippets[$"{handler.Namespace}:{handler.Opcode}"] = handler;
    public void RegisterCustomOp(string ns, string opcode, ICustomOpHandler handler) =>
        CustomOps[$"{ns}:{opcode}"] = handler;

    public static bool IsAllowedForCharacter(IReadOnlyList<string>? allowedCharacters, string? characterId) =>
        string.IsNullOrEmpty(characterId)
        || allowedCharacters is null
        || allowedCharacters.Count == 0
        || allowedCharacters.Contains(characterId, StringComparer.OrdinalIgnoreCase);

    public IEnumerable<TokenDescriptor> GetAllowedTokens(string? characterId, DerivedCardCategory? category = null, bool randomSlotOnly = false) =>
        Tokens.Values.Where(t => IsAllowedForCharacter(t.AllowedCharacters, characterId)
            && (category is null || t.Category == category)
            && (!randomSlotOnly || t.AllowInRandomTokenSlot));

    public IEnumerable<ResourceDescriptor> GetAllowedResources(string? characterId) =>
        Resources.Values.Where(r => IsAllowedForCharacter(r.AllowedCharacters, characterId));

    public IEnumerable<PowerDescriptor> GetAllowedPowers(string? characterId) =>
        Powers.Values.Where(p => IsAllowedForCharacter(p.AllowedCharacters, characterId));

    public IEnumerable<OrbDescriptor> GetAllowedOrbs(string? characterId) =>
        Orbs.Values.Where(o => IsAllowedForCharacter(o.AllowedCharacters, characterId));

    public IEnumerable<CardPredicateDescriptor> GetAllowedPredicates(string? characterId) =>
        Predicates.Values.Where(p => IsAllowedForCharacter(p.AllowedCharacters, characterId));

    public IEnumerable<EventDescriptor> GetAllowedEvents(string? characterId) =>
        Events.Values.Where(e => IsAllowedForCharacter(e.AllowedCharacters, characterId));

    public IEnumerable<RuleDescriptor> GetAllowedRules(string? characterId) =>
        Rules.Values.Where(r => IsAllowedForCharacter(r.AllowedCharacters, characterId));

    public IEnumerable<CounterDescriptor> GetAllowedCounters(string? characterId) =>
        Counters.Values.Where(c => IsAllowedForCharacter(c.AllowedCharacters, characterId));

    public IEnumerable<CustomKeywordDescriptor> GetAllowedCustomKeywords(string? characterId) =>
        CustomKeywords.Values.Where(k => IsAllowedForCharacter(k.AllowedCharacters, characterId));

    public IEnumerable<ISnippetHandler> GetAllowedSnippets(string? characterId) =>
        Snippets.Values.Where(s => IsAllowedForCharacter(s.AllowedCharacters, characterId));
}
