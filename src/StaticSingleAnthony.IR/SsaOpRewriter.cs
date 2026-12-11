namespace StaticSingleAnthony.IR;

/// <summary>
/// Authoritative structural rewriter for SSA IR operations and regions.
/// Subclasses override <see cref="MapValue"/>, <see cref="MapInt"/>, <see cref="MapTarget"/>,
/// <see cref="RewriteRegion"/>, or <see cref="RewriteOp"/> instead of duplicating switch tables across passes.
/// </summary>
public abstract class SsaOpRewriter
{
    protected virtual SsaValue MapValue(SsaValue value) => value;

    protected virtual IntExpr MapInt(IntExpr expr) => expr switch
    {
        IntExpr.Var v => new IntExpr.Var(MapValue(v.Value)),
        _ => expr
    };

    protected virtual TargetExpr MapTarget(TargetExpr target) => target switch
    {
        TargetExpr.SelectedEnemy se => new TargetExpr.SelectedEnemy(MapValue(se.EnemyVar)),
        TargetExpr.AllEnemies ae => new TargetExpr.AllEnemies(MapValue(ae.GroupVar)),
        TargetExpr.AllOtherEnemies aoe => new TargetExpr.AllOtherEnemies(MapValue(aoe.ExcludedEnemyVar)),
        TargetExpr.BoundActor ba => new TargetExpr.BoundActor(MapValue(ba.ActorVar)),
        TargetExpr.BoundCard bc => new TargetExpr.BoundCard(MapValue(bc.CardVar)),
        _ => target
    };

    public virtual SsaRegion RewriteRegion(SsaRegion region)
    {
        var mappedParams = region.Parameters.Select(MapValue).ToArray();
        var mappedOps = region.Operations.Select(RewriteOp).ToArray();
        return new SsaRegion(mappedParams, mappedOps);
    }

    public SsaOp[] RewriteOps(IReadOnlyList<SsaOp> ops)
    {
        var result = new SsaOp[ops.Count];
        for (var i = 0; i < ops.Count; i++)
            result[i] = RewriteOp(ops[i]);
        return result;
    }

    public virtual SsaOp RewriteOp(SsaOp op) => op switch
    {
        QueryStatOp q => q with { Target = MapTarget(q.Target), Result = MapValue(q.Result) },
        QueryResourceOp q => q with { Player = MapTarget(q.Player), Result = MapValue(q.Result) },
        QueryPowerOp q => q with { Target = MapTarget(q.Target), Result = MapValue(q.Result) },
        QueryCounterOp q => q with { Result = MapValue(q.Result) },
        QueryPlayFlagOp q => q with { Result = MapValue(q.Result) },
        HasOrbOp h => h with { Player = MapTarget(h.Player), Result = MapValue(h.Result) },
        BoolConstOp b => b with { Result = MapValue(b.Result) },
        BoolCombineOp b => b with
        {
            Left = MapValue(b.Left),
            Right = b.Right is null ? null : MapValue(b.Right),
            Result = MapValue(b.Result)
        },
        CompareIntOp c => c with { Left = MapInt(c.Left), Right = MapInt(c.Right), Result = MapValue(c.Result) },
        AddIntOp a => a with { Left = MapInt(a.Left), Right = MapInt(a.Right), Result = MapValue(a.Result) },
        SubIntOp s => s with { Left = MapInt(s.Left), Right = MapInt(s.Right), Result = MapValue(s.Result) },
        RatioScaleOp r => r with { Input = MapValue(r.Input), Result = MapValue(r.Result) },
        FilterZoneOp f => f with { Result = MapValue(f.Result) },
        SelectCardsOp s => s with { Count = MapInt(s.Count), Result = MapValue(s.Result) },
        SampleZoneOp s => s with { Count = MapInt(s.Count), Result = MapValue(s.Result) },
        PeekZoneOp p => p with { Count = MapInt(p.Count), Result = MapValue(p.Result) },
        SamplePoolOp s => s with { Count = MapInt(s.Count), Result = MapValue(s.Result) },
        SelectFromBagOp s => s with { SourceBag = MapValue(s.SourceBag), Count = MapInt(s.Count), Result = MapValue(s.Result) },
        CheckCardOp c => c with { Card = MapValue(c.Card), Result = MapValue(c.Result) },
        CountBagOp c => c with { Bag = MapValue(c.Bag), Result = MapValue(c.Result) },
        InstantiateTokenOp t => t with { Count = MapInt(t.Count), Result = MapValue(t.Result) },
        CloneCardOp c => c with { SourceCardOrBag = MapValue(c.SourceCardOrBag), Copies = MapInt(c.Copies), Result = MapValue(c.Result) },
        DealDamageOp d => d with
        {
            Target = MapTarget(d.Target),
            Amount = MapInt(d.Amount),
            Hits = MapInt(d.Hits),
            DealtResult = d.DealtResult is null ? null : MapValue(d.DealtResult),
            FatalCountResult = d.FatalCountResult is null ? null : MapValue(d.FatalCountResult)
        },
        GainBlockOp g => g with
        {
            Target = MapTarget(g.Target), Amount = MapInt(g.Amount),
            GainedResult = g.GainedResult is null ? null : MapValue(g.GainedResult)
        },
        DrawCardsOp d => d with { Count = MapInt(d.Count), DrawnResult = d.DrawnResult is null ? null : MapValue(d.DrawnResult) },
        DrawUntilOp d => d with { DrawnResult = d.DrawnResult is null ? null : MapValue(d.DrawnResult) },
        DiscardCardsOp d => d with { Cards = MapValue(d.Cards), DiscardedResult = d.DiscardedResult is null ? null : MapValue(d.DiscardedResult) },
        ExhaustCardsOp e => e with { Cards = MapValue(e.Cards), ExhaustedResult = e.ExhaustedResult is null ? null : MapValue(e.ExhaustedResult) },
        MoveCardsOp m => m with { Cards = MapValue(m.Cards) },
        UpgradeCardsOp u => u with { Cards = MapValue(u.Cards) },
        TransformCardsOp t => t with
        {
            Cards = MapValue(t.Cards),
            TargetCardOrBag = t.TargetCardOrBag is null ? null : MapValue(t.TargetCardOrBag),
            TransformedResult = t.TransformedResult is null ? null : MapValue(t.TransformedResult)
        },
        ModifyCardOp m => m with { CardOrBag = MapValue(m.CardOrBag), Amount = MapInt(m.Amount) },
        ModifyPowerOp m => m with { Target = MapTarget(m.Target), Amount = MapInt(m.Amount) },
        GainResourceOp g => g with { Amount = MapInt(g.Amount) },
        SpendResourceOp s => s with { Amount = MapInt(s.Amount), PaidResult = s.PaidResult is null ? null : MapValue(s.PaidResult) },
        TrySpendResourceOp s => s with { Amount = MapInt(s.Amount), ActivatedResult = MapValue(s.ActivatedResult) },
        SpendAllResourceOp s => s with { Result = MapValue(s.Result) },
        RequireResourceOp r => r with { Amount = MapInt(r.Amount), Result = MapValue(r.Result) },
        RequireGateOp r => r with { Condition = MapValue(r.Condition) },
        ChannelOrbOp c => c with { Count = MapInt(c.Count) },
        EvokeOrbOp e => e with { Times = MapInt(e.Times) },
        TriggerOrbPassiveOp t => t with { Times = MapInt(t.Times), Target = t.Target is null ? null : MapTarget(t.Target) },
        AutoPlayFromDrawOp a => a with { Count = MapInt(a.Count) },
        AutoPlayOp a => a with { CardOrBag = MapValue(a.CardOrBag), Target = a.Target is null ? null : MapTarget(a.Target) },
        ReplayCardOp r => r with { CardOrBag = MapValue(r.CardOrBag), ExtraTimes = MapInt(r.ExtraTimes) },
        ApplyRuleOp a => a with { Amount = a.Amount is null ? null : MapInt(a.Amount) },
        ConditionalCostModOp c => c with { Condition = MapValue(c.Condition), Amount = MapInt(c.Amount) },
        ModifyCardCostRuleOp m => m with { NewCost = MapInt(m.NewCost), MaxCount = m.MaxCount is null ? null : MapInt(m.MaxCount) },
        DamageMultiplierRuleOp d => d with { PercentDelta = MapInt(d.PercentDelta) },
        TurnActionLimitOp t => t with { MaxRemaining = MapInt(t.MaxRemaining) },
        TurnCardMultiplierOp t => t with { PercentDelta = MapInt(t.PercentDelta), MaxCardsPerTurn = MapInt(t.MaxCardsPerTurn) },
        ReadStateOp r => r with { Result = MapValue(r.Result) },
        WriteStateOp w => w with { Value = MapInt(w.Value) },
        YieldOp y => y with { Value = MapValue(y.Value) },
        IfOp i => i with
        {
            Condition = MapValue(i.Condition),
            Then = RewriteRegion(i.Then),
            Else = i.Else is null ? null : RewriteRegion(i.Else),
            Result = i.Result is null ? null : MapValue(i.Result)
        },
        RepeatOp r => r with { Times = MapInt(r.Times), Body = RewriteRegion(r.Body) },
        ForEachOp f => f with { Items = MapValue(f.Items), Body = RewriteRegion(f.Body) },
        OnEventOp e => e with
        {
            Body = RewriteRegion(e.Body),
            StateSlots = e.StateSlots?.Select(slot => slot.InitialInt is null
                ? slot : slot with { InitialInt = MapInt(slot.InitialInt) }).ToArray()
        },
        CallSnippetOp s => s with
        {
            IntArgs = s.IntArgs.ToDictionary(kv => kv.Key, kv => MapInt(kv.Value), StringComparer.Ordinal),
            ValueArgs = s.ValueArgs.ToDictionary(kv => kv.Key, kv => MapValue(kv.Value), StringComparer.Ordinal),
            Result = s.Result is null ? null : MapValue(s.Result),
            Regions = s.Regions?.ToDictionary(kv => kv.Key, kv => RewriteRegion(kv.Value), StringComparer.Ordinal)
        },
        CustomOp c => c with
        {
            IntArgs = c.IntArgs.ToDictionary(kv => kv.Key, kv => MapInt(kv.Value), StringComparer.Ordinal),
            ValueArgs = c.ValueArgs.ToDictionary(kv => kv.Key, kv => MapValue(kv.Value), StringComparer.Ordinal),
            Result = c.Result is null ? null : MapValue(c.Result),
            Regions = c.Regions?.ToDictionary(kv => kv.Key, kv => RewriteRegion(kv.Value), StringComparer.Ordinal),
            TargetArgs = c.TargetArgs?.ToDictionary(kv => kv.Key, kv => MapTarget(kv.Value), StringComparer.Ordinal)
        },
        _ => op
    };
}

/// <summary>
/// Alpha-renames all non-ambient SSA registers inside a sequence of operations while preserving lexical
/// scoping across nested regions.
/// </summary>
public static class SsaAlphaRenamer
{
    public static SsaOp[] Rename(IReadOnlyList<SsaOp> ops, Func<string, string> fresh, IReadOnlySet<string> ambientVars)
    {
        var rewriter = new ScopedAlphaRewriter(new Dictionary<string, string>(StringComparer.Ordinal), fresh, ambientVars);
        return rewriter.RewriteOps(ops);
    }

    private sealed class ScopedAlphaRewriter(
        Dictionary<string, string> map,
        Func<string, string> fresh,
        IReadOnlySet<string> ambientVars) : SsaOpRewriter
    {
        protected override SsaValue MapValue(SsaValue value)
        {
            if (ambientVars.Contains(value.Name)) return value;
            if (!map.TryGetValue(value.Name, out var mapped))
            {
                mapped = fresh(value.Name.TrimStart('%'));
                map[value.Name] = mapped;
            }
            return value with { Name = mapped };
        }

        public override SsaRegion RewriteRegion(SsaRegion region)
        {
            var nested = new ScopedAlphaRewriter(new Dictionary<string, string>(map, StringComparer.Ordinal), fresh, ambientVars);
            var mappedParams = region.Parameters.Select(nested.MapValue).ToArray();
            var mappedOps = region.Operations.Select(nested.RewriteOp).ToArray();
            return new SsaRegion(mappedParams, mappedOps);
        }
    }
}

/// <summary>
/// Shared structural inspection helpers built directly on <see cref="SsaOp.Output"/>,
/// <see cref="SsaOp.ReferencedValues"/>, and <see cref="SsaOp.ChildRegions"/>.
/// </summary>
public static class SsaOpInspector
{
    public static IEnumerable<string> CollectFreeVarRefs(SsaOp op)
    {
        var list = op.ReferencedValues().Select(v => v.Name).ToList();
        foreach (var (_, child) in op.ChildRegions())
        {
            var bound = new HashSet<string>(child.Parameters.Select(p => p.Name), StringComparer.Ordinal);
            foreach (var inner in child.Operations)
            {
                foreach (var r in CollectFreeVarRefs(inner))
                    if (!bound.Contains(r)) list.Add(r);
                foreach (var defVal in inner.DefinedValues())
                    bound.Add(defVal.Name);
            }
        }
        return list;
    }

    public static bool CanMergeEventState(
        OnEventOp? existing, IReadOnlyDictionary<string, object?> existingCaptures,
        OnEventOp incoming, IReadOnlyDictionary<string, object?> incomingCaptures, bool armedByPlay)
    {
        if (existing is null || incoming.Algebra != PowerAlgebraKind.AdditiveGroup
            || incoming.RequiredSelfZone is not null || incoming.ExcludedSelfZone is not null
            || incoming.StateSlots is not { Count: > 0 } slots
            || slots.Any(slot => slot.ResetAtTurnEnd || slot.Name == "uses_left"))
            return false;
        if (armedByPlay && incoming.ExcludeArmingPlay && incoming.EventId is
            "card_played" or "attack_played" or "skill_played" or "power_played" or "soul_played" or "ethereal_played"
            or "melody_wah_gained" or "melody_cho_gained" or "melody_ki_gained" or "melody_gained" or "all_melodies_collected")
            return false;

        if (!ReferenceEquals(existing, incoming))
        {
            // The base and upgraded definitions may grant different amounts to the same
            // finite listener. Only combine them when their behavior and slot layout agree.
            if (incoming.ExcludeArmingPlay
                || existing.StateSlots is not [var oldSlot] || slots is not [var newSlot]
                || oldSlot with { InitialInt = newSlot.InitialInt } != newSlot
                || existing with { Body = incoming.Body, StateSlots = slots } != incoming
                || !IncludesRemoval(incoming.Body)
                || SsaCanonicalizer.RegionSignature(existing.Body) != SsaCanonicalizer.RegionSignature(incoming.Body))
                return false;
        }
        return ReadsState(incoming.Body) && CollectFreeVarRefs(incoming)
            .Where(name => name is not ("%player" or "%all_enemies"))
            .All(name => Equals(existingCaptures.GetValueOrDefault(name), incomingCaptures.GetValueOrDefault(name)));

        static bool ReadsState(SsaRegion region) => region.Operations.Any(op =>
            op is ReadStateOp || op.ChildRegions().Any(child => ReadsState(child.Region)));
        static bool IncludesRemoval(SsaRegion region) => region.Operations.Any(op =>
            op is RemoveSelfPowerOp || op.ChildRegions().Any(child => IncludesRemoval(child.Region)));
    }

    public static bool ReferencesValue(SsaRegion region, string valueName) =>
        region.Operations.Any(op =>
            op.ReferencedValues().Any(v => v.Name == valueName)
            || op.ChildRegions().Any(c => ReferencesValue(c.Region, valueName)));

    public static bool UsesSelectedEnemyTarget(SsaOp op) =>
        op.ReferencedValues().Any(v => v.Name == "%target")
        || op.ChildRegions().Any(c => c.Region.Operations.Any(UsesSelectedEnemyTarget));

    public static IEnumerable<IntExpr> CollectDirectIntExprs(SsaOp op) => op switch
    {
        CompareIntOp c => [c.Left, c.Right],
        AddIntOp a => [a.Left, a.Right],
        SubIntOp s => [s.Left, s.Right],
        SelectCardsOp s => [s.Count],
        SampleZoneOp s => [s.Count],
        PeekZoneOp p => [p.Count],
        SamplePoolOp s => [s.Count],
        SelectFromBagOp s => [s.Count],
        InstantiateTokenOp t => [t.Count],
        CloneCardOp c => [c.Copies],
        DealDamageOp d => [d.Amount, d.Hits],
        GainBlockOp g => [g.Amount],
        DrawCardsOp d => [d.Count],
        ModifyCardOp m => [m.Amount],
        ModifyPowerOp m => [m.Amount],
        GainResourceOp g => [g.Amount],
        SpendResourceOp s => [s.Amount],
        TrySpendResourceOp s => [s.Amount],
        RequireResourceOp r => [r.Amount],
        ChannelOrbOp c => [c.Count],
        EvokeOrbOp e => [e.Times],
        TriggerOrbPassiveOp t => [t.Times],
        ReplayCardOp r => [r.ExtraTimes],
        ApplyRuleOp { Amount: { } amt } => [amt],
        ConditionalCostModOp c => [c.Amount],
        ModifyCardCostRuleOp m => m.MaxCount is null ? [m.NewCost] : [m.NewCost, m.MaxCount],
        DamageMultiplierRuleOp d => [d.PercentDelta],
        TurnActionLimitOp t => [t.MaxRemaining],
        TurnCardMultiplierOp t => [t.PercentDelta, t.MaxCardsPerTurn],
        WriteStateOp w => [w.Value],
        RepeatOp r => [r.Times],
        CallSnippetOp cs => cs.IntArgs.Values,
        CustomOp cu => cu.IntArgs.Values,
        _ => []
    };

    public static bool UsesXParam(SsaOp op, string resId) =>
        CollectDirectIntExprs(op).Any(e => e is IntExpr.XParam xp && xp.ResourceId == resId)
        || op.ChildRegions().Any(c => c.Region.Operations.Any(o => UsesXParam(o, resId)));
}
