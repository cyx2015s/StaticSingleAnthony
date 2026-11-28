using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record ExtractedSsaClause(
    string Signature,
    string SemanticKey,
    IReadOnlyList<SsaOp> Ops,
    bool IsPassive,
    bool UsesSelectedTarget,
    bool UsesSelfCard,
    bool UsesEnergyX,
    bool UsesStarX,
    CardType SourceCardType,
    IReadOnlySet<string> Provides,
    IReadOnlySet<string> Requires);

public sealed record ExtractedEventContainer(
    string Signature,
    string EventId,
    EventLifetime Lifetime,
    PowerAlgebraKind Algebra,
    IReadOnlyList<PowerStateSlot>? StateSlots,
    ZoneId? RequiredSelfZone,
    IReadOnlyList<SsaValue> PayloadParams);

/// <summary>
/// Extracts self-contained, closed Def-Use SSA semantic clauses and event containers from ANY
/// card catalog (vanilla STS2 catalogs or 3rd-party mod catalogs), alpha-renames SSA registers
/// safely, and composes novel cards purely via temperature-scaled corpus transitions + pool coherence.
/// </summary>
public sealed class SsaCorpusClauseBank
{
    public List<ExtractedSsaClause> BodyClauses { get; } = [];
    public List<ExtractedSsaClause> PassiveClauses { get; } = [];
    public List<ExtractedEventContainer> EventContainers { get; } = [];
    public SsaCorpusModel CorpusModel { get; } = new();

    private static readonly HashSet<string> AmbientVars = new(StringComparer.Ordinal)
    {
        "%player", "%all_enemies", "%target", "%self",
        SsaPrelude.EnergyXValue.Name, SsaPrelude.StarXValue.Name
    };

    public static SsaCorpusClauseBank BuildFrom(IEnumerable<SsaCard> cards, SsaExtensionRegistry registry)
    {
        var bank = new SsaCorpusClauseBank();
        var seenBody = new HashSet<string>(StringComparer.Ordinal);
        var seenPassive = new HashSet<string>(StringComparer.Ordinal);
        var seenContainers = new HashSet<string>(StringComparer.Ordinal);

        foreach (var card in cards)
        {
            bank.CorpusModel.Ingest(card);

            foreach (var clause in SplitClosedClauses(card.Body, isPassive: false, card.Shell.Type, registry))
            {
                if (seenBody.Add(clause.Signature))
                    bank.BodyClauses.Add(clause);

                foreach (var ev in clause.Ops.OfType<OnEventOp>())
                {
                    if (ev.Lifetime == EventLifetime.Combat && ev.RequiredSelfZone is null && ev.StateSlots is null)
                    {
                        var cSig = $"{ev.EventId}|{ev.Lifetime}|{ev.Algebra}";
                        if (seenContainers.Add(cSig))
                        {
                            bank.EventContainers.Add(new ExtractedEventContainer(
                                cSig, ev.EventId, ev.Lifetime, ev.Algebra, null, null, ev.Body.Parameters));
                        }
                    }
                }
            }

            foreach (var pClause in SplitClosedClauses(card.Passives, isPassive: true, card.Shell.Type, registry))
            {
                if (seenPassive.Add(pClause.Signature))
                    bank.PassiveClauses.Add(pClause);
            }
        }

        return bank;
    }

    /// <summary>
    /// Partitions a region into minimal closed Def-Use connected components so every extracted
    /// clause is self-contained (all internal SSA registers are defined before use within the clause).
    /// </summary>
    public static List<ExtractedSsaClause> SplitClosedClauses(
        SsaRegion region,
        bool isPassive,
        CardType sourceType,
        SsaExtensionRegistry registry)
    {
        var ops = region.Operations;
        if (ops.Count == 0) return [];

        // Union-Find over op indices linked by Def -> Use SSA edges
        var parent = Enumerable.Range(0, ops.Count).ToArray();
        int Find(int x) => parent[x] == x ? x : (parent[x] = Find(parent[x]));
        void Union(int a, int b) { var ra = Find(a); var rb = Find(b); if (ra != rb) parent[rb] = ra; }

        var defIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < ops.Count; i++)
        {
            foreach (var used in CollectVarRefs(ops[i]))
            {
                if (defIndex.TryGetValue(used, out var producerIdx))
                    Union(producerIdx, i);
            }
            if (TryGetDefName(ops[i], out var defName))
                defIndex[defName] = i;
        }

        var groups = new Dictionary<int, List<int>>();
        for (var i = 0; i < ops.Count; i++)
        {
            var root = Find(i);
            if (!groups.TryGetValue(root, out var list))
            {
                list = [];
                groups[root] = list;
            }
            list.Add(i);
        }

        var result = new List<ExtractedSsaClause>();
        foreach (var indices in groups.Values)
        {
            indices.Sort();
            var clauseOps = indices.Select(idx => ops[idx]).ToArray();

            // Skip clauses containing non-ambient free variables (e.g. bound to Prelude custom vars)
            var localDefs = new HashSet<string>(AmbientVars, StringComparer.Ordinal);
            var validClosed = true;
            foreach (var op in clauseOps)
            {
                foreach (var v in CollectVarRefs(op))
                {
                    if (!localDefs.Contains(v))
                    {
                        validClosed = false;
                        break;
                    }
                }
                if (!validClosed) break;
                if (TryGetDefName(op, out var dn))
                    localDefs.Add(dn);
            }
            if (!validClosed) continue;

            var usesTarget = clauseOps.Any(UsesSelectedEnemyTarget);
            var allRefs = clauseOps.SelectMany(CollectVarRefs).ToHashSet(StringComparer.Ordinal);
            var usesSelf = allRefs.Contains("%self");
            var usesEnergyX = allRefs.Contains(SsaPrelude.EnergyXValue.Name) || clauseOps.Any(o => UsesXParam(o, "energy"));
            var usesStarX = allRefs.Contains(SsaPrelude.StarXValue.Name) || clauseOps.Any(o => UsesXParam(o, "star"));

            var sig = SsaCanonicalizer.RegionSignature(SsaRegion.FromOps(clauseOps));
            var semKey = SsaCorpusModel.OpSemanticKey(clauseOps[^1]);

            var probeShell = new CardShell("_probe", "", "", 1, sourceType,
                usesTarget ? TargetMode.SingleEnemy : TargetMode.Other, CardRarity.Common, [], []);
            var probeCard = new SsaCard(probeShell, SsaCard.DefaultEnvironment(probeShell.Target, usesEnergyX, usesStarX),
                SsaPrelude.FromShell(probeShell),
                isPassive ? SsaRegion.FromOps(clauseOps) : SsaRegion.FromOps(),
                isPassive ? SsaRegion.FromOps() : SsaRegion.FromOps(clauseOps));
            var tags = SsaCoherenceAnalyzer.Analyze(probeCard, registry);

            result.Add(new ExtractedSsaClause(
                sig, semKey, clauseOps, isPassive, usesTarget, usesSelf, usesEnergyX, usesStarX,
                sourceType, tags.Provides, tags.Requires));
        }

        return result;
    }

    /// <summary>
    /// Alpha-renames all non-ambient SSA registers inside a clause so multiple clauses from
    /// different source cards can be composed into one card with zero register collisions.
    /// </summary>
    public static SsaOp[] AlphaRename(IReadOnlyList<SsaOp> ops, Func<string, string> fresh)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        return ops.Select(op => RenameOp(op, map, fresh)).ToArray();
    }

    private static SsaValue MapVal(SsaValue v, Dictionary<string, string> map, Func<string, string> fresh)
    {
        if (AmbientVars.Contains(v.Name)) return v;
        if (!map.TryGetValue(v.Name, out var mapped))
        {
            mapped = fresh(v.Name.TrimStart('%'));
            map[v.Name] = mapped;
        }
        return v with { Name = mapped };
    }

    private static IntExpr MapInt(IntExpr e, Dictionary<string, string> map, Func<string, string> fresh) => e switch
    {
        IntExpr.Var v => new IntExpr.Var(MapVal(v.Value, map, fresh)),
        _ => e
    };

    private static TargetExpr MapTarget(TargetExpr t, Dictionary<string, string> map, Func<string, string> fresh) => t switch
    {
        TargetExpr.SelectedEnemy se => new TargetExpr.SelectedEnemy(MapVal(se.EnemyVar, map, fresh)),
        TargetExpr.AllEnemies ae => new TargetExpr.AllEnemies(MapVal(ae.GroupVar, map, fresh)),
        TargetExpr.BoundActor ba => new TargetExpr.BoundActor(MapVal(ba.ActorVar, map, fresh)),
        TargetExpr.BoundCard bc => new TargetExpr.BoundCard(MapVal(bc.CardVar, map, fresh)),
        _ => t
    };

    private static SsaRegion RenameRegion(SsaRegion region, Dictionary<string, string> outerMap, Func<string, string> fresh)
    {
        var localMap = new Dictionary<string, string>(outerMap, StringComparer.Ordinal);
        var renamedParams = region.Parameters.Select(p => MapVal(p, localMap, fresh)).ToArray();
        var renamedOps = region.Operations.Select(o => RenameOp(o, localMap, fresh)).ToArray();
        return new SsaRegion(renamedParams, renamedOps);
    }

    private static SsaOp RenameOp(SsaOp op, Dictionary<string, string> map, Func<string, string> fresh) => op switch
    {
        QueryStatOp q => q with { Target = MapTarget(q.Target, map, fresh), Result = MapVal(q.Result, map, fresh) },
        QueryResourceOp q => q with { Result = MapVal(q.Result, map, fresh) },
        QueryPowerOp q => q with { Target = MapTarget(q.Target, map, fresh), Result = MapVal(q.Result, map, fresh) },
        QueryCounterOp q => q with { Result = MapVal(q.Result, map, fresh) },
        QueryPlayFlagOp q => q with { Result = MapVal(q.Result, map, fresh) },
        HasOrbOp h => h with { Result = MapVal(h.Result, map, fresh) },
        BoolConstOp b => b with { Result = MapVal(b.Result, map, fresh) },
        BoolCombineOp b => b with
        {
            Left = MapVal(b.Left, map, fresh),
            Right = b.Right is null ? null : MapVal(b.Right, map, fresh),
            Result = MapVal(b.Result, map, fresh)
        },
        CompareIntOp c => c with { Left = MapInt(c.Left, map, fresh), Right = MapInt(c.Right, map, fresh), Result = MapVal(c.Result, map, fresh) },
        AddIntOp a => a with { Left = MapInt(a.Left, map, fresh), Right = MapInt(a.Right, map, fresh), Result = MapVal(a.Result, map, fresh) },
        SubIntOp s => s with { Left = MapInt(s.Left, map, fresh), Right = MapInt(s.Right, map, fresh), Result = MapVal(s.Result, map, fresh) },
        RatioScaleOp r => r with { Input = MapVal(r.Input, map, fresh), Result = MapVal(r.Result, map, fresh) },
        FilterZoneOp f => f with { Result = MapVal(f.Result, map, fresh) },
        SelectCardsOp s => s with { Count = MapInt(s.Count, map, fresh), Result = MapVal(s.Result, map, fresh) },
        SampleZoneOp s => s with { Count = MapInt(s.Count, map, fresh), Result = MapVal(s.Result, map, fresh) },
        PeekZoneOp p => p with { Count = MapInt(p.Count, map, fresh), Result = MapVal(p.Result, map, fresh) },
        SamplePoolOp s => s with { Count = MapInt(s.Count, map, fresh), Result = MapVal(s.Result, map, fresh) },
        SelectFromBagOp s => s with { SourceBag = MapVal(s.SourceBag, map, fresh), Count = MapInt(s.Count, map, fresh), Result = MapVal(s.Result, map, fresh) },
        CheckCardOp c => c with { Card = MapVal(c.Card, map, fresh), Result = MapVal(c.Result, map, fresh) },
        CountBagOp c => c with { Bag = MapVal(c.Bag, map, fresh), Result = MapVal(c.Result, map, fresh) },
        InstantiateTokenOp t => t with { Count = MapInt(t.Count, map, fresh), Result = MapVal(t.Result, map, fresh) },
        CloneCardOp c => c with { SourceCardOrBag = MapVal(c.SourceCardOrBag, map, fresh), Copies = MapInt(c.Copies, map, fresh), Result = MapVal(c.Result, map, fresh) },
        DealDamageOp d => d with { Target = MapTarget(d.Target, map, fresh), Amount = MapInt(d.Amount, map, fresh), Hits = MapInt(d.Hits, map, fresh) },
        GainBlockOp g => g with { Target = MapTarget(g.Target, map, fresh), Amount = MapInt(g.Amount, map, fresh) },
        DrawCardsOp d => d with { Count = MapInt(d.Count, map, fresh) },
        DrawUntilOp d => d with { DrawnResult = d.DrawnResult is null ? null : MapVal(d.DrawnResult, map, fresh) },
        DiscardCardsOp d => d with { Cards = MapVal(d.Cards, map, fresh), DiscardedResult = d.DiscardedResult is null ? null : MapVal(d.DiscardedResult, map, fresh) },
        ExhaustCardsOp e => e with { Cards = MapVal(e.Cards, map, fresh), ExhaustedResult = e.ExhaustedResult is null ? null : MapVal(e.ExhaustedResult, map, fresh) },
        MoveCardsOp m => m with { Cards = MapVal(m.Cards, map, fresh) },
        UpgradeCardsOp u => u with { Cards = MapVal(u.Cards, map, fresh) },
        TransformCardsOp t => t with
        {
            Cards = MapVal(t.Cards, map, fresh),
            TargetCardOrBag = t.TargetCardOrBag is null ? null : MapVal(t.TargetCardOrBag, map, fresh),
            TransformedResult = t.TransformedResult is null ? null : MapVal(t.TransformedResult, map, fresh)
        },
        ModifyCardOp m => m with { CardOrBag = MapVal(m.CardOrBag, map, fresh), Amount = MapInt(m.Amount, map, fresh) },
        ModifyPowerOp m => m with { Target = MapTarget(m.Target, map, fresh), Amount = MapInt(m.Amount, map, fresh) },
        GainResourceOp g => g with { Amount = MapInt(g.Amount, map, fresh) },
        SpendResourceOp s => s with { Amount = MapInt(s.Amount, map, fresh), PaidResult = s.PaidResult is null ? null : MapVal(s.PaidResult, map, fresh) },
        TrySpendResourceOp s => s with { Amount = MapInt(s.Amount, map, fresh), ActivatedResult = MapVal(s.ActivatedResult, map, fresh) },
        ChannelOrbOp c => c with { Count = MapInt(c.Count, map, fresh) },
        EvokeOrbOp e => e with { Times = MapInt(e.Times, map, fresh) },
        TriggerOrbPassiveOp t => t with { Times = MapInt(t.Times, map, fresh) },
        AutoPlayOp a => a with { CardOrBag = MapVal(a.CardOrBag, map, fresh), Target = a.Target is null ? null : MapTarget(a.Target, map, fresh) },
        ReplayCardOp r => r with { CardOrBag = MapVal(r.CardOrBag, map, fresh), ExtraTimes = MapInt(r.ExtraTimes, map, fresh) },
        ApplyRuleOp a => a with { Amount = a.Amount is null ? null : MapInt(a.Amount, map, fresh) },
        ConditionalCostModOp c => c with { Condition = MapVal(c.Condition, map, fresh), Amount = MapInt(c.Amount, map, fresh) },
        ModifyCardCostRuleOp m => m with { NewCost = MapInt(m.NewCost, map, fresh) },
        DamageMultiplierRuleOp d => d with { PercentDelta = MapInt(d.PercentDelta, map, fresh) },
        TurnActionLimitOp t => t with { MaxRemaining = MapInt(t.MaxRemaining, map, fresh) },
        TurnCardMultiplierOp t => t with { PercentDelta = MapInt(t.PercentDelta, map, fresh), MaxCardsPerTurn = MapInt(t.MaxCardsPerTurn, map, fresh) },
        ReadStateOp r => r with { Result = MapVal(r.Result, map, fresh) },
        WriteStateOp w => w with { Value = MapInt(w.Value, map, fresh) },
        YieldOp y => y with { Value = MapVal(y.Value, map, fresh) },
        IfOp i => i with
        {
            Condition = MapVal(i.Condition, map, fresh),
            Then = RenameRegion(i.Then, map, fresh),
            Else = i.Else is null ? null : RenameRegion(i.Else, map, fresh),
            Result = i.Result is null ? null : MapVal(i.Result, map, fresh)
        },
        RepeatOp r => r with { Times = MapInt(r.Times, map, fresh), Body = RenameRegion(r.Body, map, fresh) },
        ForEachOp f => f with { Items = MapVal(f.Items, map, fresh), Body = RenameRegion(f.Body, map, fresh) },
        OnEventOp e => e with { Body = RenameRegion(e.Body, map, fresh) },
        CustomOp c => c with
        {
            IntArgs = c.IntArgs.ToDictionary(kv => kv.Key, kv => MapInt(kv.Value, map, fresh), StringComparer.Ordinal),
            ValueArgs = c.ValueArgs.ToDictionary(kv => kv.Key, kv => MapVal(kv.Value, map, fresh), StringComparer.Ordinal),
            Result = c.Result is null ? null : MapVal(c.Result, map, fresh),
            Regions = c.Regions?.ToDictionary(kv => kv.Key, kv => RenameRegion(kv.Value, map, fresh), StringComparer.Ordinal),
            TargetArgs = c.TargetArgs?.ToDictionary(kv => kv.Key, kv => MapTarget(kv.Value, map, fresh), StringComparer.Ordinal)
        },
        _ => op
    };

    private static bool TryGetDefName(SsaOp op, out string name)
    {
        switch (op)
        {
            case QueryStatOp q: name = q.Result.Name; return true;
            case QueryResourceOp q: name = q.Result.Name; return true;
            case QueryPowerOp q: name = q.Result.Name; return true;
            case QueryCounterOp q: name = q.Result.Name; return true;
            case QueryPlayFlagOp q: name = q.Result.Name; return true;
            case HasOrbOp h: name = h.Result.Name; return true;
            case BoolConstOp b: name = b.Result.Name; return true;
            case BoolCombineOp b: name = b.Result.Name; return true;
            case CompareIntOp c: name = c.Result.Name; return true;
            case AddIntOp a: name = a.Result.Name; return true;
            case SubIntOp s: name = s.Result.Name; return true;
            case RatioScaleOp r: name = r.Result.Name; return true;
            case FilterZoneOp f: name = f.Result.Name; return true;
            case SelectCardsOp s: name = s.Result.Name; return true;
            case SampleZoneOp s: name = s.Result.Name; return true;
            case PeekZoneOp p: name = p.Result.Name; return true;
            case SamplePoolOp s: name = s.Result.Name; return true;
            case SelectFromBagOp s: name = s.Result.Name; return true;
            case CheckCardOp c: name = c.Result.Name; return true;
            case CountBagOp c: name = c.Result.Name; return true;
            case InstantiateTokenOp t: name = t.Result.Name; return true;
            case CloneCardOp c: name = c.Result.Name; return true;
            case ExhaustCardsOp { ExhaustedResult: { } er }: name = er.Name; return true;
            case DiscardCardsOp { DiscardedResult: { } dr }: name = dr.Name; return true;
            case SpendResourceOp { PaidResult: { } pr }: name = pr.Name; return true;
            case TrySpendResourceOp ts: name = ts.ActivatedResult.Name; return true;
            case ReadStateOp rs: name = rs.Result.Name; return true;
            case IfOp { Result: { } ir }: name = ir.Name; return true;
            case CustomOp { Result: { } cr }: name = cr.Name; return true;
            default: name = ""; return false;
        }
    }

    private static IEnumerable<string> CollectVarRefs(SsaOp op)
    {
        static IEnumerable<string> FromInt(IntExpr e) => e is IntExpr.Var v ? [v.Value.Name] : Array.Empty<string>();
        static IEnumerable<string> FromTgt(TargetExpr? t) => t switch
        {
            TargetExpr.SelectedEnemy se => [se.EnemyVar.Name],
            TargetExpr.AllEnemies ae => [ae.GroupVar.Name],
            TargetExpr.BoundActor ba => [ba.ActorVar.Name],
            TargetExpr.BoundCard bc => [bc.CardVar.Name],
            _ => Array.Empty<string>()
        };

        var direct = op switch
        {
            QueryStatOp q => FromTgt(q.Target),
            QueryPowerOp q => FromTgt(q.Target),
            BoolCombineOp b => b.Right is null ? [b.Left.Name] : [b.Left.Name, b.Right.Name],
            CompareIntOp c => FromInt(c.Left).Concat(FromInt(c.Right)),
            AddIntOp a => FromInt(a.Left).Concat(FromInt(a.Right)),
            SubIntOp s => FromInt(s.Left).Concat(FromInt(s.Right)),
            RatioScaleOp r => [r.Input.Name],
            SelectCardsOp s => FromInt(s.Count),
            SampleZoneOp s => FromInt(s.Count),
            PeekZoneOp p => FromInt(p.Count),
            SamplePoolOp s => FromInt(s.Count),
            SelectFromBagOp s => new[] { s.SourceBag.Name }.Concat(FromInt(s.Count)),
            CheckCardOp c => [c.Card.Name],
            CountBagOp c => [c.Bag.Name],
            InstantiateTokenOp t => FromInt(t.Count),
            CloneCardOp c => new[] { c.SourceCardOrBag.Name }.Concat(FromInt(c.Copies)),
            DealDamageOp d => FromTgt(d.Target).Concat(FromInt(d.Amount)).Concat(FromInt(d.Hits)),
            GainBlockOp g => FromTgt(g.Target).Concat(FromInt(g.Amount)),
            DrawCardsOp d => FromInt(d.Count),
            DrawUntilOp => Array.Empty<string>(),
            DiscardCardsOp d => [d.Cards.Name],
            ExhaustCardsOp e => [e.Cards.Name],
            MoveCardsOp m => [m.Cards.Name],
            UpgradeCardsOp u => [u.Cards.Name],
            TransformCardsOp t => t.TargetCardOrBag is null ? [t.Cards.Name] : [t.Cards.Name, t.TargetCardOrBag.Name],
            ModifyCardOp m => new[] { m.CardOrBag.Name }.Concat(FromInt(m.Amount)),
            ModifyPowerOp m => FromTgt(m.Target).Concat(FromInt(m.Amount)),
            GainResourceOp g => FromInt(g.Amount),
            SpendResourceOp s => FromInt(s.Amount),
            TrySpendResourceOp s => FromInt(s.Amount),
            ChannelOrbOp c => FromInt(c.Count),
            EvokeOrbOp e => FromInt(e.Times),
            TriggerOrbPassiveOp t => FromInt(t.Times),
            AutoPlayOp a => new[] { a.CardOrBag.Name }.Concat(FromTgt(a.Target)),
            ReplayCardOp r => new[] { r.CardOrBag.Name }.Concat(FromInt(r.ExtraTimes)),
            ApplyRuleOp a => a.Amount is null ? Array.Empty<string>() : FromInt(a.Amount),
            ConditionalCostModOp c => new[] { c.Condition.Name }.Concat(FromInt(c.Amount)),
            ModifyCardCostRuleOp m => FromInt(m.NewCost),
            DamageMultiplierRuleOp d => FromInt(d.PercentDelta),
            TurnActionLimitOp t => FromInt(t.MaxRemaining),
            TurnCardMultiplierOp t => FromInt(t.PercentDelta).Concat(FromInt(t.MaxCardsPerTurn)),
            WriteStateOp w => FromInt(w.Value),
            YieldOp y => [y.Value.Name],
            IfOp i => [i.Condition.Name],
            RepeatOp r => FromInt(r.Times),
            ForEachOp f => [f.Items.Name],
            CustomOp c => c.IntArgs.Values.SelectMany(FromInt)
                .Concat(c.ValueArgs.Values.Select(v => v.Name))
                .Concat(c.TargetArgs?.Values.SelectMany(FromTgt) ?? Array.Empty<string>()),
            _ => Array.Empty<string>()
        };

        var list = direct.ToList();
        foreach (var child in op.ChildRegions())
        {
            var bound = new HashSet<string>(child.Region.Parameters.Select(p => p.Name), StringComparer.Ordinal);
            foreach (var inner in child.Region.Operations)
            {
                foreach (var r in CollectVarRefs(inner))
                    if (!bound.Contains(r)) list.Add(r);
                if (TryGetDefName(inner, out var dn))
                    bound.Add(dn);
            }
        }
        return list;
    }

    private static bool UsesSelectedEnemyTarget(SsaOp op) => op switch
    {
        DealDamageOp { Target: TargetExpr.SelectedEnemy or TargetExpr.BoundActor { ActorVar.Name: "%target" } } => true,
        ModifyPowerOp { Target: TargetExpr.SelectedEnemy or TargetExpr.BoundActor { ActorVar.Name: "%target" } } => true,
        AutoPlayOp { Target: TargetExpr.SelectedEnemy or TargetExpr.BoundActor { ActorVar.Name: "%target" } } => true,
        QueryStatOp { Target: TargetExpr.SelectedEnemy or TargetExpr.BoundActor { ActorVar.Name: "%target" } } => true,
        QueryPowerOp { Target: TargetExpr.SelectedEnemy or TargetExpr.BoundActor { ActorVar.Name: "%target" } } => true,
        CustomOp cu when cu.TargetArgs is not null && cu.TargetArgs.Values.Any(t => t is TargetExpr.SelectedEnemy or TargetExpr.BoundActor { ActorVar.Name: "%target" }) => true,
        _ => op.ChildRegions().Any(c => c.Region.Operations.Any(UsesSelectedEnemyTarget))
    };

    private static bool UsesXParam(SsaOp op, string resId) => op switch
    {
        DealDamageOp d => (d.Amount is IntExpr.XParam xa && xa.ResourceId == resId) || (d.Hits is IntExpr.XParam xh && xh.ResourceId == resId),
        GainBlockOp g => g.Amount is IntExpr.XParam xg && xg.ResourceId == resId,
        RepeatOp r => r.Times is IntExpr.XParam xr && xr.ResourceId == resId,
        _ => op.ChildRegions().Any(c => c.Region.Operations.Any(o => UsesXParam(o, resId)))
    };

    /// <summary>
    /// Synthesizes a fresh SSA card blueprint purely from the extracted clause bank using
    /// temperature-scaled corpus bigrams + PoolCoherenceState supply/demand guidance + container cross-breeding.
    /// Zero handwritten recipes or manual weights required!
    /// </summary>
    public SynthesisBlueprint? SynthesizeBlueprint(
        CardType requestedType,
        CardRarity rarity,
        int baseCost,
        bool hasEnergyX,
        bool hasStarX,
        Random rng,
        Func<string, string> fresh,
        double temperature,
        PoolCoherenceState? coherence = null)
    {
        var candidates = BodyClauses
            .Where(c => c.UsesEnergyX == hasEnergyX && c.UsesStarX == hasStarX)
            .Where(c => requestedType != CardType.Power || !c.UsesSelectedTarget)
            .Where(c => requestedType != CardType.Attack || c.SourceCardType == CardType.Attack || c.Ops.Any(o => o is DealDamageOp or CustomOp))
            .ToList();

        if (candidates.Count == 0)
            candidates = BodyClauses.Where(c => !c.UsesEnergyX && !c.UsesStarX && (requestedType != CardType.Power || !c.UsesSelectedTarget)).ToList();
        if (candidates.Count == 0) return null;

        // Power cross-breeding: wrap any compatible non-target corpus payoff clause inside any corpus Combat Event container!
        if (requestedType == CardType.Power && EventContainers.Count > 0 && rng.NextDouble() < Math.Clamp(0.35 * temperature, 0.20, 0.70))
        {
            var container = EventContainers[rng.Next(EventContainers.Count)];
            var payoffPool = BodyClauses
                .Where(c => !c.UsesSelectedTarget && !c.UsesSelfCard && !c.UsesEnergyX && !c.UsesStarX
                    && !c.Ops.Any(o => o is OnEventOp)
                    && !c.Ops.Any(ContainsOstyAttackOp)
                    && c.Ops.Count <= 3)
                .ToList();
            if (payoffPool.Count > 0)
            {
                var payoff = PickClauseWeighted(payoffPool, prevKey: null, requestedType, rng, temperature, coherence);
                var renamedPayoff = AlphaRename(payoff.Ops, fresh);
                var evOp = new OnEventOp(container.EventId, container.Lifetime,
                    new SsaRegion(container.PayloadParams, renamedPayoff),
                    Algebra: container.Algebra,
                    StateSlots: container.StateSlots,
                    RequiredSelfZone: container.RequiredSelfZone);
                return new SynthesisBlueprint([evOp], []);
            }
        }

        // Clause 1: temperature-scaled frequency + coherence supply/demand boost
        var first = PickClauseWeighted(candidates, prevKey: null, requestedType, rng, temperature, coherence);
        var ops = new List<SsaOp>(AlphaRename(first.Ops, fresh));
        var passives = new List<SsaOp>();

        // Clause 2 (and optional Clause 3 for Rare/high-cost): sampled via Clause Bigram^(1/T) + coherence!
        var targetClauses = requestedType == CardType.Power
            ? (rarity >= CardRarity.Rare && rng.Next(3) == 0 ? 2 : 1)
            : (baseCost >= 2 || rarity >= CardRarity.Rare ? rng.Next(2, 4) : (rng.Next(3) == 0 ? 1 : 2));

        var prevKey = first.SemanticKey;
        var usedSigs = new HashSet<string>(StringComparer.Ordinal) { first.Signature };
        var secondaryPool = BodyClauses
            .Where(c => !c.UsesEnergyX && !c.UsesStarX
                && (requestedType != CardType.Power || !c.UsesSelectedTarget)
                && (first.UsesSelectedTarget || !c.UsesSelectedTarget))
            .ToList();

        for (var step = 1; step < targetClauses && secondaryPool.Count > 0; step++)
        {
            var avail = secondaryPool.Where(c => !usedSigs.Contains(c.Signature)).ToList();
            if (avail.Count == 0) break;
            var next = PickClauseWeighted(avail, prevKey, requestedType, rng, temperature, coherence);
            usedSigs.Add(next.Signature);
            ops.AddRange(AlphaRename(next.Ops, fresh));
            prevKey = next.SemanticKey;
        }

        // Optional corpus Passive clause (ConditionalCostModOp, Exhaust/Draw auto-play, In-hand cost-down, etc.)
        if (requestedType != CardType.Power && PassiveClauses.Count > 0 && rng.NextDouble() < Math.Clamp(0.10 * temperature, 0.06, 0.22))
        {
            var pClause = PassiveClauses[rng.Next(PassiveClauses.Count)];
            passives.AddRange(AlphaRename(pClause.Ops, fresh));
        }

        var usesOstyAttack = ops.Any(ContainsOstyAttackOp);
        var hasOstySummon = ops.Any(o => o is GainResourceOp { ResourceId: "osty_summon" });
        if (usesOstyAttack) return null;
        if (usesOstyAttack && !hasOstySummon && requestedType != CardType.Power)
        {
            // Keep Osty attack cards focused (summon + Osty clause) so budget scaling never crushes Osty damage < 5
            ops = [new GainResourceOp("osty_summon", new IntExpr.Const(3)), .. AlphaRename(first.Ops, fresh)];
            if (!ops.Any(ContainsOstyAttackOp))
                return null;
        }

        var forbidExhaust = ops.Any(o => o is MoveCardsOp { Cards.Name: "%self", Destination: ZoneId.Hand });
        var forceExhaust = !forbidExhaust && requestedType != CardType.Power && rarity >= CardRarity.Rare && ops.Count >= 4 && rng.Next(3) == 0;
        return new SynthesisBlueprint(ops, passives, ForceExhaust: forceExhaust, ForbidExhaust: forbidExhaust);
    }

    private static bool ContainsOstyAttackOp(SsaOp op) =>
        (op is CustomOp cu && cu.SymbolArgs.GetValueOrDefault("id") is "osty_damage" or "osty_damage_bonus_hp" or "osty_damage_bonus_max_hp" or "osty_all_damage" or "kill_osty")
        || op.ChildRegions().Any(c => c.Region.Operations.Any(ContainsOstyAttackOp));

    private ExtractedSsaClause PickClauseWeighted(
        IReadOnlyList<ExtractedSsaClause> pool,
        string? prevKey,
        CardType cardType,
        Random rng,
        double temperature,
        PoolCoherenceState? coherence)
    {
        var invT = 1.0 / Math.Clamp(temperature, 0.25, 3.0);
        var weights = new double[pool.Count];
        var total = 0.0;
        for (var i = 0; i < pool.Count; i++)
        {
            var c = pool[i];
            var freq = Math.Max(1, CorpusModel.ClauseFrequencies.GetValueOrDefault(c.SemanticKey, 1));
            var w = Math.Pow(freq, invT);
            if (prevKey is not null)
            {
                var pTrans = CorpusModel.TransitionProbability(CorpusModel.ClauseBigrams, $"{cardType}:{prevKey}", c.SemanticKey, temperature);
                if (pTrans > 0.0)
                    w *= 1.0 + pTrans * 4.0;
            }
            if (coherence is not null)
            {
                foreach (var pTag in c.Provides)
                    w *= coherence.SupplyBoostForTag(pTag);
                foreach (var rTag in c.Requires)
                    w *= coherence.PayoffSynergyBoostForTag(rTag);
            }
            weights[i] = Math.Max(0.01, w);
            total += weights[i];
        }

        var roll = rng.NextDouble() * total;
        var acc = 0.0;
        for (var i = 0; i < pool.Count; i++)
        {
            acc += weights[i];
            if (roll <= acc) return pool[i];
        }
        return pool[^1];
    }
}
