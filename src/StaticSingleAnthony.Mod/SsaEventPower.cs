using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.FoolArrows;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;
using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using StsCardKeyword = MegaCrit.Sts2.Core.Entities.Cards.CardKeyword;
using StsCardType = MegaCrit.Sts2.Core.Entities.Cards.CardType;

namespace StaticSingleAnthony.Mod;

/// <summary>
/// General-purpose instanced PowerModel executing SSA OnEventOp listeners (Combat / ThisTurn)
/// and combat-wide ApplyRuleOp modifiers natively inside STS2's hook pipeline.
/// </summary>
public sealed class SsaEventPower : PowerModel
{
    public SsaCard? SourceCard { get; private set; }
    public OnEventOp? ListenerOp { get; private set; }
    public string? ActiveRuleId { get; private set; }
    public int RuleAmount { get; private set; }
    public EventLifetime RuleLifetime { get; private set; } = EventLifetime.Combat;
    public bool RemoveAtTurnEnd { get; private set; }
    private CardPlay? _armingPlay;
    private (string PredicateId, string ChargeSlot)? _limitedCardReplay;
    public int TriggerCount { get; private set; }
    public int TurnTriggerCount { get; private set; }
    public Dictionary<string, object?> CapturedValues { get; private set; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> InstanceState { get; private set; } = new(StringComparer.Ordinal);
    public Dictionary<string, object?> ExtraData { get; private set; } = new(StringComparer.Ordinal);
    public SsaCardModel? SourceCardModel { get; private set; }

    private string? _costRulePredicateId;
    private int _costRuleNewCost;
    private bool _costRuleHasLimit;
    private bool _costRuleHandOrPlayOnly;

    private DamageSide? _dmgRuleSide;
    private string? _dmgRuleActorConditionId;

    private TurnActionKind? _actionLimitKind;
    private int _actionLimitInitialAmount;
    private readonly List<CardModel> _cardsBeingPlayed = [];

    private CombatStatKind? _cardStatKind;
    private string? _cardStatPredicateId;
    private int _cardStatMaxCardsPerTurn;

    private PowerType _powerType = PowerType.Buff;
    private ModelId? _sameCardId;
    private bool _statusDrawnFirstUsedThisTurn;
    private HashSet<int>? _completedMelodies;
    private bool _firstArrowDislodgedUsedThisTurn;
    private CardModel? _nextShotSource;
    private AttackCommand? _nextShotAttack;
    private PowerModel? _cachedIconTemplate;

    private static IReadOnlyList<PowerModel>? _buffIconPool;
    private static IReadOnlyList<PowerModel>? _debuffIconPool;

    public override PowerType Type => _powerType;
    public override PowerStackType StackType => PowerStackType.Counter;
    public override PowerInstanceType InstanceType => PowerInstanceType.Instanced;
    public override int DisplayAmount
    {
        get
        {
            if (_actionLimitKind is not null)
                return Math.Max(0, RuleAmount);
            if (ListenerOp?.StateSlots is { Count: > 0 } slots
                && slots.FirstOrDefault(s => s.ExposedAsAmount) is { } exposed
                && InstanceState.TryGetValue(exposed.Name, out var exposedVal))
            {
                return Math.Max(0, exposedVal);
            }
            return base.DisplayAmount;
        }
    }
    public ModelId? SameCardId => _sameCardId;

    /// <summary>
    /// Deterministically selects a varied, valid vanilla PowerModel icon fixed to this card's identity
    /// so generated Powers visually distinguish themselves without reusing Strength's icon everywhere.
    /// </summary>
    public PowerModel ResolveIconTemplate()
    {
        if (_cachedIconTemplate is not null)
            return _cachedIconTemplate;

        var keySource = SourceCardModel?.Id.Entry ?? SourceCard?.Shell.Id;
        var extraKey = ResolveIconVariantKey();
        if (string.IsNullOrEmpty(keySource) && string.IsNullOrEmpty(extraKey))
            return _powerType == PowerType.Debuff ? ModelDb.Power<WeakPower>() : ModelDb.Power<StrengthPower>();

        EnsureIconPoolsInitialized();
        var pool = _powerType == PowerType.Debuff ? _debuffIconPool! : _buffIconPool!;
        if (pool.Count == 0)
            return _powerType == PowerType.Debuff ? ModelDb.Power<WeakPower>() : ModelDb.Power<StrengthPower>();

        var combinedKey = $"{keySource ?? ""}|{SourceCard?.Shell.EnglishTitle ?? ""}|{extraKey}";
        var hash = 2166136261u;
        foreach (var ch in combinedKey)
            hash = (hash ^ ch) * 16777619u;

        _cachedIconTemplate = pool[(int)(hash % (uint)pool.Count)];
        return _cachedIconTemplate;
    }

    private string ResolveIconVariantKey()
    {
        if (!string.IsNullOrEmpty(ActiveRuleId))
            return ActiveRuleId;
        if (ListenerOp is not null)
            return $"ev:{ListenerOp.EventId}";
        if (_dmgRuleSide is { } side)
            return $"dmg:{side}:{_dmgRuleActorConditionId}";
        if (_costRulePredicateId is not null)
            return $"cost:{_costRulePredicateId}:{_costRuleNewCost}";
        if (_actionLimitKind is { } act)
            return $"limit:{act}";
        if (_cardStatKind is { } csk)
            return $"stat:{csk}:{_cardStatPredicateId}";
        return "";
    }

    private static void EnsureIconPoolsInitialized()
    {
        if (_buffIconPool is not null && _debuffIconPool is not null)
            return;

        var stsAsm = typeof(PowerModel).Assembly;
        var validPowers = ModelDb.AllPowers
            .Where(p => p is not SsaEventPower
                && p.GetType().Assembly == stsAsm
                && !p.ResolvedBigIconPath.EndsWith("missing_power.png", StringComparison.OrdinalIgnoreCase)
                && Godot.ResourceLoader.Exists(p.PackedIconPath))
            .OrderBy(p => p.Id.Entry, StringComparer.Ordinal)
            .ToArray();

        _buffIconPool = validPowers.Where(p => p.Type == PowerType.Buff).ToArray();
        _debuffIconPool = validPowers.Where(p => p.Type == PowerType.Debuff).ToArray();
    }

    public void ConfigureSameCardRule(
        SsaCardModel cardModel,
        SsaCard sourceCard,
        string ruleId,
        ModelId sameCardId,
        int amount,
        PowerType powerType = PowerType.Buff,
        EventLifetime lifetime = EventLifetime.Combat)
    {
        SourceCardModel = cardModel;
        SourceCard = sourceCard;
        ActiveRuleId = ruleId;
        _sameCardId = sameCardId;
        _powerType = powerType;
        RuleAmount = amount;
        RuleLifetime = lifetime;
        RemoveAtTurnEnd = lifetime == EventLifetime.ThisTurn;
    }

    public void MergeRuleAmount(int delta)
    {
        RuleAmount += delta;
        SetAmount(Math.Max(1, RuleAmount), silent: true);
        InvokeDisplayAmountChanged();
    }

    public int ConfigureEvent(
        SsaCardModel cardModel,
        SsaCard sourceCard,
        OnEventOp listenerOp,
        Dictionary<string, object?> capturedValues,
        CardPlay? armingPlay)
    {
        SourceCardModel = cardModel;
        SourceCard = sourceCard;
        ListenerOp = listenerOp;
        _limitedCardReplay = SsaEventTriggerComposer.MatchLimitedCardReplay(listenerOp);
        CapturedValues = new Dictionary<string, object?>(capturedValues, StringComparer.Ordinal);
        InstanceState = new Dictionary<string, int>(StringComparer.Ordinal);
        _armingPlay = armingPlay;
        RuleLifetime = listenerOp.Lifetime;
        RemoveAtTurnEnd = listenerOp.Lifetime == EventLifetime.ThisTurn;

        var initialAmount = 1;
        if (listenerOp.StateSlots is { Count: > 0 })
        {
            foreach (var slot in listenerOp.StateSlots)
            {
                var initVal = slot.InitialInt is null
                    ? 0
                    : SsaSts2Executor.EvalStaticInt(slot.InitialInt, CapturedValues);
                InstanceState[slot.Name] = initVal;
                if (slot.ExposedAsAmount)
                    initialAmount = Math.Max(1, initVal);
            }
        }
        return initialAmount;
    }

    public void MergeAdditiveState(OnEventOp listenerOp, Dictionary<string, object?> values)
    {
        if (listenerOp.StateSlots is not { Count: > 0 }) return;
        foreach (var slot in listenerOp.StateSlots)
        {
            var delta = slot.InitialInt is null
                ? 0
                : SsaSts2Executor.EvalStaticInt(slot.InitialInt, values);
            InstanceState[slot.Name] = InstanceState.GetValueOrDefault(slot.Name) + delta;
        }
        SyncExposedAmount();
    }

    public void SyncExposedAmount()
    {
        if (Owner is null || !Owner.Powers.Contains(this)) return;
        if (ListenerOp?.StateSlots is not { Count: > 0 } slots) return;
        var exposed = slots.FirstOrDefault(s => s.ExposedAsAmount);
        if (exposed is not null && InstanceState.TryGetValue(exposed.Name, out var val))
        {
            SetAmount(Math.Max(1, val), silent: true);
            InvokeDisplayAmountChanged();
        }
    }

    public void ConfigureRule(
        SsaCardModel cardModel,
        SsaCard sourceCard,
        string ruleId,
        int amount,
        EventLifetime lifetime,
        PowerType powerType = PowerType.Buff)
    {
        SourceCardModel = cardModel;
        SourceCard = sourceCard;
        ActiveRuleId = ruleId;
        RuleAmount = amount;
        RuleLifetime = lifetime;
        RemoveAtTurnEnd = lifetime == EventLifetime.ThisTurn;
        _powerType = powerType;
    }

    public int ConfigureCostRule(
        SsaCardModel cardModel,
        SsaCard sourceCard,
        string predicateId,
        int newCost,
        EventLifetime lifetime,
        int? maxCount,
        bool handOrPlayOnly)
    {
        SourceCardModel = cardModel;
        SourceCard = sourceCard;
        _costRulePredicateId = predicateId;
        _costRuleNewCost = Math.Max(0, newCost);
        _costRuleHasLimit = maxCount is not null;
        _costRuleHandOrPlayOnly = handOrPlayOnly;
        RuleAmount = maxCount ?? 1;
        RuleLifetime = lifetime;
        RemoveAtTurnEnd = lifetime == EventLifetime.ThisTurn;
        return Math.Max(1, RuleAmount);
    }

    public int ConfigureDamageRule(
        SsaCardModel cardModel,
        SsaCard sourceCard,
        DamageSide side,
        string actorConditionId,
        int percentDelta,
        EventLifetime lifetime)
    {
        SourceCardModel = cardModel;
        SourceCard = sourceCard;
        _dmgRuleSide = side;
        _dmgRuleActorConditionId = actorConditionId;
        RuleAmount = percentDelta;
        RuleLifetime = lifetime;
        RemoveAtTurnEnd = lifetime == EventLifetime.ThisTurn;
        return Math.Max(1, Math.Abs(percentDelta));
    }

    public int ConfigureTurnActionLimit(
        SsaCardModel cardModel,
        SsaCard sourceCard,
        TurnActionKind action,
        int maxRemaining,
        EventLifetime lifetime)
    {
        SourceCardModel = cardModel;
        SourceCard = sourceCard;
        _actionLimitKind = action;
        RuleAmount = Math.Max(0, maxRemaining);
        _actionLimitInitialAmount = RuleAmount;
        RuleLifetime = lifetime;
        RemoveAtTurnEnd = lifetime == EventLifetime.ThisTurn;
        return Math.Max(1, RuleAmount);
    }

    public int ConfigureTurnCardMultiplier(
        SsaCardModel cardModel,
        SsaCard sourceCard,
        CombatStatKind stat,
        string predicateId,
        int percentDelta,
        int maxCardsPerTurn,
        EventLifetime lifetime)
    {
        SourceCardModel = cardModel;
        SourceCard = sourceCard;
        _cardStatKind = stat;
        _cardStatPredicateId = predicateId;
        RuleAmount = percentDelta;
        _cardStatMaxCardsPerTurn = Math.Max(1, maxCardsPerTurn);
        RuleLifetime = lifetime;
        RemoveAtTurnEnd = lifetime == EventLifetime.ThisTurn;
        return Math.Max(1, _cardStatMaxCardsPerTurn);
    }

    public override LocString Title
    {
        get
        {
            var table = LocManager.Instance?.GetTable("powers");
            var chinese = LocManager.Instance?.Language is "zhs" or "zht";
            var title = SourceCard is not null
                ? (ActiveRuleId == "__same_card_dmg_boost"
                    ? (chinese ? $"{SourceCard.Shell.ChineseTitle}（伤害+{RuleAmount}）" : $"{SourceCard.Shell.EnglishTitle} (+{RuleAmount} Dmg)")
                    : ActiveRuleId == "__same_card_dmg_double"
                        ? (chinese ? $"{SourceCard.Shell.ChineseTitle}（受到双倍伤害）" : $"{SourceCard.Shell.EnglishTitle} (Double Dmg)")
                        : (chinese ? SourceCard.Shell.ChineseTitle : SourceCard.Shell.EnglishTitle))
                : (chinese ? "SSA 触发效果" : "SSA Effect");
            table?.MergeWith(new Dictionary<string, string>(StringComparer.Ordinal) { [Id.Entry + ".title"] = title });
            return new LocString("powers", Id.Entry + ".title");
        }
    }

    public override LocString Description
    {
        get
        {
            var table = LocManager.Instance?.GetTable("powers");
            var chinese = LocManager.Instance?.Language is "zhs" or "zht";
            var text = FormatScopedDescription(chinese);
            table?.MergeWith(new Dictionary<string, string>(StringComparer.Ordinal) { [Id.Entry + ".description"] = text });
            var desc = new LocString("powers", Id.Entry + ".description");
            desc.Add("energyPrefix", SourceCardModel?.Pool.EnergyColorName ?? "ironclad");
            desc.Add("singleStarIcon", "[img]res://images/packed/sprite_fonts/star_icon.png[/img]");
            return desc;
        }
    }

    private string FormatScopedDescription(bool chinese)
    {
        if (SourceCard is null)
            return chinese ? "由 StaticSingleAnthony SSA 生成的持续效果。" : "Persistent SSA effect.";

        if (ActiveRuleId == "__same_card_dmg_boost")
        {
            return chinese
                ? $"本场战斗中，[gold]{SourceCard.Shell.ChineseTitle}[/gold]造成的所有攻击伤害增加{RuleAmount}点。"
                : $"[gold]{SourceCard.Shell.EnglishTitle}[/gold] deals {RuleAmount} additional Attack damage this combat.";
        }
        if (ActiveRuleId == "__same_card_dmg_double")
        {
            return chinese
                ? $"[gold]{SourceCard.Shell.ChineseTitle}[/gold]对该目标造成的攻击伤害翻倍。"
                : $"[gold]{SourceCard.Shell.EnglishTitle}[/gold] deals double Attack damage to this target.";
        }
        if (ActiveRuleId == "__show_off_scaling")
        {
            return chinese
                ? $"如果本回合有非爪牙敌人死亡，[gold]{SourceCard.Shell.ChineseTitle}[/gold]的[gold]瞄准[/gold]永久+{RuleAmount}。"
                : $"If a non-Minion enemy dies this turn, permanently increase [gold]{SourceCard.Shell.EnglishTitle}[/gold]'s [gold]Aim[/gold] by {RuleAmount}.";
        }
        if (ActiveRuleId == "next_shot_kill_grants_run_aim")
        {
            return chinese
                ? $"若你的下一次射击击杀敌人，[gold]{SourceCard.Shell.ChineseTitle}[/gold]的[gold]瞄准[/gold]永久增加{RuleAmount}。"
                : $"If your next Shot kills an enemy, [gold]{SourceCard.Shell.EnglishTitle}[/gold] permanently grants {RuleAmount} more [gold]Aim[/gold].";
        }
        if (ActiveRuleId == "__temp_dex_loss")
        {
            var abs = Math.Abs(RuleAmount);
            return chinese
                ? $"在你的回合结束时，回复{abs}点[gold]敏捷[/gold]。"
                : $"At the end of your turn, regain {abs} [gold]Dexterity[/gold].";
        }

        var singleOp = ResolveSinglePowerOp();
        if (singleOp is not null)
        {
            try
            {
                var scopedShell = SourceCard.Shell with { Keywords = [], CustomKeywords = [] };
                var scopedCard = new SsaCard(scopedShell, SourceCard.EnvParameters, SsaRegion.FromOps(singleOp));
                var scopedText = SsaRunManager.FormatDescription(scopedCard, chinese);
                if (!string.IsNullOrWhiteSpace(scopedText))
                    return scopedText;
            }
            catch
            {
                // Fall back to full source card formatting if an isolated op references outer context.
            }
        }

        return SsaRunManager.FormatDescription(SourceCard, chinese);
    }

    private SsaOp? ResolveSinglePowerOp()
    {
        if (ListenerOp is not null)
        {
            if (ListenerOp.StateSlots is [{ Name: "turns_left" } slot]
                && InstanceState.TryGetValue("turns_left", out var remTurns)
                && remTurns >= 1)
            {
                return ListenerOp with
                {
                    StateSlots = [slot with { InitialInt = new IntExpr.Const(remTurns, Upgradable: false) }]
                };
            }
            return ListenerOp;
        }
        if (_dmgRuleSide is { } side)
            return new DamageMultiplierRuleOp(side, _dmgRuleActorConditionId ?? "any", new IntExpr.Const(RuleAmount, Upgradable: false), RuleLifetime);
        if (_costRulePredicateId is not null)
            return new ModifyCardCostRuleOp(_costRulePredicateId, new IntExpr.Const(_costRuleNewCost, Upgradable: false), RuleLifetime,
                _costRuleHasLimit ? new IntExpr.Const(RuleAmount, Upgradable: false) : null, _costRuleHandOrPlayOnly);
        if (_actionLimitKind is { } act)
            return new TurnActionLimitOp(act, new IntExpr.Const(RuleAmount, Upgradable: false), RuleLifetime);
        if (_cardStatKind is { } csk)
            return new TurnCardMultiplierOp(csk, _cardStatPredicateId ?? "any", new IntExpr.Const(RuleAmount, Upgradable: false),
                new IntExpr.Const(_cardStatMaxCardsPerTurn, Upgradable: false), RuleLifetime);
        if (!string.IsNullOrEmpty(ActiveRuleId))
            return new ApplyRuleOp(ActiveRuleId, RuleAmount > 0 ? new IntExpr.Const(RuleAmount, Upgradable: false) : null);
        return null;
    }

    protected override void AfterCloned()
    {
        base.AfterCloned();
        CapturedValues = new Dictionary<string, object?>(StringComparer.Ordinal);
        InstanceState = new Dictionary<string, int>(StringComparer.Ordinal);
        ExtraData = new Dictionary<string, object?>(StringComparer.Ordinal);
        _armingPlay = null;
        _costRulePredicateId = null;
        _dmgRuleSide = null;
        _actionLimitKind = null;
        _actionLimitInitialAmount = 0;
        _cardsBeingPlayed.Clear();
        _cardStatKind = null;
        _powerType = PowerType.Buff;
        _sameCardId = null;
        _statusDrawnFirstUsedThisTurn = false;
        _completedMelodies = null;
        _firstArrowDislodgedUsedThisTurn = false;
        _cachedIconTemplate = null;
    }

    public override bool ShouldFlush(Player player)
    {
        if (player == Owner.Player && ActiveRuleId == "silent_well_laid_plans")
            return false;
        return true;
    }

    public override int ModifyCardPlayCount(CardModel card, Creature? target, int playCount)
    {
        if (Owner?.Player is { } player && card.Owner == player && Owner == player.Creature)
        {
            if (_limitedCardReplay is { } replay && InstanceState.GetValueOrDefault(replay.ChargeSlot) > 0
                && SsaSts2Executor.MatchesPredicate(card, replay.PredicateId))
                return playCount + 1;
            if (ActiveRuleId == "silent_replay_next_skills"
                && card != SourceCardModel
                && card.Type == StsCardType.Skill
                && RuleAmount > 0)
            {
                return playCount + 1;
            }
            if (ActiveRuleId == "defect_signal_boost"
                && card != SourceCardModel
                && card.Type == StsCardType.Power
                && RuleAmount > 0)
            {
                return playCount + 1;
            }
        }
        return playCount;
    }

    public override async Task AfterModifyingCardPlayCount(CardModel card)
    {
        if (_limitedCardReplay is not { } replay) return;
        TriggerCount++;
        TurnTriggerCount++;
        Flash();
        if (--InstanceState[replay.ChargeSlot] == 0)
            await PowerCmd.Remove(this);
        else
            SyncExposedAmount();
    }

    public override bool TryModifyKeywordsInCombat(CardModel card, ISet<StsCardKeyword> keywords)
    {
        if (ActiveRuleId == "silent_shivs_retain"
            && Owner?.Player is { } player
            && card.Owner == player
            && card.Tags.Contains(CardTag.Shiv))
        {
            return keywords.Add(StsCardKeyword.Retain);
        }
        return false;
    }

    public override Task AfterApplied(Creature? applier, CardModel? cardSource)
    {
        if (ActiveRuleId == "silent_shivs_retain" && Owner?.Player is { } player)
            InvokeKeywordsChangedOnShivs(player);
        return Task.CompletedTask;
    }

    public override Task AfterRemoved(Creature oldOwner)
    {
        if (ActiveRuleId == "silent_shivs_retain" && oldOwner.Player is { } player)
            InvokeKeywordsChangedOnShivs(player);
        return Task.CompletedTask;
    }

    private static void InvokeKeywordsChangedOnShivs(Player player)
    {
        if (player.PlayerCombatState is null) return;
        foreach (var card in player.PlayerCombatState.AllCards.Where(c => c.Tags.Contains(CardTag.Shiv)))
            card.InvokeKeywordsChanged();
    }

    public override decimal ModifyDamageAdditive(Creature? target, decimal amount, ValueProp props, Creature? dealer, CardModel? cardSource, CardPlay? cardPlay)
    {
        if (ActiveRuleId == "__same_card_dmg_boost"
            && dealer == Owner
            && props.IsPoweredAttack()
            && cardSource is not null
            && _sameCardId is not null
            && cardSource.Id == _sameCardId)
        {
            return RuleAmount;
        }
        if (ActiveRuleId == "silent_first_shiv_bonus"
            && dealer == Owner
            && props.IsPoweredAttack()
            && cardSource is not null
            && cardSource.Tags.Contains(CardTag.Shiv)
            && Owner?.Player is { } player
            && CombatState is not null)
        {
            var finishedShivs = CombatManager.Instance.History.CardPlaysFinished
                .Count(e => e.HappenedThisTurn(CombatState)
                    && e.CardPlay.Card.Tags.Contains(CardTag.Shiv)
                    && e.CardPlay.Player == player);
            if (finishedShivs == 0)
                return RuleAmount;
        }
        return 0m;
    }

    public override bool ShouldClearBlock(Creature creature)
    {
        if (creature == Owner && SsaSts2Executor.TryCheckShouldClearBlock(ActiveRuleId, creature, out var allowClear))
            return allowClear;
        return !(ActiveRuleId is "retain_block_between_turns" or "keep_block_next_turn" && creature == Owner);
    }

    public override bool ShouldDraw(Player player, bool fromHandDraw)
    {
        if (fromHandDraw || player != Owner.Player) return true;
        if (_actionLimitKind == TurnActionKind.CardDraw)
            return RuleAmount > 0;
        return true;
    }

    public override bool ShouldPlay(CardModel card, AutoPlayType _)
    {
        if (card.Owner != Owner.Player) return true;
        if (_actionLimitKind == TurnActionKind.CardPlay)
            return RuleAmount > _cardsBeingPlayed.Count;
        return true;
    }

    private bool MatchesCostRule(CardModel card) =>
        card.Owner == Owner.Player && _costRulePredicateId is { } predicate
        && (!_costRuleHasLimit || RuleAmount > 0)
        && (!_costRuleHandOrPlayOnly || card.Pile?.Type is PileType.Hand or PileType.Play)
        && SsaSts2Executor.MatchesPredicate(card, predicate, useLocalCost: true);

    public override bool TryModifyEnergyCostInCombatLate(CardModel card, decimal originalCost, out decimal modifiedCost)
    {
        var matches = MatchesCostRule(card);
        modifiedCost = matches ? _costRuleNewCost : originalCost;
        return matches;
    }

    public override decimal ModifyDamageMultiplicative(Creature? target, decimal amount, ValueProp props, Creature? dealer, CardModel? cardSource, CardPlay? cardPlay)
    {
        var mult = 1.0m;
        if (_dmgRuleSide == DamageSide.Outgoing
            && dealer == Owner
            && target is not null
            && props.IsPoweredAttack()
            && MatchesActorCondition(target, _dmgRuleActorConditionId))
        {
            mult += RuleAmount / 100m;
        }
        else if (_dmgRuleSide == DamageSide.Incoming
            && target == Owner
            && dealer is not null
            && props.IsPoweredAttack()
            && MatchesActorCondition(dealer, _dmgRuleActorConditionId))
        {
            mult += RuleAmount / 100m;
        }

        if (_cardStatKind == CombatStatKind.Damage
            && props.IsPoweredAttack()
            && cardSource is not null
            && cardSource.Owner == Owner.Player
            && !(cardSource.Pile?.Type == PileType.Play && cardSource.CurrentPlayIndex > 0)
            && _cardStatPredicateId is not null
            && SsaSts2Executor.MatchesPredicate(cardSource, _cardStatPredicateId))
        {
            var priorMatches = CombatManager.Instance.History.CardPlaysStarted
                .Where(e => e.HappenedThisTurn(CombatState)
                    && e.CardPlay.Player == Owner.Player
                    && SsaSts2Executor.MatchesPredicate(e.CardPlay.Card, _cardStatPredicateId)
                    && (cardPlay == null || e.CardPlay != cardPlay))
                .Select(e => e.CardPlay)
                .Distinct()
                .Count();
            if (priorMatches < _cardStatMaxCardsPerTurn)
                mult += RuleAmount / 100m;
        }

        if (ActiveRuleId == "__same_card_dmg_double"
            && target == Owner
            && props.IsPoweredAttack()
            && cardSource is not null
            && _sameCardId is not null
            && cardSource.Id == _sameCardId)
        {
            for (var k = 0; k < Math.Min(10, Math.Max(0, RuleAmount)); k++)
                mult *= 2m;
        }

        if (ActiveRuleId == "silent_double_attack_next_turn"
            && dealer == Owner
            && props.IsPoweredAttack()
            && ExtraData.TryGetValue("arming_round", out var armObj)
            && armObj is int armRound
            && CombatState is not null
            && CombatState.RoundNumber > armRound)
        {
            mult *= 2m;
        }

        return Math.Max(0m, mult);
    }

    public override decimal ModifyBlockMultiplicative(Creature target, decimal block, ValueProp props, CardModel? cardSource, CardPlay? cardPlay)
    {
        var mult = 1.0m;
        if (target == Owner && ActiveRuleId == "silent_double_block_this_turn" && props.IsCardOrMonsterMove())
            mult *= 2.0m;
        if (target == Owner
            && _cardStatKind == CombatStatKind.Block
            && props.IsCardOrMonsterMove()
            && cardSource is not null
            && cardSource.Owner == Owner.Player
            && _cardStatPredicateId is not null
            && SsaSts2Executor.MatchesPredicate(cardSource, _cardStatPredicateId))
        {
            var priorMatches = CombatManager.Instance.History.CardPlaysStarted
                .Where(e => e.HappenedThisTurn(CombatState)
                    && e.CardPlay.Player == Owner.Player
                    && SsaSts2Executor.MatchesPredicate(e.CardPlay.Card, _cardStatPredicateId)
                    && (cardPlay == null || e.CardPlay != cardPlay))
                .Select(e => e.CardPlay)
                .Distinct()
                .Count();
            if (priorMatches < _cardStatMaxCardsPerTurn)
                mult = Math.Max(0m, mult * (1.0m + RuleAmount / 100m));
        }
        return mult;
    }

    public override async Task BeforeSideTurnStart(PlayerChoiceContext choiceContext, CombatSide side, IReadOnlyList<Creature> participants, ICombatState combatState)
    {
        if (side != Owner.Side) return;
        TurnTriggerCount = 0;
        _statusDrawnFirstUsedThisTurn = false;
        _completedMelodies = null;
        _firstArrowDislodgedUsedThisTurn = false;
        if (_actionLimitKind is not null && RuleLifetime == EventLifetime.Combat)
        {
            RuleAmount = _actionLimitInitialAmount;
            SetAmount(Math.Max(1, RuleAmount), silent: true);
            InvokeDisplayAmountChanged();
        }
        if (ListenerOp?.StateSlots is { Count: > 0 } slots && InstanceState.ContainsKey("uses_left"))
        {
            var slot = slots.First(s => s.Name == "uses_left");
            InstanceState["uses_left"] = slot.InitialInt is null ? 1 : SsaSts2Executor.EvalStaticInt(slot.InitialInt, CapturedValues);
            SyncExposedAmount();
        }
        if (participants.Contains(Owner))
            await TryFireAsync("before_turn_start", choiceContext);
        if (!Owner.IsPlayer)
            await TryFireAsync("turn_start", choiceContext);
    }

    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        if (player == Owner.Player)
            await TryFireAsync("turn_start", choiceContext);
    }

    public override async Task BeforeSideTurnEnd(PlayerChoiceContext choiceContext, CombatSide side, IEnumerable<Creature> participants)
    {
        if (side != Owner.Side) return;
        await TryFireAsync("turn_end", choiceContext);
    }

    public override async Task AfterSideTurnEnd(PlayerChoiceContext choiceContext, CombatSide side, IEnumerable<Creature> participants)
    {
        if (RuleLifetime == EventLifetime.UntilEnemyTurnEnd)
        {
            if (side == CombatSide.Enemy)
                await PowerCmd.Remove(this);
            return;
        }
        if (ActiveRuleId == "silent_double_attack_next_turn"
            && side == Owner.Side
            && ExtraData.TryGetValue("arming_round", out var armObj)
            && armObj is int armRound
            && CombatState is not null
            && CombatState.RoundNumber > armRound)
        {
            await PowerCmd.Remove(this);
            return;
        }
        if (side != Owner.Side)
            return;
        if (ActiveRuleId == "__temp_dex_loss")
        {
            var restore = Math.Abs(RuleAmount);
            await PowerCmd.Remove(this);
            if (restore > 0)
                await PowerCmd.Apply<DexterityPower>(choiceContext, Owner, restore, Owner, null);
            return;
        }
        if (RemoveAtTurnEnd)
        {
            await PowerCmd.Remove(this);
            return;
        }
        if (ListenerOp?.StateSlots is { } slots)
        {
            foreach (var slot in slots.Where(slot => slot.ResetAtTurnEnd))
                InstanceState[slot.Name] = slot.InitialInt is null ? 0 : SsaSts2Executor.EvalStaticInt(slot.InitialInt, CapturedValues);
            SyncExposedAmount();
        }
    }

    public override async Task BeforeCardPlayed(CardPlay cardPlay)
    {
        if (_costRuleHasLimit && cardPlay.IsFirstInSeries && MatchesCostRule(cardPlay.Card))
        {
            RuleAmount--;
            SetAmount(RuleAmount, silent: true);
            if (RuleAmount == 0)
                await PowerCmd.Remove(this);
        }
        if (_actionLimitKind == TurnActionKind.CardPlay
            && cardPlay.Card.Owner == Owner.Player
            && cardPlay.Card != SourceCardModel)
        {
            _cardsBeingPlayed.Add(cardPlay.Card);
        }
        if (ActiveRuleId == "silent_played_skills_gain_sly"
            && cardPlay.Card.Owner == Owner.Player
            && cardPlay.Card.Type == StsCardType.Skill)
        {
            CardCmd.ApplySingleTurnSly(cardPlay.Card);
        }
    }

    public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        if (cardPlay.Card.Owner != Owner.Player) return;
        if (_nextShotSource == cardPlay.Card)
        {
            await PowerCmd.Remove(this);
            return;
        }
        if ((ActiveRuleId == "silent_replay_next_skills" && cardPlay.Card.Type == StsCardType.Skill
             || ActiveRuleId == "defect_signal_boost" && cardPlay.Card.Type == StsCardType.Power)
            && cardPlay.Card != SourceCardModel
            && RuleAmount > 0)
        {
            RuleAmount--;
            SetAmount(Math.Max(0, RuleAmount), silent: true);
            if (RuleAmount <= 0)
                await PowerCmd.Remove(this);
        }
        if (_actionLimitKind == TurnActionKind.CardPlay && _cardsBeingPlayed.Remove(cardPlay.Card))
        {
            RuleAmount = Math.Max(0, RuleAmount - 1);
            SetAmount(Math.Max(0, RuleAmount), silent: true);
            InvokeDisplayAmountChanged();
        }
        await TryFireAsync("card_played", choiceContext, eventCard: cardPlay.Card, cardPlay: cardPlay);
        if (cardPlay.Card is Soul)
            await TryFireAsync("soul_played", choiceContext, eventCard: cardPlay.Card, cardPlay: cardPlay);
        if (cardPlay.Card.Keywords.Contains(StsCardKeyword.Ethereal))
            await TryFireAsync("ethereal_played", choiceContext, eventCard: cardPlay.Card, cardPlay: cardPlay);
        var gainedWah = SsaSts2Executor.MatchesPredicate(cardPlay.Card, "wah")
            && MelodyCmd.IsFirstPlayOfMelody(cardPlay, CardTag.Wah);
        var gainedCho = SsaSts2Executor.MatchesPredicate(cardPlay.Card, "cho")
            && MelodyCmd.IsFirstPlayOfMelody(cardPlay, CardTag.Cho);
        var gainedKi = SsaSts2Executor.MatchesPredicate(cardPlay.Card, "ki")
            && MelodyCmd.IsFirstPlayOfMelody(cardPlay, CardTag.Ki);
        if (gainedWah)
        {
            await TryFireAsync("melody_wah_gained", choiceContext, eventCard: cardPlay.Card, cardPlay: cardPlay);
            await TryFireAsync("melody_gained", choiceContext, eventCard: cardPlay.Card, cardPlay: cardPlay);
        }
        if (gainedCho)
        {
            await TryFireAsync("melody_cho_gained", choiceContext, eventCard: cardPlay.Card, cardPlay: cardPlay);
            await TryFireAsync("melody_gained", choiceContext, eventCard: cardPlay.Card, cardPlay: cardPlay);
        }
        if (gainedKi)
        {
            await TryFireAsync("melody_ki_gained", choiceContext, eventCard: cardPlay.Card, cardPlay: cardPlay);
            await TryFireAsync("melody_gained", choiceContext, eventCard: cardPlay.Card, cardPlay: cardPlay);
        }
        if ((gainedWah || gainedCho || gainedKi)
            && MelodyCmd.AllMelodiesCompletion(cardPlay) is int completion
            && (_completedMelodies ??= []).Add(completion))
        {
            await TryFireAsync("all_melodies_collected", choiceContext, eventCard: cardPlay.Card, cardPlay: cardPlay);
        }
    }

    public override async Task AfterCardDrawn(PlayerChoiceContext choiceContext, CardModel card, bool fromHandDraw)
    {
        if (card.Owner != Owner.Player) return;
        if (_actionLimitKind == TurnActionKind.CardDraw && !fromHandDraw && RuleAmount > 0)
        {
            RuleAmount = Math.Max(0, RuleAmount - 1);
            SetAmount(Math.Max(0, RuleAmount), silent: true);
            InvokeDisplayAmountChanged();
        }
        await TryFireAsync("card_drawn", choiceContext, eventCard: card);
        if (CombatState is not null && CombatState.CurrentSide == Owner.Side)
            await TryFireAsync("card_drawn_during_turn", choiceContext, eventCard: card);
        if (card.Keywords.Contains(StsCardKeyword.Ethereal))
            await TryFireAsync("ethereal_drawn", choiceContext, eventCard: card);
        if ((card.Type == StsCardType.Status || card is Sadness) && !_statusDrawnFirstUsedThisTurn)
        {
            _statusDrawnFirstUsedThisTurn = true;
            await TryFireAsync("status_drawn_first", choiceContext, eventCard: card);
        }
    }

    private static bool MatchesActorCondition(Creature actor, string? conditionId)
    {
        if (SsaSts2Executor.TryMatchActorCondition(actor, conditionId, out var matched))
            return matched;
        return conditionId switch
        {
            null or "" or "any" => true,
            "vulnerable" => actor.HasPower<VulnerablePower>(),
            "weak" => actor.HasPower<WeakPower>(),
            "poison" => actor.HasPower<PoisonPower>(),
            "doom" => actor.HasPower<DoomPower>(),
            "impaled" => actor.HasPower<ImpaledPower>(),
            _ => SsaSts2Executor.QueryPowerAmount(actor, conditionId) > 0
        };
    }

    public override async Task AfterCardExhausted(PlayerChoiceContext choiceContext, CardModel card, bool causedByEthereal)
    {
        if (card.Owner != Owner.Player) return;
        await TryFireAsync("card_exhausted", choiceContext, eventCard: card);
    }

    public override async Task AfterCardDiscarded(PlayerChoiceContext choiceContext, CardModel card)
    {
        if (card.Owner != Owner.Player) return;
        await TryFireAsync("card_discarded", choiceContext, eventCard: card);
    }

    public override async Task AfterCardGeneratedForCombat(CardModel card, Player? creator)
    {
        if ((creator ?? card.Owner) != Owner.Player) return;
        await TryFireAsync("card_generated", new ThrowingPlayerChoiceContext(), eventCard: card);
        if (card.Type == StsCardType.Status || card is Sadness)
            await TryFireAsync("status_generated", new ThrowingPlayerChoiceContext(), eventCard: card);
        if (card is Sadness)
            await TryFireAsync("sadness_generated", new ThrowingPlayerChoiceContext(), eventCard: card);
    }

    public override async Task AfterArrowImpaled(ImpaledPower power, ArrowSlot arrow, PlayerChoiceContext context, CardModel? source)
    {
        var arrowOwner = arrow.owner?.Creature ?? power.Arrows.FirstOrDefault()?.owner.Creature;
        if (arrowOwner != Owner) return;
        await TryFireAsync("enemy_impaled", context, eventCard: source, eventActor: power.Owner);
    }

    public override async Task AfterArrowShot(Player owner, ArrowSlot? arrow, PlayerChoiceContext context, CardModel? source)
    {
        if (owner != Owner.Player || arrow is null) return;
        if (ActiveRuleId == "next_shot_kill_grants_run_aim")
            _nextShotSource ??= source;
        await TryFireAsync("arrow_shot", context, eventCard: source);
    }

    public override async Task AfterArrowDislodged(ImpaledPower power, ArrowSlot arrow, PlayerChoiceContext context, CardModel? source)
    {
        if (arrow.owner?.Creature != Owner) return;
        await TryFireAsync("arrow_dislodged", context, eventCard: source, eventActor: power.Owner);
        if (!_firstArrowDislodgedUsedThisTurn)
        {
            _firstArrowDislodgedUsedThisTurn = true;
            await TryFireAsync("first_arrow_dislodged", context, eventCard: source, eventActor: power.Owner);
        }
    }

    public override Task BeforeAttack(AttackCommand command)
    {
        if (_nextShotSource is not null && command.Attacker == Owner && command.ModelSource == _nextShotSource)
            _nextShotAttack ??= command;
        return Task.CompletedTask;
    }

    public override async Task AfterAttack(PlayerChoiceContext choiceContext, AttackCommand command)
    {
        if (_nextShotAttack == command)
        {
            await PowerCmd.Remove(this);
            return;
        }
        if (Owner.Player?.Osty is { } osty && command.Attacker == osty)
            await TryFireAsync("osty_attacked", choiceContext);
    }

    public override async Task AfterBlockGained(Creature creature, decimal amount, ValueProp props, CardModel? cardSource)
    {
        if (creature != Owner || amount <= 0m) return;
        await TryFireAsync("block_gained", new ThrowingPlayerChoiceContext(), eventActor: creature, eventAmount: (int)amount);
    }

    public override async Task AfterDamageGiven(PlayerChoiceContext choiceContext, Creature? dealer, DamageResult result, ValueProp props, Creature target, CardModel? cardSource)
    {
        if (dealer is not null && (dealer == Owner || dealer.PetOwner?.Creature == Owner) && props.IsPoweredAttack() && result.TotalDamage > 0)
            await TryFireAsync("owner_or_pet_attack_damage", choiceContext, eventCard: cardSource, eventActor: target, eventAmount: result.TotalDamage);
        if (Owner.Player?.Osty is { } osty && dealer == osty && target != Owner && target != osty && result.TotalDamage > 0)
            await TryFireAsync("osty_hits_enemy", choiceContext, eventCard: cardSource, eventActor: target, eventAmount: result.TotalDamage);
        if (dealer != Owner || target == Owner || !props.IsPoweredAttack()) return;
        if (result.UnblockedDamage > 0)
            await TryFireAsync("attack_unblocked_damage", choiceContext, eventCard: cardSource, eventActor: target, eventAmount: result.UnblockedDamage);
        if (result.TotalDamage > 0)
            await TryFireAsync("attack_damages_enemy", choiceContext, eventCard: cardSource, eventActor: target, eventAmount: result.TotalDamage);
    }

    public override async Task AfterOrbEvoked(PlayerChoiceContext choiceContext, OrbModel orb, IEnumerable<Creature> targets)
    {
        if (Owner.Player is null || Owner != Owner.Player.Creature) return;
        if (orb is LightningOrb)
        {
            var tgt = targets.FirstOrDefault(e => e.IsAlive) ?? CombatState?.HittableEnemies.FirstOrDefault(e => e.IsAlive);
            await TryFireAsync("lightning_evoked", choiceContext, eventActor: tgt);
        }
    }

    public override async Task AfterDeath(PlayerChoiceContext choiceContext, Creature creature, CardModel? source, bool wasRemovalPrevented, float deathAnimLength)
    {
        if (wasRemovalPrevented || creature == Owner) return;
        if (_nextShotAttack is not null && source == _nextShotSource && creature.Side != Owner.Side
            && !creature.HasPower<IllusionPower>() && creature.Powers.All(p => p is MinionPower || p.ShouldOwnerDeathTriggerFatal()))
        {
            _nextShotSource = null;
            _nextShotAttack = null;
            Flash();
            SourceCardModel?.AddRunBonusAim(RuleAmount);
            await PowerCmd.Remove(this);
            return;
        }
        if (ActiveRuleId == "__show_off_scaling"
            && creature.Side != Owner.Side
            && creature.Powers.All(p => p.ShouldOwnerDeathTriggerFatal()))
        {
            Flash();
            SourceCardModel?.AddRunBonusAim(Math.Max(1, RuleAmount));
            await PowerCmd.Remove(this);
            return;
        }
        if (creature.Side != Owner.Side && creature.Powers.All(p => p.ShouldOwnerDeathTriggerFatal()))
            await TryFireAsync("fatal", choiceContext, eventCard: source, eventActor: creature);
        await TryFireAsync("creature_dies", choiceContext, eventActor: creature);
    }

    public override async Task AfterEnergySpent(CardModel card, int amount)
    {
        if (card.Owner == Owner.Player && amount > 0)
            await TryFireAsync("energy_spent", new ThrowingPlayerChoiceContext(), eventCard: card, eventAmount: amount);
    }

    public override async Task AfterShuffle(PlayerChoiceContext choiceContext, Player player)
    {
        if (player == Owner.Player)
            await TryFireAsync("draw_pile_shuffled", choiceContext);
    }

    public override async Task AfterDamageReceived(PlayerChoiceContext choiceContext, Creature target, DamageResult result, ValueProp props, Creature? dealer, CardModel? cardSource)
    {
        if (target != Owner || dealer is null || dealer == Owner) return;
        if (props.HasFlag(ValueProp.Move))
            await TryFireAsync("attack_received", choiceContext, eventActor: dealer);
    }

    public override async Task AfterCurrentHpChanged(Creature creature, decimal delta)
    {
        if (creature == Owner && delta < 0m && CombatState.CurrentSide == Owner.Side)
            await TryFireAsync("owner_hp_lost_during_turn", new ThrowingPlayerChoiceContext(), eventActor: creature, eventAmount: (int)(-delta));
        if (Owner.Player?.Osty is { } osty && creature == osty && delta < 0m)
            await TryFireAsync("osty_loses_hp", new ThrowingPlayerChoiceContext(), eventActor: creature, eventAmount: (int)(-delta));
    }

    public override async Task AfterPowerAmountChanged(PlayerChoiceContext choiceContext, PowerModel power, decimal amount, Creature? applier, CardModel? cardSource)
    {
        if (applier == Owner && amount > 0m)
        {
            if (power is VulnerablePower)
                await TryFireAsync("vulnerable_applied", choiceContext, eventActor: power.Owner);
            if (power is DoomPower)
                await TryFireAsync("doom_applied", choiceContext, eventActor: power.Owner);
            if (power.Type == PowerType.Debuff && power.Owner.Side != Owner.Side)
                await TryFireAsync("debuff_applied", choiceContext, eventActor: power.Owner);
        }
    }

    public override async Task AfterStarsGained(int amount, Player gainer)
    {
        if (amount > 0 && gainer == Owner.Player)
        {
            await TryFireAsync("star_gained", new ThrowingPlayerChoiceContext(), eventActor: Owner, eventAmount: amount);
            await TryFireAsync("star_gained_or_spent", new ThrowingPlayerChoiceContext(), eventActor: Owner, eventAmount: amount);
        }
    }

    public override async Task AfterStarsSpent(int amount, Player spender)
    {
        if (amount > 0 && spender == Owner.Player)
        {
            await TryFireAsync("star_spent", new ThrowingPlayerChoiceContext(), eventActor: Owner, eventAmount: amount);
            await TryFireAsync("star_gained_or_spent", new ThrowingPlayerChoiceContext(), eventActor: Owner, eventAmount: amount);
        }
    }

    internal async Task TryFireAsync(
        string eventId,
        PlayerChoiceContext choiceContext,
        CardModel? eventCard = null,
        Creature? eventActor = null,
        CardPlay? cardPlay = null,
        int eventAmount = 0)
    {
        if (ListenerOp is not { } ev || SourceCard is null || SourceCardModel is null) return;
        if (!string.Equals(ev.EventId, eventId, StringComparison.Ordinal)) return;
        if (_limitedCardReplay is not null) return;
        if (!SsaSts2Executor.MatchesEventSourceZone(ev, SourceCardModel)) return;
        if (ev.ExcludeArmingPlay && cardPlay is not null && ReferenceEquals(cardPlay, _armingPlay)) return;

        TriggerCount++;
        TurnTriggerCount++;

        Flash();
        await SsaSts2Executor.ExecuteTriggeredBodyAsync(
            SourceCardModel, SourceCard, ev.Body, CapturedValues, choiceContext, eventCard, eventActor, this, eventAmount);
        SyncExposedAmount();
    }
}
