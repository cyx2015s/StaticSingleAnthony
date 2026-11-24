using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record ResourceDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    int ValuePerPoint,
    double ExpectedPoolAmount,
    bool IsSpendableCost = false,
    bool AllowRandomGain = true,
    bool AllowRandomThreshold = true);

public sealed record CounterDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    double ExpectedValue);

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
    bool AllowInRandomTokenSlot = true);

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
    string ChineseUnit = "层");

public sealed record OrbDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    int ChannelValue);

public sealed record CardPredicateDescriptor(
    string Id,
    string ChineseAdjective,
    string EnglishAdjective,
    double ExpectedZoneFraction);

public sealed record EventDescriptor(
    string Id,
    string ChineseClause,
    string EnglishClause,
    IReadOnlyList<SsaValue> PayloadParameters,
    double ExpectedTriggersPerCombat,
    double ExpectedTriggersThisTurn,
    bool SupportsPlayerChoice = true,
    bool ImplicitTargetIsEventActor = false,
    bool AllowInRandomEventSlot = true);

public sealed record RuleDescriptor(
    string Id,
    string ChineseTemplate,
    string EnglishTemplate,
    int BaseValue,
    int ValuePerStack = 0);

public sealed record CustomKeywordDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    int MinEnergyCost = 0,
    double EfficiencyAdjustment = 0);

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
        reg.RegisterResource(new("star", "蓝星", "Star", ValuePerPoint: 240, ExpectedPoolAmount: 3.0, IsSpendableCost: true));
        reg.RegisterResource(new("gold", "金币", "Gold", ValuePerPoint: 50, ExpectedPoolAmount: 150.0, AllowRandomGain: false));
        reg.RegisterResource(new("hp", "生命", "HP", ValuePerPoint: 220, ExpectedPoolAmount: 65.0, AllowRandomGain: false, AllowRandomThreshold: false));
        reg.RegisterResource(new("max_hp", "最大生命", "Max HP", ValuePerPoint: 450, ExpectedPoolAmount: 80.0, AllowRandomGain: false, AllowRandomThreshold: false));

        // Counters (unified combat/turn counters for QueryCounterOp)
        reg.RegisterCounter(new("cards_exhausted_this_turn", "本回合消耗牌数", "cards Exhausted this turn", ExpectedValue: 0.7));
        reg.RegisterCounter(new("hp_loss_events_this_turn", "本回合失去生命次数", "times you lost HP this turn", ExpectedValue: 0.45));
        reg.RegisterCounter(new("hp_loss_events_combat", "本场战斗失去生命次数", "times you lost HP this combat", ExpectedValue: 2.2));
        reg.RegisterCounter(new("cards_with_strike_tag_or_name", "牌组中“打击”牌数量", "cards containing Strike", ExpectedValue: 4.5));

        // Built-in Tokens & Enchants
        reg.RegisterToken(new("shiv", "小刀", "Shiv", "Shivs", BaseValue: 540, UpgradedValue: 740, IsAttack: true, CanTargetEnemy: true));
        reg.RegisterToken(new("soul", "灵魂", "Soul", "Souls", BaseValue: 810, UpgradedValue: 1050));
        reg.RegisterToken(new("wound", "伤口", "Wound", "Wounds", BaseValue: -350, UpgradedValue: -350, CanBeEnchanted: false));
        reg.RegisterToken(new("giant_rock", "巨石", "Giant Rock", "Giant Rocks", BaseValue: 700, UpgradedValue: 950, IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: false));
        reg.RegisterToken(new("miracle", "奇迹", "Miracle", "Miracles", BaseValue: 680, UpgradedValue: 680, AllowInRandomTokenSlot: false));

        reg.RegisterEnchant(new("sharp", "锋利", "Sharp", 1.35));
        reg.RegisterEnchant(new("glam", "华丽", "Glam", 2.50));
        reg.RegisterEnchant(new("sown", "播撒", "Sown", 2.20));

        // Built-in Powers
        reg.RegisterPower(new("strength", "力量", "Strength", ValuePerStack: 525, ChineseUnit: "点"));
        reg.RegisterPower(new("strength_this_turn", "本回合力量", "Strength this turn", ValuePerStack: 210, ChineseUnit: "点"));
        reg.RegisterPower(new("strength_gain", "获得力量", "Strength Gain", ValuePerStack: 525, ChineseUnit: "点"));
        reg.RegisterPower(new("strength_loss_this_turn", "失去力量", "Strength loss this turn", ValuePerStack: 180, IsDebuff: true, ChineseUnit: "点"));
        reg.RegisterPower(new("dexterity", "敏捷", "Dexterity", ValuePerStack: 525, ChineseUnit: "点"));
        reg.RegisterPower(new("plating", "覆甲", "Plating", ValuePerStack: 320, ChineseUnit: "层"));
        reg.RegisterPower(new("intangible", "无实体", "Intangible", ValuePerStack: 1050, ChineseUnit: "层"));
        reg.RegisterPower(new("poison", "中毒", "Poison", ValuePerStack: 200, IsDebuff: true));
        reg.RegisterPower(new("vulnerable", "易伤", "Vulnerable", ValuePerStack: 550, IsDebuff: true, DiminishingDuration: true));
        reg.RegisterPower(new("weak", "虚弱", "Weak", ValuePerStack: 470, IsDebuff: true, DiminishingDuration: true));

        // Built-in Orbs
        reg.RegisterOrb(new("lightning", "闪电", "Lightning", ChannelValue: 500));
        reg.RegisterOrb(new("frost", "冰霜", "Frost", ChannelValue: 520));
        reg.RegisterOrb(new("dark", "黑暗", "Dark", ChannelValue: 600));
        reg.RegisterOrb(new("plasma", "等离子", "Plasma", ChannelValue: 900));

        // Built-in Predicates
        reg.RegisterPredicate(new("any", "", "", 1.0));
        reg.RegisterPredicate(new("attack", "攻击", "Attack", 0.45));
        reg.RegisterPredicate(new("skill", "技能", "Skill", 0.40));
        reg.RegisterPredicate(new("power", "能力", "Power", 0.15));
        reg.RegisterPredicate(new("non_attack", "非攻击", "non-Attack", 0.55));
        reg.RegisterPredicate(new("strike", "名称含“打击”的", "containing \"Strike\"", 0.25));

        // Built-in Events (explicitly declaring payload SSA variables and cadence)
        reg.RegisterEvent(new("turn_start", "在你的回合开始时", "At the start of your turn",
            [], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 0.0));
        reg.RegisterEvent(new("turn_end", "在你的回合结束时", "At the end of your turn",
            [], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0));
        reg.RegisterEvent(new("card_drawn", "每当你抽到一张牌时", "Whenever you draw a card",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 14.4, ExpectedTriggersThisTurn: 4.8));
        reg.RegisterEvent(new("card_played", "每当你打出一张牌时", "Whenever you play a card",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 9.6, ExpectedTriggersThisTurn: 3.2));
        reg.RegisterEvent(new("attack_played", "每当你打出一张攻击牌时", "Whenever you play an Attack",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 4.65, ExpectedTriggersThisTurn: 1.55));
        reg.RegisterEvent(new("skill_played", "每当你打出一张技能牌时", "Whenever you play a Skill",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 4.35, ExpectedTriggersThisTurn: 1.45));
        reg.RegisterEvent(new("card_generated", "每当你生成一张牌时", "Whenever you create a card",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0, SupportsPlayerChoice: false));
        reg.RegisterEvent(new("attack_received", "每当你受到一次攻击时", "Whenever you are attacked",
            [new("%ev_actor", SsaType.Actor)], ExpectedTriggersPerCombat: 3.5, ExpectedTriggersThisTurn: 1.2, ImplicitTargetIsEventActor: true));
        reg.RegisterEvent(new("card_exhausted", "每当有一张牌被消耗时", "Whenever a card is Exhausted",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0));
        reg.RegisterEvent(new("owner_hp_lost_during_turn", "每当你在回合内失去生命时", "Whenever you lose HP during your turn",
            [], ExpectedTriggersPerCombat: 2.2, ExpectedTriggersThisTurn: 0.7));
        reg.RegisterEvent(new("block_gained", "每当你获得格挡时", "Whenever you gain Block",
            [], ExpectedTriggersPerCombat: 4.5, ExpectedTriggersThisTurn: 1.5));
        reg.RegisterEvent(new("vulnerable_applied", "每当你施加易伤时", "Whenever you apply Vulnerable",
            [], ExpectedTriggersPerCombat: 2.0, ExpectedTriggersThisTurn: 0.6));
        reg.RegisterEvent(new("self_drawn", "抽到这张牌时", "When you draw this card",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 1.35, ExpectedTriggersThisTurn: 0.0, AllowInRandomEventSlot: false));
        reg.RegisterEvent(new("self_exhausted", "这张牌被消耗时", "When this card is Exhausted",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 0.9, ExpectedTriggersThisTurn: 0.3, AllowInRandomEventSlot: false));
        reg.RegisterEvent(new("fatal", "斩杀时", "If Fatal",
            [], ExpectedTriggersPerCombat: 0.55, ExpectedTriggersThisTurn: 0.55, AllowInRandomEventSlot: false));

        // Built-in Rules
        reg.RegisterRule(new("keep_block_next_turn",
            "你的下一回合开始时格挡不会消失。",
            "Block is not removed at the start of your next turn.",
            BaseValue: 450));
        reg.RegisterRule(new("retain_block_between_turns",
            "格挡不再在你的回合开始时消失。",
            "Block is no longer removed at the start of your turn.",
            BaseValue: 1850));
        reg.RegisterRule(new("prevent_draw_this_turn",
            "本回合不能再抽牌。",
            "You cannot draw additional cards this turn.",
            BaseValue: -620));
        reg.RegisterRule(new("skills_cost_zero",
            "技能牌的耗能变为0。",
            "Skills cost 0.",
            BaseValue: 2600));
        reg.RegisterRule(new("vulnerable_enemy_damage_reduction_this_turn",
            "在本回合中，有易伤状态的敌人对你造成的伤害降低{0}%。",
            "Vulnerable enemies deal {0}% less damage this turn.",
            BaseValue: 650, ValuePerStack: 0));
        reg.RegisterRule(new("vulnerable_enemy_damage_bonus",
            "拥有易伤的敌人受到的伤害增加{0}%。",
            "Vulnerable enemies take {0}% more damage.",
            BaseValue: 0, ValuePerStack: 35));
        reg.RegisterRule(new("first_card_block_doubled_each_turn",
            "每回合第一次通过卡牌获得的格挡翻倍。",
            "The first time you gain Block from a card each turn is doubled.",
            BaseValue: 1750));
        reg.RegisterRule(new("next_attack_free",
            "你打出的下{0}张攻击牌耗能变为0。",
            "Your next {0} Attack(s) cost 0.",
            BaseValue: 0, ValuePerStack: 900));
        reg.RegisterRule(new("sovereign_blade_replay",
            "君王之剑获得重放{0}。",
            "Sovereign Blade gains Replay {0}.",
            BaseValue: 0, ValuePerStack: 2000));
        reg.RegisterRule(new("vulnerable_damage_bonus",
            "拥有易伤的敌人受到的伤害增加{0}%。",
            "Vulnerable enemies take {0}% more damage.",
            BaseValue: 0, ValuePerStack: 60));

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
}
