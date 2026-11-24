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
    public bool RemoveAtTurnEnd { get; private set; }
    public int ArmingPlayId { get; private set; } = -1;
    public int TriggerCount { get; private set; }
    public int TurnTriggerCount { get; private set; }
    public Dictionary<string, object?> CapturedValues { get; private set; } = new(StringComparer.Ordinal);
    public SsaCardModel? SourceCardModel { get; private set; }

    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Single;
    public override PowerInstanceType InstanceType => PowerInstanceType.Instanced;

    public void ConfigureEvent(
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
        ArmingPlayId = armingPlayId;
        RemoveAtTurnEnd = listenerOp.Lifetime == EventLifetime.ThisTurn;
    }

    public void ConfigureRule(
        SsaCardModel cardModel,
        SsaCard sourceCard,
        string ruleId,
        int amount,
        bool removeAtTurnEnd)
    {
        SourceCardModel = cardModel;
        SourceCard = sourceCard;
        ActiveRuleId = ruleId;
        RuleAmount = amount;
        RemoveAtTurnEnd = removeAtTurnEnd;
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
            desc.Add("energyPrefix", "ironclad");
            desc.Add("singleStarIcon", "[img]res://images/packed/sprite_fonts/star_icon.png[/img]");
            return desc;
        }
    }

    protected override void AfterCloned()
    {
        base.AfterCloned();
        CapturedValues = new Dictionary<string, object?>(StringComparer.Ordinal);
    }

    public override bool ShouldClearBlock(Creature creature) =>
        !(ActiveRuleId == "retain_block_between_turns" && creature == Owner);

    public override bool ShouldDraw(Player player, bool fromHandDraw) =>
        !(ActiveRuleId == "prevent_draw_this_turn" && player == Owner.Player);

    public override bool TryModifyEnergyCostInCombat(CardModel card, decimal originalCost, out decimal modifiedCost)
    {
        if (card.Owner == Owner.Player && ActiveRuleId == "skills_cost_zero" && card.Type == MegaCrit.Sts2.Core.Entities.Cards.CardType.Skill)
        {
            modifiedCost = 0m;
            return true;
        }
        modifiedCost = originalCost;
        return false;
    }

    public override decimal ModifyDamageMultiplicative(Creature? target, decimal amount, ValueProp props, Creature? dealer, CardModel? cardSource, CardPlay? cardPlay)
    {
        if (ActiveRuleId == "vulnerable_enemy_damage_bonus"
            && dealer == Owner
            && target is not null
            && target.HasPower<VulnerablePower>())
        {
            return 1.0m + RuleAmount / 100m;
        }
        if (ActiveRuleId == "vulnerable_enemy_damage_reduction_this_turn"
            && target == Owner
            && dealer is not null
            && dealer.HasPower<VulnerablePower>())
        {
            return Math.Max(0m, 1.0m - RuleAmount / 100m);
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
        if (side == Owner.Side && RemoveAtTurnEnd)
            await PowerCmd.Remove(this);
    }

    public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        if (cardPlay.Card.Owner != Owner.Player) return;
        await TryFireAsync("card_played", choiceContext, eventCard: cardPlay.Card, playId: cardPlay.Card.GetHashCode());
        if (cardPlay.Card.Type == MegaCrit.Sts2.Core.Entities.Cards.CardType.Attack)
            await TryFireAsync("attack_played", choiceContext, eventCard: cardPlay.Card, playId: cardPlay.Card.GetHashCode());
        else if (cardPlay.Card.Type == MegaCrit.Sts2.Core.Entities.Cards.CardType.Skill)
            await TryFireAsync("skill_played", choiceContext, eventCard: cardPlay.Card, playId: cardPlay.Card.GetHashCode());
    }

    public override async Task AfterCardDrawn(PlayerChoiceContext choiceContext, CardModel card, bool fromHandDraw)
    {
        if (card.Owner != Owner.Player) return;
        await TryFireAsync("card_drawn", choiceContext, eventCard: card);
    }

    public override async Task AfterCardExhausted(PlayerChoiceContext choiceContext, CardModel card, bool causedByEthereal)
    {
        if (card.Owner != Owner.Player) return;
        await TryFireAsync("card_exhausted", choiceContext, eventCard: card);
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

    private async Task TryFireAsync(
        string eventId,
        PlayerChoiceContext choiceContext,
        CardModel? eventCard = null,
        Creature? eventActor = null,
        int playId = -1)
    {
        if (ListenerOp is not { } ev || SourceCard is null || SourceCardModel is null) return;
        if (!string.Equals(ev.EventId, eventId, StringComparison.Ordinal)) return;
        if (ev.ExcludeArmingPlay && playId != -1 && playId == ArmingPlayId) return;

        if (!string.IsNullOrEmpty(ev.CardPredicateId))
        {
            if (eventCard is null || !SsaSts2Executor.MatchesPredicate(eventCard, ev.CardPredicateId))
                return;
        }

        TriggerCount++;
        TurnTriggerCount++;

        if (ev.NthPerTurn is { } nthExpr)
        {
            var nth = SsaSts2Executor.EvalStaticInt(nthExpr, CapturedValues);
            if (TurnTriggerCount != nth) return;
        }
        if (ev.Every is { } everyExpr)
        {
            var every = Math.Max(1, SsaSts2Executor.EvalStaticInt(everyExpr, CapturedValues));
            if (TriggerCount % every != 0) return;
        }

        if (ev.MaxTriggers is { } maxT && TriggerCount >= maxT)
            await PowerCmd.Remove(this);

        Flash();
        await SsaSts2Executor.ExecuteTriggeredBodyAsync(
            SourceCardModel, SourceCard, ev.Body, CapturedValues, choiceContext, eventCard, eventActor);
    }
}
