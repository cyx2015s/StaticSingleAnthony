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

public sealed record ExtractedCustomRegionContainer(
    string Signature,
    CustomOp TemplateOp,
    string RegionKey,
    CardType SourceCardType,
    SsaValue? IntParam = null);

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
    public List<ExtractedCustomRegionContainer> CustomRegionContainers { get; } = [];
    public SsaCorpusModel CorpusModel { get; } = new();
    private readonly Dictionary<(string PowerId, Type Target, int Sign), List<int>> _powerAmountSamples = new();
    public Dictionary<string, List<int>> CustomIntArgSamples { get; } = new(StringComparer.Ordinal);
    public Dictionary<CardType, int> CardCountsByType { get; } = new();
    public Dictionary<(CardType Type, CardKeyword Keyword), int> KeywordCountsByType { get; } = new();
    public Dictionary<(string SemanticKey, CardKeyword Keyword), int> KeywordCountsByClause { get; } = new();
    public Dictionary<(CardType Type, string CustomKeyword), int> CustomKeywordCountsByType { get; } = new();

    internal string? PreferredCharacterId { get; set; }
    private readonly Dictionary<string, double> _clauseAffinity = new(StringComparer.Ordinal);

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
        var seenCustomContainers = new HashSet<string>(StringComparer.Ordinal);

        foreach (var card in cards)
        {
            bank.CorpusModel.Ingest(card);
            bank.CollectNumericSamples(card.Body);
            bank.CollectNumericSamples(card.Passives);
            bank.CardCountsByType[card.Shell.Type] = bank.CardCountsByType.GetValueOrDefault(card.Shell.Type) + 1;
            foreach (var kw in card.Shell.Keywords)
                bank.KeywordCountsByType[(card.Shell.Type, kw)] = bank.KeywordCountsByType.GetValueOrDefault((card.Shell.Type, kw)) + 1;
            foreach (var ckw in card.Shell.CustomKeywords)
                bank.CustomKeywordCountsByType[(card.Shell.Type, ckw)] = bank.CustomKeywordCountsByType.GetValueOrDefault((card.Shell.Type, ckw)) + 1;

            // Extract parameterless CustomOp region containers (e.g. 3rd-party Ninjutsu N/X riders) even if a source card's payoff was empty
            foreach (var cu in card.Body.Operations.OfType<CustomOp>())
            {
                if (cu.Regions is not { Count: > 0 }) continue;
                foreach (var (rKey, reg) in cu.Regions)
                {
                    SsaValue? intParam = null;
                    if (reg.Parameters.Count == 1 && reg.Parameters[0].Type == SsaType.Int)
                        intParam = reg.Parameters[0];
                    else if (reg.Parameters.Count != 0)
                        continue;

                    var stripped = cu with
                    {
                        Regions = cu.Regions.ToDictionary(kv => kv.Key, kv => kv.Key == rKey ? new SsaRegion(reg.Parameters, []) : kv.Value, StringComparer.Ordinal)
                    };
                    var cSig = $"{cu.Namespace}:{cu.Opcode}|{rKey}|{(intParam is null ? "0" : "int")}|{string.Join(',', cu.IntArgs.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"))}|{string.Join(',', cu.SymbolArgs.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"))}";
                    if (seenCustomContainers.Add(cSig))
                    {
                        bank.CustomRegionContainers.Add(new ExtractedCustomRegionContainer(cSig, stripped, rKey, card.Shell.Type, intParam));
                    }
                }
            }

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
                case ChannelOrbOp or EvokeOrbOp or TriggerOrbPassiveOp when !registry.GetAllowedOrbs(charId).Any():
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
            if (!validClosed || HasEmptyRequiredChildRegion(clauseOps)) continue;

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
        ops.Any(op => (op is DealDamageOp d && !d.TargetsOwner())
            || (op is CustomOp cu && registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var ch) && ch.ProducesImmediateDamageFor(cu))
            || (op is CustomOp cu2 && cu2.Regions is { Count: > 0 } && cu2.Regions.Values.Any(r => HasImmediateDamageOps(r.Operations, registry)))
            || (op is IfOp ifOp && (HasImmediateDamageOps(ifOp.Then.Operations, registry) || (ifOp.Else is not null && HasImmediateDamageOps(ifOp.Else.Operations, registry))))
            || (op is RepeatOp rep && HasImmediateDamageOps(rep.Body.Operations, registry))
            || (op is ForEachOp fe && HasImmediateDamageOps(fe.Body.Operations, registry))
            || (op is CallSnippetOp cs && cs.ChildRegions().Any(r => HasImmediateDamageOps(r.Region.Operations, registry))));

    /// <summary>
    /// Returns true if any control-flow or custom region container has an empty required body
    /// (empty IfOp.Then, empty RepeatOp.Body, empty ForEachOp.Body, or empty CustomOp.Regions[k]).
    /// </summary>
    public static bool HasEmptyRequiredChildRegion(IReadOnlyList<SsaOp> ops)
    {
        foreach (var op in ops)
        {
            switch (op)
            {
                case IfOp ifOp:
                    if (ifOp.Then.Operations.Count == 0) return true;
                    if (HasEmptyRequiredChildRegion(ifOp.Then.Operations)) return true;
                    if (ifOp.Else is not null && HasEmptyRequiredChildRegion(ifOp.Else.Operations)) return true;
                    break;
                case RepeatOp rep:
                    if (rep.Body.Operations.Count == 0 || HasEmptyRequiredChildRegion(rep.Body.Operations)) return true;
                    break;
                case ForEachOp fe:
                    if (fe.Body.Operations.Count == 0 || HasEmptyRequiredChildRegion(fe.Body.Operations)) return true;
                    break;
                case CustomOp cu when cu.Regions is { Count: > 0 }:
                    foreach (var reg in cu.Regions.Values)
                        if (reg.Operations.Count == 0 || HasEmptyRequiredChildRegion(reg.Operations)) return true;
                    break;
                case OnEventOp ev:
                    if (ev.Body.Operations.Count == 0 || HasEmptyRequiredChildRegion(ev.Body.Operations)) return true;
                    break;
            }
        }
        return false;
    }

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
        SsaFrequencyTracker? tracker = null,
        string? scopeCharacterId = null)
    {
        // 1. Power cross-breeding: wrap any compatible non-target corpus payoff clause inside any corpus Combat Event container
        if (requestedType == CardType.Power && !hasEnergyX && !hasStarX
            && EventContainers.Count > 0 && rng.NextDouble() < Math.Clamp(0.35 * temperature, 0.14, 0.68))
        {
            var container = (temperature >= 1.0 && rng.Next(12) == 0 ? EventContainers.FirstOrDefault(ec => ec.EventId == "energy_spent") : null) ?? EventContainers[rng.Next(EventContainers.Count)];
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
                var renamedPayoff = MutateClauseSlots(AlphaRename(payoff.Ops, fresh), requestedType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: this);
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
                    && container.PayloadParams.Count == 0 && rng.NextDouble() < 0.65)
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
                if ((rarity >= CardRarity.Rare || (temperature >= 1.2 && rarity >= CardRarity.Uncommon)) && EventContainers.Count > 1 && rng.NextDouble() < 0.70)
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

        // 1b. Generic CustomOp region-customContainer cross-breeding (e.g. 3rd-party Ninjutsu N/X riders x ANY corpus clause!)
        if (requestedType is CardType.Attack or CardType.Skill && !hasEnergyX && !hasStarX
            && CustomRegionContainers.Count > 0
            && SampleCustomContainer(rng, registry, temperature) is { } customContainer)
        {
            var payoffPool = BodyClauses
                .Where(c => !c.UsesSelfCard && !c.UsesEnergyX && !c.UsesStarX
                    && !c.HasCombatEvent
                    && !c.Ops.Any(o => o is OnEventOp || (o is CustomOp cu && cu.Regions is { Count: > 0 }))
                    && (requestedType == CardType.Attack ? c.HasImmediateDamage : !c.HasImmediateDamage)
                    && !ContainsLifeLoss(c.Ops)
                    && c.Ops.Count <= 3)
                .ToList();
            if (payoffPool.Count > 0)
            {
                var payoff = PickClauseWeighted(payoffPool, prevKey: null, requestedType, rng, temperature, coherence, tracker, registry);
                var mutatedPayoff = MutateClauseSlots(AlphaRename(payoff.Ops, fresh), requestedType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: this);
                if (mutatedPayoff.Length > 0 && !HasEmptyRequiredChildRegion(mutatedPayoff))
                {
                    var finalPayoff = customContainer.IntParam is not null
                        ? InjectIntParam(mutatedPayoff, customContainer.IntParam, rng)
                        : mutatedPayoff;
                    var finalRegion = customContainer.IntParam is not null
                        ? new SsaRegion([customContainer.IntParam], finalPayoff)
                        : SsaRegion.FromOps(finalPayoff);
                    var newRegions = new Dictionary<string, SsaRegion>(customContainer.TemplateOp.Regions!, StringComparer.Ordinal)
                    {
                        [customContainer.RegionKey] = finalRegion
                    };
                    var wrappedOp = MutateCustomOpIntArgs(customContainer.TemplateOp with { Regions = newRegions }, temperature, Math.Clamp(0.45 * temperature, 0.25, 0.78), rng, registry, this);
                    var wrappedOps = new List<SsaOp> { wrappedOp };
                    // Optional companion clause on 2+ cost or Rare cards
                    if ((baseCost >= 1 || rarity >= CardRarity.Uncommon) && rng.Next(3) != 0)
                    {
                        var compPool = BodyClauses
                            .Where(c => !c.UsesEnergyX && !c.UsesStarX && !c.HasCombatEvent
                                && (requestedType != CardType.Skill || !c.HasImmediateDamage))
                            .ToList();
                        if (compPool.Count > 0)
                        {
                            var comp = PickClauseWeighted(compPool, prevKey: null, requestedType, rng, temperature, coherence, tracker, registry);
                            wrappedOps.AddRange(MutateClauseSlots(AlphaRename(comp.Ops, fresh), requestedType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: this));
                        }
                    }
                    return new SynthesisBlueprint(wrappedOps, [], CuratedId: $"corpus:region:{customContainer.TemplateOp.Namespace}:{customContainer.TemplateOp.Opcode}");
                }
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
            basePool.RemoveAll(c => ContainsLifeLoss(c.Ops));
            if (basePool.Count == 0)
                basePool = BodyClauses.Where(c => !c.UsesEnergyX && !c.UsesStarX && !ContainsLifeLoss(c.Ops)
                    && (requestedType != CardType.Power || !c.UsesSelectedTarget)).ToList();
            if (basePool.Count == 0) return null;

            var xClause = PickClauseWeighted(basePool, prevKey: null, requestedType, rng, temperature, coherence, tracker, registry);
            var xVar = hasStarX ? SsaPrelude.StarXValue : SsaPrelude.EnergyXValue;
            var xExpr = new IntExpr.Var(xVar);
            var renamed = MutateClauseSlots(AlphaRename(xClause.Ops, fresh), requestedType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: this);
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
        var ops = new List<SsaOp>(MutateClauseSlots(AlphaRename(first.Ops, fresh), requestedType, temperature, rng, registry, coherence, tracker, scopeCharacterId, this, fresh));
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
            ops.AddRange(MutateClauseSlots(AlphaRename(next.Ops, fresh), requestedType, temperature, rng, registry, coherence, tracker, scopeCharacterId, this, fresh));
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

    /// <summary>
    /// Temperature-driven sub-clause slot mutation: drills down inside closed Def-Use clauses to
    /// resample equivalent symbolic slots (TokenId, OrbId + orb combat counters, PowerId, MoveCardsOp destination)
    /// while strictly respecting character allowlists, M1 PoolCoherenceState synergy, and STS2 semantic invariants.
    /// At low temperature (T <= 0.55) mutation rate is 0; at FreeChaos (T = 1.45) mutation rate is ~38%.
    /// </summary>
    public static SsaOp[] MutateClauseSlots(
        SsaOp[] ops,
        CardType cardType,
        double temperature,
        Random rng,
        SsaExtensionRegistry? registry,
        PoolCoherenceState? coherence = null,
        SsaFrequencyTracker? tracker = null,
        string? scopeCharacterId = null,
        SsaCorpusClauseBank? crossBreedBank = null,
        Func<string, string>? fresh = null,
        SsaCorpusClauseBank? sampleBank = null)
    {
        if (registry is null || ops.Length == 0) return ops;
        var mutRate = Math.Clamp(0.42 * (temperature - 0.55), 0.0, 0.72);
        if (mutRate <= 0.0) return ops;

        // Detect coordinated (orb_channeled_combat counter -> ChannelOrbOp) pairs inside the clause
        string? pairedOrbReplacement = null;
        var hasOrbCounter = ops.Any(o => o is QueryCounterOp qc && qc.CounterId.EndsWith("_channeled_combat", StringComparison.Ordinal));
        var hasChannelOrb = ops.Any(o => o is ChannelOrbOp);
        if (hasOrbCounter && hasChannelOrb && rng.NextDouble() < mutRate)
        {
            var counterOrbs = registry.GetAllowedOrbs(scopeCharacterId)
                .Where(o => (tracker is null || tracker.OrbSlotWeight(o) > 0.0)
                    && registry.Counters.ContainsKey($"{o.Id}_channeled_combat"))
                .ToArray();
            if (counterOrbs.Length > 1 && (temperature < 1.0 || rng.NextDouble() < 0.30))
            {
                pairedOrbReplacement = PickCoherenceWeighted(counterOrbs, o => $"orb:{o.Id}", rng, coherence).Id;
            }
        }

        var effSampleBank = sampleBank ?? crossBreedBank;
        var result = new SsaOp[ops.Length];
        for (var i = 0; i < ops.Length; i++)
        {
            result[i] = MutateOpSlot(ops[i], cardType, temperature, mutRate, pairedOrbReplacement, rng, registry, coherence, tracker, scopeCharacterId, crossBreedBank, fresh, effSampleBank);
        }
        return result;
    }

    private static SsaOp MutateOpSlot(
        SsaOp op,
        CardType cardType,
        double temperature,
        double mutRate,
        string? pairedOrbReplacement,
        Random rng,
        SsaExtensionRegistry registry,
        PoolCoherenceState? coherence,
        SsaFrequencyTracker? tracker,
        string? scopeCharacterId,
        SsaCorpusClauseBank? crossBreedBank,
        Func<string, string>? fresh,
        SsaCorpusClauseBank? sampleBank = null)
    {
        switch (op)
        {
            case QueryCounterOp qc:
            {
                if (pairedOrbReplacement is not null && qc.CounterId.EndsWith("_channeled_combat", StringComparison.Ordinal))
                    return qc with { CounterId = $"{pairedOrbReplacement}_channeled_combat" };
                if (rng.NextDouble() < mutRate)
                {
                    var origExp = registry.Counters.TryGetValue(qc.CounterId, out var origDesc)
                        ? Math.Max(0.5, origDesc.ExpectedValue)
                        : 3.0;
                    var ratioBand = Math.Clamp(1.6 + 0.9 * temperature, 1.8, 3.5);

                    // At high temperature, also allow cross-mutating a Counter into an approximately value-equivalent PlayerSelf Stat (both yield SsaType.Int!)
                    if (temperature >= 1.0 && rng.NextDouble() < 0.22)
                    {
                        var stats = registry.Stats.Values
                            .Where(st => st.AllowInSynthesis
                                && !st.Id.StartsWith("target_", StringComparison.Ordinal)
                                && st.Id is not ("osty_alive" or "hand_space" or "hp" or "max_hp" or "missing_hp" or "base_damage")
                                && SsaExtensionRegistry.IsAllowedForCharacter(st.AllowedCharacters, scopeCharacterId)
                                && IsWithinExpectedValueBand(st.ExpectedValue, origExp, ratioBand))
                            .ToArray();
                        if (stats.Length > 0)
                        {
                            var pickedStat = PickExpectedValueWeighted(stats, st => st.ExpectedValue, origExp, temperature, st => StatCoherenceTag(st.Id), rng, coherence);
                            return new QueryStatOp(new TargetExpr.PlayerSelf(), pickedStat.Id, qc.Result);
                        }
                    }

                    var counters = registry.GetAllowedCounters(scopeCharacterId)
                        .Where(c => c.AllowInSynthesis
                            && (tracker is null || tracker.CounterSlotWeight(c) > 0.0)
                            && IsWithinExpectedValueBand(c.ExpectedValue, origExp, ratioBand))
                        .ToArray();
                    if (counters.Length > 1)
                    {
                        var picked = PickExpectedValueWeighted(counters, c => c.ExpectedValue, origExp, temperature, c => CounterCoherenceTag(c.Id), rng, coherence);
                        return qc with { CounterId = picked.Id };
                    }
                }
                return qc;
            }

            case QueryStatOp qs when qs.Target is TargetExpr.PlayerSelf
                && qs.StatId is not ("osty_alive" or "hand_space" or "hp" or "max_hp" or "missing_hp" or "base_damage")
                && registry.Stats.TryGetValue(qs.StatId, out var origStat)
                && origStat.AllowInSynthesis:
            {
                if (rng.NextDouble() < mutRate)
                {
                    var origExp = Math.Max(0.5, origStat.ExpectedValue);
                    var ratioBand = Math.Clamp(1.6 + 0.9 * temperature, 1.8, 3.5);

                    // At high temperature, allow cross-mutating PlayerSelf Stat <-> approximately value-equivalent Counter
                    if (temperature >= 1.0 && rng.NextDouble() < 0.45)
                    {
                        var counters = registry.GetAllowedCounters(scopeCharacterId)
                            .Where(c => c.AllowInSynthesis
                                && (tracker is null || tracker.CounterSlotWeight(c) > 0.0)
                                && IsWithinExpectedValueBand(c.ExpectedValue, origExp, ratioBand))
                            .ToArray();
                        if (counters.Length > 0)
                        {
                            var pickedCnt = PickExpectedValueWeighted(counters, c => c.ExpectedValue, origExp, temperature, c => CounterCoherenceTag(c.Id), rng, coherence);
                            return new QueryCounterOp(pickedCnt.Id, qs.Result);
                        }
                    }

                    var stats = registry.Stats.Values
                        .Where(st => st.AllowInSynthesis
                            && !st.Id.StartsWith("target_", StringComparison.Ordinal)
                            && st.Id is not ("osty_alive" or "hand_space" or "hp" or "max_hp" or "missing_hp" or "base_damage")
                            && SsaExtensionRegistry.IsAllowedForCharacter(st.AllowedCharacters, scopeCharacterId)
                            && IsWithinExpectedValueBand(st.ExpectedValue, origExp, ratioBand))
                        .ToArray();
                    if (stats.Length > 1)
                    {
                        var pickedStat = PickExpectedValueWeighted(stats, st => st.ExpectedValue, origExp, temperature, st => StatCoherenceTag(st.Id), rng, coherence);
                        return qs with { StatId = pickedStat.Id };
                    }
                }
                return qs;
            }

            case ChannelOrbOp ch:
            {
                if (pairedOrbReplacement is not null)
                    return ch with { OrbId = pairedOrbReplacement };
                if (rng.NextDouble() < mutRate)
                {
                    var orbs = registry.GetAllowedOrbs(scopeCharacterId)
                        .Where(o => tracker is null || tracker.OrbSlotWeight(o) > 0.0)
                        .ToArray();
                    if (orbs.Length > 1)
                    {
                        var picked = PickCoherenceWeighted(orbs, o => $"orb:{o.Id}", rng, coherence);
                        return ch with { OrbId = picked.Id };
                    }
                }
                return ch;
            }

            case HasOrbOp ho when !string.Equals(ho.OrbId, "any", StringComparison.OrdinalIgnoreCase):
            {
                if (pairedOrbReplacement is not null)
                    return ho with { OrbId = pairedOrbReplacement };
                if (rng.NextDouble() < mutRate)
                {
                    var orbs = registry.GetAllowedOrbs(scopeCharacterId)
                        .Where(o => tracker is null || tracker.OrbSlotWeight(o) > 0.0)
                        .ToArray();
                    if (orbs.Length > 1)
                    {
                        var picked = PickCoherenceWeighted(orbs, o => $"orb:{o.Id}", rng, coherence);
                        return ho with { OrbId = picked.Id };
                    }
                }
                return ho;
            }

            case InstantiateTokenOp tk when registry.Tokens.TryGetValue(tk.TokenId, out var origTok)
                && origTok.Category != DerivedCardCategory.Curse:
            {
                if (rng.NextDouble() < mutRate)
                {
                    var allowCrossPolarity = temperature >= 1.0 && scopeCharacterId is null && (origTok.Category != DerivedCardCategory.Status || rng.NextDouble() < 0.45);
                    var origPositive = origTok.BaseValue > 0;
                    var tokens = registry.GetAllowedTokens(scopeCharacterId)
                        .Where(t => t.Category != DerivedCardCategory.Curse
                            && (tracker is null || tracker.TokenSlotWeight(t.Id) > 0.0)
                            && (allowCrossPolarity || (t.BaseValue > 0) == origPositive))
                        .ToArray();
                    if (tokens.Length > 1)
                    {
                        var picked = PickCoherenceWeighted(tokens, t => $"token:{t.Id}", rng, coherence);
                        return tk with { TokenId = picked.Id };
                    }
                }
                return tk;
            }

            case ModifyPowerOp { Amount: IntExpr.Const { Upgradable: true } powerAmount } mp
                when sampleBank is not null && registry.Powers.TryGetValue(mp.PowerId, out var origPd)
                && origPd.AllowInSynthesis
                && origPd.Algebra == PowerAlgebraKind.AdditiveGroup
                && origPd.Id is not ("impaled" or "strength_loss_this_turn"):
            {
                if (rng.NextDouble() < mutRate)
                {
                    var isSelf = mp.Target is TargetExpr.PlayerSelf;
                    var mustBeOngoing = cardType == CardType.Power || VanillaExtensionDefinitions.IsOngoingPowerBuff(origPd);
                    var powers = registry.GetAllowedPowers(scopeCharacterId)
                        .Where(pd => pd.Algebra == PowerAlgebraKind.AdditiveGroup
                            && pd.Id is not ("impaled" or "strength_loss_this_turn" or "strength_this_turn" or "strength_gain")
                            && (tracker is null || tracker.PowerSlotWeight(pd) > 0.0)
                            && sampleBank._powerAmountSamples.ContainsKey((pd.Id, mp.Target.GetType(), Math.Sign(powerAmount.Value)))
                            && (isSelf
                                ? (!pd.IsDebuff && (!mustBeOngoing || (!pd.DiminishingDuration && VanillaExtensionDefinitions.IsOngoingPowerBuff(pd))))
                                : pd.IsDebuff))
                        .ToArray();
                    if (powers.Length > 1)
                    {
                        var picked = PickCoherenceWeighted(powers, p => $"power:{p.Id}", rng, coherence);
                        if (picked.Id == mp.PowerId) return mp;
                        var observed = sampleBank._powerAmountSamples[(picked.Id, mp.Target.GetType(), Math.Sign(powerAmount.Value))];
                        var amount = observed[rng.Next(observed.Count)];
                        if (picked.MaxGeneratedStacks is int cap && amount > cap) amount = cap;
                        return mp with { PowerId = picked.Id, Amount = powerAmount with { Value = amount } };
                    }
                }
                return mp;
            }

            case MoveCardsOp mv when temperature >= 1.0
                && mv.Cards.Name != "%self"
                && mv.Destination is ZoneId.Hand or ZoneId.Draw or ZoneId.Discard
                && rng.NextDouble() < mutRate * 0.40:
            {
                var roll = rng.Next(3);
                return roll switch
                {
                    0 => mv with { Destination = ZoneId.Hand, DestinationPosition = null },
                    1 => mv with { Destination = ZoneId.Draw, DestinationPosition = rng.Next(2) == 0 ? ZoneEdge.Top : (ZoneEdge?)null },
                    _ => mv with { Destination = ZoneId.Discard, DestinationPosition = null }
                };
            }

            case IfOp ifOp:
            {
                var thenOps = ifOp.Then.Operations.ToArray();
                if (crossBreedBank is not null && fresh is not null
                    && ifOp.Result is null && ifOp.Then.Parameters.Count == 0
                    && temperature >= 1.0 && rng.NextDouble() < Math.Clamp(0.35 * (temperature - 0.6), 0.0, 0.55))
                {
                    var swapped = TrySampleCrossBreedPayoff(crossBreedBank, cardType, temperature, rng, fresh, registry, coherence, tracker, scopeCharacterId);
                    if (swapped is { Length: > 0 }) thenOps = swapped;
                }
                else
                {
                    thenOps = MutateClauseSlots(thenOps, cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: sampleBank);
                }
                return ifOp with
                {
                    Then = ifOp.Then with { Operations = thenOps },
                    Else = ifOp.Else is null ? null : ifOp.Else with { Operations = MutateClauseSlots(ifOp.Else.Operations.ToArray(), cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: sampleBank) }
                };
            }

            case RepeatOp rep:
            {
                var bodyOps = rep.Body.Operations.ToArray();
                if (crossBreedBank is not null && fresh is not null
                    && rep.Body.Parameters.Count == 0
                    && temperature >= 1.0 && rng.NextDouble() < Math.Clamp(0.38 * (temperature - 0.6), 0.0, 0.58))
                {
                    var swapped = TrySampleCrossBreedPayoff(crossBreedBank, cardType, temperature, rng, fresh, registry, coherence, tracker, scopeCharacterId);
                    if (swapped is { Length: > 0 }) bodyOps = swapped;
                }
                else
                {
                    bodyOps = MutateClauseSlots(bodyOps, cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: sampleBank);
                }
                return rep with
                {
                    Body = rep.Body with { Operations = bodyOps }
                };
            }

            case CustomOp cu when cu.Regions is { Count: > 0 }:
            {
                var nextRegions = new Dictionary<string, SsaRegion>(cu.Regions.Count, StringComparer.Ordinal);
                foreach (var (rk, reg) in cu.Regions)
                {
                    var regOps = reg.Operations.ToArray();
                    var regIntParam = reg.Parameters.Count == 1 && reg.Parameters[0].Type == SsaType.Int ? reg.Parameters[0] : null;
                    if (crossBreedBank is not null && fresh is not null
                        && (reg.Parameters.Count == 0 || regIntParam is not null)
                        && temperature >= 0.85 && rng.NextDouble() < Math.Clamp(0.45 * temperature, 0.25, 0.72))
                    {
                        var swapped = TrySampleCrossBreedPayoff(crossBreedBank, cardType, temperature, rng, fresh, registry, coherence, tracker, scopeCharacterId);
                        if (swapped is { Length: > 0 } && !ContainsLifeLoss(swapped))
                            regOps = regIntParam is not null ? InjectIntParam(swapped, regIntParam, rng) : swapped;
                        else
                            regOps = MutateClauseSlots(regOps, cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: sampleBank);
                    }
                    else
                    {
                        regOps = MutateClauseSlots(regOps, cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: sampleBank);
                    }
                    nextRegions[rk] = reg with { Operations = regOps };
                }
                return MutateCustomOpIntArgs(cu with { Regions = nextRegions }, temperature, mutRate, rng, registry, sampleBank ?? crossBreedBank);
            }

            case CustomOp leafCu when leafCu.IntArgs.Count > 0:
                return MutateCustomOpIntArgs(leafCu, temperature, mutRate, rng, registry, sampleBank ?? crossBreedBank);

            case ForEachOp fe:
                return fe with
                {
                    Body = fe.Body with { Operations = MutateClauseSlots(fe.Body.Operations.ToArray(), cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: sampleBank) }
                };

            default:
                return op;
        }
    }

    private void CollectNumericSamples(SsaRegion region)
    {
        foreach (var op in region.Operations)
        {
            if (op is ModifyPowerOp { Amount: IntExpr.Const { Upgradable: true } amount } power)
                AddSample(_powerAmountSamples, (power.PowerId, power.Target.GetType(), Math.Sign(amount.Value)), amount.Value);
            if (op is CustomOp custom)
            {
                foreach (var (name, expression) in custom.IntArgs)
                {
                    if (expression is IntExpr.Const { Upgradable: true } literal)
                        AddSample(CustomIntArgSamples, CustomSampleKey(custom, name), literal.Value);
                }
            }
            foreach (var child in op.ChildRegions()) CollectNumericSamples(child.Region);
        }

        static void AddSample<TKey>(Dictionary<TKey, List<int>> samples, TKey key, int value) where TKey : notnull
        {
            if (!samples.TryGetValue(key, out var observed)) samples[key] = observed = [];
            observed.Add(value);
        }
    }

    private static string CustomSampleKey(CustomOp op, string name) =>
        $"{op.Namespace}:{op.Opcode}:{name}:" + System.Text.Json.JsonSerializer.Serialize(
            op.SymbolArgs.OrderBy(arg => arg.Key, StringComparer.Ordinal));

    // Interpolate a single varying field; preserve correlated multi-field tuples.
    private bool CanInferCustomArgument(CustomOp op, string argName) =>
        op.Namespace is not ("vanilla" or "sts2")
        && op.IntArgs.All(arg => arg.Key == argName
            || arg.Value is not IntExpr.Const { Upgradable: true } other
            || (CustomIntArgSamples.TryGetValue(CustomSampleKey(op, arg.Key), out var samples)
                && samples.All(value => value == other.Value)));

    private static CustomIntArgSpec? FindCustomIntArgSpec(CustomOp cu, string argName, SsaExtensionRegistry? registry)
    {
        if (registry is null || !registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var handler))
            return null;
        var specs = handler.GetIntArgSpecs(cu) ?? handler.IntArgSpecs;
        return specs.FirstOrDefault(sp =>
            string.Equals(sp.ArgName, argName, StringComparison.Ordinal)
            && (sp.AppliesTo is null || sp.AppliesTo(cu)));
    }

    /// <summary>
    /// Samples a numeric value for a CustomOp IntArg either from the mod's optional <see cref="CustomIntArgSpec"/>
    /// (preferred discrete weights + step/domain-aware temperature interpolation around ExpectedTypical) or
    /// automatically from the corpus's empirical observations with temperature-scaled discrete interpolation.
    /// </summary>
    public static int SampleCustomIntArg(
        CustomOp cu,
        string argName,
        int origVal,
        double temperature,
        Random rng,
        SsaExtensionRegistry? registry,
        SsaCorpusClauseBank? bank)
    {
        if (argName == "cost" && string.Equals(cu.SymbolArgs.GetValueOrDefault("x"), "yes", StringComparison.OrdinalIgnoreCase))
            return origVal;

        var spec = FindCustomIntArgSpec(cu, argName, registry);
        if (spec is not null)
        {
            var interpProb = Math.Clamp(spec.InterpolationRate * temperature, 0.0, 0.85);
            if (spec.PreferredValues is { Count: > 0 } prefs && (temperature < 0.85 || rng.NextDouble() >= interpProb))
            {
                var invT = 1.0 / Math.Clamp(temperature, 0.25, 3.0);
                var total = 0.0;
                var ws = new double[prefs.Count];
                for (var i = 0; i < prefs.Count; i++)
                {
                    ws[i] = Math.Pow(Math.Max(0.01, prefs[i].Weight), invT);
                    total += ws[i];
                }
                var roll = rng.NextDouble() * total;
                var acc = 0.0;
                for (var i = 0; i < prefs.Count; i++)
                {
                    acc += ws[i];
                    if (roll <= acc)
                        return spec.SnapValue(prefs[i].Value);
                }
                return spec.SnapValue(prefs[^1].Value);
            }

            var domain = spec.ResolveDomain();
            if (domain.Length <= 1)
                return domain.Length == 1 ? domain[0] : origVal;

            var denom = Math.Max(0.35, temperature);
            var anchor = Math.Max(0.0, spec.ExpectedTypical) + 1.0;
            var weights = new double[domain.Length];
            var domTotal = 0.0;
            for (var i = 0; i < domain.Length; i++)
            {
                var logDist = Math.Abs(Math.Log((Math.Max(0, domain[i]) + 1.0) / anchor));
                weights[i] = Math.Max(0.02, Math.Exp(-logDist / denom));
                domTotal += weights[i];
            }

            var domRoll = rng.NextDouble() * domTotal;
            var domAcc = 0.0;
            for (var i = 0; i < domain.Length; i++)
            {
                domAcc += weights[i];
                if (domRoll <= domAcc)
                    return domain[i];
            }
            return domain[^1];
        }

        var key = CustomSampleKey(cu, argName);
        if (bank is null || !bank.CanInferCustomArgument(cu, argName) || !bank.CustomIntArgSamples.TryGetValue(key, out var observed) || observed.Count == 0)
            return origVal;

        var distinct = observed.Distinct().OrderBy(v => v).ToArray();
        if (distinct.Length <= 1)
            return origVal;

        var autoInterpProb = Math.Clamp(0.45 * (temperature - 0.65), 0.0, 0.65);
        if (temperature > 0.75 && rng.NextDouble() < autoInterpProb)
        {
            var i1 = rng.Next(distinct.Length);
            var i2 = rng.Next(distinct.Length - 1);
            if (i2 >= i1) i2++;
            var lo = Math.Min(distinct[i1], distinct[i2]);
            var hi = Math.Max(distinct[i1], distinct[i2]);
            return (int)rng.NextInt64(lo, (long)hi + 1);
        }

        return observed[rng.Next(observed.Count)];
    }

    private static CustomOp MutateCustomOpIntArgs(
        CustomOp cu,
        double temperature,
        double mutRate,
        Random rng,
        SsaExtensionRegistry? registry,
        SsaCorpusClauseBank? bank)
    {
        if (cu.IntArgs.Count == 0 || mutRate <= 0.0)
            return cu;

        Dictionary<string, IntExpr>? nextArgs = null;
        foreach (var (argName, curExpr) in cu.IntArgs)
        {
            if (curExpr is not IntExpr.Const { Upgradable: true } curConst)
                continue;
            var spec = FindCustomIntArgSpec(cu, argName, registry);
            if (spec is null)
            {
                // Built-in vanilla CustomOps manage numeric scaling via TryScaleForBudget; auto-learning targets unannotated 3rd-party ops.
                // Avoid consuming RNG or mutating a constant, unseen, or correlated argument.
                var key = CustomSampleKey(cu, argName);
                if (bank is null || !bank.CanInferCustomArgument(cu, argName)
                    || !bank.CustomIntArgSamples.TryGetValue(key, out var obs) || obs.Distinct().Take(2).Count() <= 1)
                    continue;
            }
            if (rng.NextDouble() >= mutRate)
                continue;

            var picked = SampleCustomIntArg(cu, argName, curConst.Value, temperature, rng, registry, bank);
            if (picked == curConst.Value)
                continue;

            nextArgs ??= new Dictionary<string, IntExpr>(cu.IntArgs, StringComparer.Ordinal);
            nextArgs[argName] = curConst with { Value = picked };
        }

        return nextArgs is null ? cu : cu with { IntArgs = nextArgs };
    }

    /// <summary>
    /// Binds an SsaType.Int parameter (such as an X-cost value) into a parameterless clause either by
    /// directly substituting it into an existing quantity/hits/stacks slot (e.g. Channel X Frost, Summon X Osty,
    /// Deal 6 damage X times) or by wrapping the clause in RepeatOp(xParam, ...).
    /// Guarantees the resulting ops always reference <paramref name="xParam"/>.
    /// </summary>
    private static bool ContainsLifeLoss(IEnumerable<SsaOp> ops) => ops.Any(op =>
        op is SpendResourceOp { ResourceId: "hp" } or TrySpendResourceOp { ResourceId: "hp" }
        || op is DealDamageOp damage && damage.TargetsOwner()
        || op.ChildRegions().Any(child => ContainsLifeLoss(child.Region.Operations)));

    public static SsaOp[] InjectIntParam(SsaOp[] ops, SsaValue xParam, Random rng)
    {
        if (ops.Length == 0) return ops;
        if (ops.Any(o => o.ReferencedValues().Any(v => v.Name == xParam.Name)
            || o.ChildRegions().Any(c => c.Region.Operations.Any(inner => inner.ReferencedValues().Any(v => v.Name == xParam.Name)))))
            return ops;

        var xExpr = new IntExpr.Var(xParam);
        if (rng.NextDouble() < 0.65)
        {
            var copy = (SsaOp[])ops.Clone();
            for (var i = 0; i < copy.Length; i++)
            {
                SsaOp? injected = copy[i] switch
                {
                    ChannelOrbOp ch => ch with { Count = xExpr },
                    GainResourceOp gr => gr with { Amount = xExpr },
                    ModifyPowerOp mp => mp with { Amount = xExpr },
                    DrawCardsOp dr => dr with { Count = xExpr },
                    InstantiateTokenOp tk => tk with { Count = xExpr },
                    DealDamageOp dd when dd.Hits is IntExpr.Const { Value: 1 } => dd with { Hits = xExpr },
                    _ => null
                };
                if (injected is not null)
                {
                    copy[i] = injected;
                    return copy;
                }
            }
        }
        return [new RepeatOp(xExpr, SsaRegion.FromOps(ops))];
    }

    private static SsaOp[]? TrySampleCrossBreedPayoff(
        SsaCorpusClauseBank bank,
        CardType cardType,
        double temperature,
        Random rng,
        Func<string, string> fresh,
        SsaExtensionRegistry registry,
        PoolCoherenceState? coherence,
        SsaFrequencyTracker? tracker,
        string? scopeCharacterId)
    {
        var pool = bank.BodyClauses
            .Where(c => !c.UsesSelfCard && !c.UsesEnergyX && !c.UsesStarX
                && !c.HasCombatEvent
                && !c.Ops.Any(o => o is OnEventOp || (o is CustomOp cu && cu.Regions is { Count: > 0 }))
                && (cardType != CardType.Power || !c.UsesSelectedTarget)
                && (cardType != CardType.Skill || !c.HasImmediateDamage)
                && c.Ops.Count <= 3)
            .ToList();
        if (pool.Count == 0) return null;
        var picked = bank.PickClauseWeighted(pool, prevKey: null, cardType, rng, temperature, coherence, tracker, registry);
        var mutated = MutateClauseSlots(AlphaRename(picked.Ops, fresh), cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: bank);
        return mutated.Length > 0 && !HasEmptyRequiredChildRegion(mutated) ? mutated : null;
    }

    private static bool IsWithinExpectedValueBand(double candidateExp, double origExp, double ratioBand)
    {
        var c = Math.Max(0.25, candidateExp);
        var o = Math.Max(0.25, origExp);
        var ratio = c >= o ? c / o : o / c;
        return ratio <= ratioBand;
    }

    private static string? CounterCoherenceTag(string counterId) => counterId switch
    {
        "lightning_channeled_combat" => "orb:lightning",
        "frost_channeled_combat" => "orb:frost",
        "dark_channeled_combat" => "orb:dark",
        "plasma_channeled_combat" => "orb:plasma",
        "glass_channeled_combat" => "orb:glass",
        "cards_exhausted_this_turn" => "mechanic:exhaust",
        "cards_discarded_this_turn" => "mechanic:discard",
        "stars_gained_this_turn" or "star_cost_cards_owned" => "resource:star",
        "osty_attacks_this_turn" or "osty_attack_cards_owned" or "other_osty_attack_cards_owned" => "mechanic:osty",
        _ when counterId.StartsWith("melod", StringComparison.Ordinal) || counterId.Contains("_cho_") => "mechanic:melody",
        _ => null
    };

    private static string? StatCoherenceTag(string statId) => statId switch
    {
        "orb_count" or "unique_orb_count" => "orb:any",
        "all_poison_sum" => "power:poison",
        "osty_alive" or "osty_hp" or "osty_max_hp" => "mechanic:osty",
        "doom_applied_this_turn" => "power:doom",
        _ => null
    };

    private static T PickExpectedValueWeighted<T>(
        IReadOnlyList<T> candidates,
        Func<T, double> expectedValueSelector,
        double origExp,
        double temperature,
        Func<T, string?> tagSelector,
        Random rng,
        PoolCoherenceState? coherence)
    {
        if (candidates.Count <= 1) return candidates[0];
        var denom = Math.Max(0.4, temperature);
        var weights = new double[candidates.Count];
        var total = 0.0;
        for (var i = 0; i < candidates.Count; i++)
        {
            var cExp = Math.Max(0.25, expectedValueSelector(candidates[i]));
            var logDist = Math.Abs(Math.Log(cExp / Math.Max(0.25, origExp)));
            var w = Math.Exp(-logDist / denom);
            var tag = tagSelector(candidates[i]);
            if (coherence is not null && tag is not null)
                w *= coherence.SupplyBoostForTag(tag) * coherence.PayoffSynergyBoostForTag(tag);
            weights[i] = Math.Max(0.05, w);
            total += weights[i];
        }
        var roll = rng.NextDouble() * total;
        var acc = 0.0;
        for (var i = 0; i < candidates.Count; i++)
        {
            acc += weights[i];
            if (roll <= acc) return candidates[i];
        }
        return candidates[^1];
    }

    private static T PickCoherenceWeighted<T>(
        IReadOnlyList<T> candidates,
        Func<T, string> tagSelector,
        Random rng,
        PoolCoherenceState? coherence)
    {
        if (coherence is null || candidates.Count <= 1)
            return candidates[rng.Next(candidates.Count)];

        var weights = new double[candidates.Count];
        var total = 0.0;
        for (var i = 0; i < candidates.Count; i++)
        {
            var tag = tagSelector(candidates[i]);
            var w = coherence.SupplyBoostForTag(tag) * coherence.PayoffSynergyBoostForTag(tag);
            weights[i] = Math.Max(0.1, w);
            total += weights[i];
        }
        var roll = rng.NextDouble() * total;
        var acc = 0.0;
        for (var i = 0; i < candidates.Count; i++)
        {
            acc += weights[i];
            if (roll <= acc) return candidates[i];
        }
        return candidates[^1];
    }

    public static SsaPatternKind InferPatternFromOps(IReadOnlyList<SsaOp> ops)
    {
        if (ops.Any(o => o is OnEventOp)) return SsaPatternKind.EventTrigger;
        if (ops.Any(o => o is IfOp)) return SsaPatternKind.ResourceIfElse;
        if (ops.Any(o => o is ForEachOp)) return SsaPatternKind.ExhaustForEach;
        if (ops.Any(o => o is RepeatOp or RatioScaleOp)) return SsaPatternKind.RepeatOrRatio;
        return SsaPatternKind.Direct;
    }

    private ExtractedCustomRegionContainer? SampleCustomContainer(Random rng, SsaExtensionRegistry? registry, double temperature)
    {
        var chance = Math.Clamp(0.22 * temperature, 0.14, 0.42);
        var roll = rng.NextDouble();
        if (roll >= chance) return null;

        if (PreferredCharacterId is null || registry is null)
            return CustomRegionContainers[rng.Next(CustomRegionContainers.Count)];

        var local = new List<ExtractedCustomRegionContainer>();
        var foreign = new List<ExtractedCustomRegionContainer>();
        foreach (var container in CustomRegionContainers)
        {
            var allowed = OperationOwners(container.TemplateOp, registry);
            (SsaExtensionRegistry.IsAllowedForCharacter(allowed, PreferredCharacterId) ? local : foreign).Add(container);
        }

        // Keep foreign wrappers possible in a shared corpus without letting them dominate
        // pools whose own reference cards do not define a wrapper.
        var pool = foreign.Count > 0 && roll < chance * 0.15 ? foreign : local;
        return pool.Count > 0 ? pool[rng.Next(pool.Count)] : null;
    }

    private static IReadOnlyList<string>? OperationOwners(SsaOp op, SsaExtensionRegistry registry) => op switch
    {
        CustomOp custom => registry.CustomOps.GetValueOrDefault($"{custom.Namespace}:{custom.Opcode}")?.AllowedCharacters,
        ModifyPowerOp power => registry.Powers.GetValueOrDefault(power.PowerId)?.AllowedCharacters,
        GainResourceOp resource => registry.Resources.GetValueOrDefault(resource.ResourceId)?.AllowedCharacters,
        SpendResourceOp resource => registry.Resources.GetValueOrDefault(resource.ResourceId)?.AllowedCharacters,
        InstantiateTokenOp token => registry.Tokens.GetValueOrDefault(token.TokenId)?.AllowedCharacters,
        _ => null
    };

    private double ClauseAffinity(ExtractedSsaClause clause, SsaExtensionRegistry registry, string characterId)
    {
        if (_clauseAffinity.TryGetValue(clause.Signature, out var weight)) return weight;

        var localWeight = 0.0;
        var hasForeign = false;
        void Visit(IEnumerable<SsaOp> operations)
        {
            foreach (var op in operations)
            {
                if (OperationOwners(op, registry) is { Count: > 0 } owners)
                {
                    if (SsaExtensionRegistry.IsAllowedForCharacter(owners, characterId))
                    {
                        var opWeight = op is CustomOp custom
                            ? registry.CustomOps[$"{custom.Namespace}:{custom.Opcode}"].HomeClauseWeight(custom)
                            : 1.0;
                        localWeight = Math.Max(localWeight, opWeight);
                    }
                    else hasForeign = true;
                }
                foreach (var child in op.ChildRegions())
                    Visit(child.Region.Operations);
            }
        }

        Visit(clause.Ops);
        return _clauseAffinity[clause.Signature] = hasForeign ? 0.30 : localWeight > 0.0 ? 8.0 * localWeight : 1.0;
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
            if (PreferredCharacterId is { } characterId && registry is not null)
                w *= ClauseAffinity(c, registry, characterId);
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
                    if (cardType != CardType.Power && pTag.StartsWith("token:", StringComparison.Ordinal) && coherence.Supply.GetValueOrDefault(pTag) == 0)
                        w *= 1.35;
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
