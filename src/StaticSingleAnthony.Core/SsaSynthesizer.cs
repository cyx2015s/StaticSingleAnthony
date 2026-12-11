using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Lightweight provenance trace for debugging generated cards: records which source corpus cards
/// supplied the clauses, structural rewrites/cross-breeding steps, and raw vs budget-reconciled values.
/// </summary>
public sealed record SynthesisTrace(
    IReadOnlyList<string> SourceCardIds,
    IReadOnlyList<string> Steps,
    double RawEffectValue,
    double ReconciledEffectValue);

public sealed record SynthesizedPoolEntry(
    SsaCard BaseCard,
    SsaCard UpgradedCard,
    SsaPatternKind Pattern,
    CostEvaluation BaseEvaluation,
    BudgetRange TargetBudget,
    SynthesisTrace? Trace = null);

public sealed record GeneratedPoolReport(
    IReadOnlyList<SynthesizedPoolEntry> Entries,
    int InBudgetCount,
    int UniqueSignaturesCount,
    IReadOnlyDictionary<string, int> TokenProducerCounts,
    IReadOnlyDictionary<SsaPatternKind, int> PatternCounts,
    PoolCoherenceReport? Coherence = null)
{
    /// <summary>Reserve a matching generated frame for each saved slot so holes receive the missing rarity and type.</summary>
    public IReadOnlyList<SynthesizedPoolEntry> AlignWithSavedSlots(IReadOnlyList<SsaCard?> saved)
    {
        var entries = Entries.ToArray();
        CardShell? SavedShell(int slot) => slot < saved.Count ? saved[slot]?.Shell : null;
        static bool Matches(CardShell generated, CardShell? original) =>
            original is not null && generated.Rarity == original.Rarity && generated.Type == original.Type;

        for (var slot = 0; slot < Math.Min(entries.Length, saved.Count); slot++)
        {
            if (SavedShell(slot) is not { } original || Matches(entries[slot].BaseCard.Shell, original))
                continue;
            for (var other = 0; other < entries.Length; other++)
            {
                var candidate = entries[other].BaseCard.Shell;
                if (!Matches(candidate, original) || Matches(candidate, SavedShell(other)))
                    continue;
                (entries[slot], entries[other]) = (entries[other], entries[slot]);
                break;
            }
        }
        return entries;
    }
}

public sealed record SynthesisBlueprint(
    List<SsaOp> Body,
    List<SsaOp> Passives,
    bool ForceUnplayable = false,
    bool ForceExhaust = false,
    bool ForbidExhaust = false,
    bool ForbidRetain = false,
    bool ForceRetain = false,
    string? CuratedId = null,
    IReadOnlyList<string>? SourceCardIds = null,
    IReadOnlyList<string>? TraceSteps = null);

public sealed class PoolVarietyState
{
    public int BareDamageCount;
    public int BareBlockCount;
    public int StatefulGrowingPowerCount;
    public int InfiniteCostRuleCount;
    public int RetainBlockRuleCount;
    public int TurnCardMultCount;
    public int DamageMultRuleCount;
    public int ArrowSlotCount;
    public Dictionary<string, int> SingleEventPowerCounts { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> CuratedIdCounts { get; } = new(StringComparer.Ordinal);
    public int CurseCount;
    public int OstyAttackCount;
}

/// <summary>
/// Constrained SSA card and pool synthesizer using PCFG priors, pool-level archetype caps,
/// composable clause blueprints (downsides, conditions, Fatal gates, rules, multi-clause Powers),
/// budget reconciliation, and automatic local-rewrite upgrades.
/// </summary>
public sealed class SsaSynthesizer(
    SsaExtensionRegistry registry,
    SsaCostModel costModel,
    int seed,
    string? characterId = null,
    CharacterFrequencyConfig? frequency = null)
{
    private readonly Random _rng = new(seed);
    private PoolCoherenceState? _activeCoherence;
    private SsaCorpusModel? _activeCorpus;
    private SsaCorpusClauseBank? _activeClauseBank;
    private SsaUpgradeDiffModel? _activeUpgradeDiff;
    private SsaUpgradeDiffModel? _externalUpgradeDiff;
    private IReadOnlyList<(SsaCard Base, SsaCard Upgraded)>? _supplementUpgradePairs;

    public SsaSynthesizer WithUpgradeDiffModel(SsaUpgradeDiffModel model) { _externalUpgradeDiff = model; return this; }
    public SsaSynthesizer WithReferenceUpgradePairs(IReadOnlyList<(SsaCard Base, SsaCard Upgraded)> pairs) { _supplementUpgradePairs = pairs; return this; }

    private SsaUpgradeDiffModel BuildDefaultUpgradeDiff(IEnumerable<SsaCard> cards)
    {
        var reviewed = new Dictionary<string, (SsaCard Base, SsaCard Upgraded)>(StringComparer.Ordinal);
        foreach (var pair in _supplementUpgradePairs ?? [])
            reviewed[pair.Base.Shell.Id] = pair;
        var unreviewed = new List<SsaCard>();
        foreach (var card in cards)
        {
            if (reviewed.ContainsKey(card.Shell.Id)) continue;
            if (VanillaCatalogRegistry.TryGetReviewedUpgrade(card, out var upgraded))
                reviewed.Add(card.Shell.Id, (card, upgraded));
            else
                unreviewed.Add(card);
        }
        var model = SsaUpgradeDiffModel.LearnFromCorpus(unreviewed, _upgrader);
        model.IngestPairs(reviewed.Values);
        return model;
    }
    private double _activeTemperature = 1.0;
    private string? _overrideCharacterId;
    private string? EffectiveCharacterId => _overrideCharacterId ?? characterId;

    private IReadOnlyList<SsaCard> GetReferenceCards(SynthesisFreedomMode mode, out string? strictCharacterId)
    {
        strictCharacterId = null;
        if (mode == SynthesisFreedomMode.FreeChaos || EffectiveCharacterId is not { } id)
            return registry.AllReferenceCards is { Count: > 0 } all ? all : VanillaCatalogRegistry.SynthesisEntries.Select(e => e.Card).ToArray();
        if (registry.TryGetReferenceCatalog(id, out var local)) return local;
        if (VanillaCatalogRegistry.GetByCharacter(id) is { Count: > 0 } native) return native;
        strictCharacterId = id;
        // A character without a corpus uses the neutral/allowed subset of the base game.
        return VanillaCatalogRegistry.SynthesisEntries.Select(entry => entry.Card).ToArray();
    }

    /// <summary>
    /// Pure 100% corpus-driven pool synthesis: extracts closed Def-Use SSA clauses & event containers
    /// directly from <paramref name="corpusCards"/> (vanilla or 3rd-party mod catalogs) and synthesizes
    /// cards purely via temperature-scaled corpus transitions + PoolCoherenceState + 3-horizon budget envelope,
    /// requiring ZERO handwritten recipes or manual weights.
    /// </summary>
    public GeneratedPoolReport GeneratePoolFromCorpus(
        IReadOnlyList<ShellSpec> shellPlan,
        IEnumerable<SsaCard> corpusCards,
        double temperature = 1.0,
        bool balanced = true,
        SynthesisFreedomMode freedomMode = SynthesisFreedomMode.FreeChaos)
    {
        var refList = corpusCards.Where(card => !card.Shell.ExcludeFromSynthesis).ToArray();
        var cfg = CharacterFrequencyConfig.Default with
        {
            FreedomMode = freedomMode,
            StrictAllowlists = false,
            SamplingTemperature = temperature,
            UseCorpusClauseSynthesis = true
        };
        var tracker = SsaFrequencyTracker.FromSsaCards(refList, registry, characterId: EffectiveCharacterId, frequencyConfig: cfg);
        return GenerateWithReferences(shellPlan, tracker, balanced, refList, temperature: Math.Clamp(temperature, 0.25, 3.0));
    }
    private readonly HashSet<string> _seenSignatures = new(StringComparer.Ordinal);
    private readonly SsaBudgetEnvelope _budget = new(costModel);
    private readonly SsaUpgradeRewriter _upgrader = new(registry, costModel);
    private int _varCounter;

    private string Fresh(string prefix) => $"%{prefix}_{_varCounter++}";

    public SsaCard SynthesizeValidCard(CardType cardType, CardRarity rarity, int cost)
    {
        var corpusCards = GetReferenceCards(frequency?.FreedomMode ?? SynthesisFreedomMode.VanillaCurated, out var strictCharacterId);
        var tracker = SsaFrequencyTracker.FromSsaCards(corpusCards, registry, characterId: EffectiveCharacterId, frequencyConfig: frequency);
        var ownsBank = _activeClauseBank is null;
        if (ownsBank)
        {
            var isChaos = tracker.FreedomMode == SynthesisFreedomMode.FreeChaos;
            _activeClauseBank = SsaCorpusClauseBank.BuildFrom(corpusCards, registry, strictCharacterId);
            _activeCorpus = _activeClauseBank.CorpusModel;
            _activeUpgradeDiff = _externalUpgradeDiff ?? BuildDefaultUpgradeDiff(corpusCards);
            _activeTemperature = (frequency?.SamplingTemperature is > 0.0) ? frequency.SamplingTemperature : (isChaos ? 1.45 : 0.65);
        }
        try
        {
            return SynthesizeWithPolicy(cardType, rarity, cost, tracker, new PoolVarietyState(), balanced: true, out _, out _).BaseCard;
        }
        finally
        {
            if (ownsBank)
            {
                _activeClauseBank = null;
                _activeCorpus = null;
                _activeUpgradeDiff = null;
            }
        }
    }

    private string? ScopeCharacterId(SsaFrequencyTracker tracker) =>
        tracker.FreedomMode == SynthesisFreedomMode.FreeChaos ? null : EffectiveCharacterId;

    public GeneratedPoolReport GenerateCharacterPool(
        CharacterPoolProfile profile,
        IEnumerable<SsaCard>? referenceCards = null,
        bool balanced = true)
    {
        var prevCharId = _overrideCharacterId;
        _overrideCharacterId = profile.CharacterId;
        try
        {
            var freq = profile.Frequency ?? frequency;
            var freedomMode = freq?.FreedomMode ?? SynthesisFreedomMode.VanillaCurated;
            var plan = profile.BuildDetailedShellPlan(seed, freedomMode);
            return referenceCards is null
                ? GeneratePool(plan, balanced: balanced, frequencyConfig: freq)
                : GeneratePoolFromCards(plan, referenceCards, balanced: balanced, frequencyConfig: freq);
        }
        finally
        {
            _overrideCharacterId = prevCharId;
        }
    }

    public GeneratedPoolReport GeneratePool(
        IReadOnlyList<(CardRarity Rarity, CardType Type, int Cost)> shellPlan,
        IReadOnlyList<SsaCorpusEntry>? corpus = null,
        bool balanced = true,
        CharacterFrequencyConfig? frequencyConfig = null) =>
        GeneratePool(shellPlan.Select(s => new ShellSpec(s.Rarity, s.Type, s.Cost)).ToArray(), corpus, balanced, frequencyConfig);

    public GeneratedPoolReport GeneratePool(
        IReadOnlyList<ShellSpec> shellPlan,
        IReadOnlyList<SsaCorpusEntry>? corpus = null,
        bool balanced = true,
        CharacterFrequencyConfig? frequencyConfig = null)
    {
        var cfg = frequencyConfig ?? frequency;
        var references = GetReferenceCards(cfg?.FreedomMode ?? SynthesisFreedomMode.VanillaCurated, out var strictCharacterId);
        var tracker = corpus is null
            ? SsaFrequencyTracker.FromSsaCards(references, registry, characterId: EffectiveCharacterId, frequencyConfig: cfg)
            : new SsaFrequencyTracker(corpus, registry, EffectiveCharacterId, cfg);
        return GenerateWithReferences(shellPlan, tracker, balanced, references, strictCharacterId);
    }

    public GeneratedPoolReport GeneratePoolFromCards(
        IReadOnlyList<(CardRarity Rarity, CardType Type, int Cost)> shellPlan,
        IEnumerable<SsaCard> referenceCards,
        bool balanced = true,
        CharacterFrequencyConfig? frequencyConfig = null) =>
        GeneratePoolFromCards(shellPlan.Select(s => new ShellSpec(s.Rarity, s.Type, s.Cost)).ToArray(), referenceCards, balanced, frequencyConfig);

    public GeneratedPoolReport GeneratePoolFromCards(
        IReadOnlyList<ShellSpec> shellPlan,
        IEnumerable<SsaCard> referenceCards,
        bool balanced = true,
        CharacterFrequencyConfig? frequencyConfig = null)
    {
        var refList = referenceCards.Where(card => !card.Shell.ExcludeFromSynthesis).ToArray();
        var cfg = frequencyConfig ?? frequency;
        var isChaos = (cfg?.FreedomMode ?? SynthesisFreedomMode.VanillaCurated) == SynthesisFreedomMode.FreeChaos;
        var bankSource = isChaos
            ? refList.Concat(GetReferenceCards(SynthesisFreedomMode.FreeChaos, out _)).DistinctBy(c => c.Shell.Id, StringComparer.Ordinal)
            : refList;
        var bankCards = bankSource as IReadOnlyList<SsaCard> ?? bankSource.ToArray();
        var tracker = SsaFrequencyTracker.FromSsaCards(refList, registry, characterId: EffectiveCharacterId, frequencyConfig: cfg);
        return GenerateWithReferences(shellPlan, tracker, balanced, bankCards);
    }

    private GeneratedPoolReport GenerateWithReferences(IReadOnlyList<ShellSpec> shellPlan, SsaFrequencyTracker tracker,
        bool balanced, IReadOnlyList<SsaCard> references, string? strictCharacterId = null, double? temperature = null)
    {
        var isChaos = tracker.FreedomMode == SynthesisFreedomMode.FreeChaos;
        try
        {
            _activeClauseBank = SsaCorpusClauseBank.BuildFrom(references, registry, strictCharacterId);
            if (isChaos) _activeClauseBank.PreferredCharacterId = EffectiveCharacterId;
            _activeCorpus = _activeClauseBank.CorpusModel;
            _activeUpgradeDiff = _externalUpgradeDiff ?? BuildDefaultUpgradeDiff(references);
            _activeTemperature = temperature ?? (tracker.Config.SamplingTemperature > 0
                ? tracker.Config.SamplingTemperature : isChaos ? 1.45 : 0.65);
            return GeneratePoolWithTracker(shellPlan, tracker, balanced);
        }
        finally
        {
            _activeCoherence = null;
            _activeClauseBank = null;
            _activeCorpus = null;
            _activeUpgradeDiff = null;
        }
    }

    private GeneratedPoolReport GeneratePoolWithTracker(
        IReadOnlyList<ShellSpec> shellPlan,
        SsaFrequencyTracker tracker,
        bool balanced)
    {
        var entries = new List<SynthesizedPoolEntry>(shellPlan.Count);
        var patternCounts = new Dictionary<SsaPatternKind, int>();
        var tokenProducers = new Dictionary<string, int>(StringComparer.Ordinal);
        var variety = new PoolVarietyState();
        var coherence = new PoolCoherenceState(registry);
        _activeCoherence = coherence;
        var inBudget = 0;

        foreach (var spec in shellPlan)
        {
            var entry = SynthesizeWithPolicy(spec, tracker, variety, balanced, out var pattern, out var curatedId);
            tracker.Observe(entry.BaseCard, pattern);
            RecordVarietyUsage(entry.BaseCard, variety, curatedId);
            coherence.Record(entry.BaseCard);
            entries.Add(entry);
            patternCounts[pattern] = patternCounts.GetValueOrDefault(pattern) + 1;
            CountProducedTokens(entry.BaseCard.Body, tokenProducers);
            CountProducedTokens(entry.BaseCard.Passives, tokenProducers);
            var norm = entry.BaseEvaluation.NormalizedValue;
            if (norm >= entry.TargetBudget.Min * 0.88 && norm <= entry.TargetBudget.Max * 1.12)
                inBudget++;
        }

        // Pass 3 Coherence Closure: repair any orphan demand tags (Demand > 0 && Supply == 0)
        // by swapping a low-synergy filler Skill slot with a clean budget-reconciled enabler card.
        var repairedOrphans = 0;
        if (coherence.GetOrphanTags().Count > 0)
        {
            var orphans = coherence.GetOrphanTags();
            foreach (var orphanTag in orphans)
            {
                if (repairedOrphans >= 6) break;
                var swapIdx = FindCoherenceSwapSlot(entries, coherence);
                if (swapIdx < 0) break;
                var slot = entries[swapIdx];
                if (TryBuildCoherenceEnablerEntry(orphanTag, slot, balanced, tracker.FreedomMode, out var enablerEntry))
                {
                    entries[swapIdx] = enablerEntry;
                    repairedOrphans++;
                    coherence = new PoolCoherenceState(registry);
                    foreach (var e in entries) coherence.Record(e.BaseCard);
                }
            }
        }
        return new GeneratedPoolReport(
            entries,
            inBudget,
            _seenSignatures.Count,
            tokenProducers,
            patternCounts,
            coherence.BuildReport(repairedOrphans));
    }

    private SynthesizedPoolEntry SynthesizeWithPolicy(
        CardType requestedType,
        CardRarity rarity,
        int baseCost,
        SsaFrequencyTracker tracker,
        PoolVarietyState variety,
        bool balanced,
        out SsaPatternKind chosenPattern,
        out string? chosenCuratedId) =>
        SynthesizeWithPolicy(new ShellSpec(rarity, requestedType, baseCost), tracker, variety, balanced, out chosenPattern, out chosenCuratedId);

    private SynthesizedPoolEntry SynthesizeWithPolicy(
        ShellSpec spec,
        SsaFrequencyTracker tracker,
        PoolVarietyState variety,
        bool balanced,
        out SsaPatternKind chosenPattern,
        out string? chosenCuratedId)
    {
        var requestedType = spec.Type;
        var rarity = spec.Rarity;
        var baseCost = spec.Cost;
        var isXCard = spec.HasEnergyCostX || spec.HasStarCostX;

        for (var attempt = 0; attempt < 512; attempt++)
        {
            _varCounter = 0;

            var bp = _activeClauseBank!.SynthesizeBlueprint(
                requestedType, rarity, baseCost, spec.HasEnergyCostX, spec.HasStarCostX,
                _rng, Fresh, _activeTemperature, _activeCoherence,
                registry: registry,
                allowCurseDownside: tracker.FreedomMode == SynthesisFreedomMode.FreeChaos, tracker: tracker, scopeCharacterId: ScopeCharacterId(tracker))
                ?? new SynthesisBlueprint([], []);
            var pattern = SsaCorpusClauseBank.InferPatternFromOps(bp.Body);
            if ((bp.Body.Count == 0 && bp.Passives.Count == 0) || SsaCorpusClauseBank.HasEmptyRequiredChildRegion(bp.Body) || SsaCorpusClauseBank.HasEmptyRequiredChildRegion(bp.Passives))
                continue;
            if (requestedType == CardType.Power && !bp.Body.Any(costModel.IsPersistentCombatOp))
                continue;

            var hasImmDmg = ContainsImmediateDamage(bp.Body);
            if (requestedType == CardType.Attack && !hasImmDmg) continue;
            if (requestedType == CardType.Skill && hasImmDmg) continue;
            var target = UsesSelectedEnemy(bp.Body) ? TargetMode.SingleEnemy : TargetMode.Other;
            var env = SsaCard.DefaultEnvironment(target);

            // Enforce per-pool uniqueness caps on bare fillers and signature build-around rules before budget checks.
            if (!isXCard && attempt < 420 && ViolatesPoolVarietyCap(requestedType, bp, variety))
                continue;

            var customKeywords = new List<string>();
            var templateCost = (bp.ForceUnplayable || spec.HasEnergyCostX) ? 0 : baseCost;
            if (!bp.ForceUnplayable)
            {
                foreach (var ck in registry.GetAllowedCustomKeywords(ScopeCharacterId(tracker)))
                {
                    var corpusCkw = _activeClauseBank?.EstimateCustomKeywordProbability(requestedType, ck.Id, _activeTemperature) ?? 0.0;
                    var kwProb = corpusCkw > 0.0
                        ? Math.Clamp(corpusCkw * Math.Max(0.5, tracker.KeywordWeight(ck.Id)), 0.0, 0.55)
                        : Math.Clamp(0.16 * tracker.KeywordWeight(ck.Id), 0.0, 0.85);
                    if (!SsaExtensionRegistry.IsAllowedForCharacter(ck.AllowedCharacters, EffectiveCharacterId))
                        kwProb *= 0.10;

                    if (!spec.HasEnergyCostX && _rng.NextDouble() < kwProb)
                    {
                        customKeywords.Add(ck.Id);
                        templateCost = Math.Max(templateCost, ck.MinEnergyCost);
                    }
                }
            }

            var keywords = SampleKeywords(requestedType, rarity, templateCost, bp, tracker, customKeywords, out var applySlyPostReconcile);
            if (isXCard || spec.StarCost > 0) applySlyPostReconcile = false;

            var shell = new CardShell($"gen_{seed}_{attempt}", "随机生成牌", "Generated Card",
                templateCost, requestedType, target, rarity, keywords, customKeywords,
                StarCost: spec.StarCost, HasStarCostX: spec.HasStarCostX, HasEnergyCostX: spec.HasEnergyCostX);
            var rawCard = new SsaCard(shell, env, SsaPrelude.FromShell(shell), SsaRegion.FromOps(bp.Passives.ToArray()), SsaRegion.FromOps(bp.Body.ToArray()));
            if (!SsaValidator.Validate(rawCard).IsValid) continue;

            var rawVal = costModel.Evaluate(rawCard).NormalizedValue;
            if (!_budget.TryReconcile(rawCard, balanced, out var reconciled))
                continue;

            if (applySlyPostReconcile)
            {
                var printedCost = templateCost + _rng.Next(1, 3);
                var slyShell = reconciled.Shell with
                {
                    Cost = printedCost,
                    Keywords = [.. reconciled.Shell.Keywords, CardKeyword.Sly]
                };
                reconciled = new SsaCard(slyShell, reconciled.EnvParameters, reconciled.Passives, reconciled.Body);
                if (!SsaValidator.Validate(reconciled).IsValid) continue;
            }

            if (SelectAdmittedUpgrade(reconciled, tracker.FreedomMode) is not { } upgrade)
                continue;

            var sig = SsaCanonicalizer.StructuralSignature(reconciled);
            if (_seenSignatures.Add(sig))
            {
                chosenPattern = pattern;
                chosenCuratedId = bp.CuratedId;
                var eval = costModel.Evaluate(reconciled);
                var range = SsaBudgetEnvelope.RangeFor(rarity, SsaBudgetEnvelope.EffectiveBudgetCost(reconciled, costModel), balanced);
                var trace = new SynthesisTrace(
                    bp.SourceCardIds ?? [],
                    bp.TraceSteps ?? [],
                    rawVal,
                    eval.NormalizedValue);
                return new SynthesizedPoolEntry(reconciled, upgrade.UpgradedCard, pattern, eval, range, trace);
            }
        }
        throw new InvalidOperationException($"Failed to synthesize a unique valid SSA card for {rarity}/{requestedType}.");
    }

    private List<CardKeyword> SampleKeywords(
        CardType type,
        CardRarity rarity,
        int templateCost,
        SynthesisBlueprint bp,
        SsaFrequencyTracker tracker,
        List<string> customKeywords,
        out bool applySlyPostReconcile)
    {
        applySlyPostReconcile = false;
        var keywords = new List<CardKeyword>();
        if (bp.ForceUnplayable)
        {
            keywords.Add(CardKeyword.Unplayable);
            return keywords;
        }

        var primaryKey = bp.Body.Count > 0 ? SsaCorpusModel.OpSemanticKey(bp.Body[0]) : null;
        double CorpusKwProb(CardKeyword kw) =>
            _activeClauseBank?.EstimateKeywordProbability(type, kw, primaryKey, _activeTemperature) ?? 0.0;

        if (bp.ForceExhaust && type != CardType.Power && !bp.ForbidExhaust)
        {
            keywords.Add(CardKeyword.Exhaust);
        }
        else if (type != CardType.Power && !bp.ForbidExhaust && tracker.KeywordWeight("exhaust") > 0.0)
        {
            var exhChance = CorpusKwProb(CardKeyword.Exhaust);
            if (exhChance > 0.0 && _rng.NextDouble() < exhChance * Math.Min(1.5, tracker.KeywordWeight("exhaust")))
                keywords.Add(CardKeyword.Exhaust);
        }

        if (bp.ForceRetain && type != CardType.Power)
        {
            keywords.Add(CardKeyword.Retain);
        }
        else if (type != CardType.Power && !bp.ForbidRetain && tracker.KeywordWeight("retain") > 0.0)
        {
            var retChance = CorpusKwProb(CardKeyword.Retain);
            if (retChance > 0.0 && _rng.NextDouble() < retChance * Math.Min(1.5, tracker.KeywordWeight("retain")))
                keywords.Add(CardKeyword.Retain);
        }

        if (!keywords.Contains(CardKeyword.Retain) && tracker.KeywordWeight("ethereal") > 0.0)
        {
            var ethChance = CorpusKwProb(CardKeyword.Ethereal);
            if (ethChance > 0.0 && _rng.NextDouble() < ethChance * Math.Min(1.5, tracker.KeywordWeight("ethereal")))
                keywords.Add(CardKeyword.Ethereal);
        }

        if (type != CardType.Attack && tracker.KeywordWeight("innate") > 0.0)
        {
            var innChance = CorpusKwProb(CardKeyword.Innate);
            if (innChance > 0.0 && _rng.NextDouble() < innChance * Math.Min(1.5, tracker.KeywordWeight("innate")))
                keywords.Add(CardKeyword.Innate);
        }

        // Model Sly cleanly as post-budget printed cost increase (+1/+2) on 0/1 template costs, driven by corpus Sly frequency.
        if (type != CardType.Power
            && rarity != CardRarity.Basic
            && templateCost is 0 or 1
            && customKeywords.Count == 0
            && !keywords.Contains(CardKeyword.Exhaust)
            && tracker.KeywordWeight("sly") > 0.0)
        {
            var slyChance = CorpusKwProb(CardKeyword.Sly);
            if (slyChance > 0.0 && _rng.NextDouble() < Math.Min(0.28, slyChance * Math.Min(1.5, tracker.KeywordWeight("sly"))))
                applySlyPostReconcile = true;
        }

        return keywords;
    }

    private bool ViolatesPoolVarietyCap(CardType type, SynthesisBlueprint bp, PoolVarietyState variety)
    {
        if (bp.Passives.Count == 0 && bp.Body.Count == 1)
        {
            if (type == CardType.Attack && bp.Body[0] is DealDamageOp { Hits: IntExpr.Const { Value: 1 }, FatalCountResult: null }
                && variety.BareDamageCount >= 2)
                return true;
            if (type == CardType.Skill && bp.Body[0] is GainBlockOp && variety.BareBlockCount >= 2)
                return true;
        }
        if (type == CardType.Power)
        {
            if (bp.Body.OfType<OnEventOp>().Any(ev => ev.StateSlots is { Count: > 0 } ss && ss.Any(s => s.Name is "counter" or "countdown")) && variety.StatefulGrowingPowerCount >= 2)
                return true;
            if (bp.Body.Any(op => op is ModifyCardCostRuleOp { MaxCount: null }) && variety.InfiniteCostRuleCount >= 1)
                return true;
            if (bp.Body.Any(op => op is ApplyRuleOp { RuleId: "retain_block_between_turns" }) && variety.RetainBlockRuleCount >= 1)
                return true;
            if (bp.Body.Any(op => op is TurnCardMultiplierOp) && variety.TurnCardMultCount >= 2)
                return true;
            if (bp.Body.Any(op => op is DamageMultiplierRuleOp) && variety.DamageMultRuleCount >= 2)
                return true;
            if (bp.Body.Count == 1 && bp.Body[0] is OnEventOp { StateSlots: null or { Count: 0 } } soleEv
                && variety.SingleEventPowerCounts.GetValueOrDefault(soleEv.EventId) >= 2)
                return true;
        }
        if (ContainsResourceGain(bp.Body, "arrow_slot") && variety.ArrowSlotCount >= 3)
            return true;
        if (ContainsCurseToken(bp.Body, registry) && variety.CurseCount >= 2)
            return true;
        if (ContainsOstyAttack(bp.Body) && variety.OstyAttackCount >= 5)
            return true;
        return false;
    }

    private void RecordVarietyUsage(SsaCard card, PoolVarietyState variety, string? curatedId = null)
    {
        if (curatedId is not null)
            variety.CuratedIdCounts[curatedId] = variety.CuratedIdCounts.GetValueOrDefault(curatedId) + 1;
        var ops = card.Body.Operations;
        if (ContainsCurseToken(ops, registry))
            variety.CurseCount++;
        if (ContainsOstyAttack(ops))
            variety.OstyAttackCount++;
        if (card.Passives.Operations.Count == 0 && ops.Count == 1)
        {
            if (card.Shell.Type == CardType.Attack && ops[0] is DealDamageOp { Hits: IntExpr.Const { Value: 1 }, FatalCountResult: null })
                variety.BareDamageCount++;
            if (card.Shell.Type == CardType.Skill && ops[0] is GainBlockOp)
                variety.BareBlockCount++;
        }
        if (card.Shell.Type == CardType.Power)
        {
            if (ops.OfType<OnEventOp>().Any(ev => ev.StateSlots is { Count: > 0 } ss && ss.Any(s => s.Name is "counter" or "countdown")))
                variety.StatefulGrowingPowerCount++;
            if (ops.Any(op => op is ModifyCardCostRuleOp { MaxCount: null }))
                variety.InfiniteCostRuleCount++;
            if (ops.Any(op => op is ApplyRuleOp { RuleId: "retain_block_between_turns" }))
                variety.RetainBlockRuleCount++;
            if (ops.Any(op => op is TurnCardMultiplierOp))
                variety.TurnCardMultCount++;
            if (ops.Any(op => op is DamageMultiplierRuleOp))
                variety.DamageMultRuleCount++;
            if (ops.Count == 1 && ops[0] is OnEventOp { StateSlots: null or { Count: 0 } } soleEv)
                variety.SingleEventPowerCounts[soleEv.EventId] = variety.SingleEventPowerCounts.GetValueOrDefault(soleEv.EventId) + 1;
        }
        if (ContainsResourceGain(ops, "arrow_slot") || ContainsResourceGain(card.Passives.Operations, "arrow_slot"))
            variety.ArrowSlotCount++;
    }

    private static bool ContainsResourceGain(IEnumerable<SsaOp> ops, string resourceId) =>
        ops.Any(op =>
            (op is GainResourceOp gr && string.Equals(gr.ResourceId, resourceId, StringComparison.Ordinal))
            || op.ChildRegions().Any(r => ContainsResourceGain(r.Region.Operations, resourceId)));

    private static bool ContainsOstyAttack(IEnumerable<SsaOp> ops) =>
        ops.Any(op =>
            (op is CustomOp cu && cu.Namespace == "sts2" && cu.Opcode == "vanilla_dmg_op"
             && cu.SymbolArgs.GetValueOrDefault("id") is "osty_damage" or "osty_all_damage")
            || op.ChildRegions().Any(r => ContainsOstyAttack(r.Region.Operations)));

    private static bool ContainsCurseToken(IEnumerable<SsaOp> ops, SsaExtensionRegistry registry) =>
        ops.Any(op =>
            (op is InstantiateTokenOp tk
             && registry.Tokens.TryGetValue(tk.TokenId, out var desc)
             && desc.Category == DerivedCardCategory.Curse)
            || op.ChildRegions().Any(r => ContainsCurseToken(r.Region.Operations, registry)));

    private static void CountProducedTokens(SsaRegion region, Dictionary<string, int> counts)
    {
        foreach (var op in region.Operations)
        {
            if (op is InstantiateTokenOp tk)
                counts[tk.TokenId] = counts.GetValueOrDefault(tk.TokenId) + 1;
            foreach (var (_, child) in op.ChildRegions())
                CountProducedTokens(child, counts);
        }
    }

    private bool ContainsImmediateDamage(IReadOnlyList<SsaOp> ops) =>
        ops.Any(op => (op is DealDamageOp d && !d.TargetsOwner())
            || (op is CustomOp cu && registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var ch) && ch.ProducesImmediateDamageFor(cu))
            || (op is CustomOp cu2 && cu2.Regions is { Count: > 0 } && cu2.Regions.Values.Any(r => ContainsImmediateDamage(r.Operations)))
            || (op is IfOp ifOp && (ContainsImmediateDamage(ifOp.Then.Operations) || (ifOp.Else is not null && ContainsImmediateDamage(ifOp.Else.Operations))))
            || (op is RepeatOp rep && ContainsImmediateDamage(rep.Body.Operations))
            || (op is ForEachOp fe && ContainsImmediateDamage(fe.Body.Operations))
            || (op is CallSnippetOp cs && cs.ChildRegions().Any(r => ContainsImmediateDamage(r.Region.Operations))));

    private static bool UsesSelectedEnemy(IReadOnlyList<SsaOp> ops) =>
        ops.Any(op => op.ReferencedValues().Any(v => v.Name == "%target")
            || op.ChildRegions().Any(r => UsesSelectedEnemy(r.Region.Operations)));

    private int FindCoherenceSwapSlot(List<SynthesizedPoolEntry> entries, PoolCoherenceState coherence)
    {
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var c = entries[i].BaseCard;
            if (c.Shell.Type != CardType.Skill || c.Shell.Rarity > CardRarity.Uncommon) continue;
            if (c.Shell.HasEnergyCostX || c.Shell.HasStarCostX || c.Shell.StarCost > 0) continue;
            if (c.Passives.Operations.Count > 0) continue;
            var tags = SsaCoherenceAnalyzer.Analyze(c, registry);
            // Only replace cards that do not uniquely supply another demanded tag
            var isSoleSupplier = tags.Provides.Any(t => coherence.Demand.GetValueOrDefault(t) > 0 && coherence.Supply.GetValueOrDefault(t) <= 1);
            if (!isSoleSupplier && tags.Requires.Count == 0)
                return i;
        }
        return -1;
    }

    private UpgradeCandidate? SelectAdmittedUpgrade(SsaCard card, SynthesisFreedomMode mode)
    {
        var characterId = EffectiveCharacterId;
        if (!registry.AcceptsSynthesisCandidate(characterId, mode, card))
            return null;
        return _upgrader.GenerateCandidates(card, _activeUpgradeDiff).FirstOrDefault(upgrade =>
            registry.AcceptsSynthesisCandidate(characterId, mode, upgrade.UpgradedCard, card));
    }

    private bool TryBuildCoherenceEnablerEntry(
        string orphanTag,
        SynthesizedPoolEntry templateSlot,
        bool balanced,
        SynthesisFreedomMode mode,
        out SynthesizedPoolEntry enablerEntry)
    {
        enablerEntry = templateSlot;
        var player = new TargetExpr.PlayerSelf();
        var env = SsaCard.DefaultEnvironment(TargetMode.Other);
        var cost = Math.Clamp(templateSlot.BaseCard.Shell.Cost, 0, 2);
        var rarity = templateSlot.BaseCard.Shell.Rarity;
        var ops = new List<SsaOp>();
        var kws = new List<CardKeyword>();
        var customKws = new List<string>();

        if (registry.CoherenceEnablers.TryGetValue(orphanTag, out var customEnabler))
        {
            var customOps = customEnabler(orphanTag, cost, player, Fresh);
            if (customOps is not { Count: > 0 }) return false;
            ops.AddRange(customOps);
        }
        else if (orphanTag.StartsWith("token:", StringComparison.Ordinal))
        {
            var tokId = orphanTag["token:".Length..];
            if (tokId == "status") tokId = "burn";
            if (!registry.Tokens.ContainsKey(tokId)) return false;
            var bag = new SsaValue(Fresh("coh_tk"), SsaType.CardBag);
            ops.Add(new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 4 : 7), DamageProps.Powered));
            ops.Add(new InstantiateTokenOp(tokId, null, false, new IntExpr.Const(tokId == "burn" ? 1 : 2), bag));
            ops.Add(new MoveCardsOp(bag, tokId == "burn" ? ZoneId.Discard : ZoneId.Hand));
        }
        else if (orphanTag.StartsWith("orb:", StringComparison.Ordinal))
        {
            var orbId = orphanTag == "orb:any" ? "lightning" : orphanTag["orb:".Length..];
            if (!registry.Orbs.ContainsKey(orbId)) orbId = "lightning";
            ops.Add(new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 4 : 6), DamageProps.Powered));
            ops.Add(new ChannelOrbOp(orbId, new IntExpr.Const(1)));
        }
        else if (orphanTag == "resource:star")
        {
            ops.Add(new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 4 : 6), DamageProps.Powered));
            ops.Add(new GainResourceOp("star", new IntExpr.Const(2)));
        }
        else if (orphanTag == "mechanic:exhaust")
        {
            var sel = new SsaValue(Fresh("coh_ex"), SsaType.CardBag);
            ops.Add(new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 5 : 8), DamageProps.Powered));
            ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1, false), "any", sel));
            ops.Add(new ExhaustCardsOp(sel));
        }
        else if (orphanTag == "mechanic:discard")
        {
            var sel = new SsaValue(Fresh("coh_di"), SsaType.CardBag);
            ops.Add(new DrawCardsOp(new IntExpr.Const(2)));
            ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1, false), "any", sel));
            ops.Add(new DiscardCardsOp(sel));
        }
        else if (orphanTag == "keyword:ethereal")
        {
            kws.Add(CardKeyword.Ethereal);
            ops.Add(new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 6 : 10), DamageProps.Powered));
        }
        else if (orphanTag == "mechanic:osty")
        {
            ops.Add(new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 4 : 6), DamageProps.Powered));
            ops.Add(new GainResourceOp("osty_summon", new IntExpr.Const(3)));
        }
        else if (orphanTag == "mechanic:melody")
        {
            customKws.Add("wah");
            ops.Add(new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 5 : 8), DamageProps.Powered));
        }
        else if (orphanTag == "resource:forge")
        {
            ops.Add(new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 4 : 6), DamageProps.Powered));
            ops.Add(new GainResourceOp("forge", new IntExpr.Const(5)));
        }
        else if (orphanTag.StartsWith("resource:", StringComparison.Ordinal))
        {
            var resId = orphanTag["resource:".Length..];
            if (!registry.Resources.ContainsKey(resId)) return false;
            ops.Add(new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 4 : 6), DamageProps.Powered));
            ops.Add(new GainResourceOp(resId, new IntExpr.Const(2)));
        }
        else if (orphanTag == "mechanic:arrow")
        {
            ops.Add(new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 4 : 6), DamageProps.Powered));
            ops.Add(new GainResourceOp("arrow_slot", new IntExpr.Const(1)));
        }
        else if (orphanTag.StartsWith("power:", StringComparison.Ordinal))
        {
            var pwrId = orphanTag["power:".Length..];
            if (!registry.Powers.TryGetValue(pwrId, out var pd) || !pd.AllowInSynthesis) return false;
            var tgt = pd.IsDebuff
                ? (TargetExpr)new TargetExpr.AllEnemies(env.First(v => v.Name == "%all_enemies"))
                : player;
            ops.Add(new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 4 : 6), DamageProps.Powered));
            ops.Add(new ModifyPowerOp(tgt, pwrId, new IntExpr.Const(Math.Min(pd.IsDebuff ? 3 : 1, pd.MaxGeneratedStacks ?? int.MaxValue))));
        }
        else
        {
            return false;
        }

        var shell = new CardShell(
            templateSlot.BaseCard.Shell.Id,
            templateSlot.BaseCard.Shell.ChineseTitle,
            templateSlot.BaseCard.Shell.EnglishTitle,
            cost, CardType.Skill, TargetMode.Other, rarity, kws, customKws);
        var raw = new SsaCard(shell, env, SsaPrelude.FromShell(shell), SsaRegion.FromOps(), SsaRegion.FromOps(ops.ToArray()));
        if (!SsaValidator.Validate(raw).IsValid) return false;
        if (!_budget.TryReconcile(raw, balanced, out var reconciled))
            reconciled = raw;
        if (SelectAdmittedUpgrade(reconciled, mode) is not { } upgrade)
            return false;
        var eval = costModel.Evaluate(reconciled);
        var range = SsaBudgetEnvelope.RangeFor(rarity, SsaBudgetEnvelope.EffectiveBudgetCost(reconciled, costModel), balanced);
        enablerEntry = new SynthesizedPoolEntry(reconciled, upgrade.UpgradedCard, SsaPatternKind.Direct, eval, range);
        return true;
    }

}
