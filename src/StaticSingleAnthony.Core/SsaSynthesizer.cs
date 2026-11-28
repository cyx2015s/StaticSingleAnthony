using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record SynthesizedPoolEntry(
    SsaCard BaseCard,
    SsaCard UpgradedCard,
    SsaPatternKind Pattern,
    CostEvaluation BaseEvaluation,
    BudgetRange TargetBudget);

public sealed record GeneratedPoolReport(
    IReadOnlyList<SynthesizedPoolEntry> Entries,
    int InBudgetCount,
    int UniqueSignaturesCount,
    IReadOnlyDictionary<string, int> TokenProducerCounts,
    IReadOnlyDictionary<SsaPatternKind, int> PatternCounts,
    PoolCoherenceReport? Coherence = null);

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
    private double _activeTemperature = 1.0;
    private string? _overrideCharacterId;
    private string? EffectiveCharacterId => _overrideCharacterId ?? characterId;

    private static readonly Lazy<IReadOnlyList<SsaCard>> AllVanillaCardsCache = new(() =>
        IroncladCatalog.BuildAll()
            .Concat(SilentCatalog.BuildAll())
            .Concat(DefectCatalog.BuildAll())
            .Concat(NecrobinderCatalog.BuildAll())
            .Concat(RegentCatalog.BuildAll())
            .Concat(FoolCatalog.BuildAll())
            .Concat(ColorlessCatalog.BuildAll())
            .ToArray());

    private static IReadOnlyList<SsaCard> GetVanillaCatalogForCharacter(string? charId) => charId?.ToLowerInvariant() switch
    {
        "ironclad" => IroncladCatalog.BuildAll(),
        "silent" => SilentCatalog.BuildAll(),
        "defect" => DefectCatalog.BuildAll(),
        "necrobinder" => NecrobinderCatalog.BuildAll(),
        "regent" => RegentCatalog.BuildAll(),
        "fool" => FoolCatalog.BuildAll(),
        "colorless" => ColorlessCatalog.BuildAll(),
        _ => AllVanillaCardsCache.Value
    };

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
        var refList = corpusCards as IReadOnlyList<SsaCard> ?? corpusCards.ToArray();
        var cfg = CharacterFrequencyConfig.Default with
        {
            FreedomMode = freedomMode,
            StrictAllowlists = false,
            SamplingTemperature = temperature,
            UseCorpusClauseSynthesis = true
        };
        _activeClauseBank = SsaCorpusClauseBank.BuildFrom(refList, registry);
        _activeCorpus = _activeClauseBank.CorpusModel;
        _activeTemperature = Math.Clamp(temperature, 0.25, 3.0);
        try
        {
            return GeneratePoolWithTracker(shellPlan,
                SsaFrequencyTracker.FromSsaCards(refList, registry, characterId: characterId, frequencyConfig: cfg),
                balanced);
        }
        finally
        {
            _activeClauseBank = null;
            _activeCorpus = null;
        }
    }
    private readonly HashSet<string> _seenSignatures = new(StringComparer.Ordinal);
    private readonly SsaBudgetEnvelope _budget = new(costModel);
    private readonly SsaUpgradeRewriter _upgrader = new(registry, costModel);
    private int _varCounter;

    private string Fresh(string prefix) => $"%{prefix}_{_varCounter++}";

    public SsaCard SynthesizeValidCard(CardType cardType, CardRarity rarity, int cost)
    {
        var tracker = new SsaFrequencyTracker(SsaFrequencyTracker.BuildDefaultSeedCorpus(), registry, characterId, frequency);
        var ownsBank = _activeClauseBank is null;
        if (ownsBank)
        {
            var isChaos = tracker.FreedomMode == SynthesisFreedomMode.FreeChaos;
            var corpusCards = isChaos ? AllVanillaCardsCache.Value : GetVanillaCatalogForCharacter(characterId);
            _activeClauseBank = SsaCorpusClauseBank.BuildFrom(corpusCards, registry);
            _activeCorpus = _activeClauseBank.CorpusModel;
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
        CharacterFrequencyConfig? frequencyConfig = null) =>
        GeneratePoolWithTracker(shellPlan,
            new SsaFrequencyTracker(corpus ?? SsaFrequencyTracker.BuildDefaultSeedCorpus(), registry, characterId, frequencyConfig ?? frequency),
            balanced);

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
        var refList = referenceCards as IReadOnlyList<SsaCard> ?? referenceCards.ToArray();
        var cfg = frequencyConfig ?? frequency;
        var isChaos = (cfg?.FreedomMode ?? SynthesisFreedomMode.VanillaCurated) == SynthesisFreedomMode.FreeChaos;
        var bankSource = isChaos ? AllVanillaCardsCache.Value.Concat(refList) : refList;
        _activeClauseBank = SsaCorpusClauseBank.BuildFrom(bankSource, registry);
        _activeCorpus = _activeClauseBank.CorpusModel;
        _activeTemperature = (cfg?.SamplingTemperature is > 0.0) ? cfg.SamplingTemperature : (isChaos ? 1.45 : 0.65);
        try
        {
            return GeneratePoolWithTracker(shellPlan,
                SsaFrequencyTracker.FromSsaCards(refList, registry, characterId: characterId, frequencyConfig: cfg),
                balanced);
        }
        finally
        {
            _activeClauseBank = null;
            _activeCorpus = null;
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
        var ownsClauseBank = false;
        if (_activeClauseBank is null)
        {
            var isChaos = tracker.FreedomMode == SynthesisFreedomMode.FreeChaos;
            var effChar = EffectiveCharacterId;
            var isKnownVanilla = effChar?.ToLowerInvariant() is "ironclad" or "silent" or "defect" or "necrobinder" or "regent" or "fool" or "colorless";
            var corpusSource = isChaos ? AllVanillaCardsCache.Value : GetVanillaCatalogForCharacter(effChar);
            var strictChar = (!isChaos && !isKnownVanilla && effChar is not null) ? effChar : null;
            _activeClauseBank = SsaCorpusClauseBank.BuildFrom(corpusSource, registry, strictCharacterId: strictChar);
            _activeCorpus ??= _activeClauseBank.CorpusModel;
            _activeTemperature = (frequency?.SamplingTemperature is > 0.0) ? frequency.SamplingTemperature : (isChaos ? 1.45 : 0.65);
            ownsClauseBank = true;
        }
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
                if (TryBuildCoherenceEnablerEntry(orphanTag, slot, balanced, out var enablerEntry))
                {
                    entries[swapIdx] = enablerEntry;
                    repairedOrphans++;
                    coherence = new PoolCoherenceState(registry);
                    foreach (var e in entries) coherence.Record(e.BaseCard);
                }
            }
        }
        _activeCoherence = null;
        if (ownsClauseBank)
        {
            _activeClauseBank = null;
            _activeCorpus = null;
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
            var pattern = isXCard ? SsaPatternKind.RepeatOrRatio : PickPattern(rarity, requestedType, tracker);
            var singleEnv = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
            var player = new TargetExpr.PlayerSelf();
            var allEnemies = new TargetExpr.AllEnemies(singleEnv.First(v => v.Name == "%all_enemies"));
            var enemyTarget = new TargetExpr.SelectedEnemy(singleEnv.First(v => v.Name == "%target"));

            SynthesisBlueprint? extBp = null;
            if (registry.CuratedRecipes.Count > 0 && attempt < 64)
            {
                var extCtx = new SsaSynthesisContext(registry, tracker, _rng, EffectiveCharacterId, rarity, requestedType, baseCost,
                    player, allEnemies, enemyTarget, singleEnv, Fresh, spec.StarCost, spec.HasEnergyCostX, spec.HasStarCostX);
                var eligible = registry.CuratedRecipes.Where(r =>
                    r.Type == requestedType && r.MinRarity <= rarity
                    && baseCost >= r.MinCost && baseCost <= r.MaxCost
                    && variety.CuratedIdCounts.GetValueOrDefault(r.Id) < r.MaxPerPool
                    && (r.Eligible is null || r.Eligible(extCtx))).ToList();
                if (eligible.Count > 0)
                {
                    var picked = eligible[_rng.Next(eligible.Count)];
                    var lowered = picked.Lower(extCtx); if (lowered is not null) extBp = lowered with { CuratedId = picked.Id };
                }
            }
            var bp = extBp ?? (_activeClauseBank!.SynthesizeBlueprint(
                requestedType, rarity, baseCost, spec.HasEnergyCostX, spec.HasStarCostX,
                _rng, Fresh, _activeTemperature, _activeCoherence,
                registry: registry,
                allowCurseDownside: tracker.FreedomMode == SynthesisFreedomMode.FreeChaos, tracker: tracker)
                ?? new SynthesisBlueprint([], []));
            pattern = SsaCorpusClauseBank.InferPatternFromOps(bp.Body);
            if (bp.Body.Count == 0 && bp.Passives.Count == 0)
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
                    var kwProb = Math.Clamp(0.16 * tracker.KeywordWeight(ck.Id), 0.0, 0.85);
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

            var upgrades = _upgrader.GenerateCandidates(reconciled);
            if (upgrades.Count == 0) continue;

            var sig = SsaCanonicalizer.StructuralSignature(reconciled);
            if (_seenSignatures.Add(sig))
            {
                chosenPattern = pattern;
                chosenCuratedId = bp.CuratedId;
                var eval = costModel.Evaluate(reconciled);
                var range = SsaBudgetEnvelope.RangeFor(rarity, SsaBudgetEnvelope.EffectiveBudgetCost(reconciled, costModel), balanced);
                return new SynthesizedPoolEntry(reconciled, upgrades[0].UpgradedCard, pattern, eval, range);
            }
        }
        throw new InvalidOperationException($"Failed to synthesize a unique valid SSA card for {rarity}/{requestedType}.");
    }

    private SynthesisBlueprint BuildXCostFallbackBlueprint(SsaSynthesisContext c)
    {
        var xExpr = c.HasStarCostX ? new IntExpr.Var(SsaPrelude.StarXValue) : new IntExpr.Var(SsaPrelude.EnergyXValue);
        if (c.CardType == CardType.Attack)
        {
            var tgt = c.EnemyTarget;
            if (c.HasEnergyCostX && c.Rarity >= CardRarity.Rare && _rng.Next(3) == 0)
            {
                var xCond = new SsaValue(c.Fresh("xc"), SsaType.Bool);
                var xDbl = new SsaValue(c.Fresh("xd"), SsaType.Int);
                var xEff = new SsaValue(c.Fresh("xe"), SsaType.Int);
                return new([
                    new CompareIntOp(new IntExpr.Var(SsaPrelude.EnergyXValue), CompareOp.GreaterOrEqual, new IntExpr.Const(4, false), xCond),
                    new IfOp(xCond,
                        Then: SsaRegion.FromOps(
                            new RatioScaleOp(SsaPrelude.EnergyXValue, 2, 1, xDbl, UpgradableMultiplier: false, UpgradableDivisor: false),
                            new YieldOp(xDbl)),
                        Else: SsaRegion.FromOps(new YieldOp(SsaPrelude.EnergyXValue)),
                        Result: xEff),
                    new DealDamageOp(tgt, new IntExpr.Const(7), new IntExpr.Var(xEff), DamageProps.Powered)
                ], []);
            }
            var baseDmg = c.HasStarCostX ? _rng.Next(4, 7) : (tgt is TargetExpr.AllEnemies ? _rng.Next(4, 7) : _rng.Next(7, 10));
            return new([new DealDamageOp(tgt, new IntExpr.Const(baseDmg), xExpr, DamageProps.Powered)], []);
        }
        var blkPer = c.HasStarCostX ? _rng.Next(3, 6) : _rng.Next(7, 10);
        return new([new RepeatOp(xExpr, SsaRegion.FromOps(new GainBlockOp(c.Player, new IntExpr.Const(blkPer), DamageProps.Powered)))], []);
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

        if (bp.ForceExhaust && type != CardType.Power && !bp.ForbidExhaust)
        {
            keywords.Add(CardKeyword.Exhaust);
        }
        else if (type != CardType.Power && !bp.ForbidExhaust)
        {
            var exhChance = type == CardType.Skill
                ? (templateCost >= 1 ? 0.14 : 0.06)
                : (rarity >= CardRarity.Uncommon ? 0.08 : 0.0);
            if (_rng.NextDouble() < exhChance * tracker.KeywordWeight("exhaust"))
                keywords.Add(CardKeyword.Exhaust);
        }

        if (bp.ForceRetain && type != CardType.Power)
        {
            keywords.Add(CardKeyword.Retain);
        }
        else if (type != CardType.Power && !bp.ForbidRetain)
        {
            var retChance = templateCost == 0 ? 0.02 : 0.08;
            if (_rng.NextDouble() < retChance * tracker.KeywordWeight("retain"))
                keywords.Add(CardKeyword.Retain);
        }

        if (type != CardType.Power && !bp.ForbidRetain
            && !keywords.Contains(CardKeyword.Retain)
            && !keywords.Contains(CardKeyword.Ethereal)
            && tracker.KeywordWeight("retain") > 0.0
            && _rng.NextDouble() < 0.05 * tracker.KeywordWeight("retain"))
        {
            keywords.Add(CardKeyword.Retain);
        }

        if (!keywords.Contains(CardKeyword.Retain)
            && tracker.KeywordWeight("ethereal") > 0.0
            && _rng.NextDouble() < (rarity >= CardRarity.Uncommon ? 0.06 : 0.03) * tracker.KeywordWeight("ethereal"))
        {
            keywords.Add(CardKeyword.Ethereal);
        }

        if (type != CardType.Attack && tracker.KeywordWeight("innate") > 0.0
            && _rng.NextDouble() < 0.05 * tracker.KeywordWeight("innate"))
        {
            keywords.Add(CardKeyword.Innate);
        }

        // Model Sly cleanly as AA's post-budget printed cost increase (+1/+2) on 0/1 template costs.
        var slyW = tracker.KeywordWeight("sly");
        if (type != CardType.Power
            && rarity != CardRarity.Basic
            && templateCost is 0 or 1
            && customKeywords.Count == 0
            && !keywords.Contains(CardKeyword.Exhaust)
            && slyW >= 1.5
            && _rng.NextDouble() < Math.Min(0.28, 0.08 * slyW))
        {
            applySlyPostReconcile = true;
        }

        return keywords;
    }

    private SynthesisBlueprint BuildBlueprint(
        SsaPatternKind pattern,
        CardType cardType,
        CardRarity rarity,
        int baseCost,
        TargetExpr player,
        TargetExpr allEnemies,
        TargetExpr enemyTarget,
        IReadOnlyList<SsaValue> env,
        SsaFrequencyTracker tracker,
        PoolVarietyState variety)
    {
        if (cardType == CardType.Power)
            return BuildPowerBlueprint(rarity, baseCost, player, allEnemies, tracker, variety);

        if (pattern == SsaPatternKind.EventTrigger)
            return BuildEventTriggerCardBlueprint(cardType, player, allEnemies, enemyTarget, tracker);

        if (pattern == SsaPatternKind.ExhaustForEach)
            return BuildExhaustForEachBlueprint(cardType, player, allEnemies, enemyTarget, tracker);

        if (pattern == SsaPatternKind.ResourceIfElse)
            return BuildResourceIfElseBlueprint(cardType, player, allEnemies, enemyTarget, tracker);

        if (pattern == SsaPatternKind.RepeatOrRatio)
            return BuildRepeatOrRatioBlueprint(cardType, player, allEnemies, enemyTarget, tracker);

        return cardType == CardType.Attack
            ? BuildDirectAttackBlueprint(rarity, baseCost, player, allEnemies, enemyTarget, env, tracker)
            : BuildDirectSkillBlueprint(rarity, baseCost, player, allEnemies, enemyTarget, tracker);
    }

    private SynthesisBlueprint BuildPowerBlueprint(
        CardRarity rarity,
        int baseCost,
        TargetExpr player,
        TargetExpr allEnemies,
        SsaFrequencyTracker tracker,
        PoolVarietyState variety)
    {
        var roll = _rng.Next(100);

        // 1. Controlled InstancedStateful growing/countdown Powers (restricted to Colorless in Standard mode, or FreeChaos).
        var isColorless = string.Equals(characterId, "colorless", StringComparison.OrdinalIgnoreCase);
        var isFreeChaos = tracker.FreedomMode == SynthesisFreedomMode.FreeChaos;
        var allowStateful = (isColorless || isFreeChaos)
            && (variety.StatefulGrowingPowerCount < 2 || (isColorless && variety.StatefulGrowingPowerCount == 0));
        if (allowStateful && roll < 14)
        {
            if (_rng.Next(4) == 0 && rarity >= CardRarity.Rare && baseCost >= 2)
            {
                // Countdown bomb: after N turns deal AOE damage & remove self
                var turnsLeft = _rng.Next(2, 4);
                var dmgAmt = _rng.Next(22, 38);
                var c = new SsaValue(Fresh("cd"), SsaType.Int);
                var nextC = new SsaValue(Fresh("cd_n"), SsaType.Int);
                var done = new SsaValue(Fresh("cd_done"), SsaType.Bool);
                var cdBody = SsaRegion.FromOps(
                    new ReadStateOp("countdown", c),
                    new AddIntOp(new IntExpr.Var(c), new IntExpr.Const(-1, Upgradable: false), nextC),
                    new WriteStateOp("countdown", new IntExpr.Var(nextC)),
                    new CompareIntOp(new IntExpr.Var(nextC), CompareOp.LessOrEqual, new IntExpr.Const(0, Upgradable: false), done),
                    new IfOp(done, SsaRegion.FromOps(
                        new DealDamageOp(allEnemies, new IntExpr.Const(dmgAmt), new IntExpr.Const(1), DamageProps.Unpowered),
                        new RemoveSelfPowerOp())));
                return new SynthesisBlueprint(
                    [new OnEventOp("turn_end", EventLifetime.Combat, cdBody,
                        Algebra: PowerAlgebraKind.InstancedStateful,
                        StateSlots: [new PowerStateSlot("countdown", SsaType.Int, new IntExpr.Const(turnsLeft, Upgradable: false), ExposedAsAmount: true)])],
                    []);
            }

            var initAmt = _rng.Next(4, 8);
            var stepAmt = _rng.Next(2, 5);
            var evId = _rng.Next(2) == 0 ? "turn_start" : "turn_end";
            var curVal = new SsaValue(Fresh("p_cur"), SsaType.Int);
            var nextVal = new SsaValue(Fresh("p_next"), SsaType.Int);
            var body = _rng.Next(2) == 0
                ? SsaRegion.FromOps(
                    new ReadStateOp("counter", curVal),
                    new DealDamageOp(allEnemies, new IntExpr.Var(curVal), new IntExpr.Const(1), DamageProps.Unpowered),
                    new AddIntOp(new IntExpr.Var(curVal), new IntExpr.Const(stepAmt), nextVal),
                    new WriteStateOp("counter", new IntExpr.Var(nextVal)))
                : SsaRegion.FromOps(
                    new ReadStateOp("counter", curVal),
                    new GainBlockOp(player, new IntExpr.Var(curVal), DamageProps.Unpowered),
                    new AddIntOp(new IntExpr.Var(curVal), new IntExpr.Const(stepAmt), nextVal),
                    new WriteStateOp("counter", new IntExpr.Var(nextVal)));
            return new SynthesisBlueprint(
                [new OnEventOp(evId, EventLifetime.Combat, body,
                    Algebra: PowerAlgebraKind.InstancedStateful,
                    StateSlots: [new PowerStateSlot("counter", SsaType.Int, new IntExpr.Const(initAmt), ExposedAsAmount: true)])],
                []);
        }

        // 2. Signature Rule Powers (DamageMultiplier, TurnCardMultiplier, RetainBlock, InfiniteCostRule)
        if (roll < 36)
        {
            var ops = BuildPowerRuleOps(rarity, variety, tracker);
            if (ops.Count > 0)
            {
                // Optionally pair smaller rule with a secondary buff or small event trigger for richness!
                if (ops[0] is DamageMultiplierRuleOp && _rng.Next(2) == 0)
                {
                    var ev = BuildEventTriggerOp(EventLifetime.Combat, tracker, maxCount: 1);
                    if (ev is not null) ops.Add(ev);
                }
                return new SynthesisBlueprint(ops, []);
            }
        }

        // 3. Hybrid Powers (Buff/Resource/OrbSlot + OnEventOp, or Buff + Buff)
        if (roll < 68)
        {
            var ops = new List<SsaOp>();
            if (_rng.Next(3) == 0 && variety.DamageMultRuleCount < 2)
            {
                var cond = PickDamageRuleCondition(tracker);
                ops.Add(new DamageMultiplierRuleOp(DamageSide.Outgoing, cond, new IntExpr.Const(20), EventLifetime.Combat));
            }
            else
            {
                var buffPowers = registry.GetAllowedPowers(ScopeCharacterId(tracker))
                    .Where(p => VanillaExtensionDefinitions.IsOngoingPowerBuff(p) && tracker.PowerSlotWeight(p) > 0.0)
                    .ToArray();
                if (buffPowers.Length > 0)
                {
                    var picked = PickWeighted(buffPowers, p => tracker.PowerSlotWeight(p));
                    ops.Add(new ModifyPowerOp(player, picked.Id, new IntExpr.Const(_rng.Next(1, 4))));
                }
            }

            if (_rng.Next(2) == 0 && ops.Count > 0)
            {
                var extraBuffs = registry.GetAllowedPowers(ScopeCharacterId(tracker))
                    .Where(p => VanillaExtensionDefinitions.IsOngoingPowerBuff(p) && tracker.PowerSlotWeight(p) > 0.0)
                    .Where(p => ops.All(o => o is not ModifyPowerOp mp || mp.PowerId != p.Id))
                    .ToArray();
                if (extraBuffs.Length > 0)
                {
                    var picked2 = PickWeighted(extraBuffs, p => tracker.PowerSlotWeight(p));
                    ops.Add(new ModifyPowerOp(player, picked2.Id, new IntExpr.Const(_rng.Next(1, 3))));
                }
            }
            else
            {
                var evOp = BuildEventTriggerOp(EventLifetime.Combat, tracker, maxCount: 1);
                if (evOp is not null) ops.Add(evOp);
            }
            if (ops.Count > 0)
                return new SynthesisBlueprint(ops, []);
        }

        // 3b. FreeChaos unlocked classic trigger templates across ALL characters:
        // (a) "Every time you spend N Energy, ..." (EveryNAmount) and (b) "Whenever you play a Power card, ..."
        if (isFreeChaos && roll is >= 60 and < 78)
        {
            if (_rng.Next(5) < 2 && registry.Events.TryGetValue("energy_spent", out var spendEv))
            {
                var spendPayload = BuildBodyOps(player, allEnemies, new TargetExpr.RandomEnemy(), [], tracker,
                    count: 1, forceDamage: false, allowPowerBuff: false);
                if (spendPayload.Count > 0 && !CreatesSelfTriggerLoop("energy_spent", spendPayload))
                {
                    var spendOp = SsaEventTriggerComposer.BuildGuardedEventOp(
                        spendEv, EventLifetime.Combat, spendPayload, Fresh,
                        cadence: EventCadenceKind.EveryNAmount,
                        cadenceCount: _rng.Next(3, 6));
                    return new SynthesisBlueprint([spendOp], []);
                }
            }
            else if (registry.Events.TryGetValue("card_played", out var playEv))
            {
                var pwrPayload = BuildBodyOps(player, allEnemies, new TargetExpr.RandomEnemy(), playEv.PayloadParameters, tracker,
                    count: 2, forceDamage: false, allowPowerBuff: false);
                if (pwrPayload.Count > 0 && !CreatesSelfTriggerLoop("card_played", pwrPayload))
                {
                    var pwrOp = SsaEventTriggerComposer.BuildGuardedEventOp(
                        playEv, EventLifetime.Combat, pwrPayload, Fresh,
                        cardPredicateId: "power");
                    return new SynthesisBlueprint([pwrOp], []);
                }
            }
        }

        // 4. Multi-Trigger Power (Dual Positive Triggers OR Tradeoff Negative+Positive Triggers like Inferno / Biased Cognition)
        if ((isFreeChaos && roll >= 74) || (!isFreeChaos && rarity >= CardRarity.Rare && roll >= 92))
        {
            if (_rng.Next(3) == 0)
            {
                // Tradeoff Power: recurring negative turn trigger + strong positive trigger or buff
                var negEv = SsaDownsideComposer.BuildNegativePowerTrigger(registry, tracker, _rng, Fresh, player);
                var posEv = BuildEventTriggerOp(EventLifetime.Combat, tracker, maxCount: 2, excludeEventId: negEv.EventId);
                if (posEv is not null)
                    return new SynthesisBlueprint([negEv, posEv], []);
            }
            else
            {
                // Dual Positive Triggers on two distinct events
                var ev1 = BuildEventTriggerOp(EventLifetime.Combat, tracker, maxCount: 1);
                if (ev1 is not null)
                {
                    var ev2 = BuildEventTriggerOp(EventLifetime.Combat, tracker, maxCount: 1, excludeEventId: ev1.EventId);
                    if (ev2 is not null)
                        return new SynthesisBlueprint([ev1, ev2], []);
                }
            }
        }

        // 5. Multi-clause or Decomposed Guarded EventTrigger Power (BaseEvent x CardPredicate x Cadence x CombatCondition)
        var mainEv = BuildEventTriggerOp(EventLifetime.Combat, tracker, maxCount: _rng.Next(1, 3));
        return mainEv is not null
            ? new SynthesisBlueprint([mainEv], [])
            : new SynthesisBlueprint([], []);
    }

    private List<SsaOp> BuildPowerRuleOps(CardRarity rarity, PoolVarietyState variety, SsaFrequencyTracker tracker)
    {
        var choices = new List<int>();
        if (variety.DamageMultRuleCount < 2 && tracker.RuleSlotWeight("damage_mult_rule", 1.0) > 0) choices.Add(0);
        if (variety.TurnCardMultCount < 2 && tracker.RuleSlotWeight("turn_card_mult_rule", 1.0) > 0) choices.Add(1);
        if (variety.RetainBlockRuleCount < 1
            && registry.Rules.ContainsKey("retain_block_between_turns")
            && tracker.RuleSlotWeight("retain_block_between_turns", 0.0) > 0)
            choices.Add(2);
        if (variety.InfiniteCostRuleCount < 1
            && rarity >= CardRarity.Rare
            && tracker.RuleSlotWeight("corruption_skills_free", 0.0) > 0)
            choices.Add(3);

        var scopeCharId = ScopeCharacterId(tracker);
        var vanillaPowerRules = registry.GetAllowedRules(scopeCharId)
            .Where(r => r.AllowInSynthesis
                && r.Id is not ("retain_block_between_turns" or "silent_played_skills_gain_sly"
                    or "silent_replay_next_skills" or "silent_double_block_this_turn" or "silent_double_attack_next_turn")
                && tracker.RuleSlotWeight(r.Id, 0.0) > 0.0)
            .Select(r => r.Id)
            .ToArray();
        if (vanillaPowerRules.Length > 0)
            choices.Add(4);

        if (choices.Count == 0) return [];

        return choices[_rng.Next(choices.Count)] switch
        {
            0 => [new DamageMultiplierRuleOp(DamageSide.Outgoing, PickDamageRuleCondition(tracker), new IntExpr.Const(_rng.Next(20, 41)), EventLifetime.Combat)],
            1 => string.Equals(scopeCharId, "necrobinder", StringComparison.OrdinalIgnoreCase)
                ? [new TurnCardMultiplierOp(CombatStatKind.Damage, "attack", new IntExpr.Const(50), new IntExpr.Const(1, false), EventLifetime.Combat)]
                : string.Equals(scopeCharId, "ironclad", StringComparison.OrdinalIgnoreCase)
                    ? [new TurnCardMultiplierOp(CombatStatKind.Block, "gains_block", new IntExpr.Const(100, false), new IntExpr.Const(1, false), EventLifetime.Combat)]
                    : (_rng.Next(2) == 0
                        ? [new TurnCardMultiplierOp(CombatStatKind.Damage, "attack", new IntExpr.Const(50), new IntExpr.Const(1, false), EventLifetime.Combat)]
                        : [new TurnCardMultiplierOp(CombatStatKind.Block, "gains_block", new IntExpr.Const(100, false), new IntExpr.Const(1, false), EventLifetime.Combat)]),
            2 => [new ApplyRuleOp("retain_block_between_turns")],
            3 => BuildCorruptionOps(),
            _ => BuildPromotedRuleOps(vanillaPowerRules[_rng.Next(vanillaPowerRules.Length)])
        };

        List<SsaOp> BuildPromotedRuleOps(string ruleId)
        {
            IntExpr? amt = null;
            if (registry.Rules.TryGetValue(ruleId, out var ruleDesc)
                && ruleDesc.MaxRandomAmount > 0
                && ruleDesc.MaxRandomAmount >= ruleDesc.MinRandomAmount)
            {
                var sampled = ruleDesc.MinRandomAmount == ruleDesc.MaxRandomAmount
                    ? ruleDesc.MinRandomAmount
                    : _rng.Next(ruleDesc.MinRandomAmount, ruleDesc.MaxRandomAmount + 1);
                amt = new IntExpr.Const(sampled);
            }
            var ruleOp = new ApplyRuleOp(ruleId, amt);
            if (amt is null)
            {
                var buff = registry.GetAllowedPowers(scopeCharId)
                    .FirstOrDefault(p => VanillaExtensionDefinitions.IsOngoingPowerBuff(p) && tracker.PowerSlotWeight(p) > 0.0);
                if (buff is not null && _rng.Next(2) == 0)
                    return [ruleOp, new ModifyPowerOp(new TargetExpr.PlayerSelf(), buff.Id, new IntExpr.Const(1))];
            }
            return [ruleOp];
        }

        List<SsaOp> BuildCorruptionOps()
        {
            var evc = new SsaValue(Fresh("cevc"), SsaType.CardRef);
            var chk = new SsaValue(Fresh("cchk"), SsaType.Bool);
            return
            [
                new ModifyCardCostRuleOp("skill", new IntExpr.Const(0, false), EventLifetime.Combat),
                new OnEventOp("card_played", EventLifetime.Combat, new SsaRegion([evc], [
                    new CheckCardOp(evc, "skill", chk),
                    new IfOp(chk, SsaRegion.FromOps(new ExhaustCardsOp(evc)))
                ]))
            ];
        }
    }

    private string PickDamageRuleCondition(SsaFrequencyTracker tracker)
    {
        var scopeCharId = ScopeCharacterId(tracker);
        if (string.Equals(scopeCharId, "ironclad", StringComparison.OrdinalIgnoreCase)) return "vulnerable";
        if (string.Equals(scopeCharId, "silent", StringComparison.OrdinalIgnoreCase)) return "weak";
        if (string.Equals(scopeCharId, "fool", StringComparison.OrdinalIgnoreCase)) return "impaled";
        var debuffs = registry.GetAllowedPowers(scopeCharId)
            .Where(p => p.IsDebuff && p.Id is "vulnerable" or "weak" or "poison" or "doom" or "impaled")
            .Select(p => p.Id)
            .ToArray();
        return debuffs.Length > 0 && _rng.Next(4) != 0 ? debuffs[_rng.Next(debuffs.Length)] : "any";
    }

    private OnEventOp? BuildEventTriggerOp(
        EventLifetime lifetime,
        SsaFrequencyTracker tracker,
        int maxCount,
        string? excludeEventId = null)
    {
        var isFreeChaos = tracker.FreedomMode == SynthesisFreedomMode.FreeChaos;
        var scopeCharId = ScopeCharacterId(tracker);
        var events = (lifetime == EventLifetime.Combat
            ? registry.GetAllowedEvents(scopeCharId).Where(e => e.AllowInRandomEventSlot)
            : registry.GetAllowedEvents(scopeCharId).Where(e => e.AllowInRandomEventSlot && e.ExpectedTriggersThisTurn > 0))
            .Where(e => tracker.EventSlotWeight(e.Id) > 0.0
                && (excludeEventId is null || !string.Equals(e.Id, excludeEventId, StringComparison.Ordinal)))
            .ToArray();
        if (events.Length == 0) return null;

        var evDesc = PickWeighted(events, e =>
        {
            var w = tracker.EventSlotWeight(e.Id);
            if (isFreeChaos && e.Id == "energy_spent")
                w *= 2.2;
            return w;
        });
        var player = new TargetExpr.PlayerSelf();
        var env = SsaCard.DefaultEnvironment(TargetMode.Other);
        var allEnemies = new TargetExpr.AllEnemies(env.First(v => v.Name == "%all_enemies"));
        var evActorParam = evDesc.PayloadParameters.FirstOrDefault(p => p.Type == SsaType.Actor);
        var evTarget = evDesc.ImplicitTargetIsEventActor && evActorParam is not null && _rng.Next(3) != 0
            ? (TargetExpr)new TargetExpr.BoundActor(evActorParam)
            : new TargetExpr.RandomEnemy();
        List<SsaOp> bodyOps = [];
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var cand = BuildBodyOps(player, allEnemies, evTarget, evDesc.PayloadParameters,
                tracker, count: Math.Clamp(maxCount, 1, 2), forceDamage: false, allowPowerBuff: false);
            if (!CreatesSelfTriggerLoop(evDesc.Id, cand))
            {
                bodyOps = cand;
                break;
            }
        }
        if (bodyOps.Count == 0)
            bodyOps = [new DealDamageOp(allEnemies, new IntExpr.Const(3), new IntExpr.Const(1), DamageProps.Unpowered)];

        // Axis 2: Event-payload card predicate guard on ANY event carrying a CardRef (including card_discarded & card_exhausted)
        string? cardPredId = null;
        if (evDesc.PayloadParameters.Any(p => p.Type == SsaType.CardRef)
            && _rng.Next(2) == 0)
        {
            cardPredId = evDesc.Id == "card_generated" && _rng.Next(3) != 0
                ? (registry.GetAllowedPredicates(scopeCharId).FirstOrDefault(p => p.Id is "status" or "shiv" or "minion")?.Id ?? "attack")
                : PickPredicateId(allowAny: false, tracker);
        }

        // Axis 3: Decomposed trigger cadence guard (FirstNTimesPerTurn / EveryNTimes) for high-cadence Combat events
        var cadence = EventCadenceKind.EveryTime;
        var cadenceCount = 1;
        var supportsCadence = lifetime == EventLifetime.Combat
            && evDesc.Id is not ("turn_start" or "turn_end")
            && evDesc.ExpectedTriggersPerCombat >= 2.0;
        if (supportsCadence)
        {
            var cadenceRoll = _rng.Next(100);
            if (isFreeChaos && evDesc.Id is "energy_spent" or "star_gained_or_spent" && cadenceRoll < 78)
            {
                cadence = EventCadenceKind.EveryNAmount;
                cadenceCount = _rng.Next(3, 6);
            }
            else if (isFreeChaos)
            {
                if (cadenceRoll < 26)
                {
                    cadence = EventCadenceKind.FirstNTimesPerTurn;
                    cadenceCount = _rng.Next(3) == 0 ? 2 : 1;
                }
                else if (cadenceRoll < 52)
                {
                    cadence = EventCadenceKind.EveryNTimes;
                    cadenceCount = evDesc.ExpectedTriggersPerCombat >= 8.0 ? _rng.Next(3, 6) : _rng.Next(2, 4);
                }
            }
            else if (cadenceRoll < 12 && evDesc.ExpectedTriggersPerCombat >= 4.0)
            {
                cadence = EventCadenceKind.FirstNTimesPerTurn;
                cadenceCount = 1;
            }
            else if (cadenceRoll < 20 && evDesc.ExpectedTriggersPerCombat >= 8.0)
            {
                cadence = EventCadenceKind.EveryNTimes;
                cadenceCount = _rng.Next(3, 5);
            }
        }

        // Axis 4: Optional combat-state condition guard inside the event body (Hailstorm / Like Water / Pale Blue Dot style)
        List<SsaOp>? condPrefix = null;
        SsaValue? condVar = null;
        if (cadence == EventCadenceKind.EveryTime
            && evDesc.Id is "turn_start" or "turn_end" or "card_played" or "block_gained"
            && _rng.Next(isFreeChaos ? 4 : 7) == 0)
        {
            var tmpOps = new List<SsaOp>();
            var cVar = SsaConditionComposer.TryBuildCondition(
                registry, tracker, _rng, Fresh, player, enemyTarget: null, tmpOps,
                allowTargetConditions: false, allowZoneCounts: isFreeChaos, allowCompound: false);
            if (cVar is not null)
            {
                condPrefix = tmpOps;
                condVar = cVar;
            }
        }

        return SsaEventTriggerComposer.BuildGuardedEventOp(
            evDesc,
            lifetime,
            bodyOps,
            Fresh,
            cardPredicateId: cardPredId,
            cadence: cadence,
            cadenceCount: cadenceCount,
            combatConditionPrefixOps: condPrefix,
            combatConditionVar: condVar);
    }

    private static bool CreatesSelfTriggerLoop(string eventId, IEnumerable<SsaOp> ops) => eventId switch
    {
        "block_gained" => ops.Any(op => op is GainBlockOp || CreatesSelfTriggerLoop(eventId, op.ChildRegions().SelectMany(r => r.Region.Operations))),
        "vulnerable_applied" => ops.Any(op => (op is ModifyPowerOp mp && mp.PowerId == "vulnerable") || CreatesSelfTriggerLoop(eventId, op.ChildRegions().SelectMany(r => r.Region.Operations))),
        "doom_applied" => ops.Any(op => (op is ModifyPowerOp mp && mp.PowerId == "doom") || CreatesSelfTriggerLoop(eventId, op.ChildRegions().SelectMany(r => r.Region.Operations))),
        "debuff_applied" => ops.Any(op => (op is ModifyPowerOp mp && mp.PowerId is "weak" or "vulnerable" or "poison" or "doom") || CreatesSelfTriggerLoop(eventId, op.ChildRegions().SelectMany(r => r.Region.Operations))),
        "card_drawn" or "card_drawn_during_turn" or "status_drawn_first" => ops.Any(op => op is DrawCardsOp or DrawUntilOp || CreatesSelfTriggerLoop(eventId, op.ChildRegions().SelectMany(r => r.Region.Operations))),
        "card_discarded" => ops.Any(op => op is DiscardCardsOp || CreatesSelfTriggerLoop(eventId, op.ChildRegions().SelectMany(r => r.Region.Operations))),
        "card_exhausted" => ops.Any(op => op is ExhaustCardsOp || CreatesSelfTriggerLoop(eventId, op.ChildRegions().SelectMany(r => r.Region.Operations))),
        "star_gained" or "star_gained_or_spent" => ops.Any(op => (op is GainResourceOp gr && gr.ResourceId == "star") || (op is SpendResourceOp sr && sr.ResourceId == "star") || CreatesSelfTriggerLoop(eventId, op.ChildRegions().SelectMany(r => r.Region.Operations))),
        "energy_spent" => ops.Any(op => (op is SpendResourceOp sr && sr.ResourceId == "energy") || CreatesSelfTriggerLoop(eventId, op.ChildRegions().SelectMany(r => r.Region.Operations))),
        "owner_hp_lost_during_turn" => ops.Any(op => (op is SpendResourceOp sr && sr.ResourceId == "hp") || CreatesSelfTriggerLoop(eventId, op.ChildRegions().SelectMany(r => r.Region.Operations))),
        "card_generated" or "status_generated" => ops.Any(op => op is InstantiateTokenOp or SamplePoolOp or CloneCardOp || CreatesSelfTriggerLoop(eventId, op.ChildRegions().SelectMany(r => r.Region.Operations))),
        "lightning_evoked" => ops.Any(op => op is EvokeOrbOp || CreatesSelfTriggerLoop(eventId, op.ChildRegions().SelectMany(r => r.Region.Operations))),
        _ => false
    };

    private SynthesisBlueprint BuildEventTriggerCardBlueprint(
        CardType cardType,
        TargetExpr player,
        TargetExpr allEnemies,
        TargetExpr enemyTarget,
        SsaFrequencyTracker tracker)
    {
        var ops = new List<SsaOp>();
        if (cardType == CardType.Attack)
        {
            // Attack that sets up a same-turn combat trigger
            var dmgTgt = _rng.Next(3) == 0 ? allEnemies : enemyTarget;
            ops.Add(new DealDamageOp(dmgTgt, new IntExpr.Const(_rng.Next(6, 11)), new IntExpr.Const(1), DamageProps.Powered));
        }
        var evOp = BuildEventTriggerOp(EventLifetime.ThisTurn, tracker, maxCount: _rng.Next(1, 3));
        if (evOp is not null) ops.Add(evOp);
        if (tracker.FreedomMode == SynthesisFreedomMode.FreeChaos && cardType == CardType.Skill && evOp is not null && _rng.Next(4) == 0)
        {
            var evOp2 = BuildEventTriggerOp(EventLifetime.ThisTurn, tracker, maxCount: 1, excludeEventId: evOp.EventId);
            if (evOp2 is not null) ops.Add(evOp2);
        }
        else if (cardType == CardType.Skill && _rng.Next(3) == 0)
        {
            ops.Insert(0, new GainBlockOp(player, new IntExpr.Const(_rng.Next(4, 8)), DamageProps.Powered));
        }
        return new SynthesisBlueprint(ops, []);
    }

    private SynthesisBlueprint BuildExhaustForEachBlueprint(
        CardType cardType,
        TargetExpr player,
        TargetExpr allEnemies,
        TargetExpr enemyTarget,
        SsaFrequencyTracker tracker)
    {
        string predId;
        ZoneId zone;
        if ((tracker.FreedomMode == SynthesisFreedomMode.FreeChaos || string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase))
            && _rng.Next(3) == 0)
        {
            predId = "status";
            zone = ZoneId.AllCombatPiles;
        }
        else
        {
            predId = PickPredicateId(allowAny: true, tracker);
            zone = tracker.FreedomMode == SynthesisFreedomMode.VanillaCurated
                ? ZoneId.Hand
                : (_rng.Next(2) == 0 ? ZoneId.Hand : ZoneId.Discard);
        }
        var bag = new SsaValue(Fresh("bag"), SsaType.CardBag);
        var exh = new SsaValue(Fresh("exh"), SsaType.CardBag);
        var item = new SsaValue(Fresh("item"), SsaType.CardRef);
        var loopBody = BuildBodyOps(player, allEnemies, enemyTarget, [item], tracker, count: 1, forceDamage: cardType == CardType.Attack,
            allowPowerBuff: tracker.FreedomMode == SynthesisFreedomMode.FreeChaos);
        return new SynthesisBlueprint(
            [
                new FilterZoneOp(zone, predId, bag),
                new ExhaustCardsOp(bag, exh),
                new ForEachOp(exh, new SsaRegion([item], loopBody))
            ],
            []);
    }

    private SynthesisBlueprint BuildResourceIfElseBlueprint(
        CardType cardType,
        TargetExpr player,
        TargetExpr allEnemies,
        TargetExpr enemyTarget,
        SsaFrequencyTracker tracker)
    {
        var condOps = new List<SsaOp>();
        var isAttack = cardType == CardType.Attack;
        var cmpVal = SsaConditionComposer.TryBuildCondition(
            registry, tracker, _rng, Fresh, player,
            enemyTarget: isAttack ? enemyTarget : null,
            condOps,
            allowTargetConditions: isAttack,
            allowZoneCounts: true,
            allowCompound: tracker.FreedomMode == SynthesisFreedomMode.FreeChaos);
        if (cmpVal is null)
            return new SynthesisBlueprint([], []);

        var thenOps = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: 2, forceDamage: isAttack);
        var elseOps = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: 1, forceDamage: isAttack);
        var thenReg = SsaRegion.FromOps(thenOps.ToArray());
        var elseReg = SsaRegion.FromOps(elseOps.ToArray());
        if (SsaCanonicalizer.RegionSignature(thenReg) == SsaCanonicalizer.RegionSignature(elseReg))
            return new SynthesisBlueprint([], []);

        var ops = new List<SsaOp>(condOps) { new IfOp(cmpVal, thenReg, elseReg) };
        return new SynthesisBlueprint(ops, []);
    }

    private SynthesisBlueprint BuildRepeatOrRatioBlueprint(
        CardType cardType,
        TargetExpr player,
        TargetExpr allEnemies,
        TargetExpr enemyTarget,
        SsaFrequencyTracker tracker)
    {
        var scopeCharId = ScopeCharacterId(tracker);
        var counters = registry.GetAllowedCounters(scopeCharId)
            .Where(c => tracker.CounterSlotWeight(c) > 0.0)
            .ToArray();
        if (cardType == CardType.Skill)
        {
            var variant = _rng.Next(7);
            if (variant == 6 && tracker.Config.SupportsOrbActions(characterId))
            {
                var orbCounters = counters
                    .Where(c => c.Id.EndsWith("_channeled_combat", StringComparison.Ordinal))
                    .ToArray();
                var allowedOrbs = registry.GetAllowedOrbs(scopeCharId)
                    .Where(o => tracker.OrbSlotWeight(o) > 0.0)
                    .ToArray();
                if (orbCounters.Length > 0 && allowedOrbs.Length > 0)
                {
                    var srcCtr = PickWeighted(orbCounters, c => tracker.CounterSlotWeight(c));
                    var dstOrb = PickWeighted(allowedOrbs, o => tracker.OrbSlotWeight(o));
                    var cntVar = new SsaValue(Fresh("orb_cnt"), SsaType.Int);
                    return new SynthesisBlueprint(
                        [
                            new QueryCounterOp(srcCtr.Id, cntVar),
                            new ChannelOrbOp(dstOrb.Id, new IntExpr.Var(cntVar))
                        ],
                        [],
                        ForceExhaust: true);
                }
            }
            if (variant == 5 && (tracker.FreedomMode == SynthesisFreedomMode.FreeChaos || scopeCharId is "ironclad" or "silent" or "defect" or "colorless"))
            {
                var zone = _rng.Next(3) switch { 0 => ZoneId.Hand, 1 => ZoneId.Discard, _ => ZoneId.Exhaust };
                var predId = _rng.Next(2) == 0 ? "any" : PickPredicateId(allowAny: true, tracker);
                var bag = new SsaValue(Fresh("zb"), SsaType.CardBag);
                var cnt = new SsaValue(Fresh("zc"), SsaType.Int);
                var sc = new SsaValue(Fresh("zsc"), SsaType.Int);
                return new SynthesisBlueprint(
                    [
                        new FilterZoneOp(zone, predId, bag),
                        new CountBagOp(bag, cnt),
                        new RatioScaleOp(cnt, Multiplier: _rng.Next(2, 4), Divisor: 1, sc),
                        new GainBlockOp(player, new IntExpr.Var(sc), DamageProps.Powered)
                    ],
                    []);
            }
            if (variant == 0 && counters.Length > 0)
            {
                var ctr = PickWeighted(counters, c => tracker.CounterSlotWeight(c));
                var cVal = new SsaValue(Fresh("cnt"), SsaType.Int);
                var sc = new SsaValue(Fresh("sc"), SsaType.Int);
                return new SynthesisBlueprint(
                    [
                        new QueryCounterOp(ctr.Id, cVal),
                        new RatioScaleOp(cVal, Multiplier: _rng.Next(2, 5), Divisor: 1, sc),
                        new GainBlockOp(player, new IntExpr.Var(sc), DamageProps.Powered)
                    ],
                    []);
            }
            if (variant == 1)
            {
                var blkStat = new SsaValue(Fresh("cur_blk"), SsaType.Int);
                var repTimes = _rng.Next(2, 4);
                var orbs = registry.GetAllowedOrbs(scopeCharId).ToArray();
                if (orbs.Length > 0 && _rng.Next(2) == 0)
                {
                    var orb = PickWeighted(orbs, o => tracker.OrbSlotWeight(o));
                    return new SynthesisBlueprint(
                        [new RepeatOp(new IntExpr.Const(repTimes), SsaRegion.FromOps(new ChannelOrbOp(orb.Id, new IntExpr.Const(1))))],
                        []);
                }
                return new SynthesisBlueprint(
                    [
                        new QueryStatOp(player, "block", blkStat),
                        new RatioScaleOp(blkStat, Multiplier: 1, Divisor: 2, blkStat),
                        new GainBlockOp(player, new IntExpr.Var(blkStat), DamageProps.Unpowered)
                    ],
                    []);
            }
            if (variant == 2)
            {
                var repTimes = _rng.Next(2, 4);
                var repeatSub = _rng.Next(3);
                if (repeatSub == 0)
                {
                    var debuffs = registry.GetAllowedPowers(scopeCharId)
                        .Where(p => p.IsDebuff && p.Algebra == PowerAlgebraKind.AdditiveGroup && p.Id != "strength_loss_this_turn" && tracker.PowerSlotWeight(p) > 0.0)
                        .ToArray();
                    if (debuffs.Length > 0)
                    {
                        var deb = PickWeighted(debuffs, p => tracker.PowerSlotWeight(p));
                        return new SynthesisBlueprint(
                            [new RepeatOp(new IntExpr.Const(repTimes), SsaRegion.FromOps(
                                new ModifyPowerOp(_rng.Next(3) == 0 ? allEnemies : enemyTarget, deb.Id, new IntExpr.Const(1))))],
                            []);
                    }
                }
                if (repeatSub == 1)
                {
                    var posTokens = registry.GetAllowedTokens(scopeCharId, randomSlotOnly: true)
                        .Where(t => t.BaseValue > 0 && t.Category != DerivedCardCategory.Status && tracker.TokenSlotWeight(t.Id) > 0.0)
                        .ToArray();
                    if (posTokens.Length > 0)
                    {
                        var tk = PickWeighted(posTokens, t => tracker.TokenSlotWeight(t.Id));
                        var bag = new SsaValue(Fresh("rpt_tk"), SsaType.CardBag);
                        return new SynthesisBlueprint(
                            [new RepeatOp(new IntExpr.Const(repTimes), SsaRegion.FromOps(
                                new InstantiateTokenOp(tk.Id, null, Upgraded: false, new IntExpr.Const(1, Upgradable: false), bag),
                                new MoveCardsOp(bag, ZoneId.Hand)))],
                            []);
                    }
                }
                return new SynthesisBlueprint(
                    [new RepeatOp(new IntExpr.Const(repTimes), SsaRegion.FromOps(new GainBlockOp(player, new IntExpr.Const(_rng.Next(3, 5)), DamageProps.Powered)))],
                    []);
            }

            var resId = PickAllowedResource(tracker);
            if (resId is not null)
            {
                var rVal = new SsaValue(Fresh("sk_res"), SsaType.Int);
                var scaled = new SsaValue(Fresh("sk_sc"), SsaType.Int);
                var divisor = resId == "gold" ? _rng.Next(12, 22) : 1;
                return new SynthesisBlueprint(
                    [
                        new QueryResourceOp(player, resId, rVal),
                        new RatioScaleOp(rVal, Multiplier: _rng.Next(1, 3), Divisor: divisor, scaled),
                        new GainBlockOp(player, new IntExpr.Var(scaled), DamageProps.Powered)
                    ],
                    []);
            }
            return new SynthesisBlueprint(
                [new GainBlockOp(player, new IntExpr.Const(_rng.Next(6, 11)), DamageProps.Powered)],
                []);
        }

        // Attack scaling: counters, Body Slam (Ironclad/FreeChaos), debuff scaling, multi-hit RepeatOp, or Gold ratio
        var isVanilla = tracker.FreedomMode == SynthesisFreedomMode.VanillaCurated;
        var atkRoll = _rng.Next(6);
        if (atkRoll == 5 && (!isVanilla || scopeCharId is "ironclad" or "silent" or "defect" or "colorless"))
        {
            var zone = _rng.Next(3) switch { 0 => ZoneId.Hand, 1 => ZoneId.Discard, _ => ZoneId.Exhaust };
            var predId = _rng.Next(2) == 0 ? "any" : PickPredicateId(allowAny: true, tracker);
            var bag = new SsaValue(Fresh("azb"), SsaType.CardBag);
            var cnt = new SsaValue(Fresh("azc"), SsaType.Int);
            var bonus = new SsaValue(Fresh("azb_n"), SsaType.Int);
            var sum = new SsaValue(Fresh("azsum"), SsaType.Int);
            return new SynthesisBlueprint(
                [
                    new FilterZoneOp(zone, predId, bag),
                    new CountBagOp(bag, cnt),
                    new RatioScaleOp(cnt, Multiplier: _rng.Next(2, 5), Divisor: 1, bonus),
                    new AddIntOp(new IntExpr.Const(_rng.Next(4, 8)), new IntExpr.Var(bonus), sum),
                    new DealDamageOp(enemyTarget, new IntExpr.Var(sum), new IntExpr.Const(1), DamageProps.Powered)
                ],
                []);
        }
        if (atkRoll == 0 && counters.Length > 0)
        {
            var ctr = PickWeighted(counters, c => tracker.CounterSlotWeight(c));
            var cVal = new SsaValue(Fresh("cnt"), SsaType.Int);
            if (ctr.Id != "ethereal_cards_played_combat" && _rng.Next(2) == 0)
            {
                var hits = new SsaValue(Fresh("hits"), SsaType.Int);
                var hitTarget = ctr.Id.EndsWith("_channeled_combat", StringComparison.Ordinal) && _rng.Next(2) == 0
                    ? (TargetExpr)new TargetExpr.RandomEnemy()
                    : enemyTarget;
                return new SynthesisBlueprint(
                    [
                        new QueryCounterOp(ctr.Id, cVal),
                        new AddIntOp(new IntExpr.Const(1, Upgradable: false), new IntExpr.Var(cVal), hits),
                        new DealDamageOp(hitTarget, new IntExpr.Const(_rng.Next(4, 8)), new IntExpr.Var(hits), DamageProps.Powered)
                    ],
                    []);
            }
            var bonus = new SsaValue(Fresh("bonus"), SsaType.Int);
            var isAoeScale = ctr.Id.EndsWith("_channeled_combat", StringComparison.Ordinal) && _rng.Next(2) == 0;
            if (isAoeScale)
            {
                // Blizzard archetype: deal M * (orb channeled this combat) damage to ALL enemies
                return new SynthesisBlueprint(
                    [
                        new QueryCounterOp(ctr.Id, cVal),
                        new RatioScaleOp(cVal, Multiplier: _rng.Next(2, 4), Divisor: 1, bonus),
                        new DealDamageOp(allEnemies, new IntExpr.Var(bonus), new IntExpr.Const(1), DamageProps.Powered)
                    ],
                    []);
            }
            var sum = new SsaValue(Fresh("sum"), SsaType.Int);
            return new SynthesisBlueprint(
                [
                    new QueryCounterOp(ctr.Id, cVal),
                    new RatioScaleOp(cVal, Multiplier: _rng.Next(2, 5), Divisor: 1, bonus),
                    new AddIntOp(new IntExpr.Const(_rng.Next(5, 10)), new IntExpr.Var(bonus), sum),
                    new DealDamageOp(enemyTarget, new IntExpr.Var(sum), new IntExpr.Const(1), DamageProps.Powered)
                ],
                []);
        }
        if (atkRoll == 1 && (!isVanilla || string.Equals(characterId, "ironclad", StringComparison.OrdinalIgnoreCase)) && _rng.Next(2) == 0)
        {
            // Body Slam / missing HP scaling (Ironclad or FreeChaos)
            var statId = (!isVanilla && _rng.Next(2) == 0) ? "missing_hp" : "block";
            var stVal = new SsaValue(Fresh("st"), SsaType.Int);
            if (statId == "block")
            {
                return new SynthesisBlueprint(
                    [
                        new QueryStatOp(player, "block", stVal),
                        new DealDamageOp(enemyTarget, new IntExpr.Var(stVal), new IntExpr.Const(1), DamageProps.Powered)
                    ],
                    []);
            }
            var ratio = new SsaValue(Fresh("sc"), SsaType.Int);
            return new SynthesisBlueprint(
                [
                    new QueryStatOp(player, "missing_hp", stVal),
                    new RatioScaleOp(stVal, Multiplier: 1, Divisor: _rng.Next(3, 6), ratio),
                    new DealDamageOp(enemyTarget, new IntExpr.Var(ratio), new IntExpr.Const(1), DamageProps.Powered)
                ],
                []);
        }
        if (atkRoll == 2)
        {
            var debuffs = registry.GetAllowedPowers(scopeCharId)
                .Where(p => p.IsDebuff && p.Id is "vulnerable" or "weak" or "poison" or "doom" or "impaled")
                .ToArray();
            if (debuffs.Length > 0)
            {
                var deb = debuffs[_rng.Next(debuffs.Length)];
                var dVal = new SsaValue(Fresh("deb"), SsaType.Int);
                var bonus = new SsaValue(Fresh("dbon"), SsaType.Int);
                var sum = new SsaValue(Fresh("dsum"), SsaType.Int);
                return new SynthesisBlueprint(
                    [
                        new QueryPowerOp(enemyTarget, deb.Id, dVal),
                        new RatioScaleOp(dVal, Multiplier: _rng.Next(2, 4), Divisor: 1, bonus),
                        new AddIntOp(new IntExpr.Const(_rng.Next(5, 9)), new IntExpr.Var(bonus), sum),
                        new DealDamageOp(enemyTarget, new IntExpr.Var(sum), new IntExpr.Const(1), DamageProps.Powered)
                    ],
                    []);
            }
        }
        if (atkRoll == 3 || isVanilla || !registry.GetAllowedResources(scopeCharId).Any(r => r.Id == "gold"))
        {
            var hits = _rng.Next(2, 5);
            var dmgTgt = _rng.Next(5) == 0 ? new TargetExpr.RandomEnemy() : enemyTarget;
            return new SynthesisBlueprint(
                [new DealDamageOp(dmgTgt, new IntExpr.Const(_rng.Next(3, 7)), new IntExpr.Const(hits), DamageProps.Powered)],
                []);
        }

        var gold = new SsaValue(Fresh("gold"), SsaType.Int);
        var gScaled = new SsaValue(Fresh("scaled"), SsaType.Int);
        return new SynthesisBlueprint(
            [
                new QueryResourceOp(player, "gold", gold),
                new RatioScaleOp(gold, Multiplier: 1, Divisor: _rng.Next(8, 16), gScaled),
                new DealDamageOp(enemyTarget, new IntExpr.Var(gScaled), new IntExpr.Const(1), DamageProps.Powered)
            ],
            []);
    }

    private SynthesisBlueprint BuildDirectAttackBlueprint(
        CardRarity rarity,
        int baseCost,
        TargetExpr player,
        TargetExpr allEnemies,
        TargetExpr enemyTarget,
        IReadOnlyList<SsaValue> env,
        SsaFrequencyTracker tracker)
    {
        var ops = new List<SsaOp>();
        var passives = new List<SsaOp>();
        var forbidExhaust = false;
        var forceExhaust = false;
        var archetype = _rng.Next(100);

        var isVanilla = tracker.FreedomMode == SynthesisFreedomMode.VanillaCurated;
        // 1. Fatal payoff Attack (data-driven via CharacterFrequencyConfig.SupportsFatal)
        var allowFatal = tracker.Config.SupportsFatal(characterId);
        if (archetype < 12 && rarity >= CardRarity.Uncommon && allowFatal)
        {
            var kills = new SsaValue(Fresh("kills"), SsaType.Int);
            var killed = new SsaValue(Fresh("fatal"), SsaType.Bool);
            var dmgTgt = _rng.Next(3) == 0 ? allEnemies : enemyTarget;
            ops.Add(new DealDamageOp(dmgTgt, new IntExpr.Const(_rng.Next(10, 18)), new IntExpr.Const(1), DamageProps.Powered, FatalCountResult: kills));
            ops.Add(new CompareIntOp(new IntExpr.Var(kills), CompareOp.GreaterThan, new IntExpr.Const(0, Upgradable: false), killed));
            var rewardOps = BuildFatalRewardOps(player, tracker, rarity);
            ops.Add(new IfOp(killed, SsaRegion.FromOps(rewardOps.ToArray())));
            return new SynthesisBlueprint(ops, passives, ForceExhaust: rewardOps.Any(o => o is GainResourceOp { ResourceId: "max_hp" }));
        }

        // 2. Condition-bonus Attack (If target has debuff / Defect has Orb / counter > 0)
        if (archetype < 25)
        {
            var tgt = enemyTarget;
            ops.Add(new DealDamageOp(tgt, new IntExpr.Const(_rng.Next(6, 11)), new IntExpr.Const(1), DamageProps.Powered));
            var condVar = TryBuildCombatCondition(player, tgt, tracker, ops);
            if (condVar is not null)
            {
                var bonusOps = BuildBodyOps(player, allEnemies, tgt, [], tracker, count: rarity >= CardRarity.Rare ? 2 : 1, forceDamage: _rng.Next(2) == 0);
                ops.Add(new IfOp(condVar, SsaRegion.FromOps(bonusOps.ToArray())));
                return new SynthesisBlueprint(ops, passives);
            }
            ops.Clear();
        }

        // 3. Decomposed Zone-Bound / Self-Modifying Passive Attack (In-Hand triggers/payoffs + standalone self-cost reduction)
        if (archetype < 32 && rarity >= CardRarity.Uncommon && baseCost >= 1
            && (tracker.FreedomMode == SynthesisFreedomMode.FreeChaos || characterId is "ironclad" or "silent" or "defect" or "regent"))
        {
            var selfRef = env.First(v => v.Name == "%self");
            var evCard = new SsaValue(Fresh("ev_c"), SsaType.CardRef);
            var chk = new SsaValue(Fresh("chk"), SsaType.Bool);
            var mode = _rng.Next(4);

            if (mode == 0 && (tracker.FreedomMode == SynthesisFreedomMode.FreeChaos || characterId is "silent" or "regent" or "defect"))
            {
                // Retain + while in Hand at end of turn -> DamageDelta or gain Star/Block
                SsaOp payoff = string.Equals(characterId, "regent", StringComparison.OrdinalIgnoreCase) && _rng.Next(2) == 0
                    ? new GainResourceOp("star", new IntExpr.Const(1))
                    : new ModifyCardOp(selfRef, CardModKind.DamageDelta, new IntExpr.Const(_rng.Next(3, 6)), CardModLifetime.Combat);
                passives.Add(new OnEventOp("turn_end", EventLifetime.WhileInZone, SsaRegion.FromOps(payoff), RequiredSelfZone: ZoneId.Hand));
                ops.Add(new DealDamageOp(_rng.Next(2) == 0 ? allEnemies : enemyTarget, new IntExpr.Const(_rng.Next(8, 13)), new IntExpr.Const(1), DamageProps.Powered));
                return new SynthesisBlueprint(ops, passives, ForceRetain: true, ForbidExhaust: payoff is ModifyCardOp);
            }
            if (mode == 3 && baseCost >= 2)
            {
                // Declarative ConditionalCostModOp Attack (Flatten / Cho Limbs style: costs 0 or 1-2 less when condition holds)
                var condOps = new List<SsaOp>();
                var condVar = SsaConditionComposer.TryBuildCondition(
                    registry, tracker, _rng, Fresh, player, enemyTarget: null, condOps,
                    allowTargetConditions: false, allowZoneCounts: true, allowCompound: false);
                if (condVar is not null)
                {
                    var setZero = _rng.Next(2) == 0;
                    condOps.Add(setZero
                        ? new ConditionalCostModOp(condVar, new IntExpr.Const(0, Upgradable: false), SetAbsolute: true)
                        : new ConditionalCostModOp(condVar, new IntExpr.Const(-Math.Min(baseCost, _rng.Next(1, 3)), Upgradable: false)));
                    passives.AddRange(condOps);
                    ops.Add(new DealDamageOp(_rng.Next(2) == 0 ? allEnemies : enemyTarget, new IntExpr.Const(_rng.Next(10, 16)), new IntExpr.Const(1), DamageProps.Powered));
                    return new SynthesisBlueprint(ops, passives);
                }
            }
            if (mode == 1 && (tracker.FreedomMode == SynthesisFreedomMode.FreeChaos || characterId is "ironclad" or "defect" or "silent"))
            {
                // Non-zone-bound combat cost reduction (Blood-for-Blood HP loss OR Streamline Body self CostDelta -1)
                if ((tracker.FreedomMode == SynthesisFreedomMode.FreeChaos || string.Equals(characterId, "ironclad", StringComparison.OrdinalIgnoreCase)) && baseCost >= 2 && _rng.Next(2) == 0)
                {
                    passives.Add(new OnEventOp(
                        "owner_hp_lost_during_turn",
                        EventLifetime.Combat,
                        SsaRegion.FromOps(new ModifyCardOp(selfRef, CardModKind.CostDelta, new IntExpr.Const(-1, Upgradable: false), CardModLifetime.Combat))));
                    ops.Add(new DealDamageOp(enemyTarget, new IntExpr.Const(_rng.Next(4, 7)), new IntExpr.Const(1), DamageProps.Powered));
                    return new SynthesisBlueprint(ops, passives, ForbidExhaust: true);
                }
                ops.Add(new DealDamageOp(_rng.Next(2) == 0 ? allEnemies : enemyTarget, new IntExpr.Const(_rng.Next(5, 9)), new IntExpr.Const(1), DamageProps.Powered));
                ops.Add(new ModifyCardOp(selfRef, CardModKind.CostDelta, new IntExpr.Const(-1, Upgradable: false), CardModLifetime.Combat));
                return new SynthesisBlueprint(ops, passives, ForbidExhaust: true);
            }

            // General In-Hand reactive Attack: decoupled event (card_played/card_discarded/card_exhausted) x decoupled payoff (DamageDelta / ThisTurn CostDelta / Combat CostDelta / Block)
            var trigEvId = _rng.Next(2) == 0 && tracker.EventSlotWeight("card_discarded") > 0
                ? "card_discarded"
                : (_rng.Next(2) == 0 && tracker.EventSlotWeight("card_exhausted") > 0 ? "card_exhausted" : "card_played");
            var allowPred = trigEvId == "card_played" && _rng.Next(2) == 0;
            var predId = PickPredicateId(allowAny: false, tracker);
            var payoffRoll = baseCost >= 2 ? _rng.Next(4) : _rng.Next(3);
            SsaOp handPayoff = payoffRoll switch
            {
                0 => new ModifyCardOp(selfRef, CardModKind.DamageDelta, new IntExpr.Const(_rng.Next(3, 6)), CardModLifetime.Combat),
                1 => new GainBlockOp(player, new IntExpr.Const(_rng.Next(2, 5)), DamageProps.Powered),
                2 => new ModifyCardOp(selfRef, CardModKind.CostDelta, new IntExpr.Const(-1, Upgradable: false), CardModLifetime.ThisTurn),
                _ => new ModifyCardOp(selfRef, CardModKind.CostDelta, new IntExpr.Const(-1, Upgradable: false), CardModLifetime.Combat)
            };
            var passiveBody = allowPred
                ? new SsaRegion([evCard], [new CheckCardOp(evCard, predId, chk), new IfOp(chk, SsaRegion.FromOps(handPayoff))])
                : new SsaRegion([evCard], [handPayoff]);
            passives.Add(new OnEventOp(trigEvId, EventLifetime.WhileInZone, passiveBody, RequiredSelfZone: ZoneId.Hand));
            ops.Add(new DealDamageOp(_rng.Next(2) == 0 ? allEnemies : enemyTarget, new IntExpr.Const(_rng.Next(10, 15)), new IntExpr.Const(1), DamageProps.Powered));
            return new SynthesisBlueprint(ops, passives, ForbidExhaust: true);
        }

        // 4. Downside-Compensated Heavy Attack (HP loss / Status token / Discard / Exhaust hand / No-draw / Cost bump)
        if (archetype < 54 && (rarity >= CardRarity.Uncommon || baseCost >= 1))
        {
            var hits = _rng.Next(4) == 0 ? _rng.Next(2, 4) : 1;
            var dmgTgt = hits > 1
                ? (_rng.Next(6) == 0 ? new TargetExpr.RandomEnemy() : enemyTarget)
                : (_rng.Next(3) == 0 ? allEnemies : enemyTarget);
            ops.Add(new DealDamageOp(dmgTgt, new IntExpr.Const(_rng.Next(6, 14)), new IntExpr.Const(hits), DamageProps.Powered));
            if (AppendThemeDownside(ops, env.First(v => v.Name == "%self"), player, allEnemies, enemyTarget, rarity, tracker, allowStatusDownside: true, allowEndTurn: true, ref forceExhaust, ref forbidExhaust))
            {
                if (_rng.Next(2) == 0)
                {
                    var extra = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: rarity >= CardRarity.Rare ? 2 : 1, forceDamage: false);
                    ops.AddRange(extra);
                }
                return new SynthesisBlueprint(ops, passives, ForceExhaust: forceExhaust, ForbidExhaust: forbidExhaust);
            }
            ops.Clear();
        }

        // 5. Standard / Multi-hit / Paired-Utility Attack (with zone flows, copy-self, Headbutt, TopDraw autoplay, promoted vanilla ops, etc.)
        var attackVanillaOps = VanillaExtensionDefinitions.GetSynthesizableAtomicIds(characterId, tracker.FreedomMode, CardType.Attack, rarity);
        var dmgVanillaOps = attackVanillaOps
            .Where(id => VanillaExtensionDefinitions.GetAtomicSpec(id).IsDamage)
            .ToArray();
        var riderVanillaOps = attackVanillaOps
            .Where(id => !VanillaExtensionDefinitions.GetAtomicSpec(id).IsDamage)
            .ToArray();

        var dmgChanceDenom = isVanilla || string.Equals(characterId, "necrobinder", StringComparison.OrdinalIgnoreCase) ? 6 : 20;
        if (dmgVanillaOps.Length > 0 && _rng.Next(dmgChanceDenom) == 0)
        {
            var pickedDmg = dmgVanillaOps[_rng.Next(dmgVanillaOps.Length)];
            if (pickedDmg is "osty_damage" or "osty_all_damage"
                && !string.Equals(characterId, "necrobinder", StringComparison.OrdinalIgnoreCase)
                && !isVanilla)
            {
                ops.Add(new GainResourceOp("osty_summon", new IntExpr.Const(_rng.Next(3, 6))));
            }
            ops.Add(VanillaExtensionDefinitions.BuildSynthesizableAtomicOp(pickedDmg, _rng, enemyTarget));
            if (ops.Count == 1 && (rarity >= CardRarity.Uncommon || _rng.Next(2) == 0))
                ops.AddRange(BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: 1, forceDamage: false));
            ops = WrapOptionalGuardSnippet(ops, tracker);
            return new SynthesisBlueprint(ops, passives, ForceExhaust: forceExhaust, ForbidExhaust: forbidExhaust);
        }

        var useMultiHit = _rng.Next(4) == 0;
        if (tracker.FreedomMode == SynthesisFreedomMode.FreeChaos && baseCost >= 1 && _rng.Next(6) == 0)
        {
            var pick = (baseCost >= 2 || rarity >= CardRarity.Rare) ? _rng.Next(3) : _rng.Next(2);
            if (pick == 0)
            {
                // Uproar style: Deal damage + play a random Attack from Draw Pile
                var uBag = new SsaValue(Fresh("upr"), SsaType.CardBag);
                ops.Add(new DealDamageOp(enemyTarget, new IntExpr.Const(_rng.Next(5, 9)), new IntExpr.Const(1, Upgradable: false), DamageProps.Powered));
                ops.Add(new SampleZoneOp(ZoneId.Draw, new IntExpr.Const(1, Upgradable: false), "attack", uBag));
                ops.Add(new AutoPlayOp(uBag));
                return new SynthesisBlueprint(ops, passives);
            }
            if (pick == 1)
            {
                // All for One style: Deal damage + return all 0-cost cards from Discard Pile to Hand
                var afoBag = new SsaValue(Fresh("afo"), SsaType.CardBag);
                ops.Add(new DealDamageOp(enemyTarget, new IntExpr.Const(_rng.Next(7, 12)), new IntExpr.Const(1, Upgradable: false), DamageProps.Powered));
                ops.Add(new FilterZoneOp(ZoneId.Discard, "zero_cost", afoBag));
                ops.Add(new MoveCardsOp(afoBag, ZoneId.Hand, ZoneId.Discard));
                return new SynthesisBlueprint(ops, passives);
            }
            {
                // Thrash style: Deal damage + exhaust random Attack in Hand & add its base_damage to this card
                var selfRef = new SsaValue("%self", SsaType.CardRef);
                var rnd = new SsaValue(Fresh("thr_r"), SsaType.CardBag);
                var exh = new SsaValue(Fresh("thr_e"), SsaType.CardBag);
                var item = new SsaValue(Fresh("thr_i"), SsaType.CardRef);
                var baseDmg = new SsaValue(Fresh("thr_d"), SsaType.Int);
                ops.Add(new DealDamageOp(enemyTarget, new IntExpr.Const(_rng.Next(3, 6)), new IntExpr.Const(baseCost >= 2 ? 2 : 1, Upgradable: false), DamageProps.Powered));
                ops.Add(new SampleZoneOp(ZoneId.Hand, new IntExpr.Const(1, Upgradable: false), "attack", rnd));
                ops.Add(new ExhaustCardsOp(rnd, exh));
                ops.Add(new ForEachOp(exh, SsaRegion.WithParams([item],
                    new QueryStatOp(new TargetExpr.BoundCard(item), "base_damage", baseDmg),
                    new ModifyCardOp(selfRef, CardModKind.DamageDelta, new IntExpr.Var(baseDmg), CardModLifetime.Combat))));
                return new SynthesisBlueprint(ops, passives, ForbidExhaust: true);
            }
        }

        var bodyCount = rarity >= CardRarity.Uncommon ? _rng.Next(2, 4) : (_rng.Next(3) == 0 ? 1 : _rng.Next(2, 4));
        if (useMultiHit)
        {
            var hitTgt = _rng.Next(6) == 0 ? new TargetExpr.RandomEnemy() : (_rng.Next(3) == 0 ? allEnemies : enemyTarget);
            ops.Add(new DealDamageOp(hitTgt, new IntExpr.Const(_rng.Next(4, 8)), new IntExpr.Const(_rng.Next(2, 4)), DamageProps.Powered));
            if (bodyCount > 1)
                ops.AddRange(BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: bodyCount - 1, forceDamage: false));
        }
        else
        {
            ops.AddRange(BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: bodyCount, forceDamage: true));
        }

        // Attach promoted Attack riders (increase_same_card_damage, double_same_card_damage, debuffs, etc.)
        if (ops.Count <= 3 && riderVanillaOps.Length > 0 && _rng.Next(4) == 0)
        {
            var pickedRider = riderVanillaOps[_rng.Next(riderVanillaOps.Length)];
            ops.Add(VanillaExtensionDefinitions.BuildSynthesizableAtomicOp(pickedRider, _rng, enemyTarget));
            if (pickedRider == "increase_same_card_damage")
                forbidExhaust = true;
        }
        // Attach signature Attack rider idioms when still concise
        else if (ops.Count <= 3 && _rng.Next(2) == 0 && tracker.Config.SupportsAttackSignatureRiders(characterId))
        {
            var allowGeneralRiders = !isVanilla || string.Equals(characterId, "ironclad", StringComparison.OrdinalIgnoreCase)
                || tracker.Config.AllowAttackSignatureRiders == true;
            var rider = allowGeneralRiders
                ? _rng.Next(5)
                : 1;
            if (rider == 0 && allowGeneralRiders)
            {
                // Combat self damage growth (Rampage style, forbids Exhaust)
                var selfRef = env.First(v => v.Name == "%self");
                ops.Add(new ModifyCardOp(selfRef, CardModKind.DamageDelta, new IntExpr.Const(_rng.Next(3, 7)), CardModLifetime.Combat));
                forbidExhaust = true;
            }
            else if (rider == 1)
            {
                // Anger / AdaptiveStrike copy self to Discard
                var selfRef = env.First(v => v.Name == "%self");
                var cp = new SsaValue(Fresh("self_cp"), SsaType.CardBag);
                ops.Add(new CloneCardOp(selfRef, new IntExpr.Const(1, Upgradable: false), cp));
                ops.Add(new MoveCardsOp(cp, ZoneId.Discard));
                if ((!isVanilla || string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase)) && _rng.Next(2) == 0)
                    ops.Add(new ModifyCardOp(cp, CardModKind.SetCost, new IntExpr.Const(0, Upgradable: false), CardModLifetime.Combat));
            }
            else if (rider == 2 && allowGeneralRiders)
            {
                // Headbutt: Discard -> Top of Draw pile
                var sel = new SsaValue(Fresh("hb_sel"), SsaType.CardBag);
                ops.Add(new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, new IntExpr.Const(1), "any", sel));
                ops.Add(new MoveCardsOp(sel, ZoneId.Draw, ExplicitSource: ZoneId.Discard, DestinationPosition: ZoneEdge.Top));
            }
            else if (rider == 3 && allowGeneralRiders)
            {
                // Peek top of Draw & AutoPlay + Exhaust (Havoc-Attack hybrid)
                var top = new SsaValue(Fresh("top_a"), SsaType.CardBag);
                ops.Add(new PeekZoneOp(ZoneId.Draw, ZoneEdge.Top, new IntExpr.Const(1, Upgradable: false), top));
                ops.Add(new AutoPlayOp(top));
            }
            else if (rider is 4 or 5 && tracker.FreedomMode == SynthesisFreedomMode.FreeChaos)
            {
                var fcSub = _rng.Next(3);
                if (fcSub == 0)
                {
                    var uBag = new SsaValue(Fresh("upr"), SsaType.CardBag);
                    var uPred = _rng.Next(3) == 0 ? "skill" : "attack";
                    ops.Add(new SampleZoneOp(ZoneId.Draw, new IntExpr.Const(1, Upgradable: false), uPred, uBag));
                    ops.Add(new AutoPlayOp(uBag));
                }
                else if (fcSub == 1 && baseCost >= 1)
                {
                    var afoBag = new SsaValue(Fresh("afo"), SsaType.CardBag);
                    ops.Add(new FilterZoneOp(ZoneId.Discard, "zero_cost", afoBag));
                    ops.Add(new MoveCardsOp(afoBag, ZoneId.Hand, ZoneId.Discard));
                }
                else if (fcSub == 2)
                {
                    var selfRef = env.First(v => v.Name == "%self");
                    var rnd = new SsaValue(Fresh("thr_r"), SsaType.CardBag);
                    var exh = new SsaValue(Fresh("thr_e"), SsaType.CardBag);
                    var item = new SsaValue(Fresh("thr_i"), SsaType.CardRef);
                    var baseDmg = new SsaValue(Fresh("thr_d"), SsaType.Int);
                    ops.Add(new SampleZoneOp(ZoneId.Hand, new IntExpr.Const(1, Upgradable: false), "attack", rnd));
                    ops.Add(new ExhaustCardsOp(rnd, exh));
                    ops.Add(new ForEachOp(exh, SsaRegion.WithParams([item],
                        new QueryStatOp(new TargetExpr.BoundCard(item), "base_damage", baseDmg),
                        new ModifyCardOp(selfRef, CardModKind.DamageDelta, new IntExpr.Var(baseDmg), CardModLifetime.Combat))));
                    forbidExhaust = true;
                }
                else
                {
                    var selfRef = env.First(v => v.Name == "%self");
                    ops.Add(CuratedAssemblyCatalog.BuildVanillaPostPlaySelfMove(_rng, selfRef));
                    forbidExhaust = true;
                }
            }
            else if (allowGeneralRiders)
            {
                // Exhaust 1 in Hand
                var exSel = new SsaValue(Fresh("ex_a"), SsaType.CardBag);
                ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", exSel));
                ops.Add(new ExhaustCardsOp(exSel));
            }
        }

        ops = WrapOptionalGuardSnippet(ops, tracker);
        return new SynthesisBlueprint(ops, passives, ForceExhaust: forceExhaust, ForbidExhaust: forbidExhaust);
    }

    private SynthesisBlueprint BuildDirectSkillBlueprint(
        CardRarity rarity,
        int baseCost,
        TargetExpr player,
        TargetExpr allEnemies,
        TargetExpr enemyTarget,
        SsaFrequencyTracker tracker)
    {
        var ops = new List<SsaOp>();
        var passives = new List<SsaOp>();
        var forceExhaust = false;
        var forbidExhaust = false;
        var isVanilla = tracker.FreedomMode == SynthesisFreedomMode.VanillaCurated;
        var scopeCharId = ScopeCharacterId(tracker);

        // P1 Data-Driven Weighted Skill Archetype Registry (eliminates colliding numeric percentile slices)
        var archetypes = new List<(string Id, double Weight, Func<SynthesisBlueprint?> Build)>();

        if (!isVanilla && rarity >= CardRarity.Uncommon)
        {
            archetypes.Add(("unplayable_reactive", 6.0, () =>
            {
                var canDiscardEvt = !isVanilla || string.Equals(characterId, "silent", StringComparison.OrdinalIgnoreCase);
                var selfEvt = canDiscardEvt && _rng.Next(3) != 0 ? "self_discarded" : "self_drawn";
                var evCard = new SsaValue(Fresh("self_ev"), SsaType.CardRef);
                var reactOps = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: _rng.Next(1, 3), forceDamage: false, allowPowerBuff: false);
                if (selfEvt == "self_drawn" && rarity == CardRarity.Rare && _rng.Next(2) == 0)
                    reactOps = [new DrawCardsOp(new IntExpr.Const(2)), new GainResourceOp("energy", new IntExpr.Const(1))];
                if (reactOps.Count == 0) return null;
                var reqZone = selfEvt == "self_discarded" ? ZoneId.Discard : ZoneId.Hand;
                return new SynthesisBlueprint([], [new OnEventOp(selfEvt, EventLifetime.WhileInZone, new SsaRegion([evCard], reactOps), RequiredSelfZone: reqZone)],
                    ForceUnplayable: true, ForbidExhaust: true, ForbidRetain: true);
            }));
        }

        if (rarity >= CardRarity.Common && (!isVanilla || characterId is "silent" or "defect" or "necrobinder" or "regent"))
        {
            archetypes.Add(("delayed_next_turn", 14.0, () =>
            {
                var useMultiTurn = (!isVanilla || string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase)) && _rng.Next(2) == 0;
                var nextOps = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: useMultiTurn ? 1 : _rng.Next(1, 3), forceDamage: false, allowPowerBuff: false);
                if (nextOps.Count == 0) return null;
                var localOps = new List<SsaOp>();
                if (_rng.Next(2) == 0)
                    localOps.Add(new GainBlockOp(player, new IntExpr.Const(_rng.Next(4, 8)), DamageProps.Powered));
                if (useMultiTurn)
                {
                    var evId = _rng.Next(3) == 0 ? "turn_end" : "turn_start";
                    localOps.Add(SsaEventTriggerComposer.BuildGuardedEventOp(
                        registry.Events[evId], EventLifetime.Combat, nextOps, Fresh,
                        cadence: EventCadenceKind.NextNTurns, cadenceCount: _rng.Next(2, 4)));
                }
                else
                {
                    nextOps.Add(new RemoveSelfPowerOp());
                    localOps.Add(new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(nextOps.ToArray()),
                        Algebra: PowerAlgebraKind.InstancedStateful));
                }
                return new SynthesisBlueprint(localOps, []);
            }));
        }

        if (baseCost >= 2)
        {
            archetypes.Add(("cond_cost_mod", isVanilla ? 6.0 : 10.0, () =>
            {
                var condOps = new List<SsaOp>();
                var condVar = SsaConditionComposer.TryBuildCondition(
                    registry, tracker, _rng, Fresh, player, enemyTarget: null, condOps,
                    allowTargetConditions: false, allowZoneCounts: true, allowCompound: false);
                if (condVar is null) return null;
                var setZero = _rng.Next(2) == 0;
                condOps.Add(setZero
                    ? new ConditionalCostModOp(condVar, new IntExpr.Const(0, Upgradable: false), SetAbsolute: true)
                    : new ConditionalCostModOp(condVar, new IntExpr.Const(-Math.Min(baseCost, _rng.Next(1, 3)), Upgradable: false)));
                var localOps = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: _rng.Next(1, 3), forceDamage: false);
                return new SynthesisBlueprint(localOps, condOps);
            }));
        }

        if (!isVanilla && rarity >= CardRarity.Uncommon)
        {
            archetypes.Add(("exhaust_pile_autoplay", 7.0, () =>
            {
                string[] exhPreds = ["shiv", "ethereal", "soul", "attack", "zero_cost"];
                var chosenPred = exhPreds[_rng.Next(exhPreds.Length)];
                var bag = new SsaValue(Fresh("exh_ap"), SsaType.CardBag);
                var localOps = new List<SsaOp>();
                if (baseCost >= 1)
                    localOps.Add(new GainBlockOp(player, new IntExpr.Const(_rng.Next(5, 10)), DamageProps.Powered));
                localOps.Add(new FilterZoneOp(ZoneId.Exhaust, chosenPred, bag));
                if (_rng.Next(2) == 0)
                    localOps.Add(new UpgradeCardsOp(bag));
                localOps.Add(new AutoPlayOp(bag));
                return new SynthesisBlueprint(localOps, [], ForceExhaust: rarity == CardRarity.Rare && _rng.Next(2) == 0);
            }));

            if (baseCost >= 1)
            {
                archetypes.Add(("nightmare_clone", 5.5, () =>
                {
                    var sel = new SsaValue(Fresh("nm_s"), SsaType.CardBag);
                    var cl = new SsaValue(Fresh("nm_c"), SsaType.CardBag);
                    var copies = _rng.Next(2, 4);
                    var localOps = new List<SsaOp>
                    {
                        new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1, Upgradable: false), "any", sel)
                    };
                    if (_rng.Next(2) == 0)
                    {
                        localOps.Add(new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                            new CloneCardOp(sel, new IntExpr.Const(copies, Upgradable: false), cl),
                            new MoveCardsOp(cl, ZoneId.Hand),
                            new RemoveSelfPowerOp()), Algebra: PowerAlgebraKind.InstancedStateful));
                    }
                    else
                    {
                        localOps.Add(new CloneCardOp(sel, new IntExpr.Const(copies, Upgradable: false), cl));
                        localOps.Add(new MoveCardsOp(cl, ZoneId.Hand));
                    }
                    return new SynthesisBlueprint(localOps, [], ForceExhaust: true);
                }));

                archetypes.Add(("decisions_multiplay", 4.5, () =>
                {
                    var sel = new SsaValue(Fresh("dec_s"), SsaType.CardBag);
                    var pred = _rng.Next(2) == 0 ? "skill" : "attack";
                    var times = baseCost >= 2 ? 3 : 2;
                    return new SynthesisBlueprint([
                        new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1, Upgradable: false), pred, sel),
                        new RepeatOp(new IntExpr.Const(times, Upgradable: false), SsaRegion.FromOps(new AutoPlayOp(sel)))
                    ], [], ForceExhaust: true);
                }));

                archetypes.Add(("positive_fill_hand", 4.5, () =>
                {
                    var posToks = registry.GetAllowedTokens(null, randomSlotOnly: true)
                        .Where(t => t.BaseValue > 0 && t.Category != DerivedCardCategory.Status && t.Category != DerivedCardCategory.Curse)
                        .ToArray();
                    if (posToks.Length == 0) return null;
                    var pickedTok = posToks[_rng.Next(posToks.Length)];
                    var hs = new SsaValue(Fresh("fhp_n"), SsaType.Int);
                    var bag = new SsaValue(Fresh("fhp_b"), SsaType.CardBag);
                    return new SynthesisBlueprint([
                        new QueryStatOp(player, "hand_space", hs),
                        new InstantiateTokenOp(pickedTok.Id, null, false, new IntExpr.Var(hs), bag),
                        new MoveCardsOp(bag, ZoneId.Hand)
                    ], [], ForceExhaust: true);
                }));

                archetypes.Add(("self_return_hand", 5.0, () =>
                {
                    var selfRef = new SsaValue("%self", SsaType.CardRef);
                    var localOps = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: 1, forceDamage: false, allowPowerBuff: false);
                    localOps.Add(new MoveCardsOp(selfRef, ZoneId.Hand, ZoneId.Play));
                    return new SynthesisBlueprint(localOps, [], ForbidExhaust: true);
                }));
            }

            archetypes.Add(("hidden_gem_replay", 5.0, () =>
            {
                var bag = new SsaValue(Fresh("hg_b"), SsaType.CardBag);
                var localOps = new List<SsaOp>();
                if (baseCost >= 1)
                    localOps.Add(new GainBlockOp(player, new IntExpr.Const(_rng.Next(4, 8)), DamageProps.Powered));
                localOps.Add(new SampleZoneOp(ZoneId.Draw, new IntExpr.Const(1, Upgradable: false), "no_replay", bag));
                localOps.Add(new ModifyCardOp(bag, CardModKind.AddReplay, new IntExpr.Const(_rng.Next(1, 3)), CardModLifetime.Combat));
                return new SynthesisBlueprint(localOps, []);
            }));

            archetypes.Add(("top_of_draw_autoplay", 4.5, () =>
            {
                var selfRef = new SsaValue("%self", SsaType.CardRef);
                var st = new SsaValue(Fresh("td_s"), SsaType.Int);
                var cond = new SsaValue(Fresh("td_c"), SsaType.Bool);
                var localOps = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: 1, forceDamage: false, allowPowerBuff: false);
                var localPassives = new List<SsaOp>
                {
                    new OnEventOp("turn_end", EventLifetime.WhileInZone, SsaRegion.FromOps(
                        new QueryStatOp(player, "top_of_draw", st),
                        new CompareIntOp(new IntExpr.Var(st), CompareOp.GreaterThan, new IntExpr.Const(0, false), cond),
                        new IfOp(cond, SsaRegion.FromOps(new AutoPlayOp(selfRef)))), RequiredSelfZone: ZoneId.Draw)
                };
                return new SynthesisBlueprint(localOps, localPassives);
            }));

            archetypes.Add(("exhaust_zone_self_autoplay", 4.5, () =>
            {
                var selfRef = new SsaValue("%self", SsaType.CardRef);
                var evId = _rng.Next(2) == 0 ? "turn_start" : "turn_end";
                var localOps = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: _rng.Next(1, 3), forceDamage: false, allowPowerBuff: false);
                var localPassives = new List<SsaOp>
                {
                    new OnEventOp(evId, EventLifetime.WhileInZone, SsaRegion.FromOps(new AutoPlayOp(selfRef)), RequiredSelfZone: ZoneId.Exhaust)
                };
                return new SynthesisBlueprint(localOps, localPassives, ForceExhaust: _rng.Next(2) == 0);
            }));
        }

        archetypes.Add(("downside_compensated", 14.0, () =>
        {
            var localOps = new List<SsaOp>();
            var dKind = _rng.Next(4);
            if (dKind == 0 && string.Equals(characterId, "silent", StringComparison.OrdinalIgnoreCase))
            {
                var bag = new SsaValue(Fresh("hand_b"), SsaType.CardBag);
                var disc = new SsaValue(Fresh("disc_b"), SsaType.CardBag);
                var cnt = new SsaValue(Fresh("d_cnt"), SsaType.Int);
                localOps.Add(new FilterZoneOp(ZoneId.Hand, "any", bag));
                localOps.Add(new DiscardCardsOp(bag, disc));
                localOps.Add(new CountBagOp(disc, cnt));
                localOps.Add(new DrawCardsOp(new IntExpr.Var(cnt)));
                if (baseCost >= 1 || rarity >= CardRarity.Rare)
                    localOps.Add(new GainBlockOp(player, new IntExpr.Const(_rng.Next(4, 9)), DamageProps.Powered));
                return new SynthesisBlueprint(localOps, []);
            }
            if (dKind == 1 && (!isVanilla || string.Equals(characterId, "ironclad", StringComparison.OrdinalIgnoreCase)))
            {
                localOps.Add(new DrawCardsOp(new IntExpr.Const(_rng.Next(3, 5))));
                if (_rng.Next(2) == 0 && baseCost >= 1)
                    localOps.Add(new GainBlockOp(player, new IntExpr.Const(_rng.Next(5, 9)), DamageProps.Powered));
                localOps.Add(new TurnActionLimitOp(TurnActionKind.CardDraw, new IntExpr.Const(0, Upgradable: false), EventLifetime.ThisTurn));
                return new SynthesisBlueprint(localOps, []);
            }
            if (dKind == 2 && string.Equals(characterId, "ironclad", StringComparison.OrdinalIgnoreCase))
            {
                var pred = _rng.Next(2) == 0 ? "non_attack" : PickPredicateId(allowAny: true, tracker);
                var bag = new SsaValue(Fresh("sw_b"), SsaType.CardBag);
                var exh = new SsaValue(Fresh("sw_ex"), SsaType.CardBag);
                var item = new SsaValue(Fresh("sw_it"), SsaType.CardRef);
                localOps.Add(new FilterZoneOp(ZoneId.Hand, pred, bag));
                localOps.Add(new ExhaustCardsOp(bag, exh));
                localOps.Add(new ForEachOp(exh, new SsaRegion([item], [new GainBlockOp(player, new IntExpr.Const(_rng.Next(4, 8)), DamageProps.Powered)])));
                return new SynthesisBlueprint(localOps, []);
            }
            var dummySelf = new SsaValue("%self", SsaType.CardRef);
            localOps.AddRange(BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: _rng.Next(1, 3), forceDamage: false));
            var fExh = false;
            var fbExh = false;
            if (AppendThemeDownside(localOps, dummySelf, player, allEnemies, enemyTarget, rarity, tracker, allowStatusDownside: true, allowEndTurn: true, ref fExh, ref fbExh))
                return new SynthesisBlueprint(localOps, [], ForceExhaust: fExh, ForbidExhaust: fbExh);
            return null;
        }));

        if (registry.GetAllowedCounters(scopeCharId).Any(c => c.Id == "cards_exhausted_this_turn"))
        {
            archetypes.Add(("exhaust_bonus", 7.0, () =>
            {
                var exCnt = new SsaValue(Fresh("ex_c"), SsaType.Int);
                var cond = new SsaValue(Fresh("cond"), SsaType.Bool);
                return new SynthesisBlueprint([
                    new QueryCounterOp("cards_exhausted_this_turn", exCnt),
                    new CompareIntOp(new IntExpr.Var(exCnt), CompareOp.GreaterThan, new IntExpr.Const(0, Upgradable: false), cond),
                    new IfOp(cond, SsaRegion.FromOps(
                        new GainResourceOp("energy", new IntExpr.Const(2)),
                        new DrawCardsOp(new IntExpr.Const(1)))),
                    new GainBlockOp(player, new IntExpr.Const(_rng.Next(4, 9)), DamageProps.Powered)
                ], []);
            }));
        }

        archetypes.Add(("standard_direct", 42.0, () => null));

        var pickedArchetype = PickWeighted(archetypes, a => a.Weight);
        if (pickedArchetype.Id != "standard_direct" && pickedArchetype.Build() is { } builtBp)
            return builtBp;

        // 5. Standard / Multi-clause Skill + Rich Zone / Cost-Rule / Stance Pipelines
        var bodyCount = rarity >= CardRarity.Rare
            ? _rng.Next(2, 5)
            : (rarity == CardRarity.Uncommon ? _rng.Next(2, 4) : (_rng.Next(3) == 0 ? 1 : _rng.Next(2, 4)));
        ops.AddRange(BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: bodyCount, forceDamage: false));

        if (registry.GetAllowedPredicates(scopeCharId).Any(p => p.Id == "status")
            && registry.GetAllowedTokens(scopeCharId, DerivedCardCategory.CombatToken).Any(t => t.Id == "fuel" && tracker.TokenSlotWeight("fuel") > 0.0)
            && _rng.Next(6) == 0)
        {
            var bag = new SsaValue(Fresh("st_bag"), SsaType.CardBag);
            ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.All, new IntExpr.Const(1), "status", bag));
            ops.Add(new TransformCardsOp(bag, "fuel"));
        }
        else if (ops.Count <= 3 && _rng.Next(3) != 0)
        {
            var variant = _rng.Next(7);
            if (variant == 0 && (!isVanilla || string.Equals(characterId, "ironclad", StringComparison.OrdinalIgnoreCase)))
            {
                var upgSel = new SsaValue(Fresh("upg_sel"), SsaType.CardBag);
                ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", upgSel));
                ops.Add(new UpgradeCardsOp(upgSel));
            }
            else if (variant == 1 && (!isVanilla || string.Equals(characterId, "ironclad", StringComparison.OrdinalIgnoreCase)
                || string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase)))
            {
                var exSel = new SsaValue(Fresh("ex_sel"), SsaType.CardBag);
                ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", exSel));
                ops.Add(new ExhaustCardsOp(exSel));
            }
            else if (variant == 2 && (!isVanilla || characterId is "defect" or "necrobinder" or "ironclad" or "regent" or "colorless"))
            {
                // Curated 5-direction vanilla existing-card zone transitions weighted by vanilla counts
                CuratedAssemblyCatalog.AppendVanillaExistingCardMove(_rng, Fresh, registry, scopeCharId, tracker, ops);
            }
            else if (variant == 3 && registry.Rules.ContainsKey("keep_block_next_turn") && tracker.RuleSlotWeight("keep_block_next_turn", 0.0) > 0)
            {
                ops.Add(new ApplyRuleOp("keep_block_next_turn"));
            }
            else if (variant == 4 && (!isVanilla || characterId is "silent" or "defect" or "necrobinder"))
            {
                var validPreds = registry.GetAllowedPredicates(ScopeCharacterId(tracker))
                    .Where(p => p.Id is not ("any" or "non_attack" or "status" or "shiv") && tracker.PredicateSlotWeight(p) > 0.0)
                    .ToArray();
                var pickedPred = validPreds.Length > 0 ? validPreds[_rng.Next(validPreds.Length)].Id : "skill";
                var life = _rng.Next(2) == 0 ? EventLifetime.ThisTurn : EventLifetime.Combat;
                ops.Add(new ModifyCardCostRuleOp(pickedPred, new IntExpr.Const(0, Upgradable: false), life, new IntExpr.Const(1)));
            }
            else if (variant == 5 && (!isVanilla || string.Equals(characterId, "ironclad", StringComparison.OrdinalIgnoreCase)))
            {
                // Peek top draw -> AutoPlay + Exhaust
                var top = new SsaValue(Fresh("top_s"), SsaType.CardBag);
                ops.Add(new PeekZoneOp(ZoneId.Draw, ZoneEdge.Top, new IntExpr.Const(1, Upgradable: false), top));
                ops.Add(new AutoPlayOp(top));
            }
            else if (variant == 6 && tracker.Config.SupportsSkillKeywordMods(characterId) && _rng.Next(2) == 0)
            {
                if ((!isVanilla || characterId is "necrobinder" or "colorless") && _rng.Next(2) == 0)
                {
                    var rpSel = new SsaValue(Fresh("rpsel"), SsaType.CardBag);
                    ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1, Upgradable: false), "any", rpSel));
                    ops.Add(new ModifyCardOp(rpSel, CardModKind.AddReplay, new IntExpr.Const(1), CardModLifetime.Combat));
                }
                else
                {
                    var kwSel = new SsaValue(Fresh("kwsel"), SsaType.CardBag);
                    var kind = string.Equals(characterId, "silent", StringComparison.OrdinalIgnoreCase) || (!isVanilla && _rng.Next(2) == 0)
                        ? CardModKind.AddSly
                        : CardModKind.AddRetain;
                    ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1, Upgradable: false), kind == CardModKind.AddSly ? "skill" : "any", kwSel));
                    ops.Add(new ModifyCardOp(kwSel, kind, new IntExpr.Const(1, Upgradable: false), CardModLifetime.ThisTurn));
                }
            }
            else if (VanillaExtensionDefinitions.GetSynthesizableAtomicIds(characterId, tracker.FreedomMode, CardType.Skill, rarity) is { Count: > 0 } sklVanillaOps)
            {
                var picked = sklVanillaOps[_rng.Next(sklVanillaOps.Count)];
                ops.Add(VanillaExtensionDefinitions.BuildSynthesizableAtomicOp(picked, _rng, enemyTarget));
            }
            else if (!isVanilla || string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase))
            {
                // General cards_played < K conditional bonus (Defect FTL-like)
                var played = new SsaValue(Fresh("cp"), SsaType.Int);
                var guard = new SsaValue(Fresh("gd"), SsaType.Bool);
                var limit = _rng.Next(2, 4);
                SsaOp[] condPayoff = _rng.Next(3) switch
                {
                    0 => [new DrawCardsOp(new IntExpr.Const(1))],
                    1 => [new GainBlockOp(player, new IntExpr.Const(_rng.Next(5, 8)), DamageProps.Powered)],
                    _ => [new GainResourceOp("energy", new IntExpr.Const(1))]
                };
                ops.Add(new QueryCounterOp("cards_played_this_turn", played));
                ops.Add(new CompareIntOp(new IntExpr.Var(played), CompareOp.LessThan, new IntExpr.Const(limit, Upgradable: false), guard));
                ops.Add(new IfOp(guard, SsaRegion.FromOps(condPayoff)));
            }
        }

        ops = WrapOptionalGuardSnippet(ops, tracker);
        return new SynthesisBlueprint(ops, passives, ForceExhaust: forceExhaust, ForbidExhaust: forbidExhaust);
    }

    private List<SsaOp> WrapOptionalGuardSnippet(List<SsaOp> ops, SsaFrequencyTracker tracker)
    {
        var wrappers = registry.GetAllowedSnippets(ScopeCharacterId(tracker)).Where(s => s.Role == SnippetRole.GuardWrapper).ToArray();
        if (wrappers.Length == 0 || ops.Count < 2 || _rng.Next(4) != 0)
            return ops;

        var wrapper = wrappers[_rng.Next(wrappers.Length)];
        var res = new List<SsaOp>();
        if (_rng.Next(2) == 0)
        {
            res.Add(wrapper.CreateSynthesized(_rng, SsaRegion.FromOps(ops[0])));
            res.AddRange(ops.Skip(1));
        }
        else
        {
            res.Add(ops[0]);
            res.Add(wrapper.CreateSynthesized(_rng, SsaRegion.FromOps(ops.Skip(1).ToArray())));
        }
        return res;
    }

    private bool AppendThemeDownside(
        List<SsaOp> ops,
        SsaValue selfRef,
        TargetExpr player,
        TargetExpr allEnemies,
        TargetExpr enemyTarget,
        CardRarity rarity,
        SsaFrequencyTracker tracker,
        bool allowStatusDownside,
        bool allowEndTurn,
        ref bool forceExhaust,
        ref bool forbidExhaust) =>
        SsaDownsideComposer.TryAppendDownside(
            registry, tracker, _rng, Fresh, ops, selfRef, player, allEnemies, enemyTarget,
            rarity, allowStatusDownside, allowEndTurn, ref forceExhaust, ref forbidExhaust);

    private SsaValue? TryBuildCombatCondition(TargetExpr player, TargetExpr enemyTarget, SsaFrequencyTracker tracker, List<SsaOp> ops) =>
        SsaConditionComposer.TryBuildCondition(
            registry, tracker, _rng, Fresh, player, enemyTarget, ops,
            allowTargetConditions: true,
            allowZoneCounts: true,
            allowCompound: tracker.FreedomMode == SynthesisFreedomMode.FreeChaos);

    private List<SsaOp> BuildFatalRewardOps(TargetExpr player, SsaFrequencyTracker tracker, CardRarity rarity)
    {
        var scopeCharId = ScopeCharacterId(tracker);
        var allowMaxHp = (tracker.FreedomMode == SynthesisFreedomMode.FreeChaos || string.Equals(characterId, "ironclad", StringComparison.OrdinalIgnoreCase)) && rarity >= CardRarity.Rare;
        var allowGold = registry.GetAllowedResources(scopeCharId).Any(r => r.Id == "gold")
            && (tracker.FreedomMode == SynthesisFreedomMode.FreeChaos || string.Equals(characterId, "colorless", StringComparison.OrdinalIgnoreCase))
            && rarity >= CardRarity.Rare;
        var choices = new List<int>();
        if (registry.GetAllowedPowers(scopeCharId).Any(p => p.Id == "strength" && tracker.PowerSlotWeight(p) > 0.0))
            choices.Add(0);
        if (tracker.FreedomMode == SynthesisFreedomMode.FreeChaos || string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase))
            choices.Add(1);
        if (allowGold) choices.Add(2);
        if (allowMaxHp) choices.Add(3);
        if (tracker.FreedomMode == SynthesisFreedomMode.FreeChaos) choices.Add(4);
        if (choices.Count == 0) choices.Add(1);
        var choice = choices[_rng.Next(choices.Count)];
        return choice switch
        {
            0 => [new ModifyPowerOp(player, "strength", new IntExpr.Const(_rng.Next(2, 4)))],
            1 => [new GainResourceOp("energy", new IntExpr.Const(2)), new DrawCardsOp(new IntExpr.Const(2))],
            2 => [new GainResourceOp("gold", new IntExpr.Const(20))],
            3 => [new GainResourceOp("max_hp", new IntExpr.Const(3))],
            _ => BuildFatalUpgradeAllOps()
        };
    }

    private List<SsaOp> BuildFatalUpgradeAllOps()
    {
        var bag = new SsaValue(Fresh("f_upg"), SsaType.CardBag);
        return
        [
            new SelectCardsOp(ZoneId.Hand, SelectionMode.All, new IntExpr.Const(1), "any", bag),
            new UpgradeCardsOp(bag)
        ];
    }

    private string PickPredicateId(bool allowAny, SsaFrequencyTracker tracker)
    {
        var scopeCharId = ScopeCharacterId(tracker);
        var preds = registry.GetAllowedPredicates(scopeCharId)
            .Where(p => (allowAny || p.Id is not ("any" or "non_attack" or "status" or "no_replay")) && tracker.PredicateSlotWeight(p) > 0.0)
            .ToArray();
        if (preds.Length == 0) return "attack";
        var isFreeChaos = tracker.FreedomMode == SynthesisFreedomMode.FreeChaos;
        return PickWeighted(preds, p =>
        {
            var w = tracker.PredicateSlotWeight(p);
            if (isFreeChaos && p.Id is "power" or "attack" or "skill")
                w *= p.Id == "power" ? 2.6 : 1.6;
            return w;
        }).Id;
    }

    private List<SsaOp> BuildBodyOps(
        TargetExpr player,
        TargetExpr allEnemies,
        TargetExpr enemyTarget,
        IReadOnlyList<SsaValue> scopedParams,
        SsaFrequencyTracker tracker,
        int count,
        bool forceDamage,
        bool allowPowerBuff = true)
    {
        var ops = new List<SsaOp>();
        var cardParam = scopedParams.FirstOrDefault(p => p.Type == SsaType.CardRef);
        var usedChoices = new HashSet<int>();

        var isFreeChaos = tracker.FreedomMode == SynthesisFreedomMode.FreeChaos;
        var scopeCharId = ScopeCharacterId(tracker);
        var positiveTokens = registry.GetAllowedTokens(scopeCharId, randomSlotOnly: true)
            .Where(t => t.BaseValue > 0 && t.Category != DerivedCardCategory.Status && tracker.TokenSlotWeight(t.Id) > 0.0)
            .ToArray();
        var statusTokens = registry.GetAllowedTokens(scopeCharId, DerivedCardCategory.Status)
            .Where(t => tracker.TokenSlotWeight(t.Id) > 0.0)
            .ToArray();
        var allowedOrbs = registry.GetAllowedOrbs(scopeCharId)
            .Where(o => tracker.OrbSlotWeight(o) > 0.0)
            .ToArray();
        var debuffPowers = registry.GetAllowedPowers(scopeCharId)
            .Where(p => p.IsDebuff && p.Algebra == PowerAlgebraKind.AdditiveGroup && p.Id != "strength_loss_this_turn" && tracker.PowerSlotWeight(p) > 0.0)
            .ToArray();
        var buffPowers = allowPowerBuff
            ? registry.GetAllowedPowers(scopeCharId)
                .Where(p => !p.IsDebuff && p.Id is not ("strength_this_turn" or "strength_gain") && tracker.PowerSlotWeight(p) > 0.0)
                .ToArray()
            : [];
        var allowedRes = registry.GetAllowedResources(scopeCharId)
            .Where(r => r.AllowRandomGain
                && (allowPowerBuff || r.Id != "energy")
                && tracker.ResourceSlotWeight(r) > 0.0)
            .ToArray();
        var isColorless = string.Equals(characterId, "colorless", StringComparison.OrdinalIgnoreCase);

        var allowSamplePool = isFreeChaos || isColorless
            || string.Equals(characterId, "regent", StringComparison.OrdinalIgnoreCase)
            || string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase);

        for (var i = 0; i < count; i++)
        {
            var candidates = new List<(string Family, int Choice)>
            {
                ("block", 1)
            };
            if (forceDamage) candidates.Add(("damage", 0));
            if (positiveTokens.Length > 0) candidates.Add(("token", 2));
            else if (isColorless) candidates.Add(("sample_pool", 2));
            if (buffPowers.Length > 0) candidates.Add(("power_buff", 3));
            if (debuffPowers.Length > 0) candidates.Add(("power_debuff", 30));
            if (allowedRes.Length > 0) candidates.Add(("resource", 4));
            if (allowedOrbs.Length > 0 && (isFreeChaos || string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase))) candidates.Add(("orb", 5));
            if (statusTokens.Length > 0 && (isFreeChaos || string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase) || string.Equals(characterId, "fool", StringComparison.OrdinalIgnoreCase)))
                candidates.Add(("status_draw", 6));
            candidates.Add(("draw", 60));
            if (allowSamplePool) candidates.Add(("sample_pool", 7));
            if (cardParam is not null) candidates.Add(("clone", 8));
            if ((isFreeChaos || string.Equals(characterId, "silent", StringComparison.OrdinalIgnoreCase)) && tracker.ActionWeight("discard") > 0.0)
                candidates.Add(("discard", 9));

            int choice;
            if (forceDamage && i == 0)
            {
                choice = 0;
            }
            else
            {
                var weighted = candidates.Where(c => tracker.ActionWeight(c.Family) > 0.0).ToArray();
                if (weighted.Length == 0) weighted = [.. candidates];
                var filtered = weighted.Where(c => !usedChoices.Contains(c.Choice)).ToArray();
                if (filtered.Length == 0) filtered = weighted;
                choice = PickWeighted(filtered, c => tracker.ActionWeight(c.Family)).Choice;
            }
            usedChoices.Add(choice);
            switch (choice)
            {
                case 0:
                    var tgt = forceDamage && enemyTarget is TargetExpr.SelectedEnemy
                        ? enemyTarget
                        : (_rng.Next(6) == 0 ? new TargetExpr.LowestHpEnemy() : (_rng.Next(2) == 0 ? enemyTarget : allEnemies));
                    var dmgProps = (isFreeChaos || string.Equals(characterId, "necrobinder", StringComparison.OrdinalIgnoreCase)) && _rng.Next(7) == 0
                        ? DamageProps.Unblockable
                        : DamageProps.Powered;
                    ops.Add(new DealDamageOp(tgt, new IntExpr.Const(_rng.Next(5, 11)), new IntExpr.Const(1), dmgProps));
                    break;
                case 1:
                    ops.Add(new GainBlockOp(player, new IntExpr.Const(_rng.Next(4, 10)), DamageProps.Powered));
                    break;
                case 2 when positiveTokens.Length > 0:
                    var tk = PickWeighted(positiveTokens, t => tracker.TokenSlotWeight(t.Id));
                    var enchants = registry.Enchants.Values.ToArray();
                    var allowEnchant = tk.CanBeEnchanted && tk.IsAttack
                        && tracker.Config.SupportsEnchantTokens(characterId);
                    var ench = allowEnchant && enchants.Length > 0 && _rng.Next(3) == 0 ? enchants[_rng.Next(enchants.Length)].Id : null;
                    var bag = new SsaValue(Fresh("tok"), SsaType.CardBag);
                    ops.Add(new InstantiateTokenOp(tk.Id, ench, Upgraded: _rng.Next(4) == 0,
                        new IntExpr.Const(_rng.Next(1, 3)), bag));
                    ops.Add(new MoveCardsOp(bag, CuratedAssemblyCatalog.PickGeneratedCardDestination(_rng, isDownside: false)));
                    break;
                case 2 when isColorless:
                {
                    var pBag = new SsaValue(Fresh("cpool"), SsaType.CardBag);
                    ops.Add(new SamplePoolOp("colorless_pool", new IntExpr.Const(1), "any", pBag));
                    ops.Add(new MoveCardsOp(pBag, CuratedAssemblyCatalog.PickGeneratedCardDestination(_rng, isDownside: false)));
                    break;
                }
                case 3 when buffPowers.Length > 0:
                    var bpw = PickWeighted(buffPowers, p => tracker.PowerSlotWeight(p));
                    var buffAmt = bpw.Id is "aim" or "stretch" or "vigor" ? _rng.Next(4, 9) : _rng.Next(1, 3);
                    ops.Add(new ModifyPowerOp(player, bpw.Id, new IntExpr.Const(buffAmt)));
                    break;
                case 30 when debuffPowers.Length > 0:
                    if (isFreeChaos && _rng.Next(7) == 0)
                    {
                        ops.Add(new ModifyPowerOp(_rng.Next(2) == 0 ? allEnemies : enemyTarget, "strength", new IntExpr.Const(-_rng.Next(1, 3))));
                        break;
                    }
                    var pw = PickWeighted(debuffPowers, p => tracker.PowerSlotWeight(p));
                    ops.Add(new ModifyPowerOp(_rng.Next(2) == 0 ? allEnemies : enemyTarget, pw.Id,
                        new IntExpr.Const(pw.Id == "doom" ? _rng.Next(8, 15) : _rng.Next(1, 4))));
                    break;
                case 4 when allowedRes.Length > 0:
                    var rs = PickWeighted(allowedRes, r => tracker.ResourceSlotWeight(r));
                    var minGain = Math.Max(1, rs.MinRandomGain);
                    var maxGain = Math.Max(minGain, rs.MaxRandomGain);
                    var resAmt = minGain == maxGain ? minGain : _rng.Next(minGain, maxGain + 1);
                    ops.Add(new GainResourceOp(rs.Id, new IntExpr.Const(resAmt)));
                    break;
                case 5 when allowedOrbs.Length > 0:
                    var orbRoll = _rng.Next(6);
                    if (orbRoll == 0 && tracker.Config.SupportsOrbActions(characterId))
                    {
                        ops.Add(new EvokeOrbOp("rightmost", new IntExpr.Const(1)));
                    }
                    else if (orbRoll == 1 && tracker.Config.SupportsOrbActions(characterId))
                    {
                        ops.Add(new TriggerOrbPassiveOp("rightmost", new IntExpr.Const(1, Upgradable: false)));
                    }
                    else if (orbRoll == 2)
                    {
                        ops.Add(new ChannelOrbOp("random", new IntExpr.Const(1)));
                    }
                    else
                    {
                        var orb = PickWeighted(allowedOrbs, o => tracker.OrbSlotWeight(o) * (_activeCoherence?.SupplyBoostForTag($"orb:{o.Id}") ?? 1.0) * (_activeCoherence?.SupplyBoostForTag("orb:any") ?? 1.0));
                        ops.Add(new ChannelOrbOp(orb.Id, new IntExpr.Const(_rng.Next(1, 3))));
                    }
                    break;
                case 6 when statusTokens.Length > 0:
                {
                    var st = PickWeighted(statusTokens, t => tracker.TokenSlotWeight(t.Id));
                    var stBag = new SsaValue(Fresh("status"), SsaType.CardBag);
                    ops.Add(new DrawCardsOp(new IntExpr.Const(2)));
                    usedChoices.Add(60);
                    ops.Add(new InstantiateTokenOp(st.Id, null, Upgraded: false, new IntExpr.Const(1), stBag));
                    ops.Add(new MoveCardsOp(stBag, st.Id == "sadness" ? ZoneId.Hand : ZoneId.Discard));
                    break;
                }
                case 60:
                    ops.Add(new DrawCardsOp(new IntExpr.Const(1)));
                    usedChoices.Add(6);
                    usedChoices.Add(9);
                    break;
                case 7 when allowSamplePool:
                {
                    var pBag = new SsaValue(Fresh("cpool"), SsaType.CardBag);
                    var poolId = _rng.Next(4) switch
                    {
                        0 when (isFreeChaos || string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase)) && registry.Pools.ContainsKey("any_power_pool") => "any_power_pool",
                        1 when (isFreeChaos || string.Equals(characterId, "fool", StringComparison.OrdinalIgnoreCase)) && registry.Pools.ContainsKey("tarot_pool") => "tarot_pool",
                        2 when registry.Pools.ContainsKey("other_character_pool") => "other_character_pool",
                        _ => "colorless_pool"
                    };
                    if (_rng.Next(2) == 0)
                    {
                        var selBag = new SsaValue(Fresh("csel"), SsaType.CardBag);
                        ops.Add(new SamplePoolOp(poolId, new IntExpr.Const(3, Upgradable: false), "any", pBag));
                        ops.Add(new SelectFromBagOp(pBag, new IntExpr.Const(1, Upgradable: false), selBag));
                        ops.Add(new MoveCardsOp(selBag, ZoneId.Hand));
                    }
                    else
                    {
                        ops.Add(new SamplePoolOp(poolId, new IntExpr.Const(1), "any", pBag));
                        ops.Add(new MoveCardsOp(pBag, ZoneId.Hand));
                    }
                    break;
                }
                case 8 when cardParam is not null:
                    var cp = new SsaValue(Fresh("copy"), SsaType.CardBag);
                    ops.Add(new CloneCardOp(cardParam, new IntExpr.Const(1), cp));
                    ops.Add(new MoveCardsOp(cp, ZoneId.Hand));
                    break;
                case 9:
                {
                    var dSel = new SsaValue(Fresh("dis"), SsaType.CardBag);
                    ops.Add(new DrawCardsOp(new IntExpr.Const(_rng.Next(1, 3))));
                    usedChoices.Add(60);
                    ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", dSel));
                    ops.Add(new DiscardCardsOp(dSel));
                    break;
                }
                default:
                    ops.Add(new GainBlockOp(player, new IntExpr.Const(_rng.Next(4, 9)), DamageProps.Powered));
                    break;
            }
        }
        return ops;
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

    private string? PickAllowedResource(SsaFrequencyTracker tracker)
    {
        var resources = registry.GetAllowedResources(ScopeCharacterId(tracker))
            .Where(r => r.AllowRandomThreshold && tracker.ResourceSlotWeight(r) > 0.0)
            .ToArray();
        return resources.Length > 0 ? PickWeighted(resources, r => tracker.ResourceSlotWeight(r)).Id : null;
    }

    private SsaPatternKind PickPattern(CardRarity rarity, CardType type, SsaFrequencyTracker tracker)
    {
        var patterns = Enum.GetValues<SsaPatternKind>();
        return PickWeighted(patterns, p => tracker.PatternWeight(rarity, type, p));
    }

    private T PickWeighted<T>(IReadOnlyList<T> items, Func<T, double> weightFn)
    {
        var weights = items.Select(i => Math.Max(0.0, weightFn(i))).ToArray();
        var total = weights.Sum();
        if (total <= 0) return items[_rng.Next(items.Count)];
        var roll = _rng.NextDouble() * total;
        var acc = 0.0;
        for (var i = 0; i < items.Count; i++)
        {
            acc += weights[i];
            if (roll <= acc) return items[i];
        }
        return items[^1];
    }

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
        ops.Any(op => op is DealDamageOp
            || (op is CustomOp cu && registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var ch) && ch.ProducesImmediateDamage)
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

    private bool TryBuildCoherenceEnablerEntry(
        string orphanTag,
        SynthesizedPoolEntry templateSlot,
        bool balanced,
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

        if (orphanTag.StartsWith("token:", StringComparison.Ordinal))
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
        else if (orphanTag == "mechanic:arrow")
        {
            ops.Add(new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 4 : 6), DamageProps.Powered));
            ops.Add(new GainResourceOp("arrow_slot", new IntExpr.Const(1)));
        }
        else if (orphanTag.StartsWith("power:", StringComparison.Ordinal))
        {
            var pwrId = orphanTag["power:".Length..];
            if (!registry.Powers.TryGetValue(pwrId, out var pd)) return false;
            var tgt = pd.IsDebuff
                ? (TargetExpr)new TargetExpr.AllEnemies(env.First(v => v.Name == "%all_enemies"))
                : player;
            ops.Add(new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 4 : 6), DamageProps.Powered));
            ops.Add(new ModifyPowerOp(tgt, pwrId, new IntExpr.Const(pd.IsDebuff ? 3 : 1)));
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
        var upgs = _upgrader.GenerateCandidates(reconciled);
        if (upgs.Count == 0) return false;
        var eval = costModel.Evaluate(reconciled);
        var range = SsaBudgetEnvelope.RangeFor(rarity, SsaBudgetEnvelope.EffectiveBudgetCost(reconciled, costModel), balanced);
        enablerEntry = new SynthesizedPoolEntry(reconciled, upgs[0].UpgradedCard, SsaPatternKind.Direct, eval, range);
        return true;
    }

}
