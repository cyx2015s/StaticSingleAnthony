using System.Text.Json.Serialization;

namespace StaticSingleAnthony.IR;

/// <summary>
/// A lexically scoped sequence of SSA operations with explicit entry parameters (for events/loops).
/// </summary>
public sealed record SsaRegion(
    IReadOnlyList<SsaValue> Parameters,
    IReadOnlyList<SsaOp> Operations)
{
    public static SsaRegion FromOps(params SsaOp[] operations) => new([], operations);
    public static SsaRegion WithParams(IReadOnlyList<SsaValue> parameters, params SsaOp[] operations) =>
        new(parameters, operations);
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$op")]
[JsonDerivedType(typeof(QueryStatOp), "query_stat")]
[JsonDerivedType(typeof(QueryResourceOp), "query_resource")]
[JsonDerivedType(typeof(RatioScaleOp), "ratio_scale")]
[JsonDerivedType(typeof(HasOrbOp), "has_orb")]
[JsonDerivedType(typeof(CompareIntOp), "compare_int")]
[JsonDerivedType(typeof(FilterZoneOp), "filter_zone")]
[JsonDerivedType(typeof(CheckCardOp), "check_card")]
[JsonDerivedType(typeof(SelectCardsOp), "select_cards")]
[JsonDerivedType(typeof(SamplePoolOp), "sample_pool")]
[JsonDerivedType(typeof(SelectFromBagOp), "select_from_bag")]
[JsonDerivedType(typeof(InstantiateTokenOp), "instantiate_token")]
[JsonDerivedType(typeof(CloneCardOp), "clone_card")]
[JsonDerivedType(typeof(QueryPowerOp), "query_power")]
[JsonDerivedType(typeof(QueryCounterOp), "query_counter")]
[JsonDerivedType(typeof(AddIntOp), "add_int")]
[JsonDerivedType(typeof(SubIntOp), "sub_int")]
[JsonDerivedType(typeof(RequireResourceOp), "require_resource")]
[JsonDerivedType(typeof(SampleZoneOp), "sample_zone")]
[JsonDerivedType(typeof(PeekZoneOp), "peek_zone")]
[JsonDerivedType(typeof(CountBagOp), "count_bag")]
[JsonDerivedType(typeof(DealDamageOp), "deal_damage")]
[JsonDerivedType(typeof(GainBlockOp), "gain_block")]
[JsonDerivedType(typeof(DrawCardsOp), "draw_cards")]
[JsonDerivedType(typeof(DiscardCardsOp), "discard_cards")]
[JsonDerivedType(typeof(ExhaustCardsOp), "exhaust_cards")]
[JsonDerivedType(typeof(MoveCardsOp), "move_cards")]
[JsonDerivedType(typeof(UpgradeCardsOp), "upgrade_cards")]
[JsonDerivedType(typeof(ModifyPowerOp), "modify_power")]
[JsonDerivedType(typeof(GainResourceOp), "gain_resource")]
[JsonDerivedType(typeof(SpendResourceOp), "spend_resource")]
[JsonDerivedType(typeof(TrySpendResourceOp), "try_spend_resource")]
[JsonDerivedType(typeof(QueryPlayFlagOp), "query_play_flag")]
[JsonDerivedType(typeof(BoolConstOp), "bool_const")]
[JsonDerivedType(typeof(BoolCombineOp), "bool_combine")]
[JsonDerivedType(typeof(YieldOp), "yield")]
[JsonDerivedType(typeof(ChannelOrbOp), "channel_orb")]
[JsonDerivedType(typeof(EvokeOrbOp), "evoke_orb")]
[JsonDerivedType(typeof(TriggerOrbPassiveOp), "trigger_orb_passive")]
[JsonDerivedType(typeof(AutoPlayFromDrawOp), "auto_play_from_draw")]
[JsonDerivedType(typeof(AutoPlayOp), "auto_play")]
[JsonDerivedType(typeof(ApplyRuleOp), "apply_rule")]
[JsonDerivedType(typeof(ModifyCardCostRuleOp), "modify_card_cost_rule")]
[JsonDerivedType(typeof(DamageMultiplierRuleOp), "damage_mult_rule")]
[JsonDerivedType(typeof(TurnActionLimitOp), "turn_action_limit")]
[JsonDerivedType(typeof(TurnCardMultiplierOp), "turn_card_mult")]
[JsonDerivedType(typeof(ModifyCardOp), "modify_card")]
[JsonDerivedType(typeof(ConditionalCostModOp), "cond_cost_mod")]
[JsonDerivedType(typeof(ReplayCardOp), "replay_card")]
[JsonDerivedType(typeof(DrawUntilOp), "draw_until")]
[JsonDerivedType(typeof(TransformCardsOp), "transform_cards")]
[JsonDerivedType(typeof(RequireGateOp), "require_gate")]
[JsonDerivedType(typeof(SpendAllResourceOp), "spend_all_resource")]
[JsonDerivedType(typeof(IfOp), "if")]
[JsonDerivedType(typeof(RepeatOp), "repeat")]
[JsonDerivedType(typeof(ForEachOp), "for_each")]
[JsonDerivedType(typeof(ReadStateOp), "read_state")]
[JsonDerivedType(typeof(WriteStateOp), "write_state")]
[JsonDerivedType(typeof(RemoveSelfPowerOp), "remove_self_power")]
[JsonDerivedType(typeof(OnEventOp), "on_event")]
[JsonDerivedType(typeof(CallSnippetOp), "call_snippet")]
[JsonDerivedType(typeof(CustomOp), "custom")]
public abstract record SsaOp
{
    public virtual SsaValue? Output => null;
    public virtual IEnumerable<SsaValue> DefinedValues()
    {
        if (Output is { } o) yield return o;
    }
    public virtual IEnumerable<SsaValue> ReferencedValues() { yield break; }
    public virtual IEnumerable<(string Name, SsaRegion Region)> ChildRegions() { yield break; }
    public virtual bool IsPure => false;

    protected static IEnumerable<SsaValue> Ref(IntExpr expr)
    {
        if (expr is IntExpr.Var v) yield return v.Value;
    }

    protected static IEnumerable<SsaValue> Ref(TargetExpr? target)
    {
        switch (target)
        {
            case TargetExpr.SelectedEnemy se: yield return se.EnemyVar; break;
            case TargetExpr.AllEnemies ae: yield return ae.GroupVar; break;
            case TargetExpr.AllOtherEnemies aoe: yield return aoe.ExcludedEnemyVar; break;
            case TargetExpr.BoundActor ba: yield return ba.ActorVar; break;
            case TargetExpr.BoundCard bc: yield return bc.CardVar; break;
        }
    }
}

// =========================================================================
// 1. Pure Value Producers (inlineable expressions, no side effects)
// =========================================================================

public sealed record QueryStatOp(TargetExpr Target, string StatId, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Target);
}

public sealed record QueryResourceOp(TargetExpr Player, string ResourceId, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Player);
}

/// <summary>
/// Integer scaling/ratio operator: floor(Input * Multiplier / Divisor) + Bonus.
/// Models "for every 10 Gold, deal 1 damage" cleanly and allows upgrades to either raise Multiplier or lower Divisor.
/// </summary>
public sealed record RatioScaleOp(
    SsaValue Input,
    int Multiplier,
    int Divisor,
    SsaValue Result,
    bool UpgradableMultiplier = true,
    bool UpgradableDivisor = true) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() { yield return Input; }
}

public sealed record HasOrbOp(TargetExpr Player, string OrbId, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Player);
}

public sealed record CompareIntOp(IntExpr Left, CompareOp Op, IntExpr Right, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Left).Concat(Ref(Right));
}

public sealed record FilterZoneOp(ZoneId Zone, string PredicateId, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
}

/// <summary>
/// Evaluates a registered card predicate (e.g. "attack", "skill", "strike", "blade_school")
/// against a single CardRef SSA value, producing a Bool usable inside IfOp.
/// </summary>
public sealed record CheckCardOp(SsaValue Card, string PredicateId, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() { yield return Card; }
}

public sealed record SelectCardsOp(
    ZoneId Zone,
    SelectionMode Mode,
    IntExpr Count,
    string PredicateId,
    SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Count);
}

public sealed record SamplePoolOp(
    string PoolId,
    IntExpr Count,
    string PredicateId,
    SsaValue Result,
    bool Upgraded = false) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Count);
}

public sealed record SelectFromBagOp(
    SsaValue SourceBag,
    IntExpr Count,
    SsaValue Result,
    bool CanSkip = false) : SsaOp
{
    public override SsaValue? Output => Result;
    public override IEnumerable<SsaValue> ReferencedValues() => [SourceBag, .. Ref(Count)];
}

public sealed record InstantiateTokenOp(
    string TokenId,
    string? EnchantId,
    bool Upgraded,
    IntExpr Count,
    SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Count);
}

public sealed record CloneCardOp(SsaValue SourceCardOrBag, IntExpr Copies, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues()
    {
        yield return SourceCardOrBag;
        foreach (var v in Ref(Copies)) yield return v;
    }
}

public sealed record QueryPowerOp(TargetExpr Target, string PowerId, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Target);
}

public sealed record QueryCounterOp(string CounterId, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
}

public sealed record AddIntOp(IntExpr Left, IntExpr Right, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Left).Concat(Ref(Right));
}

public sealed record SubIntOp(IntExpr Left, IntExpr Right, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Left).Concat(Ref(Right));
}

public sealed record RequireResourceOp(string ResourceId, IntExpr Amount, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Amount);
}

public sealed record SampleZoneOp(
    ZoneId Zone,
    IntExpr Count,
    string PredicateId,
    SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Count);
}

public sealed record PeekZoneOp(
    ZoneId Zone,
    ZoneEdge Edge,
    IntExpr Count,
    SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Count);
}

public sealed record CountBagOp(SsaValue Bag, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues() { yield return Bag; }
}

// =========================================================================
// 2. Effect Ops (side-effecting instructions returning live results)
// =========================================================================

public sealed record DealDamageOp(
    TargetExpr Target,
    IntExpr Amount,
    IntExpr Hits,
    DamageProps Props,
    SsaValue? DealtResult = null,
    SsaValue? FatalCountResult = null) : SsaOp
{
    public bool TargetsOwner() => Target is TargetExpr.PlayerSelf or TargetExpr.BoundActor { ActorVar.Name: "%player" };

    public override SsaValue? Output => DealtResult ?? FatalCountResult;
    public override IEnumerable<SsaValue> DefinedValues()
    {
        if (DealtResult is not null) yield return DealtResult;
        if (FatalCountResult is not null) yield return FatalCountResult;
    }
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Target).Concat(Ref(Amount)).Concat(Ref(Hits));
}

public sealed record GainBlockOp(
    TargetExpr Target,
    IntExpr Amount,
    DamageProps Props,
    SsaValue? GainedResult = null) : SsaOp
{
    public override SsaValue? Output => GainedResult;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Target).Concat(Ref(Amount));
}

public sealed record DrawCardsOp(IntExpr Count, SsaValue? DrawnResult = null) : SsaOp
{
    public override SsaValue? Output => DrawnResult;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Count);
}

public sealed record DiscardCardsOp(SsaValue Cards, SsaValue? DiscardedResult = null) : SsaOp
{
    public override SsaValue? Output => DiscardedResult;
    public override IEnumerable<SsaValue> ReferencedValues() { yield return Cards; }
}

public sealed record ExhaustCardsOp(SsaValue Cards, SsaValue? ExhaustedResult = null) : SsaOp
{
    public override SsaValue? Output => ExhaustedResult;
    public override IEnumerable<SsaValue> ReferencedValues() { yield return Cards; }
}

public sealed record MoveCardsOp(
    SsaValue Cards,
    ZoneId Destination,
    ZoneId? ExplicitSource = null,
    ZoneEdge? DestinationPosition = null) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() { yield return Cards; }
}

public sealed record UpgradeCardsOp(SsaValue Cards) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() { yield return Cards; }
}

public sealed record ModifyPowerOp(
    TargetExpr Target,
    string PowerId,
    IntExpr Amount) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Target).Concat(Ref(Amount));
}

public sealed record GainResourceOp(string ResourceId, IntExpr Amount) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Amount);
}

public sealed record SpendResourceOp(
    string ResourceId,
    IntExpr Amount,
    bool OptionalGate = false,
    SsaValue? PaidResult = null) : SsaOp
{
    public override SsaValue? Output => PaidResult;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Amount);
}

/// <summary>
/// Conditional resource payment: checks if player has at least Amount (or 0 => always true),
/// spends it only when affordable, and returns Bool indicating whether activation succeeded.
/// </summary>
public sealed record TrySpendResourceOp(
    string ResourceId,
    IntExpr Amount,
    SsaValue ActivatedResult) : SsaOp
{
    public override SsaValue? Output => ActivatedResult;
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Amount);
}

public sealed record QueryPlayFlagOp(PlayFlag Flag, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
}

public sealed record BoolConstOp(bool Value, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
}

public sealed record BoolCombineOp(
    BoolOpKind Kind,
    SsaValue Left,
    SsaValue? Right,
    SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
    public override IEnumerable<SsaValue> ReferencedValues()
    {
        yield return Left;
        if (Right is not null) yield return Right;
    }
}

public sealed record YieldOp(SsaValue Value) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() { yield return Value; }
}

public sealed record ChannelOrbOp(string OrbId, IntExpr Count) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Count);
}

public sealed record EvokeOrbOp(string ScopeId, IntExpr Times) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Times);

    /// <summary>The native queue starts at the rightmost orb. Remove each orb on its last evocation.</summary>
    public IEnumerable<(bool FromQueueTail, bool Dequeue)> GetEvocations(int orbCount, int times)
    {
        var selectedCount = ScopeId == "all" ? orbCount : Math.Min(1, orbCount);
        for (var orb = 0; orb < selectedCount; orb++)
            for (var repeat = 0; repeat < times; repeat++)
                yield return (ScopeId == "leftmost", repeat == times - 1);
    }
}

public sealed record TriggerOrbPassiveOp(string ScopeId, IntExpr Times, TargetExpr? Target = null) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues()
    {
        foreach (var v in Ref(Times)) yield return v;
        foreach (var v in Ref(Target)) yield return v;
    }
}

/// <summary>Reserve the top cards from the draw pile, reshuffling as needed, then automatically play them in order.</summary>
public sealed record AutoPlayFromDrawOp(IntExpr Count, bool ForceExhaust = false) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Count);
}

public sealed record AutoPlayOp(SsaValue CardOrBag, TargetExpr? Target = null) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues()
    {
        yield return CardOrBag;
        foreach (var v in Ref(Target)) yield return v;
    }
}

public sealed record ApplyRuleOp(string RuleId, IntExpr? Amount = null) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() =>
        Amount is null ? [] : Ref(Amount);
}

/// <summary>
/// Overrides the combat energy cost of cards matching PredicateId (optionally for up to MaxCount plays).
/// Unifies "next N matching cards cost 0" (Unrelenting / FreeSkill) and "all matching cards cost C" (Corruption).
/// </summary>
public sealed record ModifyCardCostRuleOp(
    string PredicateId,
    IntExpr NewCost,
    EventLifetime Lifetime = EventLifetime.Combat,
    IntExpr? MaxCount = null,
    bool HandOrPlayOnly = false) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() =>
        MaxCount is null ? Ref(NewCost) : Ref(NewCost).Concat(Ref(MaxCount));
}

/// <summary>
/// Modifies outgoing or incoming powered attack damage by PercentDelta when the opposing actor matches ActorConditionId
/// ("any" or a registered PowerId such as "vulnerable", "weak", "impaled").
/// </summary>
public sealed record DamageMultiplierRuleOp(
    DamageSide Side,
    string ActorConditionId,
    IntExpr PercentDelta,
    EventLifetime Lifetime = EventLifetime.Combat) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(PercentDelta);
}

/// <summary>
/// Caps how many additional draws or card plays the player can perform during Lifetime (e.g. Battle Trance = 0 draws, Encore = N plays).
/// </summary>
public sealed record TurnActionLimitOp(
    TurnActionKind Action,
    IntExpr MaxRemaining,
    EventLifetime Lifetime = EventLifetime.ThisTurn) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(MaxRemaining);
}

/// <summary>
/// Modifies Damage or Block by PercentDelta on the first MaxCardsPerTurn matching cards played each turn
/// (e.g. Unmovable = +100% Block on first Block card; Lethality = +50% Damage on first Attack).
/// </summary>
public sealed record TurnCardMultiplierOp(
    CombatStatKind Stat,
    string PredicateId,
    IntExpr PercentDelta,
    IntExpr MaxCardsPerTurn,
    EventLifetime Lifetime = EventLifetime.Combat) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(PercentDelta).Concat(Ref(MaxCardsPerTurn));
}

public sealed record ModifyCardOp(
    SsaValue CardOrBag,
    CardModKind Kind,
    IntExpr Amount,
    CardModLifetime Lifetime) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues()
    {
        yield return CardOrBag;
        foreach (var v in Ref(Amount)) yield return v;
    }
}

/// <summary>
/// Declarative passive self-cost modifier evaluated dynamically while the card is in combat:
/// when <see cref="Condition"/> holds, adjusts this card's effective energy cost by <see cref="Amount"/>
/// (relative delta such as -1/-2, or absolute cost such as 0 when <see cref="SetAbsolute"/> is true).
/// Never double-stacks across repeated triggers and automatically reverts when the condition is false.
/// </summary>
public sealed record ConditionalCostModOp(
    SsaValue Condition,
    IntExpr Amount,
    bool SetAbsolute = false) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() => [Condition, .. Ref(Amount)];
}

public sealed record ReplayCardOp(SsaValue CardOrBag, IntExpr ExtraTimes) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues()
    {
        yield return CardOrBag;
        foreach (var v in Ref(ExtraTimes)) yield return v;
    }
}

public sealed record DrawUntilOp(
    string PredicateId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? MaxSafetyLimit = 10,
    SsaValue? DrawnResult = null) : SsaOp
{
    public override SsaValue? Output => DrawnResult;
}

public sealed record TransformCardsOp(
    SsaValue Cards,
    string TokenId,
    SsaValue? TransformedResult = null,
    SsaValue? TargetCardOrBag = null) : SsaOp
{
    public override SsaValue? Output => TransformedResult;
    public override IEnumerable<SsaValue> ReferencedValues()
    {
        yield return Cards;
        if (TargetCardOrBag is not null) yield return TargetCardOrBag;
    }
}

/// <summary>
/// Prelude/Calling-convention op: checks a Boolean precondition and aborts/marks card unplayable when false.
/// </summary>
public sealed record RequireGateOp(SsaValue Condition) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() { yield return Condition; }
}

/// <summary>
/// Spends all available amount of ResourceId (for X-cost cards) and binds the spent integer to Result.
/// </summary>
public sealed record SpendAllResourceOp(string ResourceId, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
}

// =========================================================================
// 3. Structured Control-Flow & Event Regions
// =========================================================================

public sealed record IfOp(
    SsaValue Condition,
    SsaRegion Then,
    SsaRegion? Else = null,
    SsaValue? Result = null) : SsaOp
{
    public override SsaValue? Output => Result;
    public override IEnumerable<SsaValue> ReferencedValues() { yield return Condition; }

    public override IEnumerable<(string Name, SsaRegion Region)> ChildRegions()
    {
        yield return ("then", Then);
        if (Else is not null) yield return ("else", Else);
    }
}

public sealed record RepeatOp(
    IntExpr Times,
    SsaRegion Body) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Times);
    public override IEnumerable<(string Name, SsaRegion Region)> ChildRegions()
    {
        yield return ("body", Body);
    }
}

public sealed record ForEachOp(
    SsaValue Items,
    SsaRegion Body) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() { yield return Items; }
    public override IEnumerable<(string Name, SsaRegion Region)> ChildRegions()
    {
        yield return ("body", Body);
    }
}

/// <summary>
/// Reads the current value of a named Power instance state slot into an immutable SSA register.
/// </summary>
public sealed record ReadStateOp(string SlotName, SsaValue Result) : SsaOp
{
    public override SsaValue? Output => Result;
    public override bool IsPure => true;
}

/// <summary>
/// Updates a named Power instance state slot for subsequent triggers.
/// </summary>
public sealed record WriteStateOp(string SlotName, IntExpr Value) : SsaOp
{
    public override IEnumerable<SsaValue> ReferencedValues() => Ref(Value);
}

/// <summary>
/// Removes the currently executing instanced Power / event listener from its owner (e.g. expiring countdowns like The Bomb).
/// </summary>
public sealed record RemoveSelfPowerOp : SsaOp;

public sealed record OnEventOp(
    string EventId,
    EventLifetime Lifetime,
    SsaRegion Body,
    ZoneId? RequiredSelfZone = null,
    bool ExcludeArmingPlay = true,
    PowerAlgebraKind Algebra = PowerAlgebraKind.InstancedStateful,
    IReadOnlyList<PowerStateSlot>? StateSlots = null,
    ZoneId? ExcludedSelfZone = null) : SsaOp
{
    public override IEnumerable<(string Name, SsaRegion Region)> ChildRegions()
    {
        yield return ("body", Body);
    }
}

/// <summary>
/// Reusable parameterized code snippet / macro instruction registered by built-in or third-party mods.
/// Can hold typed arguments and nested child SSA regions, lower cleanly into primitive SSA,
/// and attach custom valuation/upgrade/rendering rules.
/// </summary>
public sealed record CallSnippetOp(
    string Namespace,
    string Opcode,
    IReadOnlyDictionary<string, IntExpr> IntArgs,
    IReadOnlyDictionary<string, SsaValue> ValueArgs,
    IReadOnlyDictionary<string, string> SymbolArgs,
    IReadOnlyDictionary<string, SsaRegion>? Regions = null,
    SsaValue? Result = null) : SsaOp
{
    public override SsaValue? Output => Result;
    public override IEnumerable<SsaValue> ReferencedValues() =>
        IntArgs.Values.SelectMany(Ref).Concat(ValueArgs.Values);

    public override IEnumerable<(string Name, SsaRegion Region)> ChildRegions() =>
        Regions is null ? [] : Regions.Select(kv => (kv.Key, kv.Value));
}

/// <summary>
/// First-class compound SSA extension point usable by both vanilla archetypes and third-party mods
/// without requiring every operation to be lowered into fine-grained primitive IR.
/// </summary>
public sealed record CustomOp(
    string Namespace,
    string Opcode,
    IReadOnlyDictionary<string, IntExpr> IntArgs,
    IReadOnlyDictionary<string, SsaValue> ValueArgs,
    IReadOnlyDictionary<string, string> SymbolArgs,
    SsaValue? Result = null,
    IReadOnlyDictionary<string, SsaRegion>? Regions = null,
    IReadOnlyDictionary<string, TargetExpr>? TargetArgs = null) : SsaOp
{
    public override SsaValue? Output => Result;
    public override IEnumerable<SsaValue> ReferencedValues() =>
        IntArgs.Values.SelectMany(Ref)
            .Concat(ValueArgs.Values)
            .Concat(TargetArgs is null ? [] : TargetArgs.Values.SelectMany(Ref));

    public override IEnumerable<(string Name, SsaRegion Region)> ChildRegions() =>
        Regions is null ? [] : Regions.Select(kv => (kv.Key, kv.Value));
}

[method: JsonConstructor]
public sealed record SsaCard(
    CardShell Shell,
    IReadOnlyList<SsaValue> EnvParameters,
    SsaRegion Prelude,
    SsaRegion Passives,
    SsaRegion Body)
{
    public SsaCard(CardShell Shell, IReadOnlyList<SsaValue> EnvParameters, SsaRegion Prelude, SsaRegion Body)
        : this(Shell, EnvParameters, Prelude, SsaRegion.FromOps(), Body) { }

    public SsaCard(CardShell Shell, IReadOnlyList<SsaValue> EnvParameters, SsaRegion Body)
        : this(Shell, EnvParameters, SsaPrelude.FromShell(Shell), SsaRegion.FromOps(), Body) { }

    public static IReadOnlyList<SsaValue> DefaultEnvironment(
        TargetMode target,
        bool hasEnergyX = false,
        bool hasStarX = false,
        IReadOnlyList<PrePlayCostSpec>? prePlayCosts = null)
    {
        var list = new List<SsaValue>
        {
            new("%player", SsaType.Actor),
            new("%all_enemies", SsaType.EnemyGroup),
            new("%self", SsaType.CardRef)
        };
        if (target is TargetMode.SingleEnemy or TargetMode.AnyAlly) list.Add(new("%target", SsaType.Actor));
        // NOTE: Prelude binds %x_energy and %x_star via SpendAllResourceOp/IfOp, so omit them from EnvParameters
        // to preserve strict SSA single-assignment when combined with SsaPrelude.FromShell(shell).
        if (prePlayCosts is not null)
        {
            foreach (var p in prePlayCosts)
            {
                if (!string.IsNullOrEmpty(p.BoundActivatedVar))
                    list.Add(new(p.BoundActivatedVar, SsaType.Bool));
                if (!string.IsNullOrEmpty(p.BoundAmountVar))
                    list.Add(new(p.BoundAmountVar, SsaType.Int));
            }
        }
        return list;
    }
}

/// <summary>
/// Builds and pattern-matches explicit Prelude calling-convention SSA regions for Energy cost A / X
/// and Unplayable preconditions, enabling uniform cost mutation without special-case X-cost flags.
/// </summary>
public static class SsaPrelude
{
    public static SsaValue EnergyXValue { get; } = new("%x_energy", SsaType.Int);
    public static SsaValue StarXValue { get; } = new("%x_star", SsaType.Int);

    public static SsaRegion WithExtraGuard(CardShell shell, params SsaOp[] prefixGuardOps)
    {
        var basePre = FromShell(shell);
        return new SsaRegion([], [.. prefixGuardOps, .. basePre.Operations]);
    }

    public static SsaRegion FromShell(CardShell shell)
    {
        var ops = new List<SsaOp>();
        var isAuto = new SsaValue("%pre_auto", SsaType.Bool);
        var isRep = new SsaValue("%pre_replay", SsaType.Bool);
        var bypass = new SsaValue("%pre_bypass", SsaType.Bool);
        var manual = new SsaValue("%pre_manual", SsaType.Bool);

        ops.Add(new QueryPlayFlagOp(PlayFlag.IsAutoPlay, isAuto));
        ops.Add(new QueryPlayFlagOp(PlayFlag.IsReplay, isRep));
        ops.Add(new BoolCombineOp(BoolOpKind.Or, isAuto, isRep, bypass));
        ops.Add(new BoolCombineOp(BoolOpKind.Not, bypass, null, manual));

        if (shell.Keywords.Contains(CardKeyword.Unplayable))
        {
            var blocked = new SsaValue("%pre_unplayable", SsaType.Bool);
            ops.Add(new IfOp(manual, SsaRegion.FromOps(
                new BoolConstOp(false, blocked),
                new RequireGateOp(blocked))));
            return new SsaRegion([], ops);
        }

        if (shell.HasEnergyCostX)
        {
            var autoVal = new SsaValue("%pre_x_auto", SsaType.Int);
            var paidVal = new SsaValue("%pre_x_paid", SsaType.Int);
            ops.Add(new IfOp(
                bypass,
                Then: SsaRegion.FromOps(
                    new QueryResourceOp(new TargetExpr.PlayerSelf(), "energy", autoVal),
                    new YieldOp(autoVal)),
                Else: SsaRegion.FromOps(
                    new SpendAllResourceOp("energy", paidVal),
                    new YieldOp(paidVal)),
                Result: EnergyXValue));
        }
        else
        {
            var cost = Math.Max(0, shell.Cost);
            var canPay = new SsaValue("%pre_can_energy", SsaType.Bool);
            ops.Add(new IfOp(manual, SsaRegion.FromOps(
                new RequireResourceOp("energy", new IntExpr.Const(cost, Upgradable: false), canPay),
                new RequireGateOp(canPay),
                new SpendResourceOp("energy", new IntExpr.Const(cost)))));
        }

        if (shell.HasStarCostX)
        {
            var autoStar = new SsaValue("%pre_x_star_auto", SsaType.Int);
            var paidStar = new SsaValue("%pre_x_star_paid", SsaType.Int);
            ops.Add(new IfOp(
                bypass,
                Then: SsaRegion.FromOps(
                    new QueryResourceOp(new TargetExpr.PlayerSelf(), "star", autoStar),
                    new YieldOp(autoStar)),
                Else: SsaRegion.FromOps(
                    new SpendAllResourceOp("star", paidStar),
                    new YieldOp(paidStar)),
                Result: StarXValue));
        }
        else if (shell.StarCost > 0)
        {
            var canStar = new SsaValue("%pre_can_star", SsaType.Bool);
            ops.Add(new IfOp(manual, SsaRegion.FromOps(
                new RequireResourceOp("star", new IntExpr.Const(shell.StarCost, Upgradable: false), canStar),
                new RequireGateOp(canStar),
                new SpendResourceOp("star", new IntExpr.Const(shell.StarCost)))));
        }

        return new SsaRegion([], ops);
    }

    public static bool HasEnergyCostX(SsaRegion prelude) =>
        prelude.Operations.Any(op => op.Output?.Name == EnergyXValue.Name
            || (op is IfOp i && (ContainsSpendAll(i.Then, "energy") || (i.Else is not null && ContainsSpendAll(i.Else, "energy")))));

    public static bool HasStarCostX(SsaRegion prelude) =>
        prelude.Operations.Any(op => op.Output?.Name == StarXValue.Name
            || (op is IfOp i && (ContainsSpendAll(i.Then, "star") || (i.Else is not null && ContainsSpendAll(i.Else, "star")))));

    /// <summary>
    /// Pattern-matches the standard manual energy payment gate `If(%manual) { RequireResource('energy', Const(A)); ... SpendResource('energy', Const(A)) }`.
    /// Returns false for X-cost cards (which bind SpendAllResource instead of Const(A)).
    /// </summary>
    public static bool TryMatchFixedEnergyCost(SsaRegion prelude, out int cost)
    {
        if (HasEnergyCostX(prelude))
        {
            cost = -1;
            return false;
        }
        foreach (var op in prelude.Operations)
        {
            if (op is IfOp ifOp && TryMatchEnergyConstInRegion(ifOp.Then, out cost))
                return true;
        }
        cost = 0;
        return false;
    }

    /// <summary>
    /// Rewrites fixed energy cost A inside Prelude SSA via pattern-matching. Leaves X-cost cards untouched.
    /// Also synchronizes Shell.Cost for display convenience.
    /// </summary>
    public static bool TryRewriteFixedEnergyCost(SsaCard card, Func<int, int> transform, out SsaCard rewritten)
    {
        if (!TryMatchFixedEnergyCost(card.Prelude, out var current))
        {
            rewritten = card;
            return false;
        }
        var nextCost = Math.Max(0, transform(current));
        if (nextCost == current)
        {
            rewritten = card;
            return false;
        }

        var nextOps = card.Prelude.Operations.ToArray();
        for (var i = 0; i < nextOps.Length; i++)
        {
            if (nextOps[i] is IfOp ifOp && TryMatchEnergyConstInRegion(ifOp.Then, out _))
            {
                var thenOps = ifOp.Then.Operations.Select(inner => inner switch
                {
                    RequireResourceOp { ResourceId: "energy", Amount: IntExpr.Const c } rr =>
                        rr with { Amount = c with { Value = nextCost } },
                    SpendResourceOp { ResourceId: "energy", Amount: IntExpr.Const c } sr =>
                        sr with { Amount = c with { Value = nextCost } },
                    _ => inner
                }).ToArray();
                nextOps[i] = ifOp with { Then = ifOp.Then with { Operations = thenOps } };
                break;
            }
        }

        rewritten = card with
        {
            Shell = card.Shell with { Cost = nextCost },
            Prelude = card.Prelude with { Operations = nextOps }
        };
        return true;
    }

    public static int GetDisplayEnergyCost(SsaCard card) =>
        HasEnergyCostX(card.Prelude) ? -1
        : TryMatchFixedEnergyCost(card.Prelude, out var c) ? c
        : card.Shell.Cost;

    private static bool TryMatchEnergyConstInRegion(SsaRegion region, out int cost)
    {
        foreach (var op in region.Operations)
        {
            if (op is SpendResourceOp { ResourceId: "energy", Amount: IntExpr.Const c })
            {
                cost = c.Value;
                return true;
            }
        }
        cost = 0;
        return false;
    }

    private static bool ContainsSpendAll(SsaRegion region, string resourceId) =>
        region.Operations.Any(op => op is SpendAllResourceOp sa && sa.ResourceId == resourceId);
}
