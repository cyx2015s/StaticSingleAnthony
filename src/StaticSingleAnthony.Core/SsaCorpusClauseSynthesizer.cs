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
    bool HasImmediateDamage,
    bool IsPersistentPower,
    bool HasCombatEvent,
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
    public Dictionary<CardType, int> CardCountsByType { get; } = new();
    public Dictionary<(CardType Type, CardKeyword Keyword), int> KeywordCountsByType { get; } = new();
    public Dictionary<(string SemanticKey, CardKeyword Keyword), int> KeywordCountsByClause { get; } = new();
    public Dictionary<(CardType Type, string CustomKeyword), int> CustomKeywordCountsByType { get; } = new();

    private static readonly HashSet<string> AmbientVars = new(StringComparer.Ordinal)
    {
        "%player", "%all_enemies", "%target", "%self",
        SsaPrelude.EnergyXValue.Name, SsaPrelude.StarXValue.Name
    };

    public static SsaCorpusClauseBank BuildFrom(IEnumerable<SsaCard> cards, SsaExtensionRegistry registry, string? strictCharacterId = null)
    {
        var bank = new SsaCorpusClauseBank();
        var seenBody = new HashSet<string>(StringComparer.Ordinal);
        var seenPassive = new HashSet<string>(StringComparer.Ordinal);
        var seenContainers = new HashSet<string>(StringComparer.Ordinal);

        foreach (var card in cards)
        {
            bank.CorpusModel.Ingest(card);
            bank.CardCountsByType[card.Shell.Type] = bank.CardCountsByType.GetValueOrDefault(card.Shell.Type) + 1;
            foreach (var kw in card.Shell.Keywords)
                bank.KeywordCountsByType[(card.Shell.Type, kw)] = bank.KeywordCountsByType.GetValueOrDefault((card.Shell.Type, kw)) + 1;
            foreach (var ckw in card.Shell.CustomKeywords)
                bank.CustomKeywordCountsByType[(card.Shell.Type, ckw)] = bank.CustomKeywordCountsByType.GetValueOrDefault((card.Shell.Type, ckw)) + 1;

            foreach (var clause in SplitClosedClauses(card.Body, isPassive: false, card.Shell.Type, registry))
            {
                foreach (var kw in card.Shell.Keywords)
                    bank.KeywordCountsByClause[(clause.SemanticKey, kw)] = bank.KeywordCountsByClause.GetValueOrDefault((clause.SemanticKey, kw)) + 1;
                if (seenBody.Add(clause.Signature))
                    bank.BodyClauses.Add(clause);

                foreach (var ev in clause.Ops.OfType<OnEventOp>())
                {
                    if (ev.Lifetime == EventLifetime.Combat && ev.RequiredSelfZone is null && (ev.StateSlots is null || ev.EventId == "energy_spent"))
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

        if (strictCharacterId is not null)
        {
            bank.BodyClauses.RemoveAll(c => !IsClauseAllowedForCharacter(c.Ops, strictCharacterId, registry));
            bank.PassiveClauses.RemoveAll(c => !IsClauseAllowedForCharacter(c.Ops, strictCharacterId, registry));

            // Seed closed token-production clauses for character-exclusive registered tokens (e.g. 3rd-party mod tokens without referenceCards)
            foreach (var tok in registry.GetAllowedTokens(strictCharacterId).Where(t => t.AllowedCharacters is { Count: > 0 }))
            {
                var bag = new SsaValue("%mod_tok", SsaType.CardBag);
                var tokOps = new SsaOp[]
                {
                    new InstantiateTokenOp(tok.Id, null, false, new IntExpr.Const(2), bag),
                    new MoveCardsOp(bag, ZoneId.Hand)
                };
                foreach (var c in SplitClosedClauses(SsaRegion.FromOps(tokOps), isPassive: false, CardType.Skill, registry))
                {
                    if (seenBody.Add(c.Signature))
                    {
                        bank.BodyClauses.Add(c);
                        bank.CorpusModel.ClauseFrequencies[c.SemanticKey] = bank.CorpusModel.ClauseFrequencies.GetValueOrDefault(c.SemanticKey, 0) + 60;
                    }
                }
            }
        }

        return bank;
    }

    private static bool IsClauseAllowedForCharacter(IReadOnlyList<SsaOp> ops, string charId, SsaExtensionRegistry registry)
    {
        foreach (var op in ops)
        {
            switch (op)
            {
                case InstantiateTokenOp tk when registry.Tokens.TryGetValue(tk.TokenId, out var td)
                    && !SsaExtensionRegistry.IsAllowedForCharacter(td.AllowedCharacters, charId):
                    return false;
                case ModifyPowerOp mp when registry.Powers.TryGetValue(mp.PowerId, out var pd)
                    && !SsaExtensionRegistry.IsAllowedForCharacter(pd.AllowedCharacters, charId):
                    return false;
                case GainResourceOp gr when registry.Resources.TryGetValue(gr.ResourceId, out var rd)
                    && !SsaExtensionRegistry.IsAllowedForCharacter(rd.AllowedCharacters, charId):
                    return false;
                case SpendResourceOp sr when registry.Resources.TryGetValue(sr.ResourceId, out var rd)
                    && !SsaExtensionRegistry.IsAllowedForCharacter(rd.AllowedCharacters, charId):
                    return false;
                case ChannelOrbOp or EvokeOrbOp or TriggerOrbPassiveOp when !string.Equals(charId, "defect", StringComparison.OrdinalIgnoreCase):
                    return false;
            }
            if (op.ChildRegions().Any(r => !IsClauseAllowedForCharacter(r.Region.Operations, charId, registry)))
                return false;
        }
        return true;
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
            var hasImmediateDmg = HasImmediateDamageOps(clauseOps, registry);
            var isPersistentPwr = clauseOps.Any(op => IsPersistentPowerOp(op, registry));
            var hasCombatEvent = clauseOps.Any(o => o is OnEventOp { Lifetime: EventLifetime.Combat } ev && !SsaEventTriggerComposer.TryMatchNextNTurnsGuard(ev, ev.Body, out _, out _));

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
                hasImmediateDmg, isPersistentPwr, hasCombatEvent,
                sourceType, tags.Provides, tags.Requires));
        }

        return result;
    }

    private static bool HasImmediateDamageOps(IReadOnlyList<SsaOp> ops, SsaExtensionRegistry registry) =>
        ops.Any(op => op is DealDamageOp
            || (op is CustomOp cu && registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var ch) && ch.ProducesImmediateDamage)
            || (op is IfOp ifOp && (HasImmediateDamageOps(ifOp.Then.Operations, registry) || (ifOp.Else is not null && HasImmediateDamageOps(ifOp.Else.Operations, registry))))
            || (op is RepeatOp rep && HasImmediateDamageOps(rep.Body.Operations, registry))
            || (op is ForEachOp fe && HasImmediateDamageOps(fe.Body.Operations, registry))
            || (op is CallSnippetOp cs && cs.ChildRegions().Any(r => HasImmediateDamageOps(r.Region.Operations, registry))));

    private static bool IsPersistentPowerOp(SsaOp op, SsaExtensionRegistry registry) => op switch
    {
        ModifyPowerOp mp => mp.Target is TargetExpr.PlayerSelf
            && registry.Powers.TryGetValue(mp.PowerId, out var pd)
            && !pd.DiminishingDuration
            && VanillaExtensionDefinitions.IsOngoingPowerBuff(pd),
        GainResourceOp gr => gr.ResourceId is "orb_slot" or "arrow_slot",
        ApplyRuleOp ar => ar.RuleId != "keep_block_next_turn",
        OnEventOp ev => ev.Lifetime == EventLifetime.Combat,
        ModifyCardCostRuleOp mr => mr.Lifetime == EventLifetime.Combat,
        DamageMultiplierRuleOp dr => dr.Lifetime == EventLifetime.Combat,
        TurnCardMultiplierOp tr => tr.Lifetime == EventLifetime.Combat,
        _ => false
    };

    private static bool CreatesSelfTriggerLoop(string eventId, IReadOnlyList<SsaOp> ops)
    {
        foreach (var op in ops)
        {
            var loop = eventId switch
            {
                "block_gained" or "on_block_gained" => op is GainBlockOp,
                "card_drawn" or "card_drawn_during_turn" or "ethereal_drawn" or "status_drawn_first" or "on_card_drawn" => op is DrawCardsOp or DrawUntilOp,
                "card_exhausted" or "on_card_exhausted" => op is ExhaustCardsOp,
                "card_discarded" or "on_card_discarded" => op is DiscardCardsOp,
                "attack_damages_enemy" or "attack_unblocked_damage" or "damage_dealt" or "on_damage_dealt" or "on_attack_damage_dealt" => op is DealDamageOp or CustomOp { Opcode: "vanilla_dmg_op" },
                "orb_channeled" or "on_orb_channeled" => op is ChannelOrbOp,
                "orb_evoked" or "lightning_evoked" or "on_orb_evoked" => op is EvokeOrbOp or ChannelOrbOp,
                "debuff_applied" or "doom_applied" or "power_applied" or "on_power_applied" => op is ModifyPowerOp,
                "star_gained" => op is GainResourceOp { ResourceId: "star" },
                "star_spent" => op is SpendResourceOp { ResourceId: "star" } or TrySpendResourceOp { ResourceId: "star" },
                "energy_spent" => op is SpendResourceOp { ResourceId: "energy" } or TrySpendResourceOp { ResourceId: "energy" },
                "status_generated" => op is InstantiateTokenOp,
                "melody_gained" or "all_melodies_collected" => op is CustomOp or GainResourceOp,
                "draw_pile_shuffled" => op is DrawCardsOp or DrawUntilOp or MoveCardsOp,
                "card_played" or "attack_played" or "skill_played" or "power_played" or "soul_played" or "ethereal_played" or "on_card_played" or "on_attack_played" or "on_skill_played" or "on_power_played" => op is AutoPlayOp or ReplayCardOp,
                _ => false
            };
            if (loop) return true;
            if (op.ChildRegions().Any(r => CreatesSelfTriggerLoop(eventId, r.Region.Operations)))
                return true;
        }
        return false;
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

    private static IEnumerable<IntExpr> CollectDirectIntExprs(SsaOp op) => op switch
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
        ChannelOrbOp c => [c.Count],
        EvokeOrbOp e => [e.Times],
        TriggerOrbPassiveOp t => [t.Times],
        ReplayCardOp r => [r.ExtraTimes],
        ApplyRuleOp a => a.Amount is null ? Array.Empty<IntExpr>() : [a.Amount],
        ConditionalCostModOp c => [c.Amount],
        ModifyCardCostRuleOp m => [m.NewCost],
        DamageMultiplierRuleOp d => [d.PercentDelta],
        TurnActionLimitOp t => [t.MaxRemaining],
        TurnCardMultiplierOp t => [t.PercentDelta, t.MaxCardsPerTurn],
        WriteStateOp w => [w.Value],
        RepeatOp r => [r.Times],
        CustomOp c => c.IntArgs.Values,
        _ => Array.Empty<IntExpr>()
    };

    private static IEnumerable<string> CollectVarRefs(SsaOp op)
    {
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
            RatioScaleOp r => [r.Input.Name],
            SelectFromBagOp s => [s.SourceBag.Name],
            CheckCardOp c => [c.Card.Name],
            CountBagOp c => [c.Bag.Name],
            CloneCardOp c => [c.SourceCardOrBag.Name],
            DealDamageOp d => FromTgt(d.Target),
            GainBlockOp g => FromTgt(g.Target),
            DiscardCardsOp d => [d.Cards.Name],
            ExhaustCardsOp e => [e.Cards.Name],
            MoveCardsOp m => [m.Cards.Name],
            UpgradeCardsOp u => [u.Cards.Name],
            TransformCardsOp t => t.TargetCardOrBag is null ? [t.Cards.Name] : [t.Cards.Name, t.TargetCardOrBag.Name],
            ModifyCardOp m => [m.CardOrBag.Name],
            ModifyPowerOp m => FromTgt(m.Target),
            AutoPlayOp a => new[] { a.CardOrBag.Name }.Concat(FromTgt(a.Target)),
            ReplayCardOp r => [r.CardOrBag.Name],
            ConditionalCostModOp c => [c.Condition.Name],
            YieldOp y => [y.Value.Name],
            IfOp i => [i.Condition.Name],
            ForEachOp f => [f.Items.Name],
            CustomOp c => c.ValueArgs.Values.Select(v => v.Name)
                .Concat(c.TargetArgs?.Values.SelectMany(FromTgt) ?? Array.Empty<string>()),
            _ => Array.Empty<string>()
        };

        var list = direct.Concat(CollectDirectIntExprs(op).OfType<IntExpr.Var>().Select(v => v.Value.Name)).ToList();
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

    private static bool UsesXParam(SsaOp op, string resId) =>
        CollectDirectIntExprs(op).Any(e => e is IntExpr.XParam xp && xp.ResourceId == resId)
        || op.ChildRegions().Any(c => c.Region.Operations.Any(o => UsesXParam(o, resId)));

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
        PoolCoherenceState? coherence = null,
        SsaExtensionRegistry? registry = null,
        bool allowCurseDownside = false,
        SsaFrequencyTracker? tracker = null)
    {
        // 1. Power cross-breeding: wrap any compatible non-target corpus payoff clause inside any corpus Combat Event container
        if (requestedType == CardType.Power && !hasEnergyX && !hasStarX
            && EventContainers.Count > 0 && rng.NextDouble() < Math.Clamp(0.35 * temperature, 0.14, 0.68))
        {
            var container = EventContainers[rng.Next(EventContainers.Count)];
            var payoffPool = BodyClauses
                .Where(c => !c.UsesSelectedTarget && !c.UsesSelfCard && !c.UsesEnergyX && !c.UsesStarX
                    && !c.HasCombatEvent
                    && !c.Ops.Any(o => o is OnEventOp)
                    && !CreatesSelfTriggerLoop(container.EventId, c.Ops)
                    && c.Ops.Count <= 3)
                .ToList();
            if (payoffPool.Count > 0)
            {
                var payoff = PickClauseWeighted(payoffPool, prevKey: null, requestedType, rng, temperature, coherence, tracker, registry);
                var renamedPayoff = AlphaRename(payoff.Ops, fresh);
                OnEventOp evOp;
                if (container.EventId == "energy_spent" && registry is not null && registry.Events.TryGetValue("energy_spent", out var esDesc))
                {
                    evOp = SsaEventTriggerComposer.BuildGuardedEventOp(esDesc, container.Lifetime, renamedPayoff, fresh, cadence: EventCadenceKind.EveryNAmount, cadenceCount: rng.Next(3, 6));
                }
                else if (temperature >= 1.0 && container.EventId == "card_played" && registry is not null && registry.Events.TryGetValue("card_played", out var cpDesc) && rng.NextDouble() < 0.65)
                {
                    var predId = rng.Next(3) switch { 0 => "attack", 1 => "skill", _ => "power" };
                    evOp = SsaEventTriggerComposer.BuildGuardedEventOp(cpDesc, container.Lifetime, renamedPayoff, fresh, cardPredicateId: predId);
                }
                else if (temperature >= 1.0 && registry is not null && registry.Events.TryGetValue(container.EventId, out var evDesc)
                    && container.PayloadParams.Count == 0 && rng.NextDouble() < 0.50)
                {
                    var cadence = rng.Next(2) == 0 ? EventCadenceKind.EveryNTimes : EventCadenceKind.FirstNTimesPerTurn;
                    var count = cadence == EventCadenceKind.EveryNTimes ? rng.Next(2, 4) : rng.Next(1, 3);
                    evOp = SsaEventTriggerComposer.BuildGuardedEventOp(evDesc, container.Lifetime, renamedPayoff, fresh, cadence: cadence, cadenceCount: count);
                }
                else
                {
                    evOp = new OnEventOp(container.EventId, container.Lifetime,
                        new SsaRegion(container.PayloadParams, renamedPayoff),
                        Algebra: container.Algebra,
                        StateSlots: container.StateSlots,
                        RequiredSelfZone: container.RequiredSelfZone);
                }
                var pwrOps = new List<SsaOp> { evOp };
                if ((rarity >= CardRarity.Rare || (temperature >= 1.2 && rarity >= CardRarity.Uncommon)) && EventContainers.Count > 1 && rng.NextDouble() < 0.55)
                {
                    var c2 = EventContainers[rng.Next(EventContainers.Count)];
                    if (c2.EventId != container.EventId)
                    {
                        var p2Pool = payoffPool.Where(p => !CreatesSelfTriggerLoop(c2.EventId, p.Ops)).ToList();
                        if (p2Pool.Count > 0)
                        {
                            var p2 = PickClauseWeighted(p2Pool, prevKey: null, requestedType, rng, temperature, coherence, tracker, registry);
                            pwrOps.Add(new OnEventOp(c2.EventId, c2.Lifetime,
                                new SsaRegion(c2.PayloadParams, AlphaRename(p2.Ops, fresh)),
                                Algebra: c2.Algebra,
                                StateSlots: c2.StateSlots,
                                RequiredSelfZone: c2.RequiredSelfZone));
                        }
                    }
                }
                return new SynthesisBlueprint(pwrOps, [], CuratedId: $"corpus:event:{container.EventId}");
            }
        }

        // 2. Select primary clause pool strictly aligned to CardType & X-cost
        List<ExtractedSsaClause> candidates = requestedType switch
        {
            CardType.Attack => BodyClauses
                .Where(c => c.UsesEnergyX == hasEnergyX && c.UsesStarX == hasStarX && c.HasImmediateDamage && !c.HasCombatEvent)
                .ToList(),
            CardType.Skill => BodyClauses
                .Where(c => c.UsesEnergyX == hasEnergyX && c.UsesStarX == hasStarX && !c.HasImmediateDamage && !c.HasCombatEvent)
                .ToList(),
            CardType.Power => BodyClauses
                .Where(c => c.UsesEnergyX == hasEnergyX && c.UsesStarX == hasStarX && !c.UsesSelectedTarget && c.IsPersistentPower)
                .ToList(),
            _ => BodyClauses.Where(c => c.UsesEnergyX == hasEnergyX && c.UsesStarX == hasStarX).ToList()
        };

        // If an X-cost card is requested but this character's corpus has no native X-cost clause of that CardType,
        // compose a corpus-driven RepeatOp(X, <corpus clause>) directly from the corpus!
        if (candidates.Count == 0 && (hasEnergyX || hasStarX))
        {
            var basePool = requestedType switch
            {
                CardType.Attack => BodyClauses.Where(c => !c.UsesEnergyX && !c.UsesStarX && c.HasImmediateDamage && !c.HasCombatEvent && c.Ops.Count <= 2).ToList(),
                CardType.Skill => BodyClauses.Where(c => !c.UsesEnergyX && !c.UsesStarX && !c.HasImmediateDamage && !c.HasCombatEvent && !c.UsesSelfCard && c.Ops.Count <= 2).ToList(),
                CardType.Power => BodyClauses.Where(c => !c.UsesEnergyX && !c.UsesStarX && !c.UsesSelectedTarget && c.IsPersistentPower && c.Ops.Count <= 2).ToList(),
                _ => []
            };
            if (basePool.Count == 0)
                basePool = BodyClauses.Where(c => !c.UsesEnergyX && !c.UsesStarX && (requestedType != CardType.Power || !c.UsesSelectedTarget)).ToList();
            if (basePool.Count == 0) return null;

            var xClause = PickClauseWeighted(basePool, prevKey: null, requestedType, rng, temperature, coherence, tracker, registry);
            var xVar = hasStarX ? SsaPrelude.StarXValue : SsaPrelude.EnergyXValue;
            var xExpr = new IntExpr.Var(xVar);
            var renamed = AlphaRename(xClause.Ops, fresh);
            for (var ri = 0; ri < renamed.Length; ri++)
            {
                if (renamed[ri] is DealDamageOp dd0 && dd0.Amount is IntExpr.Const { Value: > 10 } dc0)
                    renamed[ri] = dd0 with { Amount = dc0 with { Value = 8 } };
            }
            if (renamed.Length == 1 && renamed[0] is DealDamageOp dd && dd.Hits is IntExpr.Const { Value: 1 })
                return new SynthesisBlueprint([dd with { Hits = xExpr }], [], CuratedId: $"corpus:x:{xClause.SemanticKey}");
            return new SynthesisBlueprint([new RepeatOp(xExpr, SsaRegion.FromOps(renamed))], [], CuratedId: $"corpus:x:{xClause.SemanticKey}");
        }

        if (candidates.Count == 0) return null;

        // Clause 1: temperature-scaled frequency + coherence supply/demand boost
        var first = PickClauseWeighted(candidates, prevKey: null, requestedType, rng, temperature, coherence, tracker, registry);
        var ops = new List<SsaOp>(AlphaRename(first.Ops, fresh));
        var passives = new List<SsaOp>();

        // Clause 2 (and optional Clause 3 for Rare/high-cost): sampled via Clause Bigram^(1/T) + coherence
        var targetClauses = (hasEnergyX || hasStarX)
            ? (requestedType == CardType.Attack ? 1 : rng.Next(1, 3))
            : requestedType == CardType.Power
                ? (rarity >= CardRarity.Rare && rng.Next(3) == 0 ? 2 : 1)
                : (baseCost >= 2 || rarity >= CardRarity.Rare ? rng.Next(2, 4) : (rng.Next(3) == 0 ? 1 : 2));

        var prevKey = first.SemanticKey;
        var usedSigs = new HashSet<string>(StringComparer.Ordinal) { first.Signature };
        var secondaryPool = requestedType switch
        {
            CardType.Attack => BodyClauses
                .Where(c => !c.UsesEnergyX && !c.UsesStarX && !c.HasCombatEvent)
                .ToList(),
            CardType.Skill => BodyClauses
                .Where(c => !c.UsesEnergyX && !c.UsesStarX && !c.HasImmediateDamage && !c.HasCombatEvent)
                .ToList(),
            CardType.Power => BodyClauses
                .Where(c => !c.UsesEnergyX && !c.UsesStarX && !c.UsesSelectedTarget && c.IsPersistentPower)
                .ToList(),
            _ => BodyClauses.Where(c => !c.UsesEnergyX && !c.UsesStarX).ToList()
        };

        for (var step = 1; step < targetClauses && secondaryPool.Count > 0; step++)
        {
            var avail = secondaryPool.Where(c => !usedSigs.Contains(c.Signature)).ToList();
            if (avail.Count == 0) break;
            var next = PickClauseWeighted(avail, prevKey, requestedType, rng, temperature, coherence, tracker, registry);
            usedSigs.Add(next.Signature);
            ops.AddRange(AlphaRename(next.Ops, fresh));
            prevKey = next.SemanticKey;
        }

        // Optional corpus Passive clause (ConditionalCostModOp, Exhaust/Draw auto-play, In-hand cost-down, etc.)
        if (requestedType != CardType.Power && !hasEnergyX && !hasStarX
            && PassiveClauses.Count > 0 && rng.NextDouble() < Math.Clamp(0.10 * temperature, 0.06, 0.22))
        {
            var pClause = PassiveClauses[rng.Next(PassiveClauses.Count)];
            passives.AddRange(AlphaRename(pClause.Ops, fresh));
        }

        if (allowCurseDownside && registry is not null && requestedType != CardType.Power && !hasEnergyX && !hasStarX
            && rarity >= CardRarity.Uncommon && rng.NextDouble() < 0.035)
        {
            var curses = registry.Tokens.Values.Where(t => t.Category == DerivedCardCategory.Curse).ToArray();
            if (curses.Length > 0)
            {
                var curse = curses[rng.Next(curses.Length)];
                var cBag = new SsaValue(fresh("curse"), SsaType.CardBag);
                ops.Add(new InstantiateTokenOp(curse.Id, null, false, new IntExpr.Const(1, false), cBag));
                ops.Add(new MoveCardsOp(cBag, ZoneId.Discard));
            }
        }

        var forbidExhaust = ops.Any(o => o is MoveCardsOp { Cards.Name: "%self", Destination: ZoneId.Hand });
        var forceExhaust = !forbidExhaust && requestedType != CardType.Power && rarity >= CardRarity.Rare && ops.Count >= 4 && rng.Next(3) == 0;
        return new SynthesisBlueprint(ops, passives, ForceExhaust: forceExhaust, ForbidExhaust: forbidExhaust, CuratedId: $"corpus:{first.SemanticKey}");
    }

    /// <summary>
    /// Estimates empirical probability of attaching <paramref name="keyword"/> to a card of
    /// <paramref name="type"/> directly from corpus keyword co-occurrence, scaled by temperature.
    /// Returns 0 when the corpus never uses this keyword for this card type.
    /// </summary>
    public double EstimateKeywordProbability(CardType type, CardKeyword keyword, string? primarySemanticKey, double temperature)
    {
        var typeCount = KeywordCountsByType.GetValueOrDefault((type, keyword));
        var clauseCount = primarySemanticKey is not null
            ? KeywordCountsByClause.GetValueOrDefault((primarySemanticKey, keyword))
            : 0;
        if (typeCount == 0 && clauseCount == 0) return 0.0;
        var total = Math.Max(1, CardCountsByType.GetValueOrDefault(type, 1));
        var emp = (typeCount + 0.35 * clauseCount) / (total + 1.0);
        return Math.Clamp(emp * Math.Pow(Math.Clamp(temperature, 0.25, 3.0), 0.35), 0.0, 0.32);
    }

    public double EstimateCustomKeywordProbability(CardType type, string customKeywordId, double temperature)
    {
        var count = CustomKeywordCountsByType.GetValueOrDefault((type, customKeywordId));
        if (count == 0) return 0.0;
        var total = Math.Max(1, CardCountsByType.GetValueOrDefault(type, 1));
        var emp = (double)count / total;
        return Math.Clamp(emp * Math.Pow(Math.Clamp(temperature, 0.25, 3.0), 0.35), 0.02, 0.45);
    }

    public static SsaPatternKind InferPatternFromOps(IReadOnlyList<SsaOp> ops)
    {
        if (ops.Any(o => o is OnEventOp)) return SsaPatternKind.EventTrigger;
        if (ops.Any(o => o is IfOp)) return SsaPatternKind.ResourceIfElse;
        if (ops.Any(o => o is ForEachOp)) return SsaPatternKind.ExhaustForEach;
        if (ops.Any(o => o is RepeatOp or RatioScaleOp)) return SsaPatternKind.RepeatOrRatio;
        return SsaPatternKind.Direct;
    }

    private ExtractedSsaClause PickClauseWeighted(
        IReadOnlyList<ExtractedSsaClause> pool,
        string? prevKey,
        CardType cardType,
        Random rng,
        double temperature,
        PoolCoherenceState? coherence,
        SsaFrequencyTracker? tracker = null, SsaExtensionRegistry? registry = null)
    {
        var invT = 1.0 / Math.Clamp(temperature, 0.25, 3.0);
        var weights = new double[pool.Count];
        var total = 0.0;
        for (var i = 0; i < pool.Count; i++)
        {
            var c = pool[i];
            var freq = Math.Max(1, CorpusModel.ClauseFrequencies.GetValueOrDefault(c.SemanticKey, 1));
            var w = Math.Pow(1.0 + Math.Log2(freq), invT);
            if (c.Ops.OfType<InstantiateTokenOp>().Any(t => t.Result.Name == "%mod_tok"))
                w *= 12.0;
            if (prevKey is not null)
            {
                var pTrans = CorpusModel.TransitionProbability(CorpusModel.ClauseBigrams, $"{cardType}:{prevKey}", c.SemanticKey, temperature);
                if (pTrans > 0.0)
                    w *= 1.0 + pTrans * 4.0;
            }
            if (coherence is not null)
            {
                foreach (var pTag in c.Provides)
                {
                    w *= coherence.SupplyBoostForTag(pTag);
                    if (cardType != CardType.Power && pTag.StartsWith("orb:", StringComparison.Ordinal) && coherence.Supply.GetValueOrDefault("orb:any") < 4)
                        w *= 2.2;
                }
                foreach (var rTag in c.Requires)
                    w *= coherence.PayoffSynergyBoostForTag(rTag);
            }
            if (tracker is not null && c.Ops.OfType<InstantiateTokenOp>().Any(tk => tracker.TokenSlotWeight(tk.TokenId) <= 0.0))
                w = 0.0;
            weights[i] = w > 0.0 ? Math.Max(0.01, w) : 0.0;
            total += weights[i];
        }

        if (total <= 0.0) return pool[rng.Next(pool.Count)];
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
