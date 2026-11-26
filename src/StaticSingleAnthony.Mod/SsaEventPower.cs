using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;
using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;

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
    public int ArmingPlayId { get; private set; } = -1;
    public int TriggerCount { get; private set; }
    public int TurnTriggerCount { get; private set; }
    public Dictionary<string, object?> CapturedValues { get; private set; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> InstanceState { get; private set; } = new(StringComparer.Ordinal);
    public Dictionary<string, object?> ExtraData { get; private set; } = new(StringComparer.Ordinal);
    public SsaCardModel? SourceCardModel { get; private set; }

    private string? _costRulePredicateId;
    private int _costRuleNewCost;
    private bool _costRuleHasLimit;

    private DamageSide? _dmgRuleSide;
    private string? _dmgRuleActorConditionId;

    private TurnActionKind? _actionLimitKind;
    private readonly List<CardModel> _cardsBeingPlayed = [];

    private CombatStatKind? _cardStatKind;
    private string? _cardStatPredicateId;
    private int _cardStatMaxCardsPerTurn;

    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;
    public override PowerInstanceType InstanceType => PowerInstanceType.Instanced;
    public override int DisplayAmount => _actionLimitKind is not null ? Math.Max(0, RuleAmount) : base.DisplayAmount;

    public int ConfigureEvent(
        SsaCardModel cardModel,
        SsaCard sourceCard,
        OnEventOp listenerOp,
        Dictionary<string, object?> capturedValues,
        int armingPlayId)
    {
        SourceCardModel = cardModel;
        SourceCard = sourceCard;
        ListenerOp = listenerOp;
        CapturedValues = new Dictionary<string, object?>(capturedValues, StringComparer.Ordinal);
        InstanceState = new Dictionary<string, int>(StringComparer.Ordinal);
        ArmingPlayId = armingPlayId;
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
        if (ListenerOp?.StateSlots is not { Count: > 0 } slots) return;
        var exposed = slots.FirstOrDefault(s => s.ExposedAsAmount);
        if (exposed is not null && InstanceState.TryGetValue(exposed.Name, out var val))
            SetAmount(Math.Max(1, val), silent: true);
    }

    public void ConfigureRule(
        SsaCardModel cardModel,
        SsaCard sourceCard,
        string ruleId,
        int amount,
        EventLifetime lifetime)
    {
        SourceCardModel = cardModel;
        SourceCard = sourceCard;
        ActiveRuleId = ruleId;
        RuleAmount = amount;
        RuleLifetime = lifetime;
        RemoveAtTurnEnd = lifetime == EventLifetime.ThisTurn;
    }

    public int ConfigureCostRule(
        SsaCardModel cardModel,
        SsaCard sourceCard,
        string predicateId,
        int newCost,
        EventLifetime lifetime,
        int? maxCount)
    {
        SourceCardModel = cardModel;
        SourceCard = sourceCard;
        _costRulePredicateId = predicateId;
        _costRuleNewCost = Math.Max(0, newCost);
        _costRuleHasLimit = maxCount is not null;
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
                ? (chinese ? SourceCard.Shell.ChineseTitle : SourceCard.Shell.EnglishTitle)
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
            var text = SourceCard is not null
                ? SsaRunManager.FormatDescription(SourceCard, chinese)
                : (chinese ? "由 StaticSingleAnthony SSA 生成的持续效果。" : "Persistent SSA effect.");
            table?.MergeWith(new Dictionary<string, string>(StringComparer.Ordinal) { [Id.Entry + ".description"] = text });
            var desc = new LocString("powers", Id.Entry + ".description");
            desc.Add("energyPrefix", SourceCardModel?.Pool.EnergyColorName ?? "ironclad");
            desc.Add("singleStarIcon", "[img]res://images/packed/sprite_fonts/star_icon.png[/img]");
            return desc;
        }
    }

    protected override void AfterCloned()
    {
        base.AfterCloned();
        CapturedValues = new Dictionary<string, object?>(StringComparer.Ordinal);
        InstanceState = new Dictionary<string, int>(StringComparer.Ordinal);
        ExtraData = new Dictionary<string, object?>(StringComparer.Ordinal);
    }

    public override bool ShouldClearBlock(Creature creature)
    {
        if (creature == Owner && SsaSts2Executor.TryCheckShouldClearBlock(ActiveRuleId, creature, out var allowClear))
            return allowClear;
        return !(ActiveRuleId == "retain_block_between_turns" && creature == Owner);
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

    public override bool TryModifyEnergyCostInCombat(CardModel card, decimal originalCost, out decimal modifiedCost)
    {
        if (card.Owner == Owner.Player
            && _costRulePredicateId is not null
            && (!_costRuleHasLimit || RuleAmount > 0)
            && SsaSts2Executor.MatchesPredicate(card, _costRulePredicateId))
        {
            modifiedCost = _costRuleNewCost;
            return true;
        }
        modifiedCost = originalCost;
        return false;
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

        return Math.Max(0m, mult);
    }

    public override decimal ModifyBlockMultiplicative(Creature target, decimal block, ValueProp props, CardModel? cardSource, CardPlay? cardPlay)
    {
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
                return Math.Max(0m, 1.0m + RuleAmount / 100m);
        }
        return 1.0m;
    }

    public override async Task BeforeSideTurnStart(PlayerChoiceContext choiceContext, CombatSide side, IReadOnlyList<Creature> participants, ICombatState combatState)
    {
        if (side != Owner.Side) return;
        TurnTriggerCount = 0;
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
        if (side == Owner.Side && RemoveAtTurnEnd)
            await PowerCmd.Remove(this);
    }

    public override Task BeforeCardPlayed(CardPlay cardPlay)
    {
        if (_actionLimitKind == TurnActionKind.CardPlay
            && cardPlay.Card.Owner == Owner.Player
            && cardPlay.Card != SourceCardModel)
        {
            _cardsBeingPlayed.Add(cardPlay.Card);
        }
        return Task.CompletedTask;
    }

    public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        if (cardPlay.Card.Owner != Owner.Player) return;
        if (_costRuleHasLimit
            && _costRulePredicateId is not null
            && cardPlay.Card != SourceCardModel
            && SsaSts2Executor.MatchesPredicate(cardPlay.Card, _costRulePredicateId)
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
        await TryFireAsync("card_played", choiceContext, eventCard: cardPlay.Card, playId: cardPlay.Card.GetHashCode());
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
            _ => false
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
    }

    public override async Task AfterBlockGained(Creature creature, decimal amount, ValueProp props, CardModel? cardSource)
    {
        if (creature != Owner || amount <= 0m) return;
        await TryFireAsync("block_gained", new ThrowingPlayerChoiceContext(), eventActor: creature);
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
            await TryFireAsync("owner_hp_lost_during_turn", new ThrowingPlayerChoiceContext(), eventActor: creature);
    }

    public override async Task AfterPowerAmountChanged(PlayerChoiceContext choiceContext, PowerModel power, decimal amount, Creature? applier, CardModel? cardSource)
    {
        if (power is VulnerablePower && applier == Owner && amount > 0m)
            await TryFireAsync("vulnerable_applied", choiceContext, eventActor: power.Owner);
    }

    public override async Task AfterStarsGained(int amount, Player gainer)
    {
        if (amount > 0 && gainer == Owner.Player)
            await TryFireAsync("star_gained", new ThrowingPlayerChoiceContext(), eventActor: Owner);
    }

    public override async Task AfterStarsSpent(int amount, Player spender)
    {
        if (amount > 0 && spender == Owner.Player)
            await TryFireAsync("star_spent", new ThrowingPlayerChoiceContext(), eventActor: Owner);
    }

    internal async Task TryFireAsync(
        string eventId,
        PlayerChoiceContext choiceContext,
        CardModel? eventCard = null,
        Creature? eventActor = null,
        int playId = -1)
    {
        if (ListenerOp is not { } ev || SourceCard is null || SourceCardModel is null) return;
        if (!string.Equals(ev.EventId, eventId, StringComparison.Ordinal)) return;
        if (ev.ExcludeArmingPlay && playId != -1 && playId == ArmingPlayId) return;

        TriggerCount++;
        TurnTriggerCount++;

        Flash();
        await SsaSts2Executor.ExecuteTriggeredBodyAsync(
            SourceCardModel, SourceCard, ev.Body, CapturedValues, choiceContext, eventCard, eventActor, this);
        SyncExposedAmount();
    }
}
