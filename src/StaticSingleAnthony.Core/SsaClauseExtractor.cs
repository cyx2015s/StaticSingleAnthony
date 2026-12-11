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
    IReadOnlySet<string> Requires,
    string? SourceCardId = null,
    SsaValue? TailOutput = null);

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

public sealed partial class SsaCorpusClauseBank
{
    private static bool IsClauseAllowedForCharacter(IReadOnlyList<SsaOp> ops, string charId, SsaExtensionRegistry registry)
    {
        foreach (var op in ops)
        {
            if (!SsaExtensionRegistry.IsAllowedForCharacter(OperationOwners(op, registry), charId))
                return false;
            if (op is ChannelOrbOp or EvokeOrbOp or TriggerOrbPassiveOp or HasOrbOp
                && !registry.GetAllowedOrbs(charId).Any())
                return false;
            if (op is SamplePoolOp pool && !SsaExtensionRegistry.IsAllowedForCharacter(
                    registry.Predicates.GetValueOrDefault(pool.PredicateId)?.AllowedCharacters, charId))
                return false;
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
        SsaExtensionRegistry registry,
        string? sourceCardId = null)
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
            foreach (var used in SsaOpInspector.CollectFreeVarRefs(ops[i]))
            {
                if (defIndex.TryGetValue(used, out var producerIdx))
                    Union(producerIdx, i);
            }
            foreach (var outDef in ops[i].DefinedValues())
                defIndex[outDef.Name] = i;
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
                foreach (var v in SsaOpInspector.CollectFreeVarRefs(op))
                {
                    if (!localDefs.Contains(v))
                    {
                        validClosed = false;
                        break;
                    }
                }
                if (!validClosed) break;
                foreach (var outVal in op.DefinedValues())
                    localDefs.Add(outVal.Name);
            }
            if (!validClosed || HasEmptyRequiredChildRegion(clauseOps)) continue;

            var usesTarget = clauseOps.Any(SsaOpInspector.UsesSelectedEnemyTarget);
            var allRefs = clauseOps.SelectMany(SsaOpInspector.CollectFreeVarRefs).ToHashSet(StringComparer.Ordinal);
            var usesSelf = allRefs.Contains("%self");
            var usesEnergyX = allRefs.Contains(SsaPrelude.EnergyXValue.Name) || clauseOps.Any(o => UsesXParam(o, "energy"));
            var usesStarX = allRefs.Contains(SsaPrelude.StarXValue.Name) || clauseOps.Any(o => UsesXParam(o, "star"));
            var hasImmediateDmg = HasImmediateDamageOps(clauseOps, registry);
            var isPersistentPwr = clauseOps.Any(op => SsaCostModel.IsPersistentCombatOp(op, registry));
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

            var tailOutput = FindTailOutput(clauseOps);
            result.Add(new ExtractedSsaClause(
                sig, semKey, clauseOps, isPassive, usesTarget, usesSelf, usesEnergyX, usesStarX,
                hasImmediateDmg, isPersistentPwr, hasCombatEvent,
                sourceType, tags.Provides, tags.Requires, sourceCardId, tailOutput));
        }

        return result;
    }

    internal static SsaValue? FindTailOutput(IReadOnlyList<SsaOp> ops)
    {
        for (var i = ops.Count - 1; i >= 0; i--)
        {
            switch (ops[i])
            {
                case CustomOp { Result: { Type: SsaType.CardBag or SsaType.Int } r }:
                    return r;
                case DiscardCardsOp { DiscardedResult: { } dr }:
                    return dr;
                case ExhaustCardsOp { ExhaustedResult: { } er }:
                    return er;
                case DrawCardsOp { DrawnResult: { } drw }:
                    return drw;
                case DealDamageOp { DealtResult: { } dmg }:
                    return dmg;
                case DealDamageOp { FatalCountResult: { } fat }:
                    return fat;
            }
        }
        return null;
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
                "attack_damages_enemy" or "attack_unblocked_damage" or "owner_or_pet_attack_damage" or "damage_dealt" or "on_damage_dealt" or "on_attack_damage_dealt" => op is DealDamageOp or CustomOp { Opcode: "vanilla_dmg_op" },
                "orb_channeled" or "on_orb_channeled" => op is ChannelOrbOp,
                "orb_evoked" or "lightning_evoked" or "on_orb_evoked" => op is EvokeOrbOp or ChannelOrbOp,
                "debuff_applied" or "doom_applied" or "power_applied" or "on_power_applied" => op is ModifyPowerOp,
                "star_gained" => op is GainResourceOp { ResourceId: "star" },
                "star_spent" => op is SpendResourceOp { ResourceId: "star" } or TrySpendResourceOp { ResourceId: "star" },
                "energy_spent" => op is SpendResourceOp { ResourceId: "energy" } or TrySpendResourceOp { ResourceId: "energy" },
                "status_generated" => op is InstantiateTokenOp,
                "melody_gained" or "all_melodies_collected" => op is CustomOp or GainResourceOp,
                "draw_pile_shuffled" => op is DrawCardsOp or DrawUntilOp or MoveCardsOp,
                "card_played" or "attack_played" or "skill_played" or "power_played" or "soul_played" or "ethereal_played" or "on_card_played" or "on_attack_played" or "on_skill_played" or "on_power_played" => op is AutoPlayOp or AutoPlayFromDrawOp or ReplayCardOp,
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
    public static SsaOp[] AlphaRename(IReadOnlyList<SsaOp> ops, Func<string, string> fresh) =>
        SsaAlphaRenamer.Rename(ops, fresh, AmbientVars);

    private static bool UsesXParam(SsaOp op, string resId) =>
        SsaOpInspector.CollectDirectIntExprs(op).Any(e => e is IntExpr.XParam xp && xp.ResourceId == resId)
        || op.ChildRegions().Any(c => c.Region.Operations.Any(o => UsesXParam(o, resId)));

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
        CustomOp custom => registry.CustomOps.GetValueOrDefault($"{custom.Namespace}:{custom.Opcode}")?.GetAllowedCharacters(custom),
        CallSnippetOp snippet => registry.Snippets.GetValueOrDefault($"{snippet.Namespace}:{snippet.Opcode}")?.AllowedCharacters,
        OnEventOp ev => registry.Events.GetValueOrDefault(ev.EventId)?.AllowedCharacters,
        ApplyRuleOp rule => registry.Rules.GetValueOrDefault(rule.RuleId)?.AllowedCharacters,
        QueryStatOp stat => registry.Stats.GetValueOrDefault(stat.StatId)?.AllowedCharacters,
        QueryCounterOp counter => registry.Counters.GetValueOrDefault(counter.CounterId)?.AllowedCharacters,
        QueryPowerOp power => registry.Powers.GetValueOrDefault(power.PowerId)?.AllowedCharacters,
        ModifyPowerOp power => registry.Powers.GetValueOrDefault(power.PowerId)?.AllowedCharacters,
        QueryResourceOp resource => registry.Resources.GetValueOrDefault(resource.ResourceId)?.AllowedCharacters,
        GainResourceOp resource => registry.Resources.GetValueOrDefault(resource.ResourceId)?.AllowedCharacters,
        SpendResourceOp resource => registry.Resources.GetValueOrDefault(resource.ResourceId)?.AllowedCharacters,
        TrySpendResourceOp resource => registry.Resources.GetValueOrDefault(resource.ResourceId)?.AllowedCharacters,
        SpendAllResourceOp resource => registry.Resources.GetValueOrDefault(resource.ResourceId)?.AllowedCharacters,
        RequireResourceOp resource => registry.Resources.GetValueOrDefault(resource.ResourceId)?.AllowedCharacters,
        InstantiateTokenOp token => registry.Tokens.GetValueOrDefault(token.TokenId)?.AllowedCharacters,
        TransformCardsOp token => registry.Tokens.GetValueOrDefault(token.TokenId)?.AllowedCharacters,
        ChannelOrbOp orb => registry.Orbs.GetValueOrDefault(orb.OrbId)?.AllowedCharacters,
        HasOrbOp orb => registry.Orbs.GetValueOrDefault(orb.OrbId)?.AllowedCharacters,
        TriggerOrbPassiveOp orb => registry.Orbs.GetValueOrDefault(orb.ScopeId)?.AllowedCharacters,
        SamplePoolOp pool => registry.Pools.GetValueOrDefault(pool.PoolId)?.AllowedCharacters,
        FilterZoneOp pred => registry.Predicates.GetValueOrDefault(pred.PredicateId)?.AllowedCharacters,
        CheckCardOp pred => registry.Predicates.GetValueOrDefault(pred.PredicateId)?.AllowedCharacters,
        SelectCardsOp pred => registry.Predicates.GetValueOrDefault(pred.PredicateId)?.AllowedCharacters,
        SampleZoneOp pred => registry.Predicates.GetValueOrDefault(pred.PredicateId)?.AllowedCharacters,
        DrawUntilOp pred => registry.Predicates.GetValueOrDefault(pred.PredicateId)?.AllowedCharacters,
        ModifyCardCostRuleOp pred => registry.Predicates.GetValueOrDefault(pred.PredicateId)?.AllowedCharacters,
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

}
