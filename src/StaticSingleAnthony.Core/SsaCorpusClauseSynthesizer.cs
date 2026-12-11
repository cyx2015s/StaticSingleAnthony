using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Extracts self-contained, closed Def-Use SSA semantic clauses and event containers from ANY
/// card catalog (vanilla STS2 catalogs or 3rd-party mod catalogs), alpha-renames SSA registers
/// safely, and composes novel cards purely via temperature-scaled corpus transitions + pool coherence.
/// </summary>
public sealed partial class SsaCorpusClauseBank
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
            if (card.Shell.ExcludeFromSynthesis) continue;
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
                var cuHandler = registry.CustomOps.GetValueOrDefault($"{cu.Namespace}:{cu.Opcode}");
                if (cuHandler is { PreserveWhole: true }) continue;
                var rSpecs = cuHandler?.GetRegionSpecs(cu);
                foreach (var (rKey, reg) in cu.Regions)
                {
                    if (rSpecs?.FirstOrDefault(rs => string.Equals(rs.RegionKey, rKey, StringComparison.Ordinal)) is { Replaceable: false })
                        continue;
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

            foreach (var clause in SplitClosedClauses(card.Body, isPassive: false, card.Shell.Type, registry, card.Shell.Id))
            {
                foreach (var kw in card.Shell.Keywords)
                    bank.KeywordCountsByClause[(clause.SemanticKey, kw)] = bank.KeywordCountsByClause.GetValueOrDefault((clause.SemanticKey, kw)) + 1;
                if (seenBody.Add(clause.Signature))
                    bank.BodyClauses.Add(clause);

                foreach (var ev in clause.Ops.OfType<OnEventOp>())
                {
                    if (ev.Lifetime == EventLifetime.Combat && ev.RequiredSelfZone is null && ev.ExcludedSelfZone is null && (ev.StateSlots is null || ev.EventId == "energy_spent"))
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

            foreach (var pClause in SplitClosedClauses(card.Passives, isPassive: true, card.Shell.Type, registry, card.Shell.Id))
            {
                if (seenPassive.Add(pClause.Signature))
                    bank.PassiveClauses.Add(pClause);
            }
        }

        if (strictCharacterId is not null)
        {
            bank.BodyClauses.RemoveAll(c => !IsClauseAllowedForCharacter(c.Ops, strictCharacterId, registry));
            bank.PassiveClauses.RemoveAll(c => !IsClauseAllowedForCharacter(c.Ops, strictCharacterId, registry));
            bank.CustomRegionContainers.RemoveAll(c => !IsClauseAllowedForCharacter([c.TemplateOp], strictCharacterId, registry));
            bank.EventContainers.RemoveAll(c => !SsaExtensionRegistry.IsAllowedForCharacter(
                registry.Events.GetValueOrDefault(c.EventId)?.AllowedCharacters, strictCharacterId));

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
                return new SynthesisBlueprint(pwrOps, [], CuratedId: $"corpus:event:{container.EventId}", SourceCardIds: payoff.SourceCardId is null ? [] : [payoff.SourceCardId], TraceSteps: [$"event-crossbreed:{container.EventId}"]);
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
        var traceSources = new List<string>();
        var traceSteps = new List<string>();
        if (first.SourceCardId is not null) traceSources.Add(first.SourceCardId);
        traceSteps.Add($"clause1:{first.SemanticKey}");
        var ops = new List<SsaOp>(MutateClauseSlots(AlphaRename(first.Ops, fresh), requestedType, temperature, rng, registry, coherence, tracker, scopeCharacterId, this, fresh));
        var passives = new List<SsaOp>();

        // Clause 2 (and optional Clause 3 for Rare/high-cost): sampled via Clause Bigram^(1/T) + coherence
        var targetClauses = (hasEnergyX || hasStarX)
            ? (requestedType == CardType.Attack ? 1 : rng.Next(1, 3))
            : requestedType == CardType.Power
                ? (rarity >= CardRarity.Rare && rng.Next(3) == 0 ? 2 : 1)
                : (baseCost >= 2 || rarity >= CardRarity.Rare ? rng.Next(2, 4) : (rng.Next(3) == 0 ? 1 : 2));

        // Organic cross-clause typed dataflow chaining: when Clause 1 naturally exposes a CardBag/Int TailOutput
        // (or ends in DiscardCardsOp / ExhaustCardsOp) at FreeChaos temperature, pipe it into a typed payoff!
        if (temperature >= 1.0 && targetClauses >= 2 && requestedType is CardType.Attack or CardType.Skill
            && !hasEnergyX && !hasStarX && registry is not null
            && (first.TailOutput is { Type: SsaType.CardBag or SsaType.Int } || ops[^1] is DiscardCardsOp or ExhaustCardsOp))
        {
            var chainRng = new Random(rng.Next());
            string consumerTag = "";
            var chainConsumer = chainRng.NextDouble() < 0.55
                ? TryBuildDataflowConsumer(ops, requestedType, chainRng, registry, scopeCharacterId, fresh, out consumerTag)
                : null;
            if (chainConsumer is not null)
            {
                ops.AddRange(chainConsumer);
                traceSteps.Add($"dataflow-chain:{first.SemanticKey}->{consumerTag}");
                targetClauses = Math.Max(1, targetClauses - 1);
            }
        }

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
            if (next.SourceCardId is not null) traceSources.Add(next.SourceCardId);
            traceSteps.Add($"clause{step + 1}:{next.SemanticKey}");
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
        return new SynthesisBlueprint(ops, passives, ForceExhaust: forceExhaust, ForbidExhaust: forbidExhaust, CuratedId: $"corpus:{first.SemanticKey}", SourceCardIds: traceSources, TraceSteps: traceSteps);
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

    private static List<SsaOp>? TryBuildDataflowConsumer(
        List<SsaOp> producerOps,
        CardType requestedType,
        Random rng,
        SsaExtensionRegistry registry,
        string? scopeCharacterId,
        Func<string, string> fresh,
        out string consumerTag)
    {
        consumerTag = "";
        if (producerOps.Count == 0) return null;

        var tailVal = FindTailOutput(producerOps);
        if (tailVal is null)
        {
            if (producerOps[^1] is DiscardCardsOp di)
            {
                tailVal = new SsaValue(fresh("disc_bag"), SsaType.CardBag);
                producerOps[^1] = di with { DiscardedResult = tailVal };
            }
            else if (producerOps[^1] is ExhaustCardsOp ex)
            {
                tailVal = new SsaValue(fresh("exh_bag"), SsaType.CardBag);
                producerOps[^1] = ex with { ExhaustedResult = tailVal };
            }
            else
            {
                return null;
            }
        }

        var consumerOps = new List<SsaOp>();
        if (tailVal.Type == SsaType.CardBag)
        {
            var cntVal = new SsaValue(fresh("bag_cnt"), SsaType.Int);
            consumerOps.Add(new CountBagOp(tailVal, cntVal));

            if (requestedType == CardType.Attack && !HasImmediateDamageOps(producerOps, registry))
            {
                var dmgPerCard = rng.Next(4, 9);
                var scaledDmg = new SsaValue(fresh("chain_dmg"), SsaType.Int);
                consumerOps.Add(new RatioScaleOp(cntVal, dmgPerCard, 1, scaledDmg));
                consumerOps.Add(new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Var(scaledDmg), new IntExpr.Const(1), DamageProps.Powered));
                consumerTag = "deal_damage";
                return consumerOps;
            }

            var allowedRes = registry.GetAllowedResources(scopeCharacterId)
                .Where(r => r.AllowRandomGain && r.Id is not ("hp" or "max_hp" or "gold") && !r.IsPersistentSlot)
                .ToList();
            var charSpecificRes = allowedRes.Where(r => r.AllowedCharacters is { Count: > 0 }).ToList();
            var allowedOrbs = registry.GetAllowedOrbs(scopeCharacterId).ToList();
            var allowedPowers = registry.GetAllowedPowers(scopeCharacterId)
                .Where(p => !p.IsDebuff && p.Id is "strength" or "dexterity" or "vigor" or "focus" or "plated_armor" or "block_next_turn")
                .ToList();

            var options = new List<(string Tag, double Weight, Action Emit)>();
            if (charSpecificRes.Count > 0)
            {
                var res = charSpecificRes[rng.Next(charSpecificRes.Count)];
                options.Add(($"gain_res:{res.Id}", 3.2, new Action(() =>
                {
                    if (res.MinRandomGain >= 3)
                    {
                        var mult = Math.Clamp(res.MinRandomGain, 2, 5);
                        var scaled = new SsaValue(fresh("res_amt"), SsaType.Int);
                        consumerOps.Add(new RatioScaleOp(cntVal, mult, 1, scaled));
                        consumerOps.Add(new GainResourceOp(res.Id, new IntExpr.Var(scaled)));
                    }
                    else
                    {
                        consumerOps.Add(new GainResourceOp(res.Id, new IntExpr.Var(cntVal)));
                    }
                })));
            }
            else if (allowedRes.Count > 0)
            {
                var res = allowedRes[rng.Next(allowedRes.Count)];
                options.Add(($"gain_res:{res.Id}", 1.8, new Action(() =>
                    consumerOps.Add(new GainResourceOp(res.Id, new IntExpr.Var(cntVal))))));
            }

            options.Add(("gain_block", 2.0, new Action(() =>
            {
                var blkPerCard = rng.Next(4, 8);
                var scaledBlk = new SsaValue(fresh("chain_blk"), SsaType.Int);
                consumerOps.Add(new RatioScaleOp(cntVal, blkPerCard, 1, scaledBlk));
                consumerOps.Add(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Var(scaledBlk), DamageProps.Powered));
            })));

            if (allowedOrbs.Count > 0)
            {
                var orb = allowedOrbs[rng.Next(allowedOrbs.Count)];
                options.Add(($"channel_orb:{orb.Id}", 1.8, new Action(() =>
                    consumerOps.Add(new ChannelOrbOp(orb.Id, new IntExpr.Var(cntVal))))));
            }

            if (allowedPowers.Count > 0)
            {
                var pw = allowedPowers[rng.Next(allowedPowers.Count)];
                options.Add(($"modify_power:{pw.Id}", 1.4, new Action(() =>
                    consumerOps.Add(new ModifyPowerOp(new TargetExpr.PlayerSelf(), pw.Id, new IntExpr.Var(cntVal))))));
            }

            if (producerOps[^1] is not DrawCardsOp)
            {
                options.Add(("draw_cards", 1.2, new Action(() =>
                    consumerOps.Add(new DrawCardsOp(new IntExpr.Var(cntVal))))));
            }

            var totalW = options.Sum(o => o.Weight);
            var roll = rng.NextDouble() * totalW;
            var picked = options[0];
            foreach (var opt in options)
            {
                roll -= opt.Weight;
                if (roll <= 0) { picked = opt; break; }
            }
            picked.Emit();
            consumerTag = picked.Tag;
            return consumerOps;
        }

        if (requestedType == CardType.Attack && !HasImmediateDamageOps(producerOps, registry))
            return null;

        var choice = rng.Next(3);
        if (choice == 0)
        {
            consumerOps.Add(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Var(tailVal), DamageProps.Powered));
            consumerTag = "gain_block_from_int";
        }
        else if (choice == 1)
        {
            var scaled = new SsaValue(fresh("half_int"), SsaType.Int);
            consumerOps.Add(new RatioScaleOp(tailVal, 1, 2, scaled));
            var res = registry.GetAllowedResources(scopeCharacterId)
                .FirstOrDefault(r => r.AllowRandomGain && r.AllowedCharacters is { Count: > 0 } && !r.IsPersistentSlot);
            if (res is not null)
            {
                consumerOps.Add(new GainResourceOp(res.Id, new IntExpr.Var(scaled)));
                consumerTag = $"gain_res_from_int:{res.Id}";
            }
            else
            {
                consumerOps.Add(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Var(tailVal), DamageProps.Powered));
                consumerTag = "gain_block_from_int";
            }
        }
        else
        {
            consumerOps.Add(new ModifyPowerOp(new TargetExpr.PlayerSelf(), "vigor", new IntExpr.Var(tailVal)));
            consumerTag = "gain_vigor_from_int";
        }
        return consumerOps;
    }

    /// <summary>
    /// Builds a typed cross-clause dataflow chain by pairing a corpus producer clause (exposing a CardBag or Int
    /// TailOutput, or ending in DiscardCardsOp / ExhaustCardsOp) with a character-aligned downstream payoff.
    /// </summary>
    public SynthesisBlueprint? TryBuildDataflowChain(
        CardType requestedType,
        CardRarity rarity,
        int baseCost,
        Random rng,
        double temperature,
        SsaExtensionRegistry registry,
        PoolCoherenceState? coherence,
        SsaFrequencyTracker? tracker,
        string? scopeCharacterId,
        Func<string, string> fresh)
    {
        var producers = BodyClauses
            .Where(c => !c.UsesEnergyX && !c.UsesStarX && !c.HasCombatEvent && !c.UsesSelfCard
                && !ContainsLifeLoss(c.Ops)
                && c.Ops.Count <= 3
                && (requestedType != CardType.Skill || !c.HasImmediateDamage)
                && (c.TailOutput is { Type: SsaType.CardBag or SsaType.Int }
                    || c.Ops[^1] is DiscardCardsOp or ExhaustCardsOp))
            .ToList();
        if (producers.Count == 0)
            return null;

        // Strongly prefer CardBag producers (e.g. Scry / Discard / Exhaust) over Int producers for richer combos
        var bagProducers = producers
            .Where(c => c.TailOutput?.Type == SsaType.CardBag || c.Ops[^1] is DiscardCardsOp or ExhaustCardsOp)
            .ToList();
        var chosenPool = bagProducers.Count > 0 && rng.NextDouble() < 0.78 ? bagProducers : producers;
        var producer = PickClauseWeighted(chosenPool, prevKey: null, requestedType, rng, temperature, coherence, tracker, registry);

        var renamed = MutateClauseSlots(AlphaRename(producer.Ops, fresh), requestedType, temperature, rng, registry, coherence, tracker, scopeCharacterId, this, fresh).ToList();
        if (renamed.Count == 0 || HasEmptyRequiredChildRegion(renamed))
            return null;

        var tailVal = FindTailOutput(renamed);
        if (tailVal is null)
        {
            if (renamed[^1] is DiscardCardsOp di)
            {
                tailVal = new SsaValue(fresh("disc_bag"), SsaType.CardBag);
                renamed[^1] = di with { DiscardedResult = tailVal };
            }
            else if (renamed[^1] is ExhaustCardsOp ex)
            {
                tailVal = new SsaValue(fresh("exh_bag"), SsaType.CardBag);
                renamed[^1] = ex with { ExhaustedResult = tailVal };
            }
            else
            {
                return null;
            }
        }

        var consumerOps = new List<SsaOp>();
        string consumerTag;

        if (tailVal.Type == SsaType.CardBag)
        {
            var cntVal = new SsaValue(fresh("bag_cnt"), SsaType.Int);
            consumerOps.Add(new CountBagOp(tailVal, cntVal));

            if (requestedType == CardType.Attack && !HasImmediateDamageOps(renamed, registry))
            {
                var dmgPerCard = rng.Next(4, 9);
                var scaledDmg = new SsaValue(fresh("chain_dmg"), SsaType.Int);
                consumerOps.Add(new RatioScaleOp(cntVal, dmgPerCard, 1, scaledDmg));
                consumerOps.Add(new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Var(scaledDmg), new IntExpr.Const(1), DamageProps.Powered));
                consumerTag = "deal_damage";
            }
            else
            {
                var allowedRes = registry.GetAllowedResources(scopeCharacterId)
                    .Where(r => r.AllowRandomGain && r.Id is not ("hp" or "max_hp" or "gold") && !r.IsPersistentSlot)
                    .ToList();
                var charSpecificRes = allowedRes
                    .Where(r => r.AllowedCharacters is { Count: > 0 })
                    .ToList();
                var allowedOrbs = registry.GetAllowedOrbs(scopeCharacterId).ToList();
                var allowedPowers = registry.GetAllowedPowers(scopeCharacterId)
                    .Where(p => !p.IsDebuff && p.Id is "strength" or "dexterity" or "vigor" or "focus" or "plated_armor" or "block_next_turn")
                    .ToList();

                var options = new List<(string Tag, double Weight, Action Emit)>();
                if (charSpecificRes.Count > 0)
                {
                    var res = charSpecificRes[rng.Next(charSpecificRes.Count)];
                    options.Add(($"gain_res:{res.Id}", 3.2, new Action(() =>
                    {
                        if (res.MinRandomGain >= 3)
                        {
                            var mult = Math.Clamp(res.MinRandomGain, 2, 5);
                            var scaled = new SsaValue(fresh("res_amt"), SsaType.Int);
                            consumerOps.Add(new RatioScaleOp(cntVal, mult, 1, scaled));
                            consumerOps.Add(new GainResourceOp(res.Id, new IntExpr.Var(scaled)));
                        }
                        else
                        {
                            consumerOps.Add(new GainResourceOp(res.Id, new IntExpr.Var(cntVal)));
                        }
                    })));
                }
                else if (allowedRes.Count > 0)
                {
                    var res = allowedRes[rng.Next(allowedRes.Count)];
                    options.Add(($"gain_res:{res.Id}", 1.8, new Action(() =>
                        consumerOps.Add(new GainResourceOp(res.Id, new IntExpr.Var(cntVal))))));
                }

                options.Add(("gain_block", 2.0, new Action(() =>
                {
                    var blkPerCard = rng.Next(4, 8);
                    var scaledBlk = new SsaValue(fresh("chain_blk"), SsaType.Int);
                    consumerOps.Add(new RatioScaleOp(cntVal, blkPerCard, 1, scaledBlk));
                    consumerOps.Add(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Var(scaledBlk), DamageProps.Powered));
                })));

                if (allowedOrbs.Count > 0)
                {
                    var orb = allowedOrbs[rng.Next(allowedOrbs.Count)];
                    options.Add(($"channel_orb:{orb.Id}", 1.8, new Action(() =>
                        consumerOps.Add(new ChannelOrbOp(orb.Id, new IntExpr.Var(cntVal))))));
                }

                if (allowedPowers.Count > 0)
                {
                    var pw = allowedPowers[rng.Next(allowedPowers.Count)];
                    options.Add(($"modify_power:{pw.Id}", 1.4, new Action(() =>
                        consumerOps.Add(new ModifyPowerOp(new TargetExpr.PlayerSelf(), pw.Id, new IntExpr.Var(cntVal))))));
                }

                if (producer.Ops[^1] is not DrawCardsOp)
                {
                    options.Add(("draw_cards", 1.2, new Action(() =>
                        consumerOps.Add(new DrawCardsOp(new IntExpr.Var(cntVal))))));
                }

                var totalW = options.Sum(o => o.Weight);
                var roll = rng.NextDouble() * totalW;
                var picked = options[0];
                foreach (var opt in options)
                {
                    roll -= opt.Weight;
                    if (roll <= 0) { picked = opt; break; }
                }
                picked.Emit();
                consumerTag = picked.Tag;
            }
        }
        else
        {
            // Int TailOutput (e.g., DealDamageOp.DealtResult / FatalCountResult / CustomOp Int result)
            if (requestedType == CardType.Attack && !HasImmediateDamageOps(renamed, registry))
                return null;

            var choice = rng.Next(3);
            if (choice == 0)
            {
                consumerOps.Add(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Var(tailVal), DamageProps.Powered));
                consumerTag = "gain_block_from_int";
            }
            else if (choice == 1)
            {
                var scaled = new SsaValue(fresh("half_int"), SsaType.Int);
                consumerOps.Add(new RatioScaleOp(tailVal, 1, 2, scaled));
                var res = registry.GetAllowedResources(scopeCharacterId)
                    .FirstOrDefault(r => r.AllowRandomGain && r.AllowedCharacters is { Count: > 0 } && !r.IsPersistentSlot);
                if (res is not null)
                {
                    consumerOps.Add(new GainResourceOp(res.Id, new IntExpr.Var(scaled)));
                    consumerTag = $"gain_res_from_int:{res.Id}";
                }
                else
                {
                    consumerOps.Add(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Var(tailVal), DamageProps.Powered));
                    consumerTag = "gain_block_from_int";
                }
            }
            else
            {
                consumerOps.Add(new ModifyPowerOp(new TargetExpr.PlayerSelf(), "vigor", new IntExpr.Var(tailVal)));
                consumerTag = "gain_vigor_from_int";
            }
        }

        renamed.AddRange(consumerOps);
        var sources = producer.SourceCardId is not null ? new[] { producer.SourceCardId } : Array.Empty<string>();
        return new SynthesisBlueprint(
            renamed,
            [],
            CuratedId: $"corpus:chain:{producer.SemanticKey}->{consumerTag}",
            SourceCardIds: sources,
            TraceSteps: [$"dataflow-chain:{producer.SemanticKey}->{consumerTag}"]);
    }
}
