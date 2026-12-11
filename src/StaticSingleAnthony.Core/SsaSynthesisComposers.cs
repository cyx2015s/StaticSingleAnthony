using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Orthogonal trigger cadence guards lowered purely into Region-SSA state slots
/// (<c>uses_left</c>, <c>every_n</c>, <c>countdown</c>, <c>counter</c>) with zero extra opcodes.
/// </summary>
public enum EventCadenceKind
{
    EveryTime,
    FirstNTimesPerTurn,
    EveryNTimes,
    CountdownOneShot,
    NextNTurns,
    EveryNAmount,
    GrowingCounter
}

/// <summary>
/// Composable, data-driven boolean condition producer shared across <see cref="IfOp"/> cards,
/// combat-state guards inside <see cref="OnEventOp"/> listeners, and <see cref="RequireGateOp"/> preludes.
/// Models STS2 v0.114 condition idioms (target debuffs, enemy attack intent, orbs, player stats,
/// turn/combat counters, zone cardinalities, resources, and FreeChaos compound boolean logic).
/// </summary>
public static class SsaEventTriggerComposer
{
    /// <summary>
    /// Wraps an arbitrary payload inside a decomposed <see cref="OnEventOp"/> with optional
    /// card-predicate guard, cadence guard (<c>uses_left</c> or <c>every_n</c>), and combat-state condition guard.
    /// </summary>
    public static OnEventOp BuildGuardedEventOp(
        EventDescriptor evDesc,
        EventLifetime lifetime,
        IReadOnlyList<SsaOp> payloadOps,
        Func<string, string> fresh,
        string? cardPredicateId = null,
        EventCadenceKind cadence = EventCadenceKind.EveryTime,
        int cadenceCount = 1,
        IReadOnlyList<SsaOp>? combatConditionPrefixOps = null,
        SsaValue? combatConditionVar = null,
        ZoneId? requiredSelfZone = null)
    {
        var innerOps = payloadOps.ToList();

        // Layer 3 (innermost): optional combat-state condition guard (e.g. "if you have Frost", "if Block >= 8")
        if (combatConditionPrefixOps is { Count: > 0 } && combatConditionVar is not null)
        {
            var condWrapped = new List<SsaOp>(combatConditionPrefixOps)
            {
                new IfOp(combatConditionVar, SsaRegion.FromOps(innerOps.ToArray()))
            };
            innerOps = condWrapped;
        }

        List<PowerStateSlot>? stateSlots = null;

        // Layer 2: optional cadence guard lowered purely into PowerStateSlot + SSA ops
        if (cadence == EventCadenceKind.FirstNTimesPerTurn)
        {
            var maxUses = Math.Max(1, cadenceCount);
            var cur = new SsaValue(fresh("ul_cur"), SsaType.Int);
            var can = new SsaValue(fresh("ul_can"), SsaType.Bool);
            var nxt = new SsaValue(fresh("ul_nxt"), SsaType.Int);
            var thenOps = new List<SsaOp>
            {
                new AddIntOp(new IntExpr.Var(cur), new IntExpr.Const(-1, Upgradable: false), nxt),
                new WriteStateOp("uses_left", new IntExpr.Var(nxt))
            };
            thenOps.AddRange(innerOps);

            innerOps =
            [
                new ReadStateOp("uses_left", cur),
                new CompareIntOp(new IntExpr.Var(cur), CompareOp.GreaterThan, new IntExpr.Const(0, Upgradable: false), can),
                new IfOp(can, SsaRegion.FromOps(thenOps.ToArray()))
            ];
            stateSlots = [new PowerStateSlot("uses_left", SsaType.Int, new IntExpr.Const(maxUses, Upgradable: maxUses == 1), ExposedAsAmount: true)];
        }
        else if (cadence == EventCadenceKind.EveryNTimes)
        {
            var threshold = Math.Max(2, cadenceCount);
            var rem = new SsaValue(fresh("en_rem"), SsaType.Int);
            var nxt = new SsaValue(fresh("en_nxt"), SsaType.Int);
            var fire = new SsaValue(fresh("en_fire"), SsaType.Bool);
            var thenOps = new List<SsaOp>
            {
                new WriteStateOp("every_n", new IntExpr.Const(threshold, Upgradable: false))
            };
            thenOps.AddRange(innerOps);

            innerOps =
            [
                new ReadStateOp("every_n", rem),
                new AddIntOp(new IntExpr.Var(rem), new IntExpr.Const(-1, Upgradable: false), nxt),
                new CompareIntOp(new IntExpr.Var(nxt), CompareOp.LessOrEqual, new IntExpr.Const(0, Upgradable: false), fire),
                new IfOp(
                    fire,
                    Then: SsaRegion.FromOps(thenOps.ToArray()),
                    Else: SsaRegion.FromOps(new WriteStateOp("every_n", new IntExpr.Var(nxt))))
            ];
            stateSlots = [new PowerStateSlot("every_n", SsaType.Int, new IntExpr.Const(threshold, Upgradable: false), ExposedAsAmount: true)];
        }
        else if (cadence == EventCadenceKind.NextNTurns)
        {
            var turns = Math.Max(1, cadenceCount);
            var rem = new SsaValue(fresh("nt_rem"), SsaType.Int);
            var nxt = new SsaValue(fresh("nt_nxt"), SsaType.Int);
            var done = new SsaValue(fresh("nt_done"), SsaType.Bool);
            var seq = new List<SsaOp>
            {
                new ReadStateOp("turns_left", rem),
                new AddIntOp(new IntExpr.Var(rem), new IntExpr.Const(-1, Upgradable: false), nxt),
                new WriteStateOp("turns_left", new IntExpr.Var(nxt))
            };
            seq.AddRange(innerOps);
            seq.Add(new CompareIntOp(new IntExpr.Var(nxt), CompareOp.LessOrEqual, new IntExpr.Const(0, Upgradable: false), done));
            seq.Add(new IfOp(done, SsaRegion.FromOps(new RemoveSelfPowerOp())));
            innerOps = seq;
            stateSlots = [new PowerStateSlot("turns_left", SsaType.Int, new IntExpr.Const(turns, Upgradable: turns is >= 2 and <= 3), ExposedAsAmount: true)];
        }
        else if (cadence == EventCadenceKind.EveryNAmount)
        {
            var step = Math.Max(2, cadenceCount);
            var player = new TargetExpr.PlayerSelf();
            var cur = new SsaValue(fresh("sp"), SsaType.Int);
            var evAmt = new SsaValue(fresh("eva"), SsaType.Int);
            var sum = new SsaValue(fresh("sum"), SsaType.Int);
            var trig = new SsaValue(fresh("tr"), SsaType.Int);
            var used = new SsaValue(fresh("usd"), SsaType.Int);
            var rem = new SsaValue(fresh("rem"), SsaType.Int);
            innerOps =
            [
                new ReadStateOp("spent", cur),
                new QueryStatOp(player, "event_amount", evAmt),
                new AddIntOp(new IntExpr.Var(cur), new IntExpr.Var(evAmt), sum),
                new RatioScaleOp(sum, 1, step, trig, UpgradableMultiplier: false, UpgradableDivisor: false),
                new RatioScaleOp(trig, step, 1, used, UpgradableMultiplier: false, UpgradableDivisor: false),
                new SubIntOp(new IntExpr.Var(sum), new IntExpr.Var(used), rem),
                new WriteStateOp("spent", new IntExpr.Var(rem)),
                new RepeatOp(new IntExpr.Var(trig), SsaRegion.FromOps(innerOps.ToArray()))
            ];
            stateSlots = [new PowerStateSlot("spent", SsaType.Int, new IntExpr.Const(0, Upgradable: false), ExposedAsAmount: true)];
        }

        // Layer 1 (outermost): optional event-payload card predicate guard (works on ANY event carrying a CardRef!)
        if (!string.IsNullOrEmpty(cardPredicateId)
            && evDesc.PayloadParameters.FirstOrDefault(p => p.Type == SsaType.CardRef) is { } cardParam)
        {
            var chk = new SsaValue(fresh("ev_chk"), SsaType.Bool);
            innerOps =
            [
                new CheckCardOp(cardParam, cardPredicateId, chk),
                new IfOp(chk, SsaRegion.FromOps(innerOps.ToArray()))
            ];
        }

        return new OnEventOp(
            evDesc.Id,
            lifetime,
            new SsaRegion(evDesc.PayloadParameters, innerOps),
            RequiredSelfZone: requiredSelfZone,
            Algebra: PowerAlgebraKind.InstancedStateful,
            StateSlots: stateSlots);
    }

    /// <summary>
    /// Detects whether an <see cref="OnEventOp"/> body uses the canonical <c>every_n</c> countdown-reset cadence guard,
    /// returning the period N and the inner payload region (unwrapping any outer <see cref="CheckCardOp"/> first if present).
    /// </summary>
    public static bool TryMatchEveryNGuard(
        OnEventOp ev,
        SsaRegion bodyRegion,
        out int periodN,
        out SsaRegion innerPayload)
    {
        periodN = 0;
        innerPayload = bodyRegion;
        if (ev.StateSlots is not [{ InitialInt: IntExpr.Const { Value: >= 2 } initConst } slot])
            return false;
        if (bodyRegion.Operations is
            [
                ReadStateOp read,
                AddIntOp { Left: IntExpr.Var input, Right: IntExpr.Const { Value: -1 } } decrement,
                CompareIntOp { Left: IntExpr.Var next, Op: CompareOp.LessOrEqual, Right: IntExpr.Const { Value: 0 } } test,
                IfOp { Result: null, Else: not null } fireIf
            ]
            && read.SlotName == slot.Name && input.Value == read.Result
            && next.Value == decrement.Result && fireIf.Condition == test.Result
            && fireIf.Then.Operations is [WriteStateOp { Value: IntExpr.Const resetValue } reset, ..]
            && reset.SlotName == slot.Name && resetValue.Value == initConst.Value
            && fireIf.Else.Operations is [WriteStateOp { Value: IntExpr.Var remaining } update]
            && update.SlotName == slot.Name && remaining.Value == decrement.Result
            && !fireIf.Then.Operations.Skip(1).Any(op => op is ReadStateOp or WriteStateOp))
        {
            periodN = initConst.Value;
            innerPayload = fireIf.Then with { Operations = [.. fireIf.Then.Operations.Skip(1)] };
            return true;
        }
        return false;
    }

    /// <summary>
    /// Detects whether an <see cref="OnEventOp"/> body uses the canonical <c>uses_left</c> per-turn cap guard.
    /// </summary>
    public static bool TryMatchUsesLeftGuard(
        OnEventOp ev,
        SsaRegion bodyRegion,
        out int maxUsesPerTurn,
        out SsaRegion innerPayload)
    {
        maxUsesPerTurn = 0;
        innerPayload = bodyRegion;
        if (ev.StateSlots is not [{ Name: "uses_left" } ulSlot])
            return false;
        if (bodyRegion.Operations is
            [
                ReadStateOp { SlotName: "uses_left" },
                CompareIntOp { Op: CompareOp.GreaterThan, Right: IntExpr.Const { Value: 0 } },
                IfOp { Else: null } ulIf
            ]
            && ulIf.Then.Operations is [AddIntOp { Right: IntExpr.Const { Value: -1 } }, WriteStateOp { SlotName: "uses_left" }, ..])
        {
            maxUsesPerTurn = ulSlot.InitialInt is IntExpr.Const c ? Math.Max(1, c.Value) : 1;
            innerPayload = ulIf.Then with { Operations = [.. ulIf.Then.Operations.Skip(2)] };
            return true;
        }
        return false;
    }

    /// <summary>
    /// Detects whether an <see cref="OnEventOp"/> body uses the canonical <c>turns_left</c> "for the next N turns" guard.
    /// </summary>
    public static bool TryMatchNextNTurnsGuard(
        OnEventOp ev,
        SsaRegion bodyRegion,
        out int turns,
        out SsaRegion innerPayload)
    {
        if (ev.EventId is "turn_start" or "turn_end")
            return TryMatchNextNTriggersGuard(ev, bodyRegion, out turns, out innerPayload);
        turns = 0;
        innerPayload = bodyRegion;
        return false;
    }

    internal static bool TryMatchNextNTriggersGuard(
        OnEventOp ev, SsaRegion bodyRegion, out int count, out SsaRegion innerPayload)
    {
        count = 0;
        innerPayload = bodyRegion;
        if (ev.StateSlots is not [{ ResetAtTurnEnd: false, InitialInt: IntExpr.Const { Value: >= 1 } initial } slot]
            || slot.Name == "uses_left")
            return false;
        var ops = bodyRegion.Operations;
        if (ops.Count >= 6
            && ops[0] is ReadStateOp read && read.SlotName == slot.Name
            && ops[1] is AddIntOp { Left: IntExpr.Var previous, Right: IntExpr.Const { Value: -1 } } decrement
            && previous.Value == read.Result
            && ops[2] is WriteStateOp { Value: IntExpr.Var updated } write
            && write.SlotName == slot.Name && updated.Value == decrement.Result
            && ops[^2] is CompareIntOp { Left: IntExpr.Var remaining, Op: CompareOp.LessOrEqual, Right: IntExpr.Const { Value: 0 } } last
            && remaining.Value == decrement.Result
            && ops[^1] is IfOp { Else: null, Result: null, Then.Operations: [RemoveSelfPowerOp] } remove
            && remove.Condition == last.Result)
        {
            count = initial.Value;
            innerPayload = bodyRegion with { Operations = [.. ops.Skip(3).Take(ops.Count - 5)] };
            return true;
        }
        return false;
    }

    // A card-play-count hook keeps all repeats on the original native play, with its target
    // and X payment intact. Other payloads still go through the normal event interpreter.
    public static (string PredicateId, string ChargeSlot)? MatchLimitedCardReplay(OnEventOp listener)
    {
        if (listener.EventId != "card_played" || listener.RequiredSelfZone is not null || listener.ExcludedSelfZone is not null
            || listener.Body.Parameters is not [{ Type: SsaType.CardRef } card]
            || listener.Body.Operations is not [CheckCardOp check, IfOp { Else: null, Result: null } guard]
            || check.Card != card || check.Result != guard.Condition
            || !TryMatchNextNTriggersGuard(listener, guard.Then, out _, out var payoff)
            || payoff.Operations is not [ReplayCardOp { ExtraTimes: IntExpr.Const { Value: 1 } } replay]
            || replay.CardOrBag != card)
            return null;
        return (check.PredicateId, listener.StateSlots![0].Name);
    }
}
