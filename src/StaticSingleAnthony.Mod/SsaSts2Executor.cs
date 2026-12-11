using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;
using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using SsaDamageProps = StaticSingleAnthony.IR.DamageProps;
using StsCardKeyword = MegaCrit.Sts2.Core.Entities.Cards.CardKeyword;
using StsCardRarity = MegaCrit.Sts2.Core.Entities.Cards.CardRarity;
using StsCardType = MegaCrit.Sts2.Core.Entities.Cards.CardType;

namespace StaticSingleAnthony.Mod;

public sealed record CustomOpSts2Context(
    Player Owner,
    ICombatState CombatState,
    SsaCardModel SourceCard,
    SsaCard SourceSsaCard,
    Dictionary<string, object?> Values,
    PlayerChoiceContext ChoiceContext,
    CardPlay? CardPlay,
    Func<SsaRegion, Task<object?>> ExecuteRegion);

/// <summary>
/// Live runtime bridge translating StaticSingleAnthony Region-SSA IR trees into
/// real Slay the Spire 2 async commands (DamageCmd, CreatureCmd, CardPileCmd, PowerCmd, CardSelectCmd).
/// </summary>
internal static class SsaSts2Executor
{
    private const int MaximumTriggerDepth = 64;
    private static int _triggerDepth;
    private static int _cardPlayDepth;
    private static int _dynVarCounter;
    private static readonly Dictionary<string, Func<CustomOp, CustomOpSts2Context, Task>> CustomOpExecutors = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Func<CustomOp, IEnumerable<IHoverTip>>> CustomOpHoverTipFactories = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, SsaResourceRuntime> ResourceRuntimes = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, SsaTokenRuntime> TokenRuntimes = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, SsaPowerRuntime> PowerRuntimes = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, SsaEnchantRuntime> EnchantRuntimes = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, SsaOrbRuntime> BuiltInOrbRuntimes = new(StringComparer.Ordinal)
    {
        ["lightning"] = SsaOrbRuntime.ForModel<LightningOrb>() with { AcceptsPassiveTarget = true },
        ["frost"] = SsaOrbRuntime.ForModel<FrostOrb>(),
        ["dark"] = SsaOrbRuntime.ForModel<DarkOrb>(),
        ["plasma"] = SsaOrbRuntime.ForModel<PlasmaOrb>(),
        ["glass"] = SsaOrbRuntime.ForModel<GlassOrb>()
    };
    private static readonly Dictionary<string, SsaOrbRuntime> OrbRuntimes = new(BuiltInOrbRuntimes, StringComparer.Ordinal);
    private static readonly Dictionary<string, Func<CardModel, bool>> PredicateMatchers = new(StringComparer.Ordinal)
    {
        ["sovereign_blade"] = card => card is SovereignBlade,
        ["playable_skill"] = card => card.Type == StsCardType.Skill && !card.Keywords.Contains(StsCardKeyword.Unplayable),
        ["playable_attack"] = card => card.Type == StsCardType.Attack && !card.Keywords.Contains(StsCardKeyword.Unplayable),
        ["zero_cost_standard_card"] = card => (card.Type is StsCardType.Attack or StsCardType.Skill or StsCardType.Power)
            && !card.EnergyCost.CostsX && card.EnergyCost.GetWithModifiers(CostModifiers.All) == 0
    };
    private static readonly Dictionary<string, Func<IEnumerable<IHoverTip>>> PredicateHoverTipFactories = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, SsaCustomKeywordRuntime> CustomKeywordRuntimes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Func<Player, ICombatState, int>> CounterQueries = new(StringComparer.Ordinal)
    {
        ["party_cards_exhausted_this_combat"] = (_, _) => CombatManager.Instance.History.Entries.OfType<CardExhaustedEntry>().Count(),
        ["completed_plays_this_turn"] = (owner, combat) => CombatManager.Instance.History.CardPlaysFinished
            .Count(play => play.HappenedThisTurn(combat) && play.CardPlay.Player == owner)
    };
    private static readonly Dictionary<string, Func<IEnumerable<IHoverTip>>> CounterHoverTipFactories = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Func<Creature, bool>> ActorConditionMatchers = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, List<Func<Player, ICombatState, CardModel, int, int>>> ResourceXModifiers = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Func<Player, ICombatState, Creature?, CardModel?, int>> StatQueries = new(StringComparer.Ordinal)
    {
        ["chosen_ally_block"] = (_, _, ally, _) => ally?.Block ?? 0,
        ["other_player_hits_on_target_this_turn"] = (owner, combat, enemy, _) => CombatManager.Instance.History.Entries
            .OfType<DamageReceivedEntry>().Count(hit => hit.Receiver == enemy && hit.HappenedThisTurn(combat)
                && hit.Dealer is { } dealer && dealer != owner.Creature && dealer.Side == owner.Creature.Side
                && hit.Result.Props.IsPoweredAttack()),
        ["other_card_energy_this_turn"] = (owner, combat, _, card) => EnergySpentOnOtherCards(owner, combat, card)
    };
    private static readonly Dictionary<string, Func<Player, IReadOnlyList<CardModel>>> PoolProviders = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, SsaRuleRuntime> RuleRuntimes = new(StringComparer.Ordinal);

    private static int EnergySpentOnOtherCards(Player owner, ICombatState combat, CardModel? card)
    {
        var history = CombatManager.Instance.History;
        var spent = history.Entries.OfType<EnergySpentEntry>()
            .Where(entry => entry.HappenedThisTurn(combat) && entry.Actor.Player == owner)
            .Sum(entry => entry.Amount);
        var current = history.CardPlaysStarted.LastOrDefault(entry =>
            entry.HappenedThisTurn(combat) && entry.CardPlay.Card == card)?.CardPlay;
        return current is not null && !history.CardPlaysFinished.Any(entry => entry.CardPlay == current)
            ? spent - current.Resources.EnergySpent
            : spent;
    }

    public static void RegisterCustomOpExecutor(string ns, string opcode, Func<CustomOp, CustomOpSts2Context, Task> executor) =>
        CustomOpExecutors[$"{ns}:{opcode}"] = executor;

    public static void RegisterCustomOpHoverTipFactory(string ns, string opcode, Func<CustomOp, IEnumerable<IHoverTip>> factory) =>
        CustomOpHoverTipFactories[$"{ns}:{opcode}"] = factory;

    public static void RegisterResourceRuntime(string resourceId, SsaResourceRuntime runtime) =>
        ResourceRuntimes[resourceId] = runtime;

    public static void RegisterTokenRuntime(string tokenId, SsaTokenRuntime runtime) =>
        TokenRuntimes[tokenId] = runtime;

    public static void RegisterPowerRuntime(string powerId, SsaPowerRuntime runtime) =>
        PowerRuntimes[powerId] = runtime;

    public static void RegisterEnchantRuntime(string enchantId, SsaEnchantRuntime runtime) =>
        EnchantRuntimes[enchantId] = runtime;

    public static void RegisterOrbRuntime(string orbId, SsaOrbRuntime runtime)
    {
        if (BuiltInOrbRuntimes.TryGetValue(orbId, out var defaults))
            runtime = runtime with
            {
                HoverTipFactory = runtime.HoverTipFactory ?? defaults.HoverTipFactory,
                MatchesOrb = runtime.MatchesOrb ?? defaults.MatchesOrb,
                AcceptsPassiveTarget = runtime.MatchesOrb is null ? defaults.AcceptsPassiveTarget : runtime.AcceptsPassiveTarget
            };
        OrbRuntimes[orbId] = runtime;
    }

    public static void RegisterPredicateMatcher(
        string predicateId,
        Func<CardModel, bool> matcher,
        Func<IEnumerable<IHoverTip>>? hoverTipsFactory = null)
    {
        PredicateMatchers[predicateId] = matcher;
        if (hoverTipsFactory is not null)
            PredicateHoverTipFactories[predicateId] = hoverTipsFactory;
    }

    public static void RegisterCustomKeywordRuntime(string keywordId, SsaCustomKeywordRuntime runtime) =>
        CustomKeywordRuntimes[keywordId] = runtime;

    public static void RegisterCounterQuery(
        string counterId,
        Func<Player, ICombatState, int> query,
        Func<IEnumerable<IHoverTip>>? hoverTipsFactory = null)
    {
        CounterQueries[counterId] = query;
        if (hoverTipsFactory is not null)
            CounterHoverTipFactories[counterId] = hoverTipsFactory;
    }

    public static void RegisterActorConditionMatcher(string conditionId, Func<Creature, bool> matcher) =>
        ActorConditionMatchers[conditionId] = matcher;

    public static void RegisterResourceXModifier(
        string resourceId,
        Func<Player, ICombatState, CardModel, int, int> modifier)
    {
        if (!ResourceXModifiers.TryGetValue(resourceId, out var list))
        {
            list = [];
            ResourceXModifiers[resourceId] = list;
        }
        list.Add(modifier);
    }

    private static int ApplyResourceXModifiers(
        Player owner,
        ICombatState combatState,
        CardModel sourceCard,
        string resourceId,
        int baseValue,
        bool applySts2Hook)
    {
        var value = applySts2Hook ? Hook.ModifyXValue(combatState, sourceCard, baseValue) : baseValue;
        if (ResourceXModifiers.TryGetValue(resourceId, out var modifiers))
        {
            foreach (var fn in modifiers)
                value = fn(owner, combatState, sourceCard, value);
        }
        return Math.Max(0, value);
    }

    public static void RegisterStatQuery(string statId, Func<Player, ICombatState, Creature?, CardModel?, int> query) =>
        StatQueries[statId] = query;

    public static void RegisterCardPoolProvider(string poolId, Func<Player, IReadOnlyList<CardModel>> provider) =>
        PoolProviders[poolId] = provider;

    public static void RegisterRuleRuntime(string ruleId, SsaRuleRuntime runtime) =>
        RuleRuntimes[ruleId] = runtime;

    internal static bool HasCustomOpExecutor(string namespacedOpcode) =>
        namespacedOpcode.StartsWith("sts2:", StringComparison.Ordinal)
        || CustomOpExecutors.ContainsKey(namespacedOpcode);

    internal static bool HasResourceRuntime(string resourceId) =>
        ResourceRuntimes.ContainsKey(resourceId);

    internal static bool TryCheckShouldClearBlock(string? ruleId, Creature creature, out bool allowClear)
    {
        if (!string.IsNullOrEmpty(ruleId) && RuleRuntimes.TryGetValue(ruleId, out var rt) && rt.ShouldClearBlock is not null)
        {
            allowClear = rt.ShouldClearBlock(creature);
            return true;
        }
        allowClear = true;
        return false;
    }

    public static async Task EmitCombatEventAsync(
        Player owner,
        string eventId,
        PlayerChoiceContext? choiceContext = null,
        CardModel? eventCard = null,
        Creature? eventActor = null)
    {
        var ctx = choiceContext ?? new ThrowingPlayerChoiceContext();
        foreach (var pwr in owner.Creature.Powers.OfType<SsaEventPower>().ToList())
            await pwr.TryFireAsync(eventId, ctx, eventCard, eventActor);

        var combatState = owner.Creature.CombatState;
        var pcs = owner.PlayerCombatState;
        if (combatState is null || pcs is null) return;

        var cards = pcs.Hand.Cards
            .Concat(pcs.DrawPile.Cards)
            .Concat(pcs.DiscardPile.Cards)
            .Concat(pcs.ExhaustPile.Cards)
            .OfType<SsaCardModel>()
            .ToList();
        foreach (var sc in cards)
            await ExecutePassivesForEventAsync(sc, sc.CurrentSsaCard, eventId, ctx, eventCard, eventActor);
    }

    internal static bool TryMatchActorCondition(Creature actor, string? conditionId, out bool matched)
    {
        if (!string.IsNullOrEmpty(conditionId) && ActorConditionMatchers.TryGetValue(conditionId, out var fn))
        {
            matched = fn(actor);
            return true;
        }
        matched = false;
        return false;
    }

    internal static IEnumerable<StsCardKeyword> EnumerateCustomKeywordFlags(IEnumerable<string> customKeywords)
    {
        foreach (var kw in customKeywords)
        {
            if (CustomKeywordRuntimes.TryGetValue(kw, out var rt) && rt.Keyword is { } flag)
                yield return flag;
        }
    }

    internal static HashSet<string> GetCustomKeywordsWithNativeFlag()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, rt) in CustomKeywordRuntimes)
        {
            if (rt.Keyword is not null)
                set.Add(id);
        }
        return set;
    }

    internal static bool TryFormatStsKeyword(StsCardKeyword kw, bool chinese, out string formatted)
    {
        foreach (var (id, rt) in CustomKeywordRuntimes)
        {
            if (rt.Keyword == kw && SsaRunManager.Registry.CustomKeywords.TryGetValue(id, out var desc))
            {
                formatted = chinese ? desc.ChineseName : desc.EnglishName;
                return true;
            }
        }
        formatted = "";
        return false;
    }

    internal static bool TryGetCustomKeywordTag(string keywordId, out CardTag tag)
    {
        if (CustomKeywordRuntimes.TryGetValue(keywordId, out var rt) && rt.Tag is { } mapped)
        {
            tag = mapped;
            return true;
        }
        tag = default;
        return false;
    }

    internal static bool TryGetCustomKeywordHoverTip(string keywordId, out IHoverTip tip)
    {
        if (CustomKeywordRuntimes.TryGetValue(keywordId, out var rt) && rt.HoverTipFactory?.Invoke() is { } built)
        {
            tip = built;
            return true;
        }
        tip = null!;
        return false;
    }

    internal static bool TryGetResourceHoverTip(string resourceId, CardModel sourceCard, out IHoverTip tip)
    {
        if (ResourceRuntimes.TryGetValue(resourceId, out var rt) && rt.HoverTipFactory?.Invoke(sourceCard) is { } built)
        {
            tip = built;
            return true;
        }
        tip = null!;
        return false;
    }

    internal static bool TryGetTokenHoverTip(string tokenId, bool upgraded, out IHoverTip tip)
    {
        if (TokenRuntimes.TryGetValue(tokenId, out var rt))
        {
            tip = rt.HoverTipFactory?.Invoke(upgraded) ?? HoverTipFactory.FromCard(rt.CanonicalCard(), upgraded);
            return true;
        }
        tip = null!;
        return false;
    }

    internal static bool TryGetPowerHoverTip(string powerId, int? amount, out IHoverTip tip)
    {
        if (PowerRuntimes.TryGetValue(powerId, out var rt) && rt.HoverTipFactory?.Invoke(amount) is { } built)
        {
            tip = built;
            return true;
        }
        tip = null!;
        return false;
    }

    internal static bool TryGetOrbHoverTip(string orbId, out IHoverTip tip)
    {
        if (OrbRuntimes.TryGetValue(orbId, out var rt) && rt.HoverTipFactory?.Invoke() is { } built)
        {
            tip = built;
            return true;
        }
        tip = null!;
        return false;
    }

    internal static bool TryGetEnchantHoverTips(string enchantId, int amount, out IEnumerable<IHoverTip> tips)
    {
        if (EnchantRuntimes.TryGetValue(enchantId, out var rt) && rt.HoverTipsFactory is not null)
        {
            tips = rt.HoverTipsFactory(amount);
            return true;
        }
        switch (enchantId)
        {
            case "sharp": tips = HoverTipFactory.FromEnchantment<Sharp>(amount); return true;
            case "glam": tips = HoverTipFactory.FromEnchantment<Glam>(amount); return true;
            case "sown": tips = HoverTipFactory.FromEnchantment<Sown>(amount); return true;
            default: tips = []; return false;
        }
    }

    internal static bool TryGetCustomOpHoverTips(CustomOp op, out IEnumerable<IHoverTip> tips)
    {
        if (CustomOpHoverTipFactories.TryGetValue($"{op.Namespace}:{op.Opcode}", out var fn))
        {
            tips = fn(op);
            return true;
        }
        tips = [];
        return false;
    }

    internal static bool TryGetPredicateHoverTips(string predicateId, out IEnumerable<IHoverTip> tips)
    {
        if (PredicateHoverTipFactories.TryGetValue(predicateId, out var fn))
        {
            tips = fn();
            return true;
        }
        tips = [];
        return false;
    }

    internal static bool TryGetCounterHoverTips(string counterId, out IEnumerable<IHoverTip> tips)
    {
        if (CounterHoverTipFactories.TryGetValue(counterId, out var fn))
        {
            tips = fn();
            return true;
        }
        tips = [];
        return false;
    }

    internal static bool TryGetRuleHoverTips(string ruleId, out IEnumerable<IHoverTip> tips)
    {
        if (RuleRuntimes.TryGetValue(ruleId, out var rt) && rt.HoverTipsFactory is not null)
        {
            tips = rt.HoverTipsFactory();
            return true;
        }
        tips = [];
        return false;
    }

    public static bool ContainsOp<TOp>(SsaRegion region) where TOp : SsaOp =>
        EnumerateAllOps(region).OfType<TOp>().Any();

    public static bool ContainsDirectOp<TOp>(SsaRegion region) where TOp : SsaOp
    {
        foreach (var op in region.Operations)
        {
            if (op is TOp)
                return true;
            if (op is OnEventOp)
                continue;
            foreach (var (_, child) in op.ChildRegions())
            {
                if (ContainsDirectOp<TOp>(child))
                    return true;
            }
        }
        return false;
    }

    public static bool UsesSelectedEnemy(SsaRegion region) =>
        EnumerateAllOps(region).Any(op => op.ReferencedValues().Any(v => v.Name == "%target"));

    public static IEnumerable<SsaOp> EnumerateAllOps(SsaRegion region)
    {
        foreach (var op in region.Operations)
        {
            yield return op;
            foreach (var (_, child) in op.ChildRegions())
            {
                foreach (var inner in EnumerateAllOps(child))
                    yield return inner;
            }
        }
    }

    public static int EvalStaticInt(IntExpr expr, Dictionary<string, object?> values) => expr switch
    {
        IntExpr.Const c => c.Value,
        IntExpr.XParam x => Convert.ToInt32(values.GetValueOrDefault($"%x_{x.ResourceId}", 0)),
        IntExpr.Var v when values.TryGetValue(v.Value.Name, out var raw) && raw is not null => Convert.ToInt32(raw),
        _ => 0
    };

    private static bool HasCustomTag(CardModel card, CardTag tag, string keyword) =>
        card.Tags.Contains(tag)
        || (card is SsaCardModel sc && sc.CurrentSsaCard.Shell.CustomKeywords.Any(k => string.Equals(k, keyword, StringComparison.OrdinalIgnoreCase)));

    public static bool MatchesPredicate(CardModel card, string predicateId, bool useLocalCost = false)
    {
        if (PredicateMatchers.TryGetValue(predicateId, out var matcher))
            return matcher(card);
        if (card is SsaCardModel ssaCard
            && SsaRunManager.Registry.Predicates.TryGetValue(predicateId, out var predDesc)
            && predDesc.CardMatcher is not null)
        {
            return predDesc.CardMatcher(ssaCard.CurrentSsaCard);
        }
        if (CustomKeywordRuntimes.TryGetValue(predicateId, out var kwRt))
        {
            if (kwRt.PredicateMatcher is not null)
                return kwRt.PredicateMatcher(card);
            if (kwRt.Tag is { } customTag)
                return HasCustomTag(card, customTag, predicateId);
            if (kwRt.Keyword is { } customKeyword)
                return card.Keywords.Contains(customKeyword)
                    || (card is SsaCardModel sc && sc.CurrentSsaCard.Shell.CustomKeywords.Any(k => string.Equals(k, predicateId, StringComparison.OrdinalIgnoreCase)));
        }
        return predicateId switch
        {
            "any" or "" => true,
            "upgradable" => card.IsUpgradable,
            "attack" => card.Type == StsCardType.Attack,
            "skill" => card.Type == StsCardType.Skill,
            "power" => card.Type == StsCardType.Power,
            "non_attack" => card.Type != StsCardType.Attack,
            "gains_block" => card.GainsBlock,
            "strike" => card.Tags.Contains(CardTag.Strike)
                || card.Title.Contains("Strike", StringComparison.OrdinalIgnoreCase)
                || card.Title.Contains("打击", StringComparison.Ordinal),
            "shiv" => HasCustomTag(card, CardTag.Shiv, "shiv"),
            "minion" => HasCustomTag(card, CardTag.Minion, "minion"),
            "wah" => HasCustomTag(card, CardTag.Wah, "wah"),
            "cho" => HasCustomTag(card, CardTag.Cho, "cho"),
            "ki" => HasCustomTag(card, CardTag.Ki, "ki"),
            "wah_or_ki" => HasCustomTag(card, CardTag.Wah, "wah") || HasCustomTag(card, CardTag.Ki, "ki"),
            "wah_or_cho" => HasCustomTag(card, CardTag.Wah, "wah") || HasCustomTag(card, CardTag.Cho, "cho"),
            "cho_or_ki" => HasCustomTag(card, CardTag.Cho, "cho") || HasCustomTag(card, CardTag.Ki, "ki"),
            "melody" => HasCustomTag(card, CardTag.Wah, "wah") || HasCustomTag(card, CardTag.Cho, "cho") || HasCustomTag(card, CardTag.Ki, "ki"),
            "fixed_energy_cost" => !card.EnergyCost.CostsX,
            "no_replay" => card.BaseReplayCount == 0,
            "sadness" => card is Sadness,
            "shoot" => HasCustomTag(card, CardTag.Shoot, "shoot") || card is TheShot,
            "status" => card.Type == StsCardType.Status || card is Sadness,
            "curse" => card.Type == StsCardType.Curse,
            "non_ethereal" => !card.Keywords.Contains(StsCardKeyword.Ethereal),
            "ethereal" => card.Keywords.Contains(StsCardKeyword.Ethereal),
            "soul" => card is Soul,
            "zero_cost" => card.EnergyCost.GetWithModifiers(useLocalCost ? CostModifiers.Local : CostModifiers.All) == 0 && !card.EnergyCost.CostsX,
            "zero_cost_attack" => card.Type == StsCardType.Attack && card.EnergyCost.GetWithModifiers(useLocalCost ? CostModifiers.Local : CostModifiers.All) == 0 && !card.EnergyCost.CostsX,
            "non_zero_cost" => card.EnergyCost.GetWithModifiers(useLocalCost ? CostModifiers.Local : CostModifiers.All) != 0 || card.EnergyCost.CostsX,
            "rare" => card.Rarity == StsCardRarity.Rare,
            "colorless" => card.Pool is ColorlessCardPool or SsaColorlessCardPool,
            "attack_or_skill" => card.Type is StsCardType.Attack or StsCardType.Skill,
            "cost_at_least_2" => card.EnergyCost.GetWithModifiers(useLocalCost ? CostModifiers.Local : CostModifiers.All) >= 2,
            _ => true
        };
    }

    /// <summary>
    /// Evaluates custom Prelude preconditions (such as empty draw pile / non-energy resource gates)
    /// without mutating combat state. Standard energy-cost checking is delegated to CardModel.BaseIsPlayable.
    /// </summary>
    public static bool EvaluatePreludeCanPlay(Player? owner, SsaCardModel cardModel, SsaCard ssaCard)
    {
        if (owner?.PlayerCombatState is null || owner.Creature.CombatState is null)
            return true;

        var values = CreateBaseFrameValues(owner, cardModel, selectedTarget: null);
        values["%pre_auto"] = false;
        values["%pre_replay"] = false;
        values["%pre_bypass"] = false;
        values["%pre_manual"] = true;
        return EvaluatePreludeRegion(owner, owner.Creature.CombatState, cardModel, ssaCard.Prelude, values, isAutoPlay: false, isReplay: false);
    }

    /// <summary>
    /// Read-only hand highlight check: returns true when any reachable single-branch IfOp (Then present, Else absent)
    /// deterministically evaluates to true using pure queries and non-mutating resource checks.
    /// </summary>
    public static bool ShouldCardGlowGold(Player owner, ICombatState combatState, SsaCardModel cardModel, SsaCard ssaCard)
    {
        if (ContainsVanillaOp(ssaCard.Body, "fool_if_dislodged_energy")
            && combatState.HittableEnemies.Any(e => e.IsAlive && e.GetPower<ImpaledPower>() is { HitCounter: 1 } imp && imp.Applier == owner.Creature))
        {
            return true;
        }
        if (ContainsVanillaOp(ssaCard.Body, "fool_double_if_impaled")
            && combatState.HittableEnemies.Any(e => e.IsAlive && e.HasPower<ImpaledPower>()))
        {
            return true;
        }
        var known = CreateBaseFrameValues(owner, cardModel, selectedTarget: null);
        known.Remove("%target");
        PopulatePreviewResourceValues(owner, combatState, cardModel, ssaCard, known, applySts2Hook: true);
        var virtualSpent = new Dictionary<string, int>(StringComparer.Ordinal);
        return EvaluateGlowRegion(owner, combatState, cardModel, ssaCard.Body, known, virtualSpent, out _);
    }

    private static void PopulatePreviewResourceValues(
        Player owner,
        ICombatState combatState,
        SsaCardModel cardModel,
        SsaCard ssaCard,
        Dictionary<string, object?> known,
        bool applySts2Hook)
    {
        if (SsaPrelude.HasEnergyCostX(ssaCard.Prelude))
        {
            var rawEnergy = Math.Max(0, owner.PlayerCombatState?.Energy ?? 0);
            known[SsaPrelude.EnergyXValue.Name] = ApplyResourceXModifiers(owner, combatState, cardModel, "energy", rawEnergy, applySts2Hook);
        }
        if (SsaPrelude.HasStarCostX(ssaCard.Prelude))
        {
            var rawStars = Math.Max(0, owner.PlayerCombatState?.Stars ?? 0);
            known[SsaPrelude.StarXValue.Name] = ApplyResourceXModifiers(owner, combatState, cardModel, "star", rawStars, applySts2Hook);
        }

        if (ssaCard.Shell.PrePlayCosts is { Count: > 0 } specs)
        {
            foreach (var spec in specs)
            {
                if (spec.Kind == PrePlayCostKind.FixedGate)
                {
                    var ok = spec.FixedAmount <= 0 || QueryResource(owner, spec.ResourceId) >= spec.FixedAmount;
                    if (!string.IsNullOrEmpty(spec.BoundActivatedVar))
                        known[spec.BoundActivatedVar] = ok;
                    if (!string.IsNullOrEmpty(spec.BoundAmountVar))
                        known[spec.BoundAmountVar] = ok ? spec.FixedAmount : 0;
                }
                else if (spec.Kind == PrePlayCostKind.SpendAllX)
                {
                    var avail = QueryResource(owner, spec.ResourceId);
                    var xVal = ApplyResourceXModifiers(owner, combatState, cardModel, spec.ResourceId, avail, applySts2Hook);
                    if (!string.IsNullOrEmpty(spec.BoundActivatedVar))
                        known[spec.BoundActivatedVar] = true;
                    if (!string.IsNullOrEmpty(spec.BoundAmountVar))
                        known[spec.BoundAmountVar] = xVal;
                }
            }
        }
    }

    private static bool EvaluateGlowRegion(
        Player owner,
        ICombatState combatState,
        SsaCardModel sourceCard,
        SsaRegion region,
        Dictionary<string, object?> known,
        Dictionary<string, int> virtualSpent,
        out object? yielded,
        int depth = 0)
    {
        yielded = null;
        if (depth > 8) return false;

        foreach (var op in region.Operations)
        {
            switch (op)
            {
                case QueryResourceOp qr:
                    known[qr.Result.Name] = Math.Max(0, QueryResource(owner, qr.ResourceId) - virtualSpent.GetValueOrDefault(qr.ResourceId, 0));
                    break;

                case QueryCounterOp qc:
                    known[qc.Result.Name] = QueryCounter(owner, combatState, qc.CounterId, known);
                    break;

                case QueryStatOp qs:
                    if (TryEvaluateReadOnlyQueryStat(owner, combatState, qs, known, out var statVal))
                        known[qs.Result.Name] = statVal;
                    break;

                case QueryPowerOp qp:
                    if (TryResolveKnownActor(qp.Target, owner, combatState, known, out var powerActor))
                        known[qp.Result.Name] = QueryPowerAmount(powerActor, qp.PowerId);
                    break;

                case HasOrbOp ho:
                    known[ho.Result.Name] = HasOrb(owner, ho.OrbId);
                    break;

                case QueryPlayFlagOp qpf:
                    known[qpf.Result.Name] = false;
                    break;

                case BoolConstOp bc:
                    known[bc.Result.Name] = bc.Value;
                    break;

                case BoolCombineOp bco:
                {
                    var hasL = known.TryGetValue(bco.Left.Name, out var lObj) && lObj is bool;
                    var hasR = bco.Right is not null && known.TryGetValue(bco.Right.Name, out var rObj) && rObj is bool;
                    var l = hasL && (bool)known[bco.Left.Name]!;
                    var r = hasR && (bool)known[bco.Right!.Name]!;
                    if (bco.Kind == BoolOpKind.Not && hasL)
                        known[bco.Result.Name] = !l;
                    else if (bco.Kind == BoolOpKind.And && ((hasL && !l) || (hasR && !r) || (hasL && hasR)))
                        known[bco.Result.Name] = hasL && hasR && l && r;
                    else if (bco.Kind == BoolOpKind.Or && ((hasL && l) || (hasR && r) || (hasL && hasR)))
                        known[bco.Result.Name] = (hasL && l) || (hasR && r);
                    break;
                }

                case AddIntOp ai:
                    if (TryEvalReadOnlyInt(ai.Left, known, out var addL) && TryEvalReadOnlyInt(ai.Right, known, out var addR))
                        known[ai.Result.Name] = addL + addR;
                    break;

                case SubIntOp si:
                    if (TryEvalReadOnlyInt(si.Left, known, out var subL) && TryEvalReadOnlyInt(si.Right, known, out var subR))
                        known[si.Result.Name] = subL - subR;
                    break;

                case RatioScaleOp rs:
                    if (known.TryGetValue(rs.Input.Name, out var rsObj) && rsObj is not null)
                    {
                        var inp = Convert.ToInt32(rsObj);
                        known[rs.Result.Name] = rs.Divisor == 0 ? 0 : (inp * rs.Multiplier) / rs.Divisor;
                    }
                    break;

                case CompareIntOp ci:
                    if (TryEvalReadOnlyInt(ci.Left, known, out var cmpL) && TryEvalReadOnlyInt(ci.Right, known, out var cmpR))
                        known[ci.Result.Name] = EvaluateComparison(cmpL, ci.Op, cmpR);
                    break;

                case FilterZoneOp fz:
                    known[fz.Result.Name] = GetPileCards(owner, fz.Zone).Where(c => MatchesPredicate(c, fz.PredicateId)).ToList();
                    break;

                case PeekZoneOp pz:
                    if (TryEvalReadOnlyInt(pz.Count, known, out var peekCnt))
                    {
                        var zoneCards = GetPileCards(owner, pz.Zone);
                        var cnt = Math.Min(zoneCards.Count, Math.Max(0, peekCnt));
                        known[pz.Result.Name] = pz.Edge == ZoneEdge.Bottom
                            ? zoneCards.TakeLast(cnt).ToList()
                            : zoneCards.Take(cnt).ToList();
                    }
                    break;

                case CountBagOp cb:
                    if (known.TryGetValue(cb.Bag.Name, out var bagObj) && bagObj is not null)
                        known[cb.Result.Name] = AsCardList(bagObj).Count;
                    break;

                case CheckCardOp chk:
                    if (known.TryGetValue(chk.Card.Name, out var cObj) && cObj is CardModel cm)
                        known[chk.Result.Name] = MatchesPredicate(cm, chk.PredicateId);
                    break;

                case TrySpendResourceOp tsr:
                    if (TryEvalReadOnlyInt(tsr.Amount, known, out var tsrAmt))
                    {
                        if (tsrAmt <= 0)
                        {
                            known[tsr.ActivatedResult.Name] = true;
                        }
                        else
                        {
                            var avail = QueryResource(owner, tsr.ResourceId) - virtualSpent.GetValueOrDefault(tsr.ResourceId, 0);
                            if (avail >= tsrAmt)
                            {
                                virtualSpent[tsr.ResourceId] = virtualSpent.GetValueOrDefault(tsr.ResourceId, 0) + tsrAmt;
                                known[tsr.ActivatedResult.Name] = true;
                            }
                            else
                            {
                                known[tsr.ActivatedResult.Name] = false;
                            }
                        }
                    }
                    break;

                case CallSnippetOp cs when SsaRunManager.Registry.Snippets.TryGetValue($"{cs.Namespace}:{cs.Opcode}", out var sn) && sn.CanLower:
                {
                    var lowered = sn.LowerToSsa(cs, (p, t) => new SsaValue($"%__glow_{depth}_{known.Count}_{p}", t), SsaRunManager.Registry);
                    if (EvaluateGlowRegion(owner, combatState, sourceCard, new SsaRegion([], lowered), known, virtualSpent, out var snYield, depth + 1))
                        return true;
                    yielded = snYield;
                    break;
                }

                case IfOp ifOp:
                    if (known.TryGetValue(ifOp.Condition.Name, out var condObj) && condObj is bool cond)
                    {
                        if (ifOp.Else is null && cond)
                            return true;
                        var branch = cond ? ifOp.Then : ifOp.Else;
                        if (branch is not null)
                        {
                            var subKnown = new Dictionary<string, object?>(known, StringComparer.Ordinal);
                            var subSpent = new Dictionary<string, int>(virtualSpent, StringComparer.Ordinal);
                            if (EvaluateGlowRegion(owner, combatState, sourceCard, branch, subKnown, subSpent, out var branchYield, depth + 1))
                                return true;
                            if (ifOp.Result is not null && branchYield is not null)
                                known[ifOp.Result.Name] = branchYield;
                        }
                    }
                    break;

                case YieldOp yo:
                    if (known.TryGetValue(yo.Value.Name, out var yVal))
                        yielded = yVal;
                    break;
            }
        }
        return false;
    }

    private static bool TryEvalReadOnlyInt(IntExpr expr, Dictionary<string, object?> known, out int value)
    {
        switch (expr)
        {
            case IntExpr.Const c:
                value = c.Value;
                return true;
            case IntExpr.XParam x when known.TryGetValue($"%x_{x.ResourceId}", out var xr) && xr is not null:
                value = Convert.ToInt32(xr);
                return true;
            case IntExpr.Var v when known.TryGetValue(v.Value.Name, out var vr) && vr is not null:
                value = Convert.ToInt32(vr);
                return true;
            default:
                value = 0;
                return false;
        }
    }

    private static bool TryResolveKnownActor(
        TargetExpr target,
        Player owner,
        ICombatState combatState,
        Dictionary<string, object?> known,
        out Creature actor)
    {
        switch (target)
        {
            case TargetExpr.PlayerSelf:
                actor = owner.Creature;
                return true;
            case TargetExpr.AllEnemies:
                var firstAlive = combatState.HittableEnemies.FirstOrDefault(e => e.IsAlive);
                if (firstAlive is not null)
                {
                    actor = firstAlive;
                    return true;
                }
                break;
            case TargetExpr.BoundActor ba when known.TryGetValue(ba.ActorVar.Name, out var bObj) && bObj is Creature bound:
                actor = bound;
                return true;
        }
        actor = null!;
        return false;
    }

    private static bool TryEvaluateReadOnlyQueryStat(
        Player owner,
        ICombatState combatState,
        QueryStatOp q,
        Dictionary<string, object?> known,
        out int value)
    {
        if (StatQueries.TryGetValue(q.StatId, out var customStat))
        {
            CardModel? cardArg = null;
            Creature? actorArg = null;
            if (q.Target is TargetExpr.BoundCard bcCustom)
            {
                if (known.GetValueOrDefault(bcCustom.CardVar.Name) is not CardModel cm)
                {
                    value = 0;
                    return false;
                }
                cardArg = cm;
            }
            else if (q.Target is TargetExpr.SelectedEnemy)
            {
                value = 0;
                return false;
            }
            else if (TryResolveKnownActor(q.Target, owner, combatState, known, out var resolved))
            {
                actorArg = resolved;
            }
            value = customStat(owner, combatState, actorArg, cardArg);
            return true;
        }
        if (q.Target is TargetExpr.BoundCard bc)
        {
            if (known.GetValueOrDefault(bc.CardVar.Name) is CardModel card && q.StatId == "base_damage")
            {
                value = EvaluateQueryStat(owner, combatState, q, known);
                return true;
            }
            value = 0;
            return false;
        }
        if (q.StatId is "hand_space" or "other_cards_in_hand" or "orb_count" or "unique_orb_count"
            or "all_poison_sum" or "osty_alive" or "osty_hp" or "osty_max_hp"
            or "first_play_this_turn" or "osty_attacked_this_turn"
            or "doom_applied_this_turn" or "enemies_count" or "top_of_draw"
            or "has_any_arrow" or "has_wah_or_ki" or "has_cho_or_ki" or "has_wah_or_cho")
        {
            value = EvaluateQueryStat(owner, combatState, q, known);
            return true;
        }
        if (TryResolveKnownActor(q.Target, owner, combatState, known, out _))
        {
            value = EvaluateQueryStat(owner, combatState, q, known);
            return true;
        }
        value = 0;
        return false;
    }

    public static async Task ExecuteCardPlayAsync(
        SsaCardModel cardModel,
        SsaCard ssaCard,
        PlayerChoiceContext choiceContext,
        CardPlay cardPlay)
    {
        if (_cardPlayDepth >= MaximumTriggerDepth) return;
        _cardPlayDepth++;
        try
        {
        var owner = cardModel.Owner;
        var combatState = cardModel.CombatState ?? owner.Creature.CombatState;
        if (combatState is null) return;

        var isReplay = !cardPlay.IsFirstInSeries;
        var values = CreateBaseFrameValues(owner, cardModel, cardPlay.Target);
        values["%__play_start_stretch"] = owner.Creature.GetPowerAmount<StretchPower>();
        values["%__play_start_history_count"] = CombatManager.Instance.History.Entries.Count();
        if (SsaPrelude.HasEnergyCostX(ssaCard.Prelude))
        {
            var rawEnergyX = cardPlay.IsAutoPlay
                ? Math.Max(0, owner.PlayerCombatState?.Energy ?? 0)
                : cardModel.ResolveEnergyXValue();
            values[SsaPrelude.EnergyXValue.Name] = ApplyResourceXModifiers(
                owner, combatState, cardModel, "energy", rawEnergyX, applySts2Hook: cardPlay.IsAutoPlay);
        }
        if (SsaPrelude.HasStarCostX(ssaCard.Prelude))
        {
            var rawStarX = cardPlay.IsAutoPlay
                ? Math.Max(0, owner.PlayerCombatState?.Stars ?? 0)
                : cardModel.ResolveStarXValue();
            values[SsaPrelude.StarXValue.Name] = ApplyResourceXModifiers(
                owner, combatState, cardModel, "star", rawStarX, applySts2Hook: cardPlay.IsAutoPlay);
        }

        // Resolve optional / mod-declared pre-play costs (star gates / spend-all-X etc.)
        await ResolvePrePlayCostsAsync(owner, combatState, cardModel, ssaCard, values, cardPlay.IsAutoPlay, isReplay);

        // Execute Prelude (non-energy setup queries/gates; standard energy spend is already performed by STS2 Play)
        await ExecuteRegionAsync(
            owner, combatState, cardModel, ssaCard, ssaCard.Prelude,
            values, choiceContext, cardPlay,
            suppressPreludeEnergySpend: true,
            isAutoPlay: cardPlay.IsAutoPlay,
            isReplay: isReplay);

        // Execute Body
        await ExecuteRegionAsync(
            owner, combatState, cardModel, ssaCard, ssaCard.Body,
            values, choiceContext, cardPlay,
            suppressPreludeEnergySpend: false,
            isAutoPlay: cardPlay.IsAutoPlay,
            isReplay: isReplay);
        }
        finally
        {
            _cardPlayDepth--;
        }
    }

    private sealed class Sts2ReadOnlyBackend(Player owner, ICombatState combatState) : ISsaReadOnlyBackend<CardModel>
    {
        public bool TryQueryStat(TargetExpr target, string statId, Dictionary<string, object?> values, out int value) =>
            TryEvaluateReadOnlyQueryStat(owner, combatState, new QueryStatOp(target, statId, new SsaValue("%_tmp", SsaType.Int)), values, out value);
        public int QueryResource(string resourceId) => SsaSts2Executor.QueryResource(owner, resourceId);
        public int QueryCounter(string counterId) => SsaSts2Executor.QueryCounter(owner, combatState, counterId);
        public bool TryQueryPower(TargetExpr target, string powerId, Dictionary<string, object?> values, out int value)
        {
            if (TryResolveKnownActor(target, owner, combatState, values, out var powerActor))
            {
                value = QueryPowerAmount(powerActor, powerId);
                return true;
            }
            value = 0;
            return false;
        }
        public bool HasOrb(string orbId) => SsaSts2Executor.HasOrb(owner, orbId);
        public IReadOnlyList<CardModel> GetZoneCards(ZoneId zone) => GetPileCards(owner, zone);
        public bool MatchesPredicate(CardModel card, string predicateId) => SsaSts2Executor.MatchesPredicate(card, predicateId, useLocalCost: true);
        public IReadOnlyList<CardModel> AsCardList(object? val) => SsaSts2Executor.AsCardList(val);
    }

    public static bool TryEvaluateConditionalCostMod(
        SsaCardModel cardModel,
        SsaCard ssaCard,
        decimal originalCost,
        out decimal modifiedCost)
    {
        modifiedCost = originalCost;
        var owner = cardModel.Owner;
        var combatState = cardModel.CombatState ?? owner?.Creature.CombatState;
        if (owner is null || combatState is null) return false;
        var values = CreateBaseFrameValues(owner, cardModel, null);
        var backend = new Sts2ReadOnlyBackend(owner, combatState);
        return SsaPureEvalEngine.TryEvalConditionalCostMod(ssaCard, originalCost, values, backend, out modifiedCost);
    }

    public static async Task ExecutePassivesForEventAsync(
        SsaCardModel cardModel,
        SsaCard ssaCard,
        string eventId,
        PlayerChoiceContext choiceContext,
        CardModel? eventCard = null,
        Creature? eventActor = null,
        int eventAmount = 0)
    {
        if (ssaCard.Passives.Operations.Count == 0) return;
        var owner = cardModel.Owner;
        var combatState = cardModel.CombatState ?? owner?.Creature.CombatState;
        if (owner is null || combatState is null) return;

        foreach (var op in ssaCard.Passives.Operations.OfType<OnEventOp>())
        {
            if (!string.Equals(op.EventId, eventId, StringComparison.Ordinal)) continue;
            if (op.ExcludeArmingPlay && eventId == "card_played" && eventCard == cardModel) continue;
            if (!MatchesEventSourceZone(op, cardModel))
                continue;

            var captured = CreateBaseFrameValues(owner, cardModel, eventActor);
            await ExecuteTriggeredBodyAsync(cardModel, ssaCard, op.Body, captured, choiceContext, eventCard, eventActor, eventAmount: eventAmount);
        }
    }

    internal static bool MatchesEventSourceZone(OnEventOp op, CardModel source)
    {
        var pile = source.Pile?.Type;
        return (op.RequiredSelfZone is not { } required || pile == ToStsPileType(required))
            && (op.ExcludedSelfZone is not { } excluded || (pile.HasValue && pile != ToStsPileType(excluded)));
    }

    public static async Task ExecuteTriggeredBodyAsync(
        SsaCardModel sourceCardModel,
        SsaCard sourceCard,
        SsaRegion body,
        Dictionary<string, object?> capturedValues,
        PlayerChoiceContext choiceContext,
        CardModel? eventCard = null,
        Creature? eventActor = null,
        SsaEventPower? selfPower = null,
        int eventAmount = 0)
    {
        if (_triggerDepth >= MaximumTriggerDepth) return;

        var owner = sourceCardModel.Owner;
        var combatState = sourceCardModel.CombatState ?? owner?.Creature.CombatState;
        if (owner is null || combatState is null) return;

        _triggerDepth++;
        try
        {
            var values = new Dictionary<string, object?>(capturedValues, StringComparer.Ordinal)
            {
                ["%player"] = owner.Creature,
                ["%all_enemies"] = combatState.HittableEnemies.Where(e => e.IsAlive).ToList(),
                ["%self"] = sourceCardModel,
                ["%ev_amount"] = eventAmount
            };

            if (eventCard is not null)
            {
                values["%ev_card"] = eventCard;
                if (body.Parameters.FirstOrDefault(p => p.Type == SsaType.CardRef) is { } cp)
                    values[cp.Name] = eventCard;
            }
            if (eventActor is not null && body.Parameters.FirstOrDefault(p => p.Type == SsaType.Actor) is { } ap)
                values[ap.Name] = eventActor;

            await ExecuteRegionAsync(
                owner, combatState, sourceCardModel, sourceCard, body,
                values, choiceContext, cardPlay: null,
                suppressPreludeEnergySpend: false,
                isAutoPlay: false,
                isReplay: false,
                selfPower: selfPower);
        }
        finally
        {
            _triggerDepth--;
        }
    }

    private static Dictionary<string, object?> CreateBaseFrameValues(Player owner, SsaCardModel cardModel, Creature? selectedTarget) =>
        new(StringComparer.Ordinal)
        {
            ["%player"] = owner.Creature,
            ["%all_enemies"] = owner.Creature.CombatState?.HittableEnemies.Where(e => e.IsAlive).ToList() ?? [],
            ["%self"] = cardModel,
            ["%target"] = selectedTarget
        };

    private static bool EvaluatePreludeRegion(
        Player owner,
        ICombatState combatState,
        SsaCardModel sourceCard,
        SsaRegion region,
        Dictionary<string, object?> values,
        bool isAutoPlay,
        bool isReplay)
    {
        foreach (var op in region.Operations)
        {
            switch (op)
            {
                case QueryStatOp stat:
                    values[stat.Result.Name] = TryEvaluateReadOnlyQueryStat(owner, combatState, stat, values, out var value) ? value : 0;
                    break;
                case QueryPlayFlagOp qpf:
                    values[qpf.Result.Name] = qpf.Flag switch
                    {
                        PlayFlag.IsAutoPlay => isAutoPlay,
                        PlayFlag.IsReplay => isReplay,
                        PlayFlag.IsTriggered => false,
                        _ => false
                    };
                    break;
                case BoolConstOp bc:
                    values[bc.Result.Name] = bc.Value;
                    break;
                case BoolCombineOp bco:
                {
                    var l = (bool)values.GetValueOrDefault(bco.Left.Name, false)!;
                    var r = bco.Right is not null && (bool)values.GetValueOrDefault(bco.Right.Name, false)!;
                    values[bco.Result.Name] = bco.Kind switch
                    {
                        BoolOpKind.And => l && r,
                        BoolOpKind.Or => l || r,
                        BoolOpKind.Not => !l,
                        _ => false
                    };
                    break;
                }
                case FilterZoneOp fz:
                    values[fz.Result.Name] = GetPileCards(owner, fz.Zone)
                        .Where(c => MatchesPredicate(c, fz.PredicateId))
                        .ToList();
                    break;

                case CheckCardOp chk:
                    values[chk.Result.Name] = values.GetValueOrDefault(chk.Card.Name) is CardModel cm
                        && MatchesPredicate(cm, chk.PredicateId);
                    break;
                case CountBagOp cb:
                    values[cb.Result.Name] = AsCardList(values.GetValueOrDefault(cb.Bag.Name)).Count;
                    break;
                case QueryResourceOp qr:
                    values[qr.Result.Name] = QueryResource(owner, qr.ResourceId);
                    break;
                case QueryCounterOp qc:
                    values[qc.Result.Name] = QueryCounter(owner, combatState, qc.CounterId, values);
                    break;
                case QueryPowerOp qp:
                {
                    var actor = ResolveActors(qp.Target, owner, combatState, values).FirstOrDefault();
                    values[qp.Result.Name] = actor is null ? 0 : QueryPowerAmount(actor, qp.PowerId);
                    break;
                }
                case HasOrbOp ho:
                    values[ho.Result.Name] = HasOrb(owner, ho.OrbId);
                    break;
                case AddIntOp ai:
                    values[ai.Result.Name] = EvalStaticInt(ai.Left, values) + EvalStaticInt(ai.Right, values);
                    break;

                case SubIntOp si:
                    values[si.Result.Name] = EvalStaticInt(si.Left, values) - EvalStaticInt(si.Right, values);
                    break;
                case CompareIntOp ci:
                {
                    var l = EvalStaticInt(ci.Left, values);
                    var r = EvalStaticInt(ci.Right, values);
                    values[ci.Result.Name] = EvaluateComparison(l, ci.Op, r);
                    break;
                }
                case RequireResourceOp rr:
                    // Standard Energy/Star costs are checked directly by STS2 EnergyCost/CanonicalStarCost pipeline.
                    values[rr.Result.Name] = rr.ResourceId is "energy" or "star"
                        || QueryResource(owner, rr.ResourceId) >= EvalStaticInt(rr.Amount, values);
                    break;
                case RequireGateOp rg:
                    if (rg.Condition.Name is not ("%pre_can_energy" or "%pre_can_star" or "%pre_unplayable")
                        && !(bool)values.GetValueOrDefault(rg.Condition.Name, false)!)
                    {
                        return false;
                    }
                    break;
                case IfOp ifOp:
                {
                    var cond = (bool)values.GetValueOrDefault(ifOp.Condition.Name, false)!;
                    var sub = cond ? ifOp.Then : ifOp.Else;
                    if (sub is not null && !EvaluatePreludeRegion(owner, combatState, sourceCard, sub,
                        new Dictionary<string, object?>(values, StringComparer.Ordinal), isAutoPlay, isReplay))
                    {
                        return false;
                    }
                    break;
                }
            }
        }
        return true;
    }

    private static async Task ResolvePrePlayCostsAsync(
        Player owner,
        ICombatState combatState,
        SsaCardModel cardModel,
        SsaCard ssaCard,
        Dictionary<string, object?> values,
        bool isAutoPlay,
        bool isReplay)
    {
        if (ssaCard.Shell.PrePlayCosts is not { Count: > 0 } specs) return;

        var commitSnapshot = isReplay ? cardModel.LastSeriesPrePlayCommit : new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var spec in specs)
        {
            if (isReplay && spec.InheritBoundValuesOnReplay && commitSnapshot is not null)
            {
                if (!string.IsNullOrEmpty(spec.BoundActivatedVar) && commitSnapshot.TryGetValue(spec.BoundActivatedVar, out var actVal))
                    values[spec.BoundActivatedVar] = actVal;
                if (!string.IsNullOrEmpty(spec.BoundAmountVar) && commitSnapshot.TryGetValue(spec.BoundAmountVar, out var amtVal))
                    values[spec.BoundAmountVar] = amtVal;
                if (commitSnapshot.TryGetValue($"%pre_x_spent_{spec.ResourceId}", out var preSpent))
                    values[$"%pre_x_spent_{spec.ResourceId}"] = preSpent;
                continue;
            }

            if ((isAutoPlay && spec.BypassOnAutoPlay) || (isReplay && spec.BypassOnReplay))
            {
                if (!string.IsNullOrEmpty(spec.BoundActivatedVar))
                    values[spec.BoundActivatedVar] = true;
                if (spec.Kind == PrePlayCostKind.SpendAllX && !string.IsNullOrEmpty(spec.BoundAmountVar))
                {
                    var availX = QueryResource(owner, spec.ResourceId);
                    var modX = ApplyResourceXModifiers(owner, combatState, cardModel, spec.ResourceId, availX, applySts2Hook: true);
                    values[spec.BoundAmountVar] = modX;
                    values[$"%pre_x_spent_{spec.ResourceId}"] = modX;
                }
                continue;
            }

            if (spec.Kind == PrePlayCostKind.FixedGate)
            {
                var avail = QueryResource(owner, spec.ResourceId);
                var ok = spec.FixedAmount <= 0 || avail >= spec.FixedAmount;
                if (ok && spec.FixedAmount > 0 && spec.ResourceId != "energy")
                    await SpendResourceDirectAsync(new ThrowingPlayerChoiceContext(), owner, spec.ResourceId, spec.FixedAmount, cardModel, null);
                if (!string.IsNullOrEmpty(spec.BoundActivatedVar))
                {
                    values[spec.BoundActivatedVar] = ok;
                    commitSnapshot![spec.BoundActivatedVar] = ok;
                }
                if (!string.IsNullOrEmpty(spec.BoundAmountVar))
                {
                    var boundAmt = ok ? spec.FixedAmount : 0;
                    values[spec.BoundAmountVar] = boundAmt;
                    commitSnapshot![spec.BoundAmountVar] = boundAmt;
                }
            }
            else if (spec.Kind == PrePlayCostKind.SpendAllX)
            {
                var avail = QueryResource(owner, spec.ResourceId);
                if (spec.ResourceId == "star" && avail > 0)
                    await PlayerCmd.SetStars(0m, owner);
                else if (spec.ResourceId == "energy" && avail > 0)
                    await PlayerCmd.SetEnergy(0m, owner);
                else if (avail > 0)
                    await SpendResourceDirectAsync(new ThrowingPlayerChoiceContext(), owner, spec.ResourceId, avail, cardModel, null);
                var finalX = ApplyResourceXModifiers(
                    owner, combatState, cardModel, spec.ResourceId, avail,
                    applySts2Hook: spec.ResourceId is not ("energy" or "star"));
                values[$"%pre_x_spent_{spec.ResourceId}"] = finalX;
                commitSnapshot![$"%pre_x_spent_{spec.ResourceId}"] = finalX;
                if (!string.IsNullOrEmpty(spec.BoundActivatedVar))
                {
                    values[spec.BoundActivatedVar] = true;
                    commitSnapshot[spec.BoundActivatedVar] = true;
                }
                if (!string.IsNullOrEmpty(spec.BoundAmountVar))
                {
                    values[spec.BoundAmountVar] = finalX;
                    commitSnapshot[spec.BoundAmountVar] = finalX;
                }
            }
        }

        if (!isReplay)
            cardModel.LastSeriesPrePlayCommit = commitSnapshot;
    }

    private static async Task<object?> ExecuteRegionAsync(
        Player owner,
        ICombatState combatState,
        SsaCardModel sourceCard,
        SsaCard sourceSsaCard,
        SsaRegion region,
        Dictionary<string, object?> values,
        PlayerChoiceContext choiceContext,
        CardPlay? cardPlay,
        bool suppressPreludeEnergySpend,
        bool isAutoPlay,
        bool isReplay,
        SsaEventPower? selfPower = null)
    {
        object? yielded = null;

        for (var opIndex = 0; opIndex < region.Operations.Count; opIndex++)
        {
            var op = region.Operations[opIndex];
            switch (op)
            {
                case QueryStatOp q:
                    values[q.Result.Name] = EvaluateQueryStat(owner, combatState, q, values);
                    break;

                case QueryResourceOp qr:
                    values[qr.Result.Name] = QueryResource(owner, qr.ResourceId);
                    break;

                case QueryPowerOp qp:
                {
                    var actor = ResolveActors(qp.Target, owner, combatState, values).FirstOrDefault();
                    values[qp.Result.Name] = actor is null ? 0 : QueryPowerAmount(actor, qp.PowerId);
                    break;
                }

                case QueryCounterOp qc:
                    values[qc.Result.Name] = QueryCounter(owner, combatState, qc.CounterId, values);
                    break;

                case AddIntOp ai:
                    values[ai.Result.Name] = EvalStaticInt(ai.Left, values) + EvalStaticInt(ai.Right, values);
                    break;

                case SubIntOp si:
                    values[si.Result.Name] = EvalStaticInt(si.Left, values) - EvalStaticInt(si.Right, values);
                    break;

                case RequireResourceOp rr:
                    values[rr.Result.Name] = (suppressPreludeEnergySpend && rr.ResourceId is "energy" or "star")
                        || QueryResource(owner, rr.ResourceId) >= EvalStaticInt(rr.Amount, values);
                    break;

                case RequireGateOp:
                    // Playability gates have already been verified before OnPlay in live combat.
                    break;

                case SpendAllResourceOp sa:
                    if (suppressPreludeEnergySpend && sa.ResourceId == "energy")
                    {
                        values[sa.Result.Name] = values.GetValueOrDefault(SsaPrelude.EnergyXValue.Name, 0);
                    }
                    else if (suppressPreludeEnergySpend && sa.ResourceId == "star")
                    {
                        values[sa.Result.Name] = values.GetValueOrDefault(SsaPrelude.StarXValue.Name, 0);
                    }
                    else if (suppressPreludeEnergySpend && values.TryGetValue($"%pre_x_spent_{sa.ResourceId}", out var preX) && preX is int px)
                    {
                        values[sa.Result.Name] = px;
                    }
                    else if (sa.ResourceId == "star")
                    {
                        var stars = owner.PlayerCombatState?.Stars ?? 0;
                        await PlayerCmd.SetStars(0m, owner);
                        values[sa.Result.Name] = ApplyResourceXModifiers(owner, combatState, sourceCard, "star", stars, applySts2Hook: true);
                    }
                    else if (sa.ResourceId == "energy")
                    {
                        var energy = owner.PlayerCombatState?.Energy ?? 0;
                        await PlayerCmd.SetEnergy(0m, owner);
                        values[sa.Result.Name] = ApplyResourceXModifiers(owner, combatState, sourceCard, "energy", energy, applySts2Hook: true);
                    }
                    else
                    {
                        var avail = QueryResource(owner, sa.ResourceId);
                        var spent = avail > 0
                            ? await SpendResourceDirectAsync(choiceContext, owner, sa.ResourceId, avail, sourceCard, cardPlay)
                            : 0;
                        values[sa.Result.Name] = ApplyResourceXModifiers(owner, combatState, sourceCard, sa.ResourceId, spent, applySts2Hook: true);
                    }
                    break;

                case RatioScaleOp rs:
                {
                    var input = Convert.ToInt32(values.GetValueOrDefault(rs.Input.Name, 0));
                    values[rs.Result.Name] = rs.Divisor == 0 ? 0 : (input * rs.Multiplier) / rs.Divisor;
                    break;
                }

                case HasOrbOp ho:
                    values[ho.Result.Name] = HasOrb(owner, ho.OrbId);
                    break;

                case CompareIntOp ci:
                    values[ci.Result.Name] = EvaluateComparison(
                        EvalStaticInt(ci.Left, values), ci.Op, EvalStaticInt(ci.Right, values));
                    break;

                case QueryPlayFlagOp qpf:
                    values[qpf.Result.Name] = qpf.Flag switch
                    {
                        PlayFlag.IsAutoPlay => isAutoPlay,
                        PlayFlag.IsReplay => isReplay,
                        PlayFlag.IsTriggered => cardPlay is null,
                        _ => false
                    };
                    break;

                case BoolConstOp bc:
                    values[bc.Result.Name] = bc.Value;
                    break;

                case BoolCombineOp bco:
                {
                    var l = (bool)values.GetValueOrDefault(bco.Left.Name, false)!;
                    var r = bco.Right is not null && (bool)values.GetValueOrDefault(bco.Right.Name, false)!;
                    values[bco.Result.Name] = bco.Kind switch
                    {
                        BoolOpKind.And => l && r,
                        BoolOpKind.Or => l || r,
                        BoolOpKind.Not => !l,
                        _ => false
                    };
                    break;
                }

                case TrySpendResourceOp tsr:
                {
                    var amt = EvalStaticInt(tsr.Amount, values);
                    if (amt <= 0)
                    {
                        values[tsr.ActivatedResult.Name] = true;
                    }
                    else if (QueryResource(owner, tsr.ResourceId) >= amt)
                    {
                        await SpendResourceDirectAsync(choiceContext, owner, tsr.ResourceId, amt, sourceCard, cardPlay);
                        values[tsr.ActivatedResult.Name] = true;
                    }
                    else
                    {
                        values[tsr.ActivatedResult.Name] = false;
                    }
                    break;
                }

                case FilterZoneOp fz:
                    values[fz.Result.Name] = GetPileCards(owner, fz.Zone)
                        .Where(c => MatchesPredicate(c, fz.PredicateId))
                        .ToList();
                    break;

                case CheckCardOp chk:
                    values[chk.Result.Name] = values.GetValueOrDefault(chk.Card.Name) is CardModel cm
                        && MatchesPredicate(cm, chk.PredicateId);
                    break;

                case SelectCardsOp sc:
                    values[sc.Result.Name] = await SelectCardsAsync(
                        owner, sourceCard, sc, values, choiceContext, region.Operations, opIndex + 1);
                    break;

                case SampleZoneOp sz:
                {
                    var pool = GetPileCards(owner, sz.Zone).Where(c => MatchesPredicate(c, sz.PredicateId)).ToList();
                    var cnt = Math.Min(pool.Count, Math.Max(0, EvalStaticInt(sz.Count, values)));
                    var picked = new List<CardModel>(cnt);
                    var rng = owner.RunState.Rng.CombatCardSelection;
                    for (var k = 0; k < cnt && pool.Count > 0; k++)
                    {
                        var chosen = rng.NextItem(pool);
                        if (chosen is null) break;
                        picked.Add(chosen);
                        pool.Remove(chosen);
                    }
                    values[sz.Result.Name] = picked;
                    break;
                }

                case PeekZoneOp pz:
                {
                    var zoneCards = GetPileCards(owner, pz.Zone);
                    var cnt = Math.Min(zoneCards.Count, Math.Max(0, EvalStaticInt(pz.Count, values)));
                    values[pz.Result.Name] = pz.Edge == ZoneEdge.Bottom
                        ? zoneCards.TakeLast(cnt).ToList()
                        : zoneCards.Take(cnt).ToList();
                    break;
                }

                case SamplePoolOp sp:
                {
                    var cnt = Math.Max(0, EvalStaticInt(sp.Count, values));
                    var poolCards = ResolvePoolCandidates(owner, sp.PoolId)
                        .Where(c => MatchesPredicate(c, sp.PredicateId))
                        .ToList();
                    var generated = cnt == 0 || poolCards.Count == 0
                        ? []
                        : (cnt > 1
                            ? CardFactory.GetDistinctForCombat(owner, poolCards, cnt, owner.RunState.Rng.CombatCardGeneration)
                            : CardFactory.GetForCombat(owner, poolCards, cnt, owner.RunState.Rng.CombatCardGeneration)).ToList();
                    if (sp.Upgraded)
                        foreach (var card in generated.Where(card => card.IsUpgradable))
                            CardCmd.Upgrade(card);
                    values[sp.Result.Name] = generated;
                    break;
                }

                case SelectFromBagOp sfb:
                {
                    var pool = AsCardList(values.GetValueOrDefault(sfb.SourceBag.Name));
                    var cnt = Math.Max(0, EvalStaticInt(sfb.Count, values));
                    if (cnt == 0 || pool.Count == 0)
                    {
                        values[sfb.Result.Name] = new List<CardModel>();
                    }
                    else if (cnt >= pool.Count && !sfb.CanSkip)
                    {
                        values[sfb.Result.Name] = pool;
                    }
                    else if (cnt == 1 && pool.Count <= 3)
                    {
                        var chosen = await CardSelectCmd.FromChooseACardScreen(choiceContext, pool, owner, canSkip: sfb.CanSkip);
                        values[sfb.Result.Name] = chosen is not null ? [chosen] : new List<CardModel>();
                    }
                    else
                    {
                        var prompt = InferSelectionPrompt(sfb.Result.Name, region.Operations, opIndex + 1, isUpTo: false);
                        var maximum = Math.Min(cnt, pool.Count);
                        var prefs = new CardSelectorPrefs(prompt, sfb.CanSkip ? 0 : maximum, maximum);
                        values[sfb.Result.Name] = (await CardSelectCmd.FromSimpleGrid(choiceContext, pool, owner, prefs)).ToList();
                    }
                    break;
                }

                case InstantiateTokenOp tk:
                    values[tk.Result.Name] = InstantiateTokens(owner, combatState, tk, values);
                    break;

                case CloneCardOp cl:
                {
                    var copies = Math.Max(0, EvalStaticInt(cl.Copies, values));
                    var sources = AsCardList(values.GetValueOrDefault(cl.SourceCardOrBag.Name));
                    var clones = new List<CardModel>();
                    foreach (var src in sources)
                    {
                        for (var k = 0; k < copies; k++)
                            clones.Add(src.Pile is { IsCombatPile: true } ? src.CreateClone() : combatState.CreateCard(src.CanonicalInstance, owner));
                    }
                    values[cl.Result.Name] = clones;
                    break;
                }

                case CountBagOp cb:
                    values[cb.Result.Name] = AsCardList(values.GetValueOrDefault(cb.Bag.Name)).Count;
                    break;

                case DealDamageOp dd:
                    await ExecuteDealDamageAsync(owner, combatState, sourceCard, dd, values, choiceContext, cardPlay);
                    break;

                case GainBlockOp gb:
                    await ExecuteGainBlockAsync(owner, combatState, gb, values, cardPlay);
                    break;

                case DrawCardsOp dr:
                {
                    var cnt = Math.Max(0, EvalStaticInt(dr.Count, values));
                    var drawn = cnt == 0
                        ? []
                        : (await CardPileCmd.Draw(choiceContext, cnt, owner)).ToList();
                    if (dr.DrawnResult is not null)
                        values[dr.DrawnResult.Name] = drawn;
                    break;
                }

                case DrawUntilOp du:
                {
                    var drawn = new List<CardModel>();
                    while (du.MaxSafetyLimit is not { } limit || drawn.Count < limit)
                    {
                        var next = await CardPileCmd.Draw(choiceContext, owner);
                        if (next is null) break;
                        drawn.Add(next);
                        if (MatchesPredicate(next, du.PredicateId)
                            || (du.MaxSafetyLimit is null && owner.PlayerCombatState?.Hand.Cards.Count >= CardPile.MaxCardsInHand))
                            break;
                    }
                    if (du.DrawnResult is not null)
                        values[du.DrawnResult.Name] = drawn;
                    break;
                }

                case DiscardCardsOp di:
                {
                    var cards = AsCardList(values.GetValueOrDefault(di.Cards.Name));
                    if (cards.Count > 0)
                        await CardCmd.Discard(choiceContext, cards);
                    if (di.DiscardedResult is not null)
                        values[di.DiscardedResult.Name] = cards;
                    break;
                }

                case ExhaustCardsOp ex:
                {
                    var cards = AsCardList(values.GetValueOrDefault(ex.Cards.Name));
                    foreach (var c in cards)
                        await CardCmd.Exhaust(choiceContext, c);
                    if (ex.ExhaustedResult is not null)
                        values[ex.ExhaustedResult.Name] = cards;
                    break;
                }

                case MoveCardsOp mv:
                {
                    var destPile = ToStsPileType(mv.Destination);
                    CardPilePosition? explicitPos = mv.DestinationPosition switch
                    {
                        ZoneEdge.Top => CardPilePosition.Top,
                        ZoneEdge.Bottom => CardPilePosition.Bottom,
                        _ => null
                    };
                    var previewAdds = new List<CardPileAddResult>();
                    foreach (var c in AsCardList(values.GetValueOrDefault(mv.Cards.Name)))
                    {
                        if (c == sourceCard && mv.ExplicitSource == ZoneId.Play && mv.Cards.Name == "%self")
                            continue; // Post-play %self relocation is resolved cleanly via CardModel.ModifyCardPlayResultLocation.
                        if (c.Pile is null)
                        {
                            var res = explicitPos is { } pos
                                ? await CardPileCmd.AddGeneratedCardToCombat(c, destPile, owner, pos)
                                : await CardPileCmd.AddGeneratedCardToCombat(c, destPile, owner);
                            if (res.success && destPile is PileType.Draw or PileType.Discard or PileType.Exhaust)
                                previewAdds.Add(res);
                        }
                        else if (c.Pile.Type != destPile)
                        {
                            if (explicitPos is { } pos)
                                await CardPileCmd.Add(c, destPile, pos, sourceCard);
                            else
                                await CardPileCmd.Add(c, destPile);
                        }
                    }
                    if (previewAdds.Count > 0)
                    {
                        var style = previewAdds.Count <= 5 ? CardPreviewStyle.HorizontalLayout : CardPreviewStyle.MessyLayout;
                        CardCmd.PreviewCardPileAdd(previewAdds, 1.0f, style);
                        await Cmd.Wait(0.45f);
                    }
                    break;
                }

                case UpgradeCardsOp up:
                {
                    var upgradable = AsCardList(values.GetValueOrDefault(up.Cards.Name))
                        .Where(c => c.IsUpgradable)
                        .ToList();
                    if (upgradable.Count > 0)
                        CardCmd.Upgrade(upgradable, CardPreviewStyle.HorizontalLayout);
                    break;
                }

                case TransformCardsOp tc:
                {
                    var cards = AsCardList(values.GetValueOrDefault(tc.Cards.Name));
                    var targetRefs = tc.TargetCardOrBag is null
                        ? null
                        : (tc.TargetCardOrBag.Name == "%self"
                            ? [sourceCard]
                            : AsCardList(values.GetValueOrDefault(tc.TargetCardOrBag.Name)));
                    var transformed = new List<CardModel>(cards.Count);
                    for (var ci = 0; ci < cards.Count; ci++)
                    {
                        var c = cards[ci];
                        CardModel replacement;
                        if (targetRefs is { Count: > 0 })
                        {
                            var tmpl = targetRefs[ci % targetRefs.Count];
                            replacement = tmpl.Pile is { IsCombatPile: true } || tmpl == sourceCard
                                ? tmpl.CreateClone()
                                : combatState.CreateCard(tmpl.CanonicalInstance, owner);
                        }
                        else
                        {
                            replacement = CreateTokenCard(owner, combatState, tc.TokenId);
                        }
                        await CardCmd.Transform(c, replacement);
                        transformed.Add(replacement);
                    }
                    if (tc.TransformedResult is not null)
                        values[tc.TransformedResult.Name] = transformed;
                    break;
                }

                case ModifyCardOp mc:
                {
                    var amt = EvalStaticInt(mc.Amount, values);
                    foreach (var c in AsCardList(values.GetValueOrDefault(mc.CardOrBag.Name)))
                        ApplyCombatCardModification(c, mc.Kind, amt, mc.Lifetime);
                    break;
                }

                case ModifyPowerOp mp:
                    await ExecuteModifyPowerAsync(owner, combatState, sourceCard, mp, values, choiceContext);
                    break;

                case GainResourceOp gr:
                    await GainResourceDirectAsync(choiceContext, owner, gr.ResourceId, EvalStaticInt(gr.Amount, values), sourceCard);
                    break;

                case SpendResourceOp sr:
                    if (suppressPreludeEnergySpend && sr.ResourceId is "energy" or "star")
                    {
                        if (sr.PaidResult is not null)
                            values[sr.PaidResult.Name] = EvalStaticInt(sr.Amount, values);
                    }
                    else
                    {
                        var amt = Math.Max(0, EvalStaticInt(sr.Amount, values));
                        var paid = await SpendResourceDirectAsync(choiceContext, owner, sr.ResourceId, amt, sourceCard, cardPlay);
                        if (sr.PaidResult is not null)
                            values[sr.PaidResult.Name] = paid;
                    }
                    break;

                case ApplyRuleOp ar:
                {
                    var amt = ar.Amount is null ? 1 : EvalStaticInt(ar.Amount, values);
                    if (RuleRuntimes.TryGetValue(ar.RuleId, out var ruleRt) && ruleRt.ApplyAsync is not null)
                    {
                        await ruleRt.ApplyAsync(choiceContext, owner, amt, sourceCard);
                        break;
                    }
                    switch (ar.RuleId)
                    {
                        case "ironclad_corruption":
                            await PowerCmd.Apply<CorruptionPower>(choiceContext, owner.Creature, 1m, owner.Creature, sourceCard);
                            break;
                        case "regent_void_form":
                            if (amt > 0)
                                await PowerCmd.Apply<VoidFormPower>(choiceContext, owner.Creature, amt, owner.Creature, sourceCard);
                            break;
                        case "ironclad_replay_next_attacks":
                            if (amt > 0)
                                await PowerCmd.Apply<OneTwoPunchPower>(choiceContext, owner.Creature, amt, owner.Creature, sourceCard);
                            break;
                        case "silent_poison_extra_triggers":
                            await PowerCmd.Apply<AccelerantPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "silent_shiv_bonus_damage":
                            await PowerCmd.Apply<AccuracyPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "silent_shivs_hit_all":
                            await PowerCmd.Apply<FanOfKnivesPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "silent_well_laid_plans":
                            await PowerCmd.Apply<WellLaidPlansPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "defect_buffer":
                            await PowerCmd.Apply<BufferPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "defect_signal_boost":
                            await PowerCmd.Apply<SignalBoostPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "necro_calcify":
                            await PowerCmd.Apply<CalcifyPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "regent_sovereign_blade_all":
                            await PowerCmd.Apply<SeekingEdgePower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "regent_sovereign_blade_block":
                            await PowerCmd.Apply<ParryPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "regent_sovereign_blade_replay":
                            await PowerCmd.Apply<SwordSagePower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "retain_hand_this_turn":
                            await PowerCmd.Apply<RetainHandPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "keep_block_next_turn":
                            await PowerCmd.Apply<BlurPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "silent_played_skills_gain_sly":
                            await PowerCmd.Apply<MasterPlannerPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "silent_replay_next_skills":
                            await PowerCmd.Apply<BurstPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "silent_double_block_this_turn":
                            await PowerCmd.Apply<ShadowmeldPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "silent_double_attack_next_turn":
                            await PowerCmd.Apply<ShadowStepPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "colorless_die_on_unblocked_attack":
                            await PowerCmd.Apply<TheGambitPower>(choiceContext, owner.Creature, 1m, owner.Creature, sourceCard);
                            break;
                        case "necro_forbidden_grimoire":
                            await PowerCmd.Apply<ForbiddenGrimoirePower>(choiceContext, owner.Creature, 1m, owner.Creature, sourceCard);
                            break;
                        case "regent_royalties_gold":
                            await PowerCmd.Apply<RoyaltiesPower>(choiceContext, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        case "silent_add_card_reward":
                            if (combatState.RunState.CurrentRoom is CombatRoom combatRoom)
                            {
                                combatRoom.AddExtraReward(owner, new CardReward(CardCreationOptions.ForRoom(owner, combatRoom.RoomType), 3, owner));
                                await PowerCmd.Apply<TheHuntPower>(choiceContext, owner.Creature, 1m, owner.Creature, sourceCard);
                            }
                            break;
                        case "silent_pinpoint_cost_per_skill":
                            // Evaluated dynamically while in hand via SsaCardModel.TryModifyEnergyCostInCombat.
                            break;
                        default:
                        {
                            var rulePower = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                            var lifetime = RuleRuntimes.TryGetValue(ar.RuleId, out var rtMeta)
                                ? rtMeta.Lifetime
                                : EventLifetime.Combat;
                            rulePower.ConfigureRule(sourceCard, sourceSsaCard, ar.RuleId, amt, lifetime);
                            await PowerCmd.Apply(choiceContext, rulePower, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                            break;
                        }
                    }
                    break;
                }

                case ModifyCardCostRuleOp mcRule:
                {
                    var newCost = EvalStaticInt(mcRule.NewCost, values);
                    int? maxCnt = mcRule.MaxCount is null ? null : Math.Max(0, EvalStaticInt(mcRule.MaxCount, values));
                    if (maxCnt is <= 0)
                        break;
                    if (mcRule.HandOrPlayOnly && mcRule.Lifetime == EventLifetime.Combat && newCost == 0 && maxCnt is { } charges)
                    {
                        switch (mcRule.PredicateId)
                        {
                            case "attack":
                                await PowerCmd.Apply<FreeAttackPower>(choiceContext, owner.Creature, charges, owner.Creature, sourceCard);
                                continue;
                            case "skill":
                                await PowerCmd.Apply<FreeSkillPower>(choiceContext, owner.Creature, charges, owner.Creature, sourceCard);
                                continue;
                            case "power":
                                await PowerCmd.Apply<FreePowerPower>(choiceContext, owner.Creature, charges, owner.Creature, sourceCard);
                                continue;
                            case "ethereal":
                                await PowerCmd.Apply<VeilpiercerPower>(choiceContext, owner.Creature, charges, owner.Creature, sourceCard);
                                continue;
                        }
                    }
                    var pwr = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    var displayAmt = pwr.ConfigureCostRule(sourceCard, sourceSsaCard, mcRule.PredicateId, newCost, mcRule.Lifetime, maxCnt, mcRule.HandOrPlayOnly);
                    await PowerCmd.Apply(choiceContext, pwr, owner.Creature, displayAmt, owner.Creature, sourceCard);
                    break;
                }

                case DamageMultiplierRuleOp dmgRule:
                {
                    var pwr = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    var pct = EvalStaticInt(dmgRule.PercentDelta, values);
                    var displayAmt = pwr.ConfigureDamageRule(sourceCard, sourceSsaCard, dmgRule.Side, dmgRule.ActorConditionId, pct, dmgRule.Lifetime);
                    await PowerCmd.Apply(choiceContext, pwr, owner.Creature, displayAmt, owner.Creature, sourceCard);
                    break;
                }

                case TurnActionLimitOp limRule:
                {
                    var pwr = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    var max = Math.Max(0, EvalStaticInt(limRule.MaxRemaining, values));
                    var displayAmt = pwr.ConfigureTurnActionLimit(sourceCard, sourceSsaCard, limRule.Action, max, limRule.Lifetime);
                    await PowerCmd.Apply(choiceContext, pwr, owner.Creature, displayAmt, owner.Creature, sourceCard);
                    break;
                }

                case TurnCardMultiplierOp ordRule:
                {
                    var pwr = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    var pct = EvalStaticInt(ordRule.PercentDelta, values);
                    var maxCards = Math.Max(1, EvalStaticInt(ordRule.MaxCardsPerTurn, values));
                    var displayAmt = pwr.ConfigureTurnCardMultiplier(sourceCard, sourceSsaCard, ordRule.Stat, ordRule.PredicateId, pct, maxCards, ordRule.Lifetime);
                    await PowerCmd.Apply(choiceContext, pwr, owner.Creature, displayAmt, owner.Creature, sourceCard);
                    break;
                }

                case ChannelOrbOp ch:
                    await ChannelOrbsAsync(choiceContext, owner, ch.OrbId, Math.Max(0, EvalStaticInt(ch.Count, values)));
                    break;

                case EvokeOrbOp evOrb:
                {
                    var times = Math.Max(0, EvalStaticInt(evOrb.Times, values));
                    if (evOrb.ScopeId == "leftmost")
                    {
                        for (var k = 0; k < times; k++)
                            await OrbCmd.EvokeNext(choiceContext, owner);
                    }
                    else if (evOrb.ScopeId == "all")
                    {
                        var orbCount = owner.PlayerCombatState?.OrbQueue.Orbs.Count ?? 0;
                        for (var r = 0; r < times; r++)
                        {
                            for (var k = 0; k < orbCount; k++)
                                await OrbCmd.EvokeNext(choiceContext, owner, dequeue: r == times - 1);
                        }
                    }
                    else
                    {
                        for (var k = 0; k < times; k++)
                            await OrbCmd.EvokeLast(choiceContext, owner);
                    }
                    break;
                }

                case TriggerOrbPassiveOp trOrb:
                {
                    var times = Math.Max(0, EvalStaticInt(trOrb.Times, values));
                    if (times > 0 && owner.PlayerCombatState is { } orbPcs)
                    {
                        var explicitTgt = trOrb.Target is not null
                            ? ResolveActors(trOrb.Target, owner, combatState, values).FirstOrDefault(e => e.IsAlive)
                            : null;
                        IReadOnlyList<OrbModel> targetOrbs = trOrb.ScopeId switch
                        {
                            "rightmost" => orbPcs.OrbQueue.Orbs is { Count: > 0 } ? [orbPcs.OrbQueue.Orbs[^1]] : [],
                            "all" => orbPcs.OrbQueue.Orbs.ToList(),
                            _ when OrbRuntimes.TryGetValue(trOrb.ScopeId, out var runtime) && runtime.MatchesOrb is { } matches =>
                                orbPcs.OrbQueue.Orbs.Where(matches).ToList(),
                            _ => []
                        };
                        foreach (var orb in targetOrbs)
                        {
                            var passiveTarget = explicitTgt is not null && OrbRuntimes.Values.Any(rt =>
                                rt.AcceptsPassiveTarget && rt.MatchesOrb?.Invoke(orb) == true) ? explicitTgt : null;
                            for (var k = 0; k < times; k++)
                                await OrbCmd.Passive(choiceContext, orb, passiveTarget);
                        }
                    }
                    break;
                }

                case AutoPlayFromDrawOp fromDraw:
                    await CardPileCmd.AutoPlayFromDrawPile(choiceContext, owner,
                        Math.Max(0, EvalStaticInt(fromDraw.Count, values)), CardPilePosition.Top, fromDraw.ForceExhaust);
                    break;

                case AutoPlayOp au:
                    foreach (var c in AsCardList(values.GetValueOrDefault(au.CardOrBag.Name)))
                    {
                        if (c == sourceCard && c.Pile?.Type == PileType.Play) continue;
                        // CardCmd chooses a random legal target when passed null, and consumes
                        // the target RNG only after checking the played card's own target type.
                        var autoTgt = au.Target is null or TargetExpr.RandomEnemy || c.TargetType is not (TargetType.AnyEnemy or TargetType.AnyAlly) ? null
                            : ResolveActors(au.Target, owner, combatState, values).FirstOrDefault(e => e.IsAlive);
                        await CardCmd.AutoPlay(choiceContext, c, autoTgt);
                    }
                    break;

                case ReplayCardOp rc:
                {
                    var times = Math.Max(0, EvalStaticInt(rc.ExtraTimes, values));
                    foreach (var c in AsCardList(values.GetValueOrDefault(rc.CardOrBag.Name)))
                    {
                        if (c == sourceCard) continue;
                        for (var k = 0; k < times; k++)
                        {
                            var randomEnemy = combatState.HittableEnemies.FirstOrDefault(e => e.IsAlive);
                            await CardCmd.AutoPlay(choiceContext, c, randomEnemy);
                        }
                    }
                    break;
                }

                case CallSnippetOp cs when SsaRunManager.Registry.Snippets.TryGetValue($"{cs.Namespace}:{cs.Opcode}", out var sn) && sn.CanLower:
                {
                    var lowered = sn.LowerToSsa(cs, (p, t) => new SsaValue($"%__rt_{_dynVarCounter++}_{p}", t), SsaRunManager.Registry);
                    yielded = await ExecuteRegionAsync(
                        owner, combatState, sourceCard, sourceSsaCard, new SsaRegion([], lowered),
                        values, choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower);
                    break;
                }

                case CustomOp cu when CustomOpExecutors.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var customExec):
                {
                    var ctx = new CustomOpSts2Context(
                        owner, combatState, sourceCard, sourceSsaCard, values, choiceContext, cardPlay,
                        r => ExecuteRegionAsync(
                            owner, combatState, sourceCard, sourceSsaCard, r,
                            new Dictionary<string, object?>(values, StringComparer.Ordinal),
                            choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower));
                    await customExec(cu, ctx);
                    break;
                }

                case CustomOp { Namespace: "sts2", Opcode: "vanilla_op" or "vanilla_dmg_op" } vop:
                    await ExecuteVanillaAtomicOpAsync(vop, owner, combatState, sourceCard, sourceSsaCard, values, choiceContext, cardPlay, selfPower);
                    break;

                case CustomOp { Namespace: "sts2", Opcode: "shoot_arrow" } sa:
                {
                    var dmg = Math.Max(0, EvalStaticInt(sa.IntArgs.GetValueOrDefault("damage", new IntExpr.Const(0)), values));
                    var hits = Math.Max(1, EvalStaticInt(sa.IntArgs.GetValueOrDefault("hits", new IntExpr.Const(1)), values));
                    var arrows = Math.Max(1, EvalStaticInt(sa.IntArgs.GetValueOrDefault("arrows", new IntExpr.Const(1)), values));
                    var tgtExpr = sa.TargetArgs is not null && sa.TargetArgs.TryGetValue("target", out var te)
                        ? te
                        : new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor));
                    var isAoe = tgtExpr is TargetExpr.AllEnemies;
                    var totalUnblocked = 0;
                    var anyShotSucceeded = false;

                    for (var arrowIdx = 0; arrowIdx < arrows; arrowIdx++)
                    {
                        var impaleTarget = isAoe
                            ? combatState.HittableEnemies.FirstOrDefault(e => e.IsAlive)
                            : (ResolveActors(tgtExpr, owner, combatState, values).FirstOrDefault(e => e.IsAlive)
                               ?? combatState.HittableEnemies.FirstOrDefault(e => e.IsAlive));
                        if (impaleTarget is null) break;

                        var cmd = DamageCmd.Attack(dmg)
                            .FromCard(sourceCard, cardPlay)
                            .FromArrow()
                            .WithHitCount(hits)
                            .WithHitFx("vfx/vfx_attack_slash");
                        cmd = isAoe
                            ? cmd.TargetingAllOpponents(combatState)
                            : tgtExpr is TargetExpr.RandomEnemy
                                ? cmd.TargetingRandomOpponents(combatState)
                                : cmd.Targeting(impaleTarget);

                        var shotSucceeded = await ArrowCmd.ShootArrowAtTarget(
                            impaleTarget, owner, choiceContext, sourceCard,
                            async () => await cmd.Execute(choiceContext));

                        if (!shotSucceeded) break;
                        anyShotSucceeded = true;
                        totalUnblocked += cmd.Results.SelectMany(h => h).Sum(r => r.UnblockedDamage);
                    }

                    if (sa.Result is not null)
                        values[sa.Result.Name] = totalUnblocked;

                    if (anyShotSucceeded && sa.Regions is not null && sa.Regions.TryGetValue("follow_up", out var fu))
                    {
                        var subValues = new Dictionary<string, object?>(values, StringComparer.Ordinal);
                        await ExecuteRegionAsync(
                            owner, combatState, sourceCard, sourceSsaCard, fu,
                            subValues, choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower);
                    }
                    break;
                }

                case CustomOp { Namespace: "sts2", Opcode: "dislodge_arrows" } da:
                {
                    var tgtExpr = da.TargetArgs is not null && da.TargetArgs.TryGetValue("target", out var te)
                        ? te
                        : new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor));
                    var impaledTargets = ResolveActors(tgtExpr, owner, combatState, values)
                        .Where(e => e.IsAlive && ArrowCmd.CreatureIsImpaledByPlayersArrow(e, owner))
                        .ToList();
                    if (impaledTargets.Count > 0)
                    {
                        foreach (var target in impaledTargets)
                        {
                            while (ArrowCmd.CreatureIsImpaledByPlayersArrow(target, owner))
                                await ArrowCmd.DislodgeArrow(target, owner, choiceContext, sourceCard);
                        }
                        if (da.Regions is not null && da.Regions.TryGetValue("follow_up", out var fu))
                        {
                            var subValues = new Dictionary<string, object?>(values, StringComparer.Ordinal);
                            await ExecuteRegionAsync(
                                owner, combatState, sourceCard, sourceSsaCard, fu,
                                subValues, choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower);
                        }
                    }
                    break;
                }

                case IfOp ifOp:
                {
                    var cond = (bool)values.GetValueOrDefault(ifOp.Condition.Name, false)!;
                    var branch = cond ? ifOp.Then : ifOp.Else;
                    if (branch is not null)
                    {
                        var subValues = new Dictionary<string, object?>(values, StringComparer.Ordinal);
                        var res = await ExecuteRegionAsync(
                            owner, combatState, sourceCard, sourceSsaCard, branch,
                            subValues, choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower);
                        if (ifOp.Result is not null)
                            values[ifOp.Result.Name] = res;
                    }
                    break;
                }

                case RepeatOp rep:
                {
                    var times = Math.Max(0, EvalStaticInt(rep.Times, values));
                    for (var k = 0; k < times; k++)
                    {
                        var subValues = new Dictionary<string, object?>(values, StringComparer.Ordinal);
                        await ExecuteRegionAsync(
                            owner, combatState, sourceCard, sourceSsaCard, rep.Body,
                            subValues, choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower);
                    }
                    break;
                }

                case ForEachOp fe:
                {
                    var items = AsCardList(values.GetValueOrDefault(fe.Items.Name));
                    var paramName = fe.Body.Parameters[0].Name;
                    foreach (var item in items)
                    {
                        var subValues = new Dictionary<string, object?>(values, StringComparer.Ordinal)
                        {
                            [paramName] = item
                        };
                        await ExecuteRegionAsync(
                            owner, combatState, sourceCard, sourceSsaCard, fe.Body,
                            subValues, choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower);
                    }
                    break;
                }

                case ReadStateOp rs:
                    values[rs.Result.Name] = selfPower is not null && selfPower.InstanceState.TryGetValue(rs.SlotName, out var slotVal)
                        ? slotVal
                        : 0;
                    break;

                case WriteStateOp ws:
                    if (selfPower is not null)
                    {
                        selfPower.InstanceState[ws.SlotName] = EvalStaticInt(ws.Value, values);
                        selfPower.SyncExposedAmount();
                    }
                    break;

                case RemoveSelfPowerOp:
                    if (selfPower is not null)
                        await PowerCmd.Remove(selfPower);
                    break;

                case OnEventOp ev:
                {
                    if (ev.Algebra == PowerAlgebraKind.AdditiveGroup && ev.StateSlots is { Count: > 0 })
                    {
                        var existing = owner.Creature.Powers.OfType<SsaEventPower>().FirstOrDefault(p =>
                            p.SourceCard?.Shell.Id == sourceSsaCard.Shell.Id
                            && SsaOpInspector.CanMergeEventState(p.ListenerOp, p.CapturedValues, ev, values, cardPlay is not null));
                        if (existing is not null)
                        {
                            existing.MergeAdditiveState(ev, values);
                            break;
                        }
                    }

                    var evPower = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    var initialAmount = evPower.ConfigureEvent(sourceCard, sourceSsaCard, ev, values, cardPlay);
                    await PowerCmd.Apply(choiceContext, evPower, owner.Creature, initialAmount, owner.Creature, sourceCard);
                    break;
                }

                case YieldOp yo:
                    yielded = values.GetValueOrDefault(yo.Value.Name);
                    break;
            }
        }

        return yielded;
    }

    private static async Task ExecuteDealDamageAsync(
        Player owner,
        ICombatState combatState,
        SsaCardModel sourceCard,
        DealDamageOp dd,
        Dictionary<string, object?> values,
        PlayerChoiceContext choiceContext,
        CardPlay? cardPlay)
    {
        var amt = Math.Max(0, EvalStaticInt(dd.Amount, values));
        var hits = EvalStaticInt(dd.Hits, values);
        if (hits <= 0)
        {
            if (dd.DealtResult is not null) values[dd.DealtResult.Name] = 0;
            if (dd.FatalCountResult is not null) values[dd.FatalCountResult.Name] = 0;
            return;
        }

        if (dd.Props == SsaDamageProps.Unblockable)
        {
            var targets = ResolveActors(dd.Target, owner, combatState, values).Where(c => c.IsAlive).ToList();
            var total = 0;
            var killed = 0;
            for (var h = 0; h < hits; h++)
            {
                var results = await CreatureCmd.Damage(
                    choiceContext, targets, amt, ValueProp.Unblockable | ValueProp.Unpowered,
                    owner.Creature, sourceCard, cardPlay);
                foreach (var r in results)
                {
                    total += r.UnblockedDamage;
                    if (r.WasTargetKilled) killed++;
                }
            }
            if (dd.DealtResult is not null) values[dd.DealtResult.Name] = total;
            if (dd.FatalCountResult is not null) values[dd.FatalCountResult.Name] = killed;
            return;
        }

        var totalDealt = 0;
        var fatalCount = 0;
        if (dd.Target is TargetExpr.AllOtherEnemies)
        {
            var others = ResolveActors(dd.Target, owner, combatState, values).Where(e => e.IsAlive).ToList();
            foreach (var other in others)
            {
                var subCmd = DamageCmd.Attack(amt)
                    .FromCard(sourceCard, cardPlay)
                    .WithHitCount(hits)
                    .WithHitFx("vfx/vfx_attack_slash");
                if (dd.Props == SsaDamageProps.Unpowered)
                    subCmd = subCmd.Unpowered();
                await subCmd.Targeting(other).Execute(choiceContext);
                foreach (var hitResults in subCmd.Results)
                {
                    foreach (var r in hitResults)
                    {
                        totalDealt += r.UnblockedDamage;
                        if (r.WasTargetKilled) fatalCount++;
                    }
                }
            }
            if (dd.DealtResult is not null) values[dd.DealtResult.Name] = totalDealt;
            if (dd.FatalCountResult is not null) values[dd.FatalCountResult.Name] = fatalCount;
            return;
        }

        var cmd = DamageCmd.Attack(amt)
            .FromCard(sourceCard, cardPlay)
            .WithHitCount(hits)
            .WithHitFx("vfx/vfx_attack_slash");

        if (dd.Props == SsaDamageProps.Unpowered)
            cmd = cmd.Unpowered();

        switch (dd.Target)
        {
            case TargetExpr.AllEnemies:
                cmd = cmd.TargetingAllOpponents(combatState);
                break;
            case TargetExpr.RandomEnemy:
                cmd = cmd.TargetingRandomOpponents(combatState);
                break;
            default:
                var single = ResolveActors(dd.Target, owner, combatState, values).FirstOrDefault(e => e.IsAlive)
                    ?? combatState.HittableEnemies.FirstOrDefault(e => e.IsAlive);
                if (single is null)
                {
                    if (dd.DealtResult is not null) values[dd.DealtResult.Name] = 0;
                    if (dd.FatalCountResult is not null) values[dd.FatalCountResult.Name] = 0;
                    return;
                }
                cmd = cmd.Targeting(single);
                break;
        }

        await cmd.Execute(choiceContext);

        foreach (var hitResults in cmd.Results)
        {
            foreach (var r in hitResults)
            {
                totalDealt += r.UnblockedDamage;
                if (r.WasTargetKilled) fatalCount++;
            }
        }
        if (dd.DealtResult is not null) values[dd.DealtResult.Name] = totalDealt;
        if (dd.FatalCountResult is not null) values[dd.FatalCountResult.Name] = fatalCount;
        values["%__last_deal_damage_op"] = dd;
        values["%__last_deal_damage_fatal"] = fatalCount;
    }

    private static async Task ExecuteGainBlockAsync(
        Player owner,
        ICombatState combatState,
        GainBlockOp gb,
        Dictionary<string, object?> values,
        CardPlay? cardPlay)
    {
        var amt = Math.Max(0, EvalStaticInt(gb.Amount, values));
        var props = gb.Props == SsaDamageProps.Powered ? ValueProp.Move : ValueProp.Unpowered;
        var targets = ResolveActors(gb.Target, owner, combatState, values);
        var gained = 0;
        foreach (var actor in targets)
        {
            var before = actor.Block;
            await CreatureCmd.GainBlock(actor, amt, props, cardPlay);
            gained += Math.Max(0, actor.Block - before);
        }
        if (gb.GainedResult is not null)
            values[gb.GainedResult.Name] = gained;
    }

    private static async Task<List<CardModel>> SelectCardsAsync(
        Player owner,
        SsaCardModel sourceCard,
        SelectCardsOp sc,
        Dictionary<string, object?> values,
        PlayerChoiceContext choiceContext,
        IReadOnlyList<SsaOp> regionOps,
        int nextOpIndex)
    {
        if (sc is { Zone: ZoneId.Hand, Mode: SelectionMode.Exact, PredicateId: "upgradable", Count: IntExpr.Const { Value: 1 } })
            return await CardSelectCmd.FromHandForUpgrade(choiceContext, owner, sourceCard) is { } upgrade ? [upgrade] : [];

        var pool = GetPileCards(owner, sc.Zone).Where(c => MatchesPredicate(c, sc.PredicateId)).ToList();
        if (pool.Count == 0 || sc.Mode == SelectionMode.All)
            return pool;

        var maxCount = Math.Max(0, EvalStaticInt(sc.Count, values));
        if (maxCount == 0) return [];
        if (sc.Mode == SelectionMode.Exact && pool.Count <= maxCount)
            return pool;

        var minCount = sc.Mode == SelectionMode.UpTo ? 0 : Math.Min(pool.Count, maxCount);
        var prompt = InferSelectionPrompt(sc.Result.Name, regionOps, nextOpIndex, isUpTo: minCount == 0 && maxCount > 0);
        var prefs = new CardSelectorPrefs(prompt, minCount, maxCount);

        if (sc.Zone == ZoneId.Hand)
        {
            return (await CardSelectCmd.FromHand(
                choiceContext, owner, prefs, c => MatchesPredicate(c, sc.PredicateId), sourceCard)).ToList();
        }

        var pile = CardPile.Get(ToStsPileType(sc.Zone), owner);
        if (pile is null) return [];
        return (await CardSelectCmd.FromCombatPile(
            choiceContext, pile, owner, prefs, c => MatchesPredicate(c, sc.PredicateId))).ToList();
    }

    private static LocString InferSelectionPrompt(
        string selectedVarName,
        IReadOnlyList<SsaOp> ops,
        int startIndex,
        bool isUpTo)
    {
        EnsureCardSelectionPromptsInstalled();
        for (var i = startIndex; i < ops.Count; i++)
        {
            if (TryInferPromptFromOp(ops[i], selectedVarName, isUpTo, out var found))
                return found;
        }
        return new LocString("card_selection", isUpTo ? "SSA_SELECT_GENERIC_UPTO" : "SSA_SELECT_GENERIC");
    }

    private static bool TryInferPromptFromOp(SsaOp op, string varName, bool isUpTo, out LocString prompt)
    {
        switch (op)
        {
            case ExhaustCardsOp ex when ex.Cards.Name == varName:
                prompt = CardSelectorPrefs.ExhaustSelectionPrompt;
                return true;
            case DiscardCardsOp dc when dc.Cards.Name == varName:
                prompt = CardSelectorPrefs.DiscardSelectionPrompt;
                return true;
            case UpgradeCardsOp up when up.Cards.Name == varName:
                prompt = CardSelectorPrefs.UpgradeSelectionPrompt;
                return true;
            case TransformCardsOp tc when tc.Cards.Name == varName:
                prompt = CardSelectorPrefs.TransformSelectionPrompt;
                return true;
            case AutoPlayOp ap when ap.CardOrBag.Name == varName:
                prompt = new LocString("card_selection", isUpTo ? "SSA_SELECT_PLAY_UPTO" : "SSA_SELECT_PLAY");
                return true;
            case MoveCardsOp mv when mv.Cards.Name == varName:
                if (mv.Destination == ZoneId.Exhaust)
                {
                    prompt = CardSelectorPrefs.ExhaustSelectionPrompt;
                    return true;
                }
                var key = (mv.Destination, mv.DestinationPosition) switch
                {
                    (ZoneId.Hand, _) => "SSA_SELECT_HAND",
                    (ZoneId.Draw, ZoneEdge.Top) => "SSA_SELECT_DRAW_TOP",
                    (ZoneId.Draw, ZoneEdge.Bottom) => "SSA_SELECT_DRAW_BOTTOM",
                    (ZoneId.Draw, _) => "SSA_SELECT_DRAW",
                    (ZoneId.Discard, _) => "SSA_SELECT_DISCARD",
                    _ => "SSA_SELECT_GENERIC"
                };
                prompt = new LocString("card_selection", isUpTo ? key + "_UPTO" : key);
                return true;
            default:
                foreach (var (_, child) in op.ChildRegions())
                {
                    foreach (var childOp in child.Operations)
                    {
                        if (TryInferPromptFromOp(childOp, varName, isUpTo, out prompt))
                            return true;
                    }
                }
                prompt = default!;
                return false;
        }
    }

    private static void EnsureCardSelectionPromptsInstalled()
    {
        var table = LocManager.Instance?.GetTable("card_selection");
        if (table is null) return;
        var zh = LocManager.Instance?.Language is "zhs" or "zht";
        table.MergeWith(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SSA_SELECT_GENERIC"] = zh ? "选择{Amount}张牌。" : "Choose {Amount} card(s).",
            ["SSA_SELECT_GENERIC_UPTO"] = zh ? "选择最多{Amount}张牌。" : "Choose up to {Amount} card(s).",
            ["SSA_SELECT_HAND"] = zh ? "选择{Amount}张牌加入手牌。" : "Choose {Amount} card(s) to put into your Hand.",
            ["SSA_SELECT_HAND_UPTO"] = zh ? "选择最多{Amount}张牌加入手牌。" : "Choose up to {Amount} card(s) to put into your Hand.",
            ["SSA_SELECT_DRAW"] = zh ? "选择{Amount}张牌放入抽牌堆。" : "Choose {Amount} card(s) to put into your Draw Pile.",
            ["SSA_SELECT_DRAW_UPTO"] = zh ? "选择最多{Amount}张牌放入抽牌堆。" : "Choose up to {Amount} card(s) to put into your Draw Pile.",
            ["SSA_SELECT_DRAW_TOP"] = zh ? "选择{Amount}张牌放到抽牌堆顶。" : "Choose {Amount} card(s) to put on top of your Draw Pile.",
            ["SSA_SELECT_DRAW_TOP_UPTO"] = zh ? "选择最多{Amount}张牌放到抽牌堆顶。" : "Choose up to {Amount} card(s) to put on top of your Draw Pile.",
            ["SSA_SELECT_DRAW_BOTTOM"] = zh ? "选择{Amount}张牌放到抽牌堆底。" : "Choose {Amount} card(s) to put on the bottom of your Draw Pile.",
            ["SSA_SELECT_DRAW_BOTTOM_UPTO"] = zh ? "选择最多{Amount}张牌放到抽牌堆底。" : "Choose up to {Amount} card(s) to put on the bottom of your Draw Pile.",
            ["SSA_SELECT_DISCARD"] = zh ? "选择{Amount}张牌放入弃牌堆。" : "Choose {Amount} card(s) to put into your Discard Pile.",
            ["SSA_SELECT_DISCARD_UPTO"] = zh ? "选择最多{Amount}张牌放入弃牌堆。" : "Choose up to {Amount} card(s) to put into your Discard Pile.",
            ["SSA_SELECT_PLAY"] = zh ? "选择{Amount}张牌打出。" : "Choose {Amount} card(s) to play.",
            ["SSA_SELECT_PLAY_UPTO"] = zh ? "选择最多{Amount}张牌打出。" : "Choose up to {Amount} card(s) to play."
        });
    }

    private static CardModel CreateTokenCard(Player owner, ICombatState combatState, string tokenId)
    {
        if (TokenRuntimes.TryGetValue(tokenId, out var rt))
        {
            return rt.CreateInstance is not null
                ? rt.CreateInstance(owner, combatState)
                : combatState.CreateCard(rt.CanonicalCard(), owner);
        }
        var created = combatState.CreateCard(ResolveTokenCanonicalCard(tokenId), owner);
        if (string.Equals(tokenId, "ink_shiv", StringComparison.Ordinal))
            CardCmd.Enchant<Inky>(created, 1m);
        return created;
    }

    private static List<CardModel> InstantiateTokens(
        Player owner,
        ICombatState combatState,
        InstantiateTokenOp tk,
        Dictionary<string, object?> values)
    {
        var cnt = Math.Max(0, EvalStaticInt(tk.Count, values));
        var list = new List<CardModel>(cnt);
        for (var k = 0; k < cnt; k++)
        {
            var card = CreateTokenCard(owner, combatState, tk.TokenId);
            if (tk.Upgraded && card.IsUpgradable)
                CardCmd.Upgrade(card);
            if (!string.IsNullOrEmpty(tk.EnchantId) && EnchantRuntimes.TryGetValue(tk.EnchantId, out var encRt))
            {
                encRt.Apply(card, 1m);
            }
            else
            {
                switch (tk.EnchantId)
                {
                    case "sharp": CardCmd.Enchant<Sharp>(card, 1m); break;
                    case "glam": CardCmd.Enchant<Glam>(card, 1m); break;
                    case "sown": CardCmd.Enchant<Sown>(card, 1m); break;
                }
            }
            list.Add(card);
        }
        return list;
    }

    private static CardModel ResolveTokenCanonicalCard(string tokenId)
    {
        if (TokenRuntimes.TryGetValue(tokenId, out var rt))
            return rt.CanonicalCard();
        return tokenId switch
    {
        "shiv" or "ink_shiv" => ModelDb.Card<Shiv>(),
        "soul" => ModelDb.Card<Soul>(),
        "sweeping_gaze" => ModelDb.Card<SweepingGaze>(),
        "giant_rock" => ModelDb.Card<GiantRock>(),
        "fuel" => ModelDb.Card<Fuel>(),
        "luminesce" or "miracle" => ModelDb.Card<Luminesce>(),
        "sovereign_blade" => ModelDb.Card<SovereignBlade>(),
        "minion_strike" => ModelDb.Card<MinionStrike>(),
        "minion_dive_bomb" => ModelDb.Card<MinionDiveBomb>(),
        "minion_sacrifice" => ModelDb.Card<MinionSacrifice>(),
        "joy" => ModelDb.Card<Joy>(),
        "the_shot" => ModelDb.Card<TheShot>(),
        "sadness" => ModelDb.Card<Sadness>(),
        "wound" => ModelDb.Card<Wound>(),
        "burn" => ModelDb.Card<Burn>(),
        "dazed" => ModelDb.Card<Dazed>(),
        "void" => ModelDb.Card<MegaCrit.Sts2.Core.Models.Cards.Void>(),
        "slimed" => ModelDb.Card<Slimed>(),
        "debris" => ModelDb.Card<Debris>(),
        "curse_clumsy" => ModelDb.Card<Clumsy>(),
        "curse_decay" => ModelDb.Card<Decay>(),
        "curse_doubt" => ModelDb.Card<Doubt>(),
        "curse_injury" => ModelDb.Card<Injury>(),
        "curse_regret" => ModelDb.Card<Regret>(),
        "curse_shame" => ModelDb.Card<Shame>(),
        "curse_writhe" => ModelDb.Card<Writhe>(),
        "curse_bad_luck" => ModelDb.Card<BadLuck>(),
        "curse_debt" => ModelDb.Card<Debt>(),
        "curse_normality" => ModelDb.Card<Normality>(),
        _ => ModelDb.Card<GiantRock>()
        };
    }

    private static async Task ExecuteVanillaAtomicOpAsync(
        CustomOp op,
        Player owner,
        ICombatState combatState,
        SsaCardModel sourceCard,
        SsaCard sourceSsaCard,
        Dictionary<string, object?> values,
        PlayerChoiceContext choiceContext,
        CardPlay? cardPlay,
        SsaEventPower? selfPower = null)
    {
        var id = op.SymbolArgs.GetValueOrDefault("id", "");
        var amt = op.IntArgs.TryGetValue("amount", out var aExpr) ? EvalStaticInt(aExpr, values) : 1;
        Creature? tgt = null;
        if (op.TargetArgs is not null && op.TargetArgs.TryGetValue("target", out var te))
            tgt = ResolveActors(te, owner, combatState, values).FirstOrDefault(e => e.IsAlive);

        var aliveEnemies = combatState.HittableEnemies.Where(e => e.IsAlive).ToList();
        var pcs = owner.PlayerCombatState;
        var rng = owner.RunState.Rng.CombatCardSelection;

        switch (id)
        {
            case "lose_all_melodies":
                MelodyCmd.LoseAll(owner);
                break;
            case "end_turn":
                PlayerCmd.EndTurn(owner, canBackOut: false);
                break;
            case "remove_block_and_artifact":
                if (tgt is not null)
                {
                    if (tgt.Block > 0)
                        await CreatureCmd.LoseBlock(choiceContext, tgt, tgt.Block, owner.Creature);
                    if (tgt.GetPower<ArtifactPower>() is { } art)
                        await PowerCmd.Remove(art);
                }
                break;
            case "trigger_poison_now":
                foreach (var enemy in aliveEnemies)
                {
                    if (enemy.GetPower<PoisonPower>() is { Amount: > 0 } poison)
                        await poison.Trigger();
                }
                break;
            case "increase_same_card_damage":
            {
                var existing = owner.Creature.Powers.OfType<SsaEventPower>().FirstOrDefault(p =>
                    p.ActiveRuleId == "__same_card_dmg_boost" && p.SameCardId == sourceCard.Id);
                if (existing is not null)
                {
                    existing.MergeRuleAmount(Math.Max(1, amt));
                }
                else
                {
                    var boost = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    boost.ConfigureSameCardRule(sourceCard, sourceSsaCard, "__same_card_dmg_boost", sourceCard.Id, Math.Max(1, amt), PowerType.Buff);
                    await PowerCmd.Apply(choiceContext, boost, owner.Creature, Math.Max(1, amt), owner.Creature, sourceCard);
                }
                break;
            }
            case "shuffle_unexhausted_into_draw":
                if (pcs is not null)
                {
                    foreach (var c in pcs.Hand.Cards.ToList())
                        await CardPileCmd.Add(c, PileType.Draw, CardPilePosition.Random, sourceCard);
                    foreach (var c in pcs.DiscardPile.Cards.ToList())
                        await CardPileCmd.Add(c, PileType.Draw, CardPilePosition.Random, sourceCard);
                    await CardPileCmd.Shuffle(choiceContext, owner);
                }
                break;
            case "osty_damage":
                if (owner.IsOstyAlive && owner.Osty is not null && tgt is not null && amt > 0)
                    await DamageCmd.Attack(amt).FromOsty(owner.Osty, sourceCard, cardPlay).Targeting(tgt).Execute(choiceContext);
                break;
            case "osty_all_damage":
                if (owner.IsOstyAlive && owner.Osty is not null && amt > 0)
                    await DamageCmd.Attack(amt).FromOsty(owner.Osty, sourceCard, cardPlay).TargetingAllOpponents(combatState).Execute(choiceContext);
                break;
            case "kill_osty":
                if (owner.IsOstyAlive && owner.Osty is not null)
                    await CreatureCmd.Kill(owner.Osty, sourceCard);
                break;
            case "heal_osty":
                if (owner.IsOstyAlive && owner.Osty is not null && amt > 0)
                    await CreatureCmd.Heal(owner.Osty, amt);
                break;
            case "apply_doom_self":
                if (amt > 0)
                    await PowerCmd.Apply<DoomPower>(choiceContext, owner.Creature, amt, owner.Creature, sourceCard);
                break;
            case "double_vuln_weak":
                if (tgt is not null && amt > 0)
                    await PowerCmd.Apply<DebilitatePower>(choiceContext, tgt, amt, owner.Creature, sourceCard);
                break;
            case "double_same_card_damage":
            case "double_sovereign_blade_target":
            {
                if (tgt is null) break;
                var matchId = id == "double_sovereign_blade_target" ? ModelDb.Card<SovereignBlade>().Id : sourceCard.Id;
                var lifetime = id == "double_sovereign_blade_target" ? EventLifetime.ThisTurn : EventLifetime.Combat;
                var existing = tgt.Powers.OfType<SsaEventPower>().FirstOrDefault(p =>
                    p.ActiveRuleId == "__same_card_dmg_double" && p.SameCardId == matchId && p.RuleLifetime == lifetime);
                if (existing is not null)
                {
                    existing.MergeRuleAmount(1);
                }
                else
                {
                    var debuff = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    debuff.ConfigureSameCardRule(sourceCard, sourceSsaCard, "__same_card_dmg_double", matchId, 1, PowerType.Debuff, lifetime);
                    await PowerCmd.Apply(choiceContext, debuff, tgt, 1m, owner.Creature, sourceCard);
                }
                break;
            }
            case "copy_target_debuffs":
                if (tgt is not null)
                {
                    var debuffs = tgt.Powers.Where(p => p.Type == PowerType.Debuff && p.Amount > 0 && p is not SsaEventPower).ToList();
                    foreach (var other in aliveEnemies.Where(e => e != tgt))
                    {
                        foreach (var deb in debuffs)
                        {
                            var cloned = (PowerModel)deb.ToMutable();
                            await PowerCmd.Apply(choiceContext, cloned, other, deb.Amount, owner.Creature, sourceCard);
                        }
                    }
                }
                break;
            case "kill_enemies_at_doom_threshold":
            {
                var doomed = aliveEnemies.Where(e => e.GetPowerAmount<DoomPower>() >= e.CurrentHp && e.GetPowerAmount<DoomPower>() > 0).ToList();
                if (doomed.Count > 0)
                    await CreatureCmd.Kill(doomed, sourceCard);
                break;
            }
            case "reflect_blocked_damage_turn":
                await PowerCmd.Apply<ReflectPower>(choiceContext, owner.Creature, 1m, owner.Creature, sourceCard);
                break;
            case "procure_random_potion":
            {
                var pot = PotionFactory.CreateRandomPotionInCombat(owner, owner.RunState.Rng.CombatPotionGeneration);
                if (pot is not null)
                    await PotionCmd.TryToProcure(pot, owner);
                break;
            }
            case "oblivion_doom_per_play":
                if (tgt is not null && amt > 0)
                    await PowerCmd.Apply<OblivionPower>(choiceContext, tgt, amt, owner.Creature, sourceCard);
                break;
            case "strangle_lose_hp_per_play":
                if (tgt is not null && amt > 0)
                    await PowerCmd.Apply<StranglePower>(choiceContext, tgt, amt, owner.Creature, sourceCard);
                break;
            case "sic_em_osty_summon":
                if (tgt is not null && amt > 0)
                    await PowerCmd.Apply<SicEmPower>(choiceContext, tgt, amt, owner.Creature, sourceCard);
                break;
            case "increase_all_costs_turn":
                if (amt > 0)
                    await PowerCmd.Apply<BorrowedTimePower>(choiceContext, owner.Creature, amt, owner.Creature, sourceCard);
                break;
            case "no_block_from_cards":
                if (amt > 0)
                    await PowerCmd.Apply<NoBlockPower>(choiceContext, owner.Creature, amt, owner.Creature, sourceCard);
                break;
            case "next_turn_block_equal_current":
                if (owner.Creature.Block > 0)
                    await PowerCmd.Apply<BlockNextTurnPower>(choiceContext, owner.Creature, owner.Creature.Block, owner.Creature, sourceCard);
                break;
            case "lose_orb_slots":
                if (amt > 0)
                    OrbCmd.RemoveSlots(owner, amt);
                break;
            case "double_x_at_threshold":
                if (values.TryGetValue(SsaPrelude.EnergyXValue.Name, out var exObj) && exObj is int exVal && exVal >= amt)
                    values[SsaPrelude.EnergyXValue.Name] = exVal * 2;
                if (values.TryGetValue(SsaPrelude.StarXValue.Name, out var sxObj) && sxObj is int sxVal && sxVal >= amt)
                    values[SsaPrelude.StarXValue.Name] = sxVal * 2;
                break;
            case "repeat_area_on_kill":
                if (values.TryGetValue("%__last_deal_damage_op", out var ddObj) && ddObj is DealDamageOp lastDd
                    && values.TryGetValue("%__last_deal_damage_fatal", out var fkObj) && fkObj is int initialKills && initialKills > 0)
                {
                    var pending = initialKills;
                    var safety = 0;
                    while (pending > 0 && safety++ < 20 && combatState.HittableEnemies.Any(e => e.IsAlive))
                    {
                        pending--;
                        await ExecuteDealDamageAsync(owner, combatState, sourceCard, lastDd, values, choiceContext, cardPlay);
                        if (values.TryGetValue("%__last_deal_damage_fatal", out var moreObj) && moreObj is int moreKills && moreKills > 0)
                            pending += moreKills;
                    }
                }
                break;
            case "increase_this_card_block_run":
                if (amt > 0)
                    sourceCard.AddRunBonusBlock(amt);
                break;
            case "increase_this_card_damage_run":
                if (amt > 0)
                    sourceCard.AddRunBonusDamage(amt);
                break;
            case "fool_show_off_scaling":
            case "next_shot_kill_grants_run_aim":
                if (amt > 0)
                {
                    var showOff = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    var nextShot = id == "next_shot_kill_grants_run_aim";
                    showOff.ConfigureRule(sourceCard, sourceSsaCard, nextShot ? id : "__show_off_scaling",
                        amt, nextShot ? EventLifetime.Combat : EventLifetime.ThisTurn);
                    await PowerCmd.Apply(choiceContext, showOff, owner.Creature, amt, owner.Creature, sourceCard);
                }
                break;
            case "fool_enemy_shoot_dmg_up":
                if (tgt is not null && amt > 0)
                    await PowerCmd.Apply<DislikeYouPower>(choiceContext, tgt, amt, owner.Creature, sourceCard);
                break;
            case "fool_arrows_double_damage":
                await PowerCmd.Apply<HoningPower>(choiceContext, owner.Creature, 100m, owner.Creature, sourceCard);
                break;
            case "fool_next_shot_bonus_mult":
                await PowerCmd.Apply<QuietusPower>(choiceContext, owner.Creature, Math.Max(2, amt), owner.Creature, sourceCard);
                break;
            case "fool_impaled_bonus_pct":
                if (amt > 0)
                {
                    var impRule = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    var display = impRule.ConfigureDamageRule(sourceCard, sourceSsaCard, DamageSide.Outgoing, "impaled", amt, EventLifetime.Combat);
                    await PowerCmd.Apply(choiceContext, impRule, owner.Creature, display, owner.Creature, sourceCard);
                }
                break;
            case "fool_autoplay_lowest_hand":
                if (pcs is not null)
                {
                    var count = Math.Max(1, amt);
                    for (var i = 0; i < count; i++)
                    {
                        var lowestGroup = pcs.Hand.Cards
                            .Where(c => !c.Keywords.Contains(StsCardKeyword.Unplayable))
                            .GroupBy(c => !c.EnergyCost.CostsX ? c.EnergyCost.GetResolved() : 999999999)
                            .OrderBy(g => g.Key)
                            .FirstOrDefault();
                        if (lowestGroup is null) break;
                        var pick = rng.NextItem(lowestGroup);
                        if (pick is not null)
                            await CardCmd.AutoPlay(choiceContext, pick, null);
                    }
                }
                break;
            case "fool_scry_choose_discard":
                if (pcs is not null && amt > 0)
                {
                    var drawPile = pcs.DrawPile;
                    if (drawPile.Cards.Count == 0)
                    {
                        await CardPileCmd.ShuffleIfNecessary(choiceContext, owner);
                    }
                    else if (drawPile.Cards.Count < amt && pcs.DiscardPile.Cards.Any())
                    {
                        var alreadyInDraw = drawPile.Cards.ToList();
                        await CardPileCmd.Shuffle(choiceContext, owner);
                        await CardPileCmd.Add(alreadyInDraw.Where(c => c.Pile == drawPile).Reverse(), drawPile, CardPilePosition.Top, null, skipVisuals: true);
                    }
                    var topCards = drawPile.Cards.Take(amt).ToList();
                    if (topCards.Count > 0)
                    {
                        EnsureCardSelectionPromptsInstalled();
                        var prefs = new CardSelectorPrefs(new LocString("card_selection", "SSA_SELECT_HAND"), 1);
                        var picked = (await CardSelectCmd.FromCombatPile(choiceContext, drawPile, owner, prefs, topCards.Contains)).ToList();
                        foreach (var item in picked)
                            await CardPileCmd.Add(item, PileType.Hand);
                        await CardCmd.Discard(choiceContext, topCards.Except(picked).Where(c => c.Pile == drawPile));
                    }
                }
                break;
            case "fool_reclaim_spent_stretch":
                if (values.TryGetValue("%__play_start_stretch", out var startObj) && startObj is int startStretch)
                {
                    var spentStretch = Math.Max(0, startStretch - owner.Creature.GetPowerAmount<StretchPower>());
                    if (spentStretch > 0)
                        await PowerCmd.Apply<StretchPower>(choiceContext, owner.Creature, spentStretch, owner.Creature, sourceCard);
                }
                break;
            case "fool_double_if_impaled":
            case "fool_aim_multiplier":
            case "fool_if_dislodged_energy":
                // Handled via SsaCardModel hooks (ModifyDamageMultiplicative, ModifyDamageAdditive, AfterArrowDislodged).
                break;
        }
    }

    private static async Task ExecuteModifyPowerAsync(
        Player owner,
        ICombatState combatState,
        SsaCardModel sourceCard,
        ModifyPowerOp mp,
        Dictionary<string, object?> values,
        PlayerChoiceContext choiceContext)
    {
        var amt = EvalStaticInt(mp.Amount, values);
        if (amt == 0) return;
        var targets = ResolveActors(mp.Target, owner, combatState, values).Where(a => a.IsAlive).ToList();
        foreach (var target in targets)
        {
            if (PowerRuntimes.TryGetValue(mp.PowerId, out var powerRt))
            {
                await powerRt.ApplyAsync(choiceContext, target, amt, owner.Creature, sourceCard);
                continue;
            }
            switch (mp.PowerId)
            {
                case "strength" or "strength_gain":
                    await PowerCmd.Apply<StrengthPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "strength_this_turn":
                    await PowerCmd.Apply<SetupStrikePower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "strength_loss_this_turn":
                    await PowerCmd.Apply<ManglePower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "vigor":
                    await PowerCmd.Apply<VigorPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "dexterity":
                    await PowerCmd.Apply<DexterityPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "dexterity_this_turn":
                    if (amt > 0)
                    {
                        await PowerCmd.Apply<AnticipatePower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    }
                    else if (amt < 0)
                    {
                        await PowerCmd.Apply<DexterityPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                        var dexRestore = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                        dexRestore.ConfigureRule(sourceCard, sourceCard.CurrentSsaCard, "__temp_dex_loss", Math.Abs(amt), EventLifetime.ThisTurn, PowerType.Debuff);
                        await PowerCmd.Apply(choiceContext, dexRestore, target, Math.Abs(amt), owner.Creature, sourceCard);
                    }
                    break;
                case "thorns":
                    await PowerCmd.Apply<ThornsPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "thorns_this_turn":
                    await PowerCmd.Apply<ChoBarbsPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "plating":
                    await PowerCmd.Apply<PlatingPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "intangible":
                    await PowerCmd.Apply<IntangiblePower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "energy_next_turn":
                    await PowerCmd.Apply<EnergyNextTurnPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "draw_next_turn":
                    await PowerCmd.Apply<DrawCardsNextTurnPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "block_next_turn":
                    await PowerCmd.Apply<BlockNextTurnPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "star_next_turn":
                    await PowerCmd.Apply<StarNextTurnPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "focus_this_turn":
                    if (amt > 0)
                        await PowerCmd.Apply<SynchronizePower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    else if (amt < 0)
                        await PowerCmd.Apply<HyperbeamFocusDownPower>(choiceContext, target, Math.Abs(amt), owner.Creature, sourceCard);
                    break;
                case "stretch":
                    await PowerCmd.Apply<StretchPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "aim":
                    await PowerCmd.Apply<AimPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "focus":
                    await PowerCmd.Apply<FocusPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "doom":
                    await PowerCmd.Apply<DoomPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "impaled":
                    if (amt > 0)
                        await ArrowCmd.ShootArrowAtTarget(target, owner, choiceContext, sourceCard, () => Task.CompletedTask);
                    break;
                case "poison":
                    await PowerCmd.Apply<PoisonPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "vulnerable":
                    await PowerCmd.Apply<VulnerablePower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "weak":
                    await PowerCmd.Apply<WeakPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
            }
        }
    }

    private static async Task GainResourceDirectAsync(
        PlayerChoiceContext choiceContext,
        Player owner,
        string resourceId,
        int amount,
        CardModel? sourceCard = null)
    {
        if (amount <= 0) return;
        if (ResourceRuntimes.TryGetValue(resourceId, out var resRt))
        {
            await resRt.GainAsync(choiceContext, owner, amount, sourceCard);
            return;
        }
        switch (resourceId)
        {
            case "energy": await PlayerCmd.GainEnergy(amount, owner); break;
            case "star": await PlayerCmd.GainStars(amount, owner); break;
            case "gold": await PlayerCmd.GainGold(amount, owner); break;
            case "forge": await ForgeCmd.Forge(amount, owner, sourceCard); break;
            case "orb_slot": await OrbCmd.AddSlots(owner, amount); break;
            case "osty_summon":
                await CreatureCmd.TriggerAnim(
                    owner.Creature,
                    MegaCrit.Sts2.Core.Models.Characters.Necrobinder.GetSummonAnimIfApplicable(owner.Character),
                    MegaCrit.Sts2.Core.Models.Characters.Necrobinder.GetSummonDelayIfApplicable(owner.Character));
                await OstyCmd.Summon(choiceContext, owner, amount, sourceCard);
                break;
            case "arrow_slot":
                for (var k = 0; k < amount; k++)
                    ArrowCmd.GainArrowSlot(owner);
                break;
            case "max_hp": await CreatureCmd.GainMaxHp(owner.Creature, amount); break;
            case "hp": await CreatureCmd.Heal(owner.Creature, amount); break;
        }
    }

    private static async Task<int> SpendResourceDirectAsync(
        PlayerChoiceContext choiceContext,
        Player owner,
        string resourceId,
        int amount,
        CardModel? cardSource,
        CardPlay? cardPlay)
    {
        if (amount <= 0) return 0;
        if (ResourceRuntimes.TryGetValue(resourceId, out var resRt))
            return await resRt.SpendAsync(choiceContext, owner, amount, cardSource, cardPlay);
        switch (resourceId)
        {
            case "energy":
            {
                var paid = Math.Min(owner.PlayerCombatState?.Energy ?? 0, amount);
                if (paid > 0) await PlayerCmd.LoseEnergy(paid, owner);
                return paid;
            }
            case "star":
            {
                var paid = Math.Min(owner.PlayerCombatState?.Stars ?? 0, amount);
                if (paid > 0) await PlayerCmd.LoseStars(paid, owner);
                return paid;
            }
            case "gold":
            {
                var paid = Math.Min(owner.Gold, amount);
                if (paid > 0) await PlayerCmd.LoseGold(paid, owner);
                return paid;
            }
            case "max_hp":
            {
                await CreatureCmd.LoseMaxHp(choiceContext, owner.Creature, amount, cardSource);
                return amount;
            }
            case "hp":
            {
                var results = await CreatureCmd.Damage(
                    choiceContext, owner.Creature, amount, ValueProp.Unblockable | ValueProp.Unpowered,
                    owner.Creature, cardSource, cardPlay);
                return results.Sum(r => r.UnblockedDamage);
            }
            default:
                return 0;
        }
    }

    private static async Task ChannelOrbsAsync(PlayerChoiceContext choiceContext, Player owner, string orbId, int count)
    {
        for (var k = 0; k < count; k++)
        {
            if (OrbRuntimes.TryGetValue(orbId, out var orbRt))
                await orbRt.ChannelAsync(choiceContext, owner);
            else if (orbId == "random")
                await OrbCmd.Channel(choiceContext, OrbModel.GetRandomOrb(owner.RunState.Rng.CombatOrbGeneration).ToMutable(), owner);
        }
    }

    private static void ApplyCombatCardModification(CardModel card, CardModKind kind, int amount, CardModLifetime lifetime)
    {
        if (kind == CardModKind.AddReplay)
        {
            if (lifetime == CardModLifetime.ThisTurn)
                card.ExtraReplayThisTurn += amount;
            else
                card.BaseReplayCount += amount;
            return;
        }
        switch (kind)
        {
            case CardModKind.MakeFree:
                if (lifetime == CardModLifetime.ThisTurn) card.SetToFreeThisTurn();
                else card.SetToFreeThisCombat();
                return;
            case CardModKind.SetCost:
                if (lifetime == CardModLifetime.ThisTurn) card.EnergyCost.SetThisTurn(Math.Max(0, amount));
                else if (lifetime == CardModLifetime.UntilPlayed) card.EnergyCost.SetUntilPlayed(Math.Max(0, amount));
                else card.EnergyCost.SetThisCombat(Math.Max(0, amount));
                return;
            case CardModKind.CostDelta:
                if (lifetime == CardModLifetime.ThisTurn) card.EnergyCost.AddThisTurn(amount);
                else if (lifetime == CardModLifetime.UntilPlayed)
                {
                    if (!card.EnergyCost.CostsX) card.EnergyCost.AddUntilPlayed(amount);
                }
                else card.EnergyCost.AddThisCombat(amount);
                return;
        }

        if (card is SsaCardModel sc)
        {
            var cur = sc.CurrentSsaCard;
            var updated = cur;
            switch (kind)
            {
                case CardModKind.DamageDelta:
                    updated = cur with { Body = RewriteDamageDelta(cur.Body, amount) };
                    break;
                case CardModKind.BlockDelta:
                    updated = cur with { Body = RewriteBlockDelta(cur.Body, amount) };
                    break;
                case CardModKind.AddEthereal:
                    if (!cur.Shell.Keywords.Contains(StaticSingleAnthony.IR.CardKeyword.Retain)
                        && !cur.Shell.Keywords.Contains(StaticSingleAnthony.IR.CardKeyword.Ethereal))
                    {
                        updated = cur with
                        {
                            Shell = cur.Shell with { Keywords = [.. cur.Shell.Keywords, StaticSingleAnthony.IR.CardKeyword.Ethereal] }
                        };
                    }
                    if (!card.Keywords.Contains(StsCardKeyword.Retain))
                    {
                        CardCmd.ApplyKeyword(card, StsCardKeyword.Ethereal);
                        if (lifetime == CardModLifetime.ThisTurn)
                            sc.MarkSingleTurnEthereal();
                    }
                    break;
                case CardModKind.AddRetain:
                    if (!cur.Shell.Keywords.Contains(StaticSingleAnthony.IR.CardKeyword.Retain))
                    {
                        updated = cur with
                        {
                            Shell = cur.Shell with
                            {
                                Keywords = [.. cur.Shell.Keywords.Where(k => k != StaticSingleAnthony.IR.CardKeyword.Ethereal), StaticSingleAnthony.IR.CardKeyword.Retain]
                            }
                        };
                    }
                    if (lifetime == CardModLifetime.ThisTurn)
                        CardCmd.ApplySingleTurnRetain(card);
                    else
                        CardCmd.ApplyKeyword(card, StsCardKeyword.Retain);
                    break;
                case CardModKind.AddSly:
                    if (!cur.Shell.Keywords.Contains(StaticSingleAnthony.IR.CardKeyword.Sly))
                    {
                        updated = cur with
                        {
                            Shell = cur.Shell with { Keywords = [.. cur.Shell.Keywords, StaticSingleAnthony.IR.CardKeyword.Sly] }
                        };
                    }
                    if (lifetime == CardModLifetime.ThisTurn)
                        CardCmd.ApplySingleTurnSly(card);
                    else
                        CardCmd.ApplyKeyword(card, StsCardKeyword.Sly);
                    break;
            }
            sc.ApplyCombatModification(updated, lifetime);
            return;
        }

        if (kind == CardModKind.DamageDelta && card.DynamicVars.TryGetValue("Damage", out var dmgVar))
        {
            dmgVar.BaseValue = Math.Max(0m, dmgVar.BaseValue + amount);
        }
        else if (kind == CardModKind.BlockDelta && card.DynamicVars.TryGetValue("Block", out var blkVar))
        {
            blkVar.BaseValue = Math.Max(0m, blkVar.BaseValue + amount);
        }
        else if (kind == CardModKind.AddEthereal && !card.Keywords.Contains(StsCardKeyword.Retain))
        {
            CardCmd.ApplyKeyword(card, StsCardKeyword.Ethereal);
        }
        else if (kind == CardModKind.AddRetain)
        {
            if (lifetime == CardModLifetime.ThisTurn) CardCmd.ApplySingleTurnRetain(card);
            else CardCmd.ApplyKeyword(card, StsCardKeyword.Retain);
        }
        else if (kind == CardModKind.AddSly)
        {
            if (lifetime == CardModLifetime.ThisTurn) CardCmd.ApplySingleTurnSly(card);
            else CardCmd.ApplyKeyword(card, StsCardKeyword.Sly);
        }
    }

    internal static SsaCard ApplyRunBonuses(SsaCard card, int bonusDamage, int bonusBlock, int bonusAim)
    {
        var body = card.Body;
        if (bonusDamage != 0) body = RewriteDamageDelta(body, bonusDamage);
        if (bonusBlock != 0) body = RewriteBlockDelta(body, bonusBlock);
        if (bonusAim != 0) body = RewritePowerDelta(body, "aim", bonusAim);
        return card with { Body = body };
    }

    private static SsaRegion RewriteDamageDelta(SsaRegion region, int delta) =>
        region with
        {
            Operations = region.Operations.Select(op => op switch
            {
                DealDamageOp { Amount: IntExpr.Const c } d when !d.TargetsOwner() =>
                    d with { Amount = c with { Value = Math.Max(0, c.Value + delta) } },
                CustomOp { Namespace: "sts2", Opcode: "shoot_arrow" } sa
                    when sa.IntArgs.TryGetValue("damage", out var sd) && sd is IntExpr.Const sc =>
                    sa with { IntArgs = new Dictionary<string, IntExpr>(sa.IntArgs, StringComparer.Ordinal) { ["damage"] = sc with { Value = Math.Max(0, sc.Value + delta) } } },
                CustomOp { Namespace: "sts2", Opcode: "vanilla_dmg_op" or "vanilla_op" } vo
                    when vo.SymbolArgs.GetValueOrDefault("id") is "osty_damage" or "osty_all_damage" or "osty_damage_bonus_hp" or "osty_damage_bonus_max_hp"
                    && vo.IntArgs.TryGetValue("amount", out var oa) && oa is IntExpr.Const oc =>
                    vo with { IntArgs = new Dictionary<string, IntExpr>(vo.IntArgs, StringComparer.Ordinal) { ["amount"] = oc with { Value = Math.Max(0, oc.Value + delta) } } },
                IfOp ifOp => ifOp with
                {
                    Then = RewriteDamageDelta(ifOp.Then, delta),
                    Else = ifOp.Else is not null ? RewriteDamageDelta(ifOp.Else, delta) : null
                },
                RepeatOp rep => rep with { Body = RewriteDamageDelta(rep.Body, delta) },
                ForEachOp fe => fe with { Body = RewriteDamageDelta(fe.Body, delta) },
                _ => op
            }).ToArray()
        };

    private static SsaRegion RewriteBlockDelta(SsaRegion region, int delta) =>
        region with
        {
            Operations = region.Operations.Select(op => op switch
            {
                GainBlockOp { Amount: IntExpr.Const c } b =>
                    b with { Amount = c with { Value = Math.Max(0, c.Value + delta) } },
                IfOp ifOp => ifOp with
                {
                    Then = RewriteBlockDelta(ifOp.Then, delta),
                    Else = ifOp.Else is not null ? RewriteBlockDelta(ifOp.Else, delta) : null
                },
                RepeatOp rep => rep with { Body = RewriteBlockDelta(rep.Body, delta) },
                ForEachOp fe => fe with { Body = RewriteBlockDelta(fe.Body, delta) },
                _ => op
            }).ToArray()
        };

    private static SsaRegion RewritePowerDelta(SsaRegion region, string powerId, int delta) =>
        region with
        {
            Operations = region.Operations.Select(op => op switch
            {
                ModifyPowerOp { Amount: IntExpr.Const c } mp when string.Equals(mp.PowerId, powerId, StringComparison.Ordinal) =>
                    mp with { Amount = c with { Value = Math.Max(0, c.Value + delta) } },
                IfOp ifOp => ifOp with
                {
                    Then = RewritePowerDelta(ifOp.Then, powerId, delta),
                    Else = ifOp.Else is not null ? RewritePowerDelta(ifOp.Else, powerId, delta) : null
                },
                RepeatOp rep => rep with { Body = RewritePowerDelta(rep.Body, powerId, delta) },
                ForEachOp fe => fe with { Body = RewritePowerDelta(fe.Body, powerId, delta) },
                _ => op
            }).ToArray()
        };

    private static int EvaluateQueryStat(Player owner, ICombatState combatState, QueryStatOp q, Dictionary<string, object?> values)
    {
        if (StatQueries.TryGetValue(q.StatId, out var customStat))
        {
            var cardArg = q.Target is TargetExpr.BoundCard bcCustom
                ? values.GetValueOrDefault(bcCustom.CardVar.Name) as CardModel
                : null;
            var actorArg = q.Target is TargetExpr.BoundCard
                ? null
                : ResolveActors(q.Target, owner, combatState, values).FirstOrDefault();
            return customStat(owner, combatState, actorArg, cardArg);
        }
        if (q.Target is TargetExpr.BoundCard bc
            && values.GetValueOrDefault(bc.CardVar.Name) is CardModel card
            && q.StatId == "base_damage")
        {
            if (card is SsaCardModel sc)
            {
                return EnumerateAllOps(sc.CurrentSsaCard.Body)
                    .OfType<DealDamageOp>()
                    .Where(d => !d.TargetsOwner())
                    .Select(d => d.Amount is IntExpr.Const c ? c.Value : 0)
                    .FirstOrDefault();
            }
            return card.DynamicVars.TryGetValue("Damage", out var dmgVar) ? (int)dmgVar.BaseValue : 0;
        }

        if (q.StatId == "hand_space")
            return Math.Max(0, 10 - (owner.PlayerCombatState?.Hand.Cards.Count ?? 0));
        if (q.StatId == "other_cards_in_hand")
        {
            var self = values.GetValueOrDefault("%self") as CardModel;
            return owner.PlayerCombatState?.Hand.Cards.Count(c => c != self) ?? 0;
        }
        if (q.StatId == "orb_count")
            return owner.PlayerCombatState?.OrbQueue.Orbs.Count ?? 0;
        if (q.StatId == "unique_orb_count")
            return owner.PlayerCombatState?.OrbQueue.Orbs.Select(o => o.Id).Distinct().Count() ?? 0;
        if (q.StatId == "all_poison_sum")
            return combatState.HittableEnemies.Where(e => e.IsAlive).Sum(e => e.GetPowerAmount<PoisonPower>());
        if (q.StatId == "osty_alive")
            return owner.IsOstyAlive ? 1 : 0;
        if (q.StatId == "osty_hp")
            return owner.IsOstyAlive && owner.Osty is not null ? owner.Osty.CurrentHp : 0;
        if (q.StatId == "osty_max_hp")
            return owner.IsOstyAlive && owner.Osty is not null ? owner.Osty.MaxHp : 0;
        if (q.StatId == "enemies_count")
            return combatState.HittableEnemies.Count(e => e.IsAlive);
        if (q.StatId == "doom_applied_this_turn")
            return CombatManager.Instance.History.Entries.OfType<PowerReceivedEntry>()
                .Any(e => e.HappenedThisTurn(combatState) && e.Applier == owner.Creature && e.Power is DoomPower && e.Amount > 0m) ? 1 : 0;
        if (q.StatId == "has_any_arrow")
            return ArrowCmd.PlayerHasAnyArrows(owner) ? 1 : 0;
        if (q.StatId == "top_of_draw")
            return GetPileCards(owner, ZoneId.Draw) is { Count: > 0 } drawPile
                && values.GetValueOrDefault("%self") is CardModel selfCard
                && ReferenceEquals(drawPile[0], selfCard) ? 1 : 0;
        if (q.StatId == "has_wah_or_ki")
            return MelodyCmd.HasWahMelody(owner) || MelodyCmd.HasKiMelody(owner) ? 1 : 0;
        if (q.StatId == "has_cho_or_ki")
            return MelodyCmd.HasChoMelody(owner) || MelodyCmd.HasKiMelody(owner) ? 1 : 0;
        if (q.StatId == "has_wah_or_cho")
            return MelodyCmd.HasWahMelody(owner) || MelodyCmd.HasChoMelody(owner) ? 1 : 0;
        if (q.StatId == "event_amount")
            return values.TryGetValue("%ev_amount", out var eva) && eva is int ea ? ea : 0;
        if (q.StatId == "first_play_this_turn")
            return values.GetValueOrDefault("%self") is CardModel selfCardForFirst
                && !CombatManager.Instance.History.CardPlaysFinished.Any(e => e.CardPlay.Card == selfCardForFirst && e.HappenedThisTurn(combatState)) ? 1 : 0;
        if (q.StatId == "osty_attacked_this_turn")
            return QueryCounter(owner, combatState, "osty_creature_attacks_this_turn", values) > 0 ? 1 : 0;

        var actor = ResolveActors(q.Target, owner, combatState, values).FirstOrDefault();
        if (actor is null) return 0;
        return q.StatId switch
        {
            "block" => actor.Block,
            "hp" => actor.CurrentHp,
            "max_hp" => actor.MaxHp,
            "missing_hp" => Math.Max(0, actor.MaxHp - actor.CurrentHp),
            "target_intends_attack" => actor.Monster?.IntendsToAttack == true ? 1 : 0,
            "target_unique_debuffs" => actor.Powers.Count(p => p.Type == PowerType.Debuff && p.Amount > 0),
            _ => 0
        };
    }

    private static int QueryResource(Player owner, string resourceId)
    {
        if (ResourceRuntimes.TryGetValue(resourceId, out var resRt))
            return resRt.Query(owner);
        return resourceId switch
        {
            "energy" => owner.PlayerCombatState?.Energy ?? 0,
            "star" => owner.PlayerCombatState?.Stars ?? 0,
            "gold" => owner.Gold,
            "arrow_slot" or "arrow" => owner.PlayerCombatState?.AvailableArrowCount ?? 0,
            "hp" => owner.Creature.CurrentHp,
            "max_hp" => owner.Creature.MaxHp,
            _ => 0
        };
    }

    internal static int QueryPowerAmount(Creature actor, string powerId)
    {
        if (PowerRuntimes.TryGetValue(powerId, out var powerRt))
            return powerRt.QueryAmount(actor);
        return powerId switch
    {
        "strength" or "strength_gain" => actor.GetPowerAmount<StrengthPower>(),
        "strength_this_turn" => actor.Powers.OfType<TemporaryStrengthPower>().Sum(p => p.Amount),
        "strength_loss_this_turn" => actor.Powers.OfType<ManglePower>().Sum(p => p.Amount),
        "vigor" => actor.GetPowerAmount<VigorPower>(),
        "dexterity" => actor.GetPowerAmount<DexterityPower>(),
        "dexterity_this_turn" => actor.Powers.OfType<TemporaryDexterityPower>().Sum(p => p.Amount),
        "thorns" => actor.GetPowerAmount<ThornsPower>(),
        "thorns_this_turn" => actor.Powers.OfType<TemporaryThornsPower>().Sum(p => p.Amount),
        "plating" => actor.GetPowerAmount<PlatingPower>(),
        "intangible" => actor.GetPowerAmount<IntangiblePower>(),
        "energy_next_turn" => actor.GetPowerAmount<EnergyNextTurnPower>(),
        "draw_next_turn" => actor.GetPowerAmount<DrawCardsNextTurnPower>(),
        "block_next_turn" => actor.GetPowerAmount<BlockNextTurnPower>(),
        "star_next_turn" => actor.GetPowerAmount<StarNextTurnPower>(),
        "focus_this_turn" => actor.Powers.OfType<TemporaryFocusPower>().Sum(p => p is HyperbeamFocusDownPower ? -p.Amount : p.Amount),
        "stretch" => actor.GetPowerAmount<StretchPower>(),
        "aim" => actor.GetPowerAmount<AimPower>(),
        "focus" => actor.GetPowerAmount<FocusPower>(),
        "doom" => actor.GetPowerAmount<DoomPower>(),
        "impaled" => ArrowCmd.CreatureIsImpaledByArrow(actor) ? Math.Max(1, actor.GetPowerAmount<ImpaledPower>()) : 0,
        "poison" => actor.GetPowerAmount<PoisonPower>(),
        "vulnerable" => actor.GetPowerAmount<VulnerablePower>(),
        "weak" => actor.GetPowerAmount<WeakPower>(),
        _ => 0
        };
    }

    private static int QueryCounter(Player owner, ICombatState combatState, string counterId, Dictionary<string, object?>? values = null)
    {
        if (CounterQueries.TryGetValue(counterId, out var query))
            return query(owner, combatState);
        var history = CombatManager.Instance.History;
        if (counterId == "prior_attack_hits_target")
        {
            var target = values?.GetValueOrDefault("%target") as Creature;
            if (target is null) return 0;
            var entries = values is not null && values.TryGetValue("%__play_start_history_count", out var cntObj) && cntObj is int startCnt
                ? history.Entries.Take(startCnt)
                : history.Entries;
            return entries.OfType<DamageReceivedEntry>().Count(dre =>
                dre.HappenedThisTurn(combatState)
                && dre.Dealer == owner.Creature
                && dre.Receiver == target
                && dre.Result.Props.IsPoweredAttack());
        }
        return counterId switch
        {
            "cards_exhausted_this_turn" => history.Entries.OfType<CardExhaustedEntry>()
                .Count(e => e.HappenedThisTurn(combatState) && e.Card.Owner == owner),
            "ethereal_cards_played_combat" => history.CardPlaysFinished
                .Count(e => e.CardPlay.Player == owner && e.WasEthereal),
            "cards_played_this_turn" => history.CardPlaysStarted
                .Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Card.Owner == owner),
            "attacks_played_this_turn" => history.CardPlaysStarted
                .Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Card.Owner == owner && e.CardPlay.Card.Type == StsCardType.Attack),
            "skills_played_this_turn" => history.CardPlaysStarted
                .Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Card.Owner == owner && e.CardPlay.Card.Type == StsCardType.Skill),
            "cards_discarded_this_turn" => history.Entries.OfType<CardDiscardedEntry>()
                .Count(e => e.HappenedThisTurn(combatState) && e.Card.Owner == owner),
            "energy_spent_this_turn" => history.Entries.OfType<EnergySpentEntry>()
                .Where(e => e.HappenedThisTurn(combatState) && e.Actor == owner.Creature)
                .Sum(e => e.Amount),
            "stars_gained_this_turn" => history.Entries.OfType<StarsModifiedEntry>()
                .Where(e => e.HappenedThisTurn(combatState) && e.Amount > 0 && e.Actor == owner.Creature)
                .Sum(e => e.Amount),
            "hp_loss_events_this_turn" => history.Entries.OfType<DamageReceivedEntry>()
                .Count(e => e.HappenedThisTurn(combatState) && e.Receiver == owner.Creature && e.Result.UnblockedDamage > 0),
            "hp_loss_events_combat" => history.Entries.OfType<DamageReceivedEntry>()
                .Count(e => e.Receiver == owner.Creature && e.Result.UnblockedDamage > 0),
            "held_melodies" => MelodyCmd.MelodyCount(owner),
            "melodies_played_this_turn" => history.CardPlaysStarted
                .Where(e => e.HappenedThisTurn(combatState) && e.CardPlay.Player == owner)
                .SelectMany(e => e.CardPlay.Card.Tags).Where(tag => tag is CardTag.Wah or CardTag.Cho or CardTag.Ki).Distinct().Count(),
            "melody_wah_played_this_turn" => history.CardPlaysFinished
                .Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Card.Owner == owner && e.CardPlay.Card.Tags.Contains(CardTag.Wah)),
            "melody_cho_played_this_turn" => history.CardPlaysFinished
                .Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Card.Owner == owner && e.CardPlay.Card.Tags.Contains(CardTag.Cho)),
            "melody_ki_played_this_turn" => history.CardPlaysFinished
                .Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Card.Owner == owner && e.CardPlay.Card.Tags.Contains(CardTag.Ki)),
            "cards_with_strike_tag_or_name" => owner.PlayerCombatState?.AllCards
                .Count(c => c.Tags.Contains(CardTag.Strike)) ?? 0,
            "cards_drawn_this_combat" => history.Entries.OfType<CardDrawnEntry>()
                .Count(e => e.Card.Owner == owner),
            "extra_cards_drawn_this_turn" => history.Entries.OfType<CardDrawnEntry>()
                .Count(e => e.HappenedThisTurn(combatState) && e.Actor == owner.Creature && !e.FromHandDraw),
            "cards_drawn_this_turn" => history.Entries.OfType<CardDrawnEntry>()
                .Count(e => e.HappenedThisTurn(combatState) && e.Card.Owner == owner),
            "cards_played_combat" => history.CardPlaysStarted
                .Count(e => e.CardPlay.Card.Owner == owner),
            "cards_generated_combat" => history.Entries.OfType<CardGeneratedEntry>()
                .Count(e => (e.Creator ?? e.Card.Owner) == owner),
            "star_cost_cards_owned" => owner.PlayerCombatState?.AllCards
                .Count(c => c.BaseStarCost > 0 || c.HasStarCostX) ?? 0,
            "lightning_channeled_combat" => history.Entries.OfType<OrbChanneledEntry>()
                .Count(e => e.Actor == owner.Creature && e.Orb is LightningOrb),
            "frost_channeled_combat" => history.Entries.OfType<OrbChanneledEntry>()
                .Count(e => e.Actor == owner.Creature && e.Orb is FrostOrb),
            "dark_channeled_combat" => history.Entries.OfType<OrbChanneledEntry>()
                .Count(e => e.Actor == owner.Creature && e.Orb is DarkOrb),
            "plasma_channeled_combat" => history.Entries.OfType<OrbChanneledEntry>()
                .Count(e => e.Actor == owner.Creature && e.Orb is PlasmaOrb),
            "glass_channeled_combat" => history.Entries.OfType<OrbChanneledEntry>()
                .Count(e => e.Actor == owner.Creature && e.Orb is GlassOrb),
            "enemies_count" => combatState.HittableEnemies.Count(e => e.IsAlive),
            "sadness_generated_combat" => history.Entries.OfType<CardGeneratedEntry>()
                .Count(e => (e.Creator ?? e.Card.Owner) == owner && e.Card is Sadness),
            "deck_cho_or_ki_count" => owner.PlayerCombatState?.AllCards
                .Count(c => c.Tags.Contains(CardTag.Cho) || c.Tags.Contains(CardTag.Ki)) ?? 0,
            "osty_creature_attacks_this_turn" => owner.Osty is { } osty
                ? history.Entries.OfType<CreatureAttackedEntry>().Count(e => e.Actor == osty && e.HappenedThisTurn(combatState))
                : 0,
            "osty_attacks_this_turn" => history.CardPlaysFinished
                .Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Card.Owner == owner && IsOstyAttackModel(e.CardPlay.Card)),
            "osty_attack_cards_owned" => owner.PlayerCombatState?.AllCards
                .Count(IsOstyAttackModel) ?? 0,
            "other_osty_attack_cards_owned" => values?.GetValueOrDefault("%self") is CardModel selfForOsty
                ? (owner.PlayerCombatState?.AllCards.Count(c => c != selfForOsty && IsOstyAttackModel(c)) ?? 0)
                : Math.Max(0, (owner.PlayerCombatState?.AllCards.Count(IsOstyAttackModel) ?? 0) - 1),
            _ => 0
        };
    }

    private static bool IsOstyAttackModel(CardModel c) =>
        c.Type == StsCardType.Attack
        && (c.Tags.Contains(CardTag.OstyAttack)
            || (c is SsaCardModel sc && HasOstyAttackOp(sc.CurrentSsaCard.Body)));

    internal static bool HasOstyAttackOp(SsaRegion region) =>
        region.Operations.Any(op =>
            (op is CustomOp { Namespace: "sts2", Opcode: "vanilla_op" or "vanilla_dmg_op" } vop
                && vop.SymbolArgs.GetValueOrDefault("id") is "osty_damage" or "osty_damage_bonus_hp" or "osty_damage_bonus_max_hp" or "osty_all_damage")
            || op.ChildRegions().Any(r => HasOstyAttackOp(r.Region)));

    internal static bool HasShootArrowOp(SsaRegion region) =>
        region.Operations.Any(op =>
            op is CustomOp { Namespace: "sts2", Opcode: "shoot_arrow" }
            || op.ChildRegions().Any(r => HasShootArrowOp(r.Region)));

    internal static bool ContainsVanillaOp(SsaRegion region, string vanillaOpId) =>
        region.Operations.Any(op =>
            (op is CustomOp { Namespace: "sts2", Opcode: "vanilla_op" or "vanilla_dmg_op" } vop
                && string.Equals(vop.SymbolArgs.GetValueOrDefault("id"), vanillaOpId, StringComparison.Ordinal))
            || op.ChildRegions().Any(r => ContainsVanillaOp(r.Region, vanillaOpId)));

    internal static int GetVanillaOpConstAmount(SsaRegion region, string vanillaOpId)
    {
        foreach (var op in EnumerateAllOps(region))
        {
            if (op is CustomOp { Namespace: "sts2", Opcode: "vanilla_op" or "vanilla_dmg_op" } vop
                && string.Equals(vop.SymbolArgs.GetValueOrDefault("id"), vanillaOpId, StringComparison.Ordinal)
                && vop.IntArgs.TryGetValue("amount", out var aExpr)
                && aExpr is IntExpr.Const c)
            {
                return c.Value;
            }
        }
        return 0;
    }

    internal static int GetApplyRuleConstAmount(SsaCard card, string ruleId)
    {
        foreach (var op in EnumerateAllOps(card.Body).Concat(EnumerateAllOps(card.Passives)))
        {
            if (op is ApplyRuleOp ar && string.Equals(ar.RuleId, ruleId, StringComparison.Ordinal))
                return ar.Amount is IntExpr.Const c ? c.Value : 1;
        }
        return 0;
    }

    private static bool HasOrb(Player owner, string orbId)
    {
        if (!OrbRuntimes.TryGetValue(orbId, out var runtime)) return false;
        return runtime.HasOrb?.Invoke(owner)
            ?? (runtime.MatchesOrb is { } matches && owner.PlayerCombatState?.OrbQueue.Orbs.Any(matches) == true);
    }

    private static IReadOnlyList<CardModel> ResolvePoolCandidates(Player owner, string poolId)
    {
        if (PoolProviders.TryGetValue(poolId, out var customProvider))
            return customProvider(owner);
        return poolId switch
        {
            "colorless_pool" => SsaRunManager.IsAnyRunActive
                ? ModelDb.CardPool<SsaColorlessCardPool>().AllCards.ToList()
                : ModelDb.CardPool<ColorlessCardPool>().AllCards.ToList(),
            "tarot_pool" => TarotCards.All.ToList(),
            "any_power_pool" => owner.Character.CardPool
                .GetUnlockedCards(owner.UnlockState, owner.RunState.CardMultiplayerConstraint)
                .Where(c => c.Type == StsCardType.Power)
                .ToList() is { Count: > 0 } charPowers
                    ? charPowers
                    : ModelDb.AllCharacterCardPools
                        .SelectMany(p => p.AllCards)
                        .Where(c => c.Type == StsCardType.Power)
                        .DistinctBy(c => c.Id)
                        .ToList(),
            "other_character_pool" => ModelDb.AllCharacterCardPools
                .Where(p => p != owner.Character.CardPool)
                .SelectMany(p => p.GetUnlockedCards(owner.UnlockState, owner.RunState.CardMultiplayerConstraint))
                .DistinctBy(c => c.Id)
                .ToList(),
            _ => owner.Character.CardPool.GetUnlockedCards(owner.UnlockState, owner.RunState.CardMultiplayerConstraint).ToList()
        };
    }

    private static IReadOnlyList<CardModel> GetPileCards(Player owner, ZoneId zone) => zone switch
    {
        ZoneId.OutsideHand => owner.PlayerCombatState!.AllCards.Where(card => card.Pile?.Type != PileType.Hand).ToList(),
        ZoneId.OutsideExhaust => owner.PlayerCombatState!.AllCards.Where(card => card.Pile?.Type != PileType.Exhaust).ToList(),
        ZoneId.AllCombatPiles =>
            (CardPile.Get(PileType.Draw, owner)?.Cards ?? Array.Empty<CardModel>())
            .Concat(CardPile.Get(PileType.Hand, owner)?.Cards ?? Array.Empty<CardModel>())
            .Concat(CardPile.Get(PileType.Discard, owner)?.Cards ?? Array.Empty<CardModel>())
            .ToList(),
        _ => CardPile.Get(ToStsPileType(zone), owner)?.Cards ?? Array.Empty<CardModel>()
    };

    internal static PileType ToStsPileType(ZoneId zone) => zone switch
    {
        ZoneId.Hand => PileType.Hand,
        ZoneId.Draw => PileType.Draw,
        ZoneId.Discard => PileType.Discard,
        ZoneId.Exhaust => PileType.Exhaust,
        ZoneId.Play => PileType.Play,
        _ => PileType.Hand
    };

    private static bool EvaluateComparison(int left, CompareOp op, int right) =>
        SsaPureEvalEngine.EvaluateComparison(left, op, right);

    private static List<CardModel> AsCardList(object? val) => val switch
    {
        CardModel single => [single],
        List<CardModel> list => list,
        IEnumerable<CardModel> seq => seq.ToList(),
        _ => []
    };

    private static IReadOnlyList<Creature> ResolveActors(
        TargetExpr target,
        Player owner,
        ICombatState combatState,
        Dictionary<string, object?> values) => target switch
    {
        TargetExpr.PlayerSelf => [owner.Creature],
        TargetExpr.SelectedEnemy se => values.GetValueOrDefault(se.EnemyVar.Name) is Creature c ? [c] : [],
        TargetExpr.AllEnemies => combatState.HittableEnemies.Where(e => e.IsAlive).ToList(),
        TargetExpr.AllOtherEnemies aoe => combatState.HittableEnemies
            .Where(e => e.IsAlive && e != (values.GetValueOrDefault(aoe.ExcludedEnemyVar.Name) as Creature))
            .ToList(),
        TargetExpr.RandomEnemy => combatState.HittableEnemies.Where(e => e.IsAlive).ToList() is { Count: > 0 } alive
            ? [owner.RunState.Rng.CombatTargets.NextItem(alive)!]
            : [],
        TargetExpr.LowestHpEnemy => combatState.HittableEnemies.Where(e => e.IsAlive).OrderBy(e => e.CurrentHp).FirstOrDefault() is { } low
            ? [low]
            : [],
        TargetExpr.BoundActor ba => values.GetValueOrDefault(ba.ActorVar.Name) is Creature b ? [b] : [],
        _ => []
    };

    /// <summary>
    /// Computes Enchantment + live Combat/Target preview values for an <see cref="SsaCardModel"/> description,
    /// mirroring STS2's DamageVar / BlockVar / CalculatedDamageVar preview semantics.
    /// </summary>
    public static SsaCardPreviewMap? BuildCardPreviewMap(
        SsaCardModel cardModel,
        SsaCard ssaCard,
        SsaCardRenderContext.Snapshot ctx)
    {
        if (!cardModel.IsMutable)
            return null;

        var hasEnchantment = cardModel.Enchantment is not null;
        var owner = cardModel.Owner;
        var combatState = cardModel.CombatState ?? owner?.Creature?.CombatState;
        var effectivePile = cardModel.Pile?.Type ?? ctx.PileType;
        var inCombat = combatState is not null
            && CombatManager.Instance.IsInProgress
            && !ctx.IsUpgradePreview
            && (effectivePile is PileType.Hand or PileType.Play || cardModel.UpgradePreviewType == CardUpgradePreviewType.Combat);
        var runGlobalHooks = inCombat && !ctx.ForceUnpoweredPreview && owner is not null;

        if (!hasEnchantment && !runGlobalHooks)
            return null;

        var known = owner is not null
            ? CreateBaseFrameValues(owner, cardModel, ctx.Target)
            : new Dictionary<string, object?>(StringComparer.Ordinal);
        if (ctx.Target is null)
            known.Remove("%target");

        if (runGlobalHooks && owner is not null && combatState is not null)
            PopulatePreviewResourceValues(owner, combatState, cardModel, ssaCard, known, applySts2Hook: true);

        var ops = new Dictionary<SsaOp, SsaOpPreview>(ReferenceEqualityComparer.Instance);
        PopulatePreviewRegion(cardModel, owner, combatState, ssaCard.Body, known, ctx, runGlobalHooks, ops, depth: 0);
        if (ops.Count == 0)
            return null;

        var highlightCombatDiff = runGlobalHooks || (hasEnchantment && cardModel.IsEnchantmentPreview && !ctx.IsUpgradePreview);
        return new SsaCardPreviewMap(ops, inCombat: runGlobalHooks, highlightCombatDiff: highlightCombatDiff);
    }

    private static void PopulatePreviewRegion(
        SsaCardModel cardModel,
        Player? owner,
        ICombatState? combatState,
        SsaRegion region,
        Dictionary<string, object?> known,
        SsaCardRenderContext.Snapshot ctx,
        bool runGlobalHooks,
        Dictionary<SsaOp, SsaOpPreview> ops,
        int depth)
    {
        if (depth > 8) return;

        foreach (var op in region.Operations)
        {
            switch (op)
            {
                case OnEventOp:
                    // Enchantment and Hand/Combat buffs do not rewrite deferred event triggers.
                    continue;

                case IfOp ifOp:
                    PopulatePreviewRegion(cardModel, owner, combatState, ifOp.Then,
                        new Dictionary<string, object?>(known, StringComparer.Ordinal), ctx, runGlobalHooks, ops, depth + 1);
                    if (ifOp.Else is not null)
                    {
                        PopulatePreviewRegion(cardModel, owner, combatState, ifOp.Else,
                            new Dictionary<string, object?>(known, StringComparer.Ordinal), ctx, runGlobalHooks, ops, depth + 1);
                    }
                    continue;

                case RepeatOp rep:
                    PopulatePreviewRegion(cardModel, owner, combatState, rep.Body,
                        new Dictionary<string, object?>(known, StringComparer.Ordinal), ctx, runGlobalHooks, ops, depth + 1);
                    continue;

                case ForEachOp fe:
                    PopulatePreviewRegion(cardModel, owner, combatState, fe.Body,
                        new Dictionary<string, object?>(known, StringComparer.Ordinal), ctx, runGlobalHooks, ops, depth + 1);
                    continue;

                case QueryResourceOp qr when runGlobalHooks && owner is not null:
                    known[qr.Result.Name] = QueryResource(owner, qr.ResourceId);
                    break;

                case QueryCounterOp qc when runGlobalHooks && owner is not null && combatState is not null:
                    known[qc.Result.Name] = QueryCounter(owner, combatState, qc.CounterId, known);
                    break;

                case QueryStatOp qs when runGlobalHooks && owner is not null && combatState is not null:
                    if (TryResolvePreviewStat(owner, combatState, qs, known, ctx.Target, out var statVal))
                        known[qs.Result.Name] = statVal;
                    break;

                case QueryPowerOp qp when runGlobalHooks && owner is not null && combatState is not null:
                    if (TryResolvePreviewActor(qp.Target, owner, combatState, known, ctx.Target, out var powActor))
                        known[qp.Result.Name] = powActor is not null ? QueryPowerAmount(powActor, qp.PowerId) : 0;
                    break;

                case HasOrbOp ho when runGlobalHooks && owner is not null:
                    known[ho.Result.Name] = HasOrb(owner, ho.OrbId);
                    break;

                case FilterZoneOp fz when runGlobalHooks && owner is not null:
                    known[fz.Result.Name] = GetPileCards(owner, fz.Zone).Where(c => MatchesPredicate(c, fz.PredicateId)).ToList();
                    break;

                case PeekZoneOp pz when runGlobalHooks && owner is not null:
                    if (TryEvalReadOnlyInt(pz.Count, known, out var peekCnt))
                    {
                        var zoneCards = GetPileCards(owner, pz.Zone);
                        var cnt = Math.Min(zoneCards.Count, Math.Max(0, peekCnt));
                        known[pz.Result.Name] = pz.Edge == ZoneEdge.Bottom ? zoneCards.TakeLast(cnt).ToList() : zoneCards.Take(cnt).ToList();
                    }
                    break;

                case CountBagOp cb when runGlobalHooks && known.TryGetValue(cb.Bag.Name, out var bagObj) && bagObj is not null:
                    known[cb.Result.Name] = AsCardList(bagObj).Count;
                    break;

                case CheckCardOp chk when runGlobalHooks && known.TryGetValue(chk.Card.Name, out var cObj) && cObj is CardModel cm:
                    known[chk.Result.Name] = MatchesPredicate(cm, chk.PredicateId);
                    break;

                case AddIntOp ai when TryEvalReadOnlyInt(ai.Left, known, out var addL) && TryEvalReadOnlyInt(ai.Right, known, out var addR):
                    known[ai.Result.Name] = addL + addR;
                    break;

                case SubIntOp si when TryEvalReadOnlyInt(si.Left, known, out var subL) && TryEvalReadOnlyInt(si.Right, known, out var subR):
                    known[si.Result.Name] = subL - subR;
                    break;

                case RatioScaleOp rs when known.TryGetValue(rs.Input.Name, out var rsObj) && rsObj is not null:
                {
                    var inp = Convert.ToInt32(rsObj);
                    known[rs.Result.Name] = rs.Divisor == 0 ? 0 : (inp * rs.Multiplier) / rs.Divisor;
                    break;
                }

                case CompareIntOp ci when TryEvalReadOnlyInt(ci.Left, known, out var cmpL) && TryEvalReadOnlyInt(ci.Right, known, out var cmpR):
                    known[ci.Result.Name] = EvaluateComparison(cmpL, ci.Op, cmpR);
                    break;

                case DealDamageOp d:
                {
                    var preview = BuildDamageOpPreview(cardModel, owner, combatState, region, d.Target, d.Amount, d.Hits, d.Props, known, ctx, runGlobalHooks, bonusFlat: 0, dealerOverride: null);
                    if (preview is not null)
                        ops[d] = preview;
                    if (d.DealtResult is not null && preview is not null)
                    {
                        var perHit = preview.CalculatedPreviewAmount ?? preview.PreviewAmount;
                        var hCount = preview.DynamicHits ?? (d.Hits is IntExpr.Const hc ? Math.Max(1, hc.Value) : 1);
                        known[d.DealtResult.Name] = Math.Max(0, perHit) * Math.Max(0, hCount);
                    }
                    break;
                }

                case GainBlockOp b:
                {
                    var preview = BuildBlockOpPreview(cardModel, owner, combatState, region, b, known, ctx, runGlobalHooks);
                    if (preview is not null)
                        ops[b] = preview;
                    if (b.GainedResult is not null && preview is not null)
                        known[b.GainedResult.Name] = Math.Max(0, preview.CalculatedPreviewAmount ?? preview.PreviewAmount);
                    break;
                }

                case CustomOp { Namespace: "sts2", Opcode: "vanilla_dmg_op" or "vanilla_op" } cu:
                {
                    var vid = cu.SymbolArgs.GetValueOrDefault("id");
                    if (vid == "double_x_at_threshold" && cu.IntArgs.TryGetValue("amount", out var threshExpr)
                        && TryEvalReadOnlyInt(threshExpr, known, out var thresh))
                    {
                        if (known.TryGetValue(SsaPrelude.EnergyXValue.Name, out var exObj) && exObj is int exVal && exVal >= thresh)
                            known[SsaPrelude.EnergyXValue.Name] = exVal * 2;
                        if (known.TryGetValue(SsaPrelude.StarXValue.Name, out var sxObj) && sxObj is int sxVal && sxVal >= thresh)
                            known[SsaPrelude.StarXValue.Name] = sxVal * 2;
                    }
                    else if (vid is "osty_damage" or "osty_all_damage" or "osty_damage_bonus_hp" or "osty_damage_bonus_max_hp"
                        && cu.IntArgs.TryGetValue("amount", out var ostyAmt))
                    {
                        var bonusHp = vid == "osty_damage_bonus_hp"
                            ? (owner?.IsOstyAlive == true && owner.Osty is not null ? owner.Osty.CurrentHp : 0)
                            : vid == "osty_damage_bonus_max_hp"
                                ? (owner?.IsOstyAlive == true && owner.Osty is not null ? owner.Osty.MaxHp : 0)
                                : 0;
                        var tgtExpr = vid == "osty_all_damage" ? (TargetExpr)new TargetExpr.AllEnemies(new("%all_enemies", SsaType.EnemyGroup)) : new TargetExpr.SelectedEnemy(new("%target", SsaType.Actor));
                        var dealer = owner?.IsOstyAlive == true ? owner.Osty : null;
                        var preview = BuildDamageOpPreview(cardModel, owner, combatState, region, tgtExpr, ostyAmt, new IntExpr.Const(1, false), SsaDamageProps.Powered, known, ctx, runGlobalHooks, bonusHp, dealer);
                        if (preview is not null)
                            ops[cu] = preview;
                    }
                    break;
                }

                case CustomOp { Namespace: "sts2", Opcode: "shoot_arrow" } sa:
                {
                    if (sa.IntArgs.TryGetValue("damage", out var shotDmg))
                    {
                        var hitsExpr = sa.IntArgs.GetValueOrDefault("hits", new IntExpr.Const(1, false));
                        var tgtExpr = sa.TargetArgs is not null && sa.TargetArgs.TryGetValue("target", out var te)
                            ? te
                            : new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor));
                        var preview = BuildDamageOpPreview(cardModel, owner, combatState, region, tgtExpr, shotDmg, hitsExpr, SsaDamageProps.Powered, known, ctx, runGlobalHooks, bonusFlat: 0, dealerOverride: null, extraProps: ValueProp.FromArrow);
                        if (preview is not null)
                            ops[sa] = preview;
                    }
                    break;
                }
            }
        }
    }

    private static bool TryResolvePreviewActor(
        TargetExpr target,
        Player owner,
        ICombatState combatState,
        Dictionary<string, object?> known,
        Creature? selectedTarget,
        out Creature? actor)
    {
        if (target is TargetExpr.SelectedEnemy)
        {
            actor = selectedTarget;
            return true;
        }
        if (target is TargetExpr.LowestHpEnemy)
        {
            actor = combatState.HittableEnemies.Where(e => e.IsAlive).OrderBy(e => e.CurrentHp).FirstOrDefault();
            return true;
        }
        if (TryResolveKnownActor(target, owner, combatState, known, out var resolved))
        {
            actor = resolved;
            return true;
        }
        actor = null;
        return false;
    }

    private static bool TryResolvePreviewStat(
        Player owner,
        ICombatState combatState,
        QueryStatOp q,
        Dictionary<string, object?> known,
        Creature? selectedTarget,
        out int value)
    {
        if (q.Target is TargetExpr.SelectedEnemy)
        {
            if (selectedTarget is null)
            {
                value = 0;
                return true;
            }
            if (StatQueries.TryGetValue(q.StatId, out var customStat))
            {
                value = customStat(owner, combatState, selectedTarget, null);
                return true;
            }
            value = q.StatId switch
            {
                "block" => selectedTarget.Block,
                "hp" => selectedTarget.CurrentHp,
                "max_hp" => selectedTarget.MaxHp,
                "missing_hp" => Math.Max(0, selectedTarget.MaxHp - selectedTarget.CurrentHp),
                "target_intends_attack" => selectedTarget.Monster?.IntendsToAttack == true ? 1 : 0,
                "target_unique_debuffs" => selectedTarget.Powers.Count(p => p.Type == PowerType.Debuff && p.Amount > 0),
                _ => 0
            };
            return true;
        }
        return TryEvaluateReadOnlyQueryStat(owner, combatState, q, known, out value);
    }

    private static SsaOpPreview? BuildDamageOpPreview(
        SsaCardModel cardModel,
        Player? owner,
        ICombatState? combatState,
        SsaRegion region,
        TargetExpr targetExpr,
        IntExpr amountExpr,
        IntExpr hitsExpr,
        SsaDamageProps ssaProps,
        Dictionary<string, object?> known,
        SsaCardRenderContext.Snapshot ctx,
        bool runGlobalHooks,
        int bonusFlat,
        Creature? dealerOverride,
        ValueProp extraProps = default)
    {
        int? dynHits = null;
        if (runGlobalHooks && hitsExpr is not IntExpr.Const && TryEvalReadOnlyInt(hitsExpr, known, out var hv))
            dynHits = Math.Max(0, hv);

        if (ssaProps == SsaDamageProps.Unblockable)
        {
            if (runGlobalHooks && amountExpr is not IntExpr.Const && TryEvalReadOnlyInt(amountExpr, known, out var unbAmt))
            {
                var cVal = Math.Max(0, unbAmt);
                return new SsaOpPreview(cVal, cVal, CalculatedBaseAmount: cVal, CalculatedPreviewAmount: cVal, DynamicHits: dynHits);
            }
            return null;
        }

        var props = (ssaProps == SsaDamageProps.Powered ? ValueProp.Move : ValueProp.Unpowered) | extraProps;
        var effTarget = runGlobalHooks && combatState is not null ? ResolvePreviewTarget(targetExpr, ctx.Target, combatState) : null;
        var dealer = dealerOverride ?? owner?.Creature;

        if (amountExpr is IntExpr.Const dc)
        {
            var rawAmt = Math.Max(0, dc.Value);
            var enchanted = ApplyEnchantmentDamage(cardModel, rawAmt, props);
            var preview = runGlobalHooks && owner is not null && combatState is not null
                ? ComputeLiveDamagePreview(cardModel, owner, combatState, effTarget, dealer, rawAmt + bonusFlat, props, ctx.PreviewMode)
                : enchanted;
            var baseForColor = !runGlobalHooks && cardModel.IsEnchantmentPreview && !ctx.IsUpgradePreview ? rawAmt : enchanted;
            return new SsaOpPreview(baseForColor, preview, DynamicHits: dynHits);
        }

        if (TryExtractConstBaseFromScaledVar(region, amountExpr, out var baseConst))
        {
            var enchantedBaseOnly = ApplyEnchantmentDamage(cardModel, baseConst, props);
            var baseForColor = !runGlobalHooks && cardModel.IsEnchantmentPreview && !ctx.IsUpgradePreview ? baseConst : enchantedBaseOnly;
            if (runGlobalHooks && owner is not null && combatState is not null && TryEvalReadOnlyInt(amountExpr, known, out var fullAmt))
            {
                var clamped = Math.Max(0, fullAmt + bonusFlat);
                var enchTotal = ApplyEnchantmentDamage(cardModel, clamped, props);
                var liveTotal = ComputeLiveDamagePreview(cardModel, owner, combatState, effTarget, dealer, clamped, props, ctx.PreviewMode);
                return new SsaOpPreview(enchantedBaseOnly, enchantedBaseOnly, CalculatedBaseAmount: enchTotal, CalculatedPreviewAmount: liveTotal, DynamicHits: dynHits);
            }
            if (enchantedBaseOnly != baseConst)
                return new SsaOpPreview(baseForColor, enchantedBaseOnly);
            return null;
        }

        var outsideBonus = Math.Max(0, ApplyEnchantmentDamage(cardModel, 0, props));
        if (runGlobalHooks && owner is not null && combatState is not null && TryEvalReadOnlyInt(amountExpr, known, out var dynRaw))
        {
            var clamped = Math.Max(0, dynRaw + bonusFlat);
            var enchTotal = ApplyEnchantmentDamage(cardModel, clamped, props);
            var liveTotal = ComputeLiveDamagePreview(cardModel, owner, combatState, effTarget, dealer, clamped, props, ctx.PreviewMode);
            return new SsaOpPreview(clamped, clamped, CalculatedBaseAmount: enchTotal, CalculatedPreviewAmount: liveTotal, DynamicHits: dynHits, EnchantedBonusOutsideCombat: outsideBonus);
        }
        return outsideBonus > 0 ? new SsaOpPreview(0, 0, EnchantedBonusOutsideCombat: outsideBonus) : null;
    }

    private static SsaOpPreview? BuildBlockOpPreview(
        SsaCardModel cardModel,
        Player? owner,
        ICombatState? combatState,
        SsaRegion region,
        GainBlockOp b,
        Dictionary<string, object?> known,
        SsaCardRenderContext.Snapshot ctx,
        bool runGlobalHooks)
    {
        var props = b.Props == SsaDamageProps.Powered ? ValueProp.Move : ValueProp.Unpowered;

        if (b.Amount is IntExpr.Const bc)
        {
            var rawAmt = Math.Max(0, bc.Value);
            var enchanted = ApplyEnchantmentBlock(cardModel, rawAmt);
            var preview = runGlobalHooks && owner is not null && combatState is not null
                ? ComputeLiveBlockPreview(cardModel, owner, combatState, rawAmt, props)
                : enchanted;
            var baseForColor = !runGlobalHooks && cardModel.IsEnchantmentPreview && !ctx.IsUpgradePreview ? rawAmt : enchanted;
            return new SsaOpPreview(baseForColor, preview);
        }

        if (TryExtractConstBaseFromScaledVar(region, b.Amount, out var baseConst))
        {
            var enchantedBaseOnly = ApplyEnchantmentBlock(cardModel, baseConst);
            var baseForColor = !runGlobalHooks && cardModel.IsEnchantmentPreview && !ctx.IsUpgradePreview ? baseConst : enchantedBaseOnly;
            if (runGlobalHooks && owner is not null && combatState is not null && TryEvalReadOnlyInt(b.Amount, known, out var fullAmt))
            {
                var clamped = Math.Max(0, fullAmt);
                var enchTotal = ApplyEnchantmentBlock(cardModel, clamped);
                var liveTotal = ComputeLiveBlockPreview(cardModel, owner, combatState, clamped, props);
                return new SsaOpPreview(enchantedBaseOnly, enchantedBaseOnly, CalculatedBaseAmount: enchTotal, CalculatedPreviewAmount: liveTotal);
            }
            if (enchantedBaseOnly != baseConst)
                return new SsaOpPreview(baseForColor, enchantedBaseOnly);
            return null;
        }

        var outsideBonus = Math.Max(0, ApplyEnchantmentBlock(cardModel, 0));
        if (runGlobalHooks && owner is not null && combatState is not null && TryEvalReadOnlyInt(b.Amount, known, out var dynRaw))
        {
            var clamped = Math.Max(0, dynRaw);
            var enchTotal = ApplyEnchantmentBlock(cardModel, clamped);
            var liveTotal = ComputeLiveBlockPreview(cardModel, owner, combatState, clamped, props);
            return new SsaOpPreview(clamped, clamped, CalculatedBaseAmount: enchTotal, CalculatedPreviewAmount: liveTotal, EnchantedBonusOutsideCombat: outsideBonus);
        }
        return outsideBonus > 0 ? new SsaOpPreview(0, 0, EnchantedBonusOutsideCombat: outsideBonus) : null;
    }

    private static bool TryExtractConstBaseFromScaledVar(SsaRegion region, IntExpr expr, out int baseConst)
    {
        if (expr is IntExpr.Var v)
        {
            var op = region.Operations.FirstOrDefault(o => o.Output?.Name == v.Value.Name);
            if (op is AddIntOp { Left: IntExpr.Const lc, Right: IntExpr.Var rhs }
                && region.Operations.Any(o => o.Output?.Name == rhs.Value.Name && o is RatioScaleOp or QueryStatOp))
            {
                baseConst = lc.Value;
                return true;
            }
            if (op is SubIntOp { Left: IntExpr.Const sc, Right: IntExpr.Var srhs }
                && region.Operations.Any(o => o.Output?.Name == srhs.Value.Name && o is RatioScaleOp))
            {
                baseConst = sc.Value;
                return true;
            }
        }
        baseConst = 0;
        return false;
    }

    private static Creature? ResolvePreviewTarget(TargetExpr targetExpr, Creature? hoveredTarget, ICombatState combatState) => targetExpr switch
    {
        TargetExpr.SelectedEnemy => hoveredTarget,
        TargetExpr.LowestHpEnemy => combatState.HittableEnemies.Where(e => e.IsAlive).OrderBy(e => e.CurrentHp).FirstOrDefault(),
        _ => null
    };

    private static int ApplyEnchantmentDamage(SsaCardModel card, decimal baseDamage, ValueProp props)
    {
        var num = baseDamage;
        if (card.Enchantment is { } ench)
        {
            num += ench.EnchantDamageAdditive(num, props);
            num *= ench.EnchantDamageMultiplicative(num, props);
        }
        return (int)Math.Max(0m, num);
    }

    private static int ApplyEnchantmentBlock(SsaCardModel card, decimal baseBlock)
    {
        var num = baseBlock;
        if (card.Enchantment is { } ench)
        {
            num += ench.EnchantBlockAdditive(num);
            num *= ench.EnchantBlockMultiplicative(num);
        }
        return (int)Math.Max(0m, num);
    }

    private static int ComputeLiveDamagePreview(
        SsaCardModel cardModel,
        Player owner,
        ICombatState combatState,
        Creature? target,
        Creature? dealer,
        decimal rawDamage,
        ValueProp props,
        CardPreviewMode previewMode)
    {
        var num = Hook.ModifyDamage(
            owner.RunState, combatState, target, dealer, rawDamage, props,
            cardModel, null, ModifyDamageHookType.All, previewMode, out _);
        if (target is not null)
        {
            var results = CreatureCmd.GetDamageResultsPreview(
                owner.RunState, combatState, target, num, props, dealer ?? owner.Creature, cardModel, DamagePreviewTiming.Immediate);
            num = results.Sum(d => d.TotalDamage + d.OverkillDamage);
        }
        return (int)Math.Max(0m, num);
    }

    private static int ComputeLiveBlockPreview(
        SsaCardModel cardModel,
        Player owner,
        ICombatState combatState,
        decimal rawBlock,
        ValueProp props)
    {
        var num = Hook.ModifyBlock(combatState, owner.Creature, rawBlock, props, cardModel, null, out _);
        return (int)Math.Max(0m, num);
    }
}
