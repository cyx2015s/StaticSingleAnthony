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
    IReadOnlyDictionary<SsaPatternKind, int> PatternCounts);

/// <summary>
/// Constrained SSA card and pool synthesizer using PCFG priors, closed-loop rejection-bias feedback,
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
    private readonly HashSet<string> _seenSignatures = new(StringComparer.Ordinal);
    private readonly SsaBudgetEnvelope _budget = new(costModel);
    private readonly SsaUpgradeRewriter _upgrader = new(registry, costModel);
    private int _varCounter;

    private string Fresh(string prefix) => $"%{prefix}_{_varCounter++}";

    public SsaCard SynthesizeValidCard(CardType cardType, CardRarity rarity, int cost)
    {
        var tracker = new SsaFrequencyTracker(SsaFrequencyTracker.BuildDefaultSeedCorpus(), registry, characterId, frequency);
        return SynthesizeWithPolicy(cardType, rarity, cost, tracker, balanced: true, out _).BaseCard;
    }

    public GeneratedPoolReport GenerateCharacterPool(
        CharacterPoolProfile profile,
        IEnumerable<SsaCard>? referenceCards = null,
        bool balanced = true)
    {
        var plan = profile.BuildShellPlan(seed);
        var freq = profile.Frequency ?? frequency;
        return referenceCards is null
            ? GeneratePool(plan, balanced: balanced, frequencyConfig: freq)
            : GeneratePoolFromCards(plan, referenceCards, balanced: balanced, frequencyConfig: freq);
    }

    public GeneratedPoolReport GeneratePool(
        IReadOnlyList<(CardRarity Rarity, CardType Type, int Cost)> shellPlan,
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
        GeneratePoolWithTracker(shellPlan,
            SsaFrequencyTracker.FromSsaCards(referenceCards, registry, characterId: characterId, frequencyConfig: frequencyConfig ?? frequency),
            balanced);

    private GeneratedPoolReport GeneratePoolWithTracker(
        IReadOnlyList<(CardRarity Rarity, CardType Type, int Cost)> shellPlan,
        SsaFrequencyTracker tracker,
        bool balanced)
    {
        var entries = new List<SynthesizedPoolEntry>(shellPlan.Count);
        var patternCounts = new Dictionary<SsaPatternKind, int>();
        var tokenProducers = new Dictionary<string, int>(StringComparer.Ordinal);
        var inBudget = 0;

        foreach (var (rarity, type, cost) in shellPlan)
        {
            var entry = SynthesizeWithPolicy(type, rarity, cost, tracker, balanced, out var pattern);
            tracker.Observe(entry.BaseCard, pattern);
            entries.Add(entry);
            patternCounts[pattern] = patternCounts.GetValueOrDefault(pattern) + 1;
            CountProducedTokens(entry.BaseCard.Body, tokenProducers);
            if (entry.BaseEvaluation.EffectValue >= entry.TargetBudget.Min * 0.88
                && entry.BaseEvaluation.EffectValue <= entry.TargetBudget.Max * 1.12)
            {
                inBudget++;
            }
        }

        return new GeneratedPoolReport(
            entries,
            inBudget,
            _seenSignatures.Count,
            tokenProducers,
            patternCounts);
    }

    private SynthesizedPoolEntry SynthesizeWithPolicy(
        CardType requestedType,
        CardRarity rarity,
        int baseCost,
        SsaFrequencyTracker tracker,
        bool balanced,
        out SsaPatternKind chosenPattern)
    {
        for (var attempt = 0; attempt < 384; attempt++)
        {
            _varCounter = 0;
            var pattern = PickPattern(rarity, requestedType, tracker);
            var target = requestedType == CardType.Attack && _rng.Next(2) == 0
                ? TargetMode.SingleEnemy
                : TargetMode.Other;
            var env = SsaCard.DefaultEnvironment(target);
            var player = new TargetExpr.PlayerSelf();
            var allEnemies = new TargetExpr.AllEnemies(env.First(v => v.Name == "%all_enemies"));
            var enemyTarget = target == TargetMode.SingleEnemy
                ? (TargetExpr)new TargetExpr.SelectedEnemy(env.First(v => v.Name == "%target"))
                : new TargetExpr.RandomEnemy();

            var ops = BuildPatternOps(pattern, requestedType, player, allEnemies, enemyTarget, env, tracker);
            var hasImmDmg = ContainsImmediateDamage(ops);
            if (requestedType == CardType.Attack && !hasImmDmg)
                continue;
            if (requestedType == CardType.Skill && hasImmDmg)
                continue;
            var actualType = requestedType;

            if (actualType == CardType.Attack && target == TargetMode.SingleEnemy && !UsesSelectedEnemy(ops))
                continue;
            if (actualType != CardType.Attack && target == TargetMode.SingleEnemy)
                continue;

            var customKeywords = new List<string>();
            var finalCost = baseCost;
            foreach (var ck in registry.GetAllowedCustomKeywords(characterId))
            {
                var kwProb = Math.Clamp(0.16 * tracker.KeywordWeight(ck.Id), 0.0, 0.85);
                if (_rng.NextDouble() < kwProb)
                {
                    customKeywords.Add(ck.Id);
                    finalCost = Math.Max(finalCost, ck.MinEnergyCost);
                }
            }

            var keywords = new List<CardKeyword>();
            if (actualType == CardType.Skill && baseCost >= 1 && _rng.NextDouble() < 0.14 * tracker.KeywordWeight("exhaust"))
                keywords.Add(CardKeyword.Exhaust);
            if (actualType != CardType.Power && _rng.NextDouble() < 0.06 * tracker.KeywordWeight("retain"))
                keywords.Add(CardKeyword.Retain);
            if (!keywords.Contains(CardKeyword.Retain) && _rng.NextDouble() < 0.05 * tracker.KeywordWeight("ethereal"))
                keywords.Add(CardKeyword.Ethereal);
            if (actualType != CardType.Attack && _rng.NextDouble() < 0.04 * tracker.KeywordWeight("innate"))
                keywords.Add(CardKeyword.Innate);
            if (actualType != CardType.Power && tracker.KeywordWeight("sly") > 1.0 && _rng.NextDouble() < 0.06 * tracker.KeywordWeight("sly"))
                keywords.Add(CardKeyword.Sly);

            var shell = new CardShell($"gen_{seed}_{attempt}", "随机生成牌", "Generated Card",
                finalCost, actualType, target, rarity, keywords, customKeywords);
            var rawCard = new SsaCard(shell, env, SsaRegion.FromOps(ops.ToArray()));
            if (!SsaValidator.Validate(rawCard).IsValid) continue;

            if (!_budget.TryReconcile(rawCard, balanced, out var reconciled))
                continue;

            var upgrades = _upgrader.GenerateCandidates(reconciled);
            if (upgrades.Count == 0) continue;

            var sig = SsaCanonicalizer.StructuralSignature(reconciled);
            if (_seenSignatures.Add(sig))
            {
                chosenPattern = pattern;
                var eval = costModel.Evaluate(reconciled);
                var range = SsaBudgetEnvelope.RangeFor(rarity, SsaBudgetEnvelope.EffectiveCost(reconciled), balanced);
                return new SynthesizedPoolEntry(reconciled, upgrades[0].UpgradedCard, pattern, eval, range);
            }
        }
        throw new InvalidOperationException($"Failed to synthesize a unique valid SSA card for {rarity}/{requestedType}.");
    }

    private List<SsaOp> BuildPatternOps(
        SsaPatternKind pattern,
        CardType cardType,
        TargetExpr player,
        TargetExpr allEnemies,
        TargetExpr enemyTarget,
        IReadOnlyList<SsaValue> env,
        SsaFrequencyTracker tracker)
    {
        var ops = new List<SsaOp>();

        if (pattern == SsaPatternKind.EventTrigger)
        {
            if (cardType == CardType.Power && (_rng.Next(5) == 0 || (string.Equals(characterId, "colorless", StringComparison.OrdinalIgnoreCase) && _rng.Next(2) == 0)))
            {
                var initAmt = _rng.Next(4, 9);
                var stepAmt = _rng.Next(2, 6);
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
                ops.Add(new OnEventOp(
                    evId,
                    EventLifetime.Combat,
                    body,
                    Algebra: PowerAlgebraKind.InstancedStateful,
                    StateSlots: [new PowerStateSlot("counter", SsaType.Int, new IntExpr.Const(initAmt), ExposedAsAmount: true)]));
                return ops;
            }

            var events = (cardType == CardType.Power
                ? registry.GetAllowedEvents(characterId).Where(e => e.AllowInRandomEventSlot)
                : registry.GetAllowedEvents(characterId).Where(e => e.AllowInRandomEventSlot && e.ExpectedTriggersThisTurn > 0))
                .Where(e => tracker.EventSlotWeight(e.Id) > 0.0)
                .ToArray();
            if (events.Length == 0) return ops;
            var evDesc = PickWeighted(events, e => tracker.EventSlotWeight(e.Id));
            var lifetime = cardType == CardType.Power ? EventLifetime.Combat : EventLifetime.ThisTurn;
            var bodyOps = BuildBodyOps(player, allEnemies, new TargetExpr.RandomEnemy(), evDesc.PayloadParameters,
                tracker, count: _rng.Next(1, 3), forceDamage: false);

            if (evDesc.Id is "card_played" or "card_drawn"
                && evDesc.PayloadParameters.FirstOrDefault(p => p.Type == SsaType.CardRef) is { } cardParam
                && _rng.Next(2) == 0)
            {
                var preds = registry.GetAllowedPredicates(characterId)
                    .Where(p => p.Id is not ("any" or "non_attack"))
                    .ToArray();
                if (preds.Length > 0)
                {
                    var pickedPred = PickWeighted(preds, p => tracker.PredicateSlotWeight(p));
                    var chkVar = new SsaValue(Fresh("chk"), SsaType.Bool);
                    var wrapped = new SsaOp[]
                    {
                        new CheckCardOp(cardParam, pickedPred.Id, chkVar),
                        new IfOp(chkVar, SsaRegion.FromOps(bodyOps.ToArray()))
                    };
                    ops.Add(new OnEventOp(evDesc.Id, lifetime, new SsaRegion(evDesc.PayloadParameters, wrapped),
                        Algebra: PowerAlgebraKind.InstancedStateful));
                    return ops;
                }
            }

            ops.Add(new OnEventOp(evDesc.Id, lifetime, new SsaRegion(evDesc.PayloadParameters, bodyOps),
                Algebra: PowerAlgebraKind.InstancedStateful));
            return ops;
        }

        if (cardType == CardType.Power)
        {
            var buffPowers = registry.GetAllowedPowers(characterId)
                .Where(p => !p.IsDebuff && p.Id is not ("strength_this_turn" or "strength_gain"))
                .ToArray();
            if (buffPowers.Length > 0)
            {
                var picked = PickWeighted(buffPowers, p => tracker.PowerSlotWeight(p));
                ops.Add(new ModifyPowerOp(player, picked.Id, new IntExpr.Const(_rng.Next(1, 4))));
                return ops;
            }
        }

        if (pattern == SsaPatternKind.ExhaustForEach)
        {
            var predicates = registry.GetAllowedPredicates(characterId).ToArray();
            var pred = predicates[_rng.Next(predicates.Length)];
            var zone = _rng.Next(2) == 0 ? ZoneId.Hand : ZoneId.Discard;
            var bag = new SsaValue(Fresh("bag"), SsaType.CardBag);
            var exh = new SsaValue(Fresh("exh"), SsaType.CardBag);
            var item = new SsaValue(Fresh("item"), SsaType.CardRef);
            ops.Add(new FilterZoneOp(zone, pred.Id, bag));
            ops.Add(new ExhaustCardsOp(bag, exh));
            var loopBody = BuildBodyOps(player, allEnemies, enemyTarget, [item], tracker, count: 1, forceDamage: cardType == CardType.Attack);
            ops.Add(new ForEachOp(exh, new SsaRegion([item], loopBody)));
            return ops;
        }

        if (pattern == SsaPatternKind.ResourceIfElse)
        {
            var resId = PickAllowedResource(tracker);
            if (resId is not null)
            {
                var rVal = new SsaValue(Fresh("res"), SsaType.Int);
                var cmpVal = new SsaValue(Fresh("cond"), SsaType.Bool);
                var threshold = resId == "gold" ? 100 : 2;
                ops.Add(new QueryResourceOp(player, resId, rVal));
                ops.Add(new CompareIntOp(new IntExpr.Var(rVal), CompareOp.GreaterThan, new IntExpr.Const(threshold), cmpVal));
                var thenOps = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: 1, forceDamage: cardType == CardType.Attack);
                var elseOps = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: 1, forceDamage: false);
                var thenReg = SsaRegion.FromOps(thenOps.ToArray());
                var elseReg = SsaRegion.FromOps(elseOps.ToArray());
                if (SsaCanonicalizer.RegionSignature(thenReg) != SsaCanonicalizer.RegionSignature(elseReg))
                {
                    ops.Add(new IfOp(cmpVal, thenReg, elseReg));
                    return ops;
                }
            }
        }

        if (pattern == SsaPatternKind.RepeatOrRatio && cardType == CardType.Skill)
        {
            var resId = PickAllowedResource(tracker);
            if (resId is not null)
            {
                var rVal = new SsaValue(Fresh("sk_res"), SsaType.Int);
                var scaled = new SsaValue(Fresh("sk_sc"), SsaType.Int);
                var divisor = resId == "gold" ? _rng.Next(12, 22) : 1;
                ops.Add(new QueryResourceOp(player, resId, rVal));
                ops.Add(new RatioScaleOp(rVal, Multiplier: _rng.Next(1, 3), Divisor: divisor, scaled));
                ops.Add(new GainBlockOp(player, new IntExpr.Var(scaled), DamageProps.Powered));
                return ops;
            }
        }

        if (pattern == SsaPatternKind.RepeatOrRatio && cardType == CardType.Attack)
        {
            var hasExhaustCounter = registry.GetAllowedCounters(characterId).Any(c => c.Id == "cards_exhausted_this_turn");
            var variant = _rng.Next(hasExhaustCounter ? 3 : 2);
            if (variant == 0)
            {
                var gold = new SsaValue(Fresh("gold"), SsaType.Int);
                var scaled = new SsaValue(Fresh("scaled"), SsaType.Int);
                ops.Add(new QueryResourceOp(player, "gold", gold));
                ops.Add(new RatioScaleOp(gold, Multiplier: 1, Divisor: _rng.Next(8, 16), scaled));
                ops.Add(new DealDamageOp(enemyTarget, new IntExpr.Var(scaled), new IntExpr.Const(1), DamageProps.Powered));
            }
            else if (variant == 1 && !hasExhaustCounter && _rng.Next(2) == 0)
            {
                var hits = _rng.Next(2, 4);
                ops.Add(new DealDamageOp(enemyTarget, new IntExpr.Const(_rng.Next(4, 8)), new IntExpr.Const(hits), DamageProps.Powered));
            }
            else if (variant == 1)
            {
                var vuln = new SsaValue(Fresh("vuln"), SsaType.Int);
                var bonus = new SsaValue(Fresh("bonus"), SsaType.Int);
                var sum = new SsaValue(Fresh("sum"), SsaType.Int);
                ops.Add(new QueryPowerOp(enemyTarget, "vulnerable", vuln));
                ops.Add(new RatioScaleOp(vuln, Multiplier: _rng.Next(2, 4), Divisor: 1, bonus));
                ops.Add(new AddIntOp(new IntExpr.Const(_rng.Next(4, 9)), new IntExpr.Var(bonus), sum));
                ops.Add(new DealDamageOp(enemyTarget, new IntExpr.Var(sum), new IntExpr.Const(1), DamageProps.Powered));
            }
            else
            {
                var cnt = new SsaValue(Fresh("exh_cnt"), SsaType.Int);
                var hits = new SsaValue(Fresh("hits"), SsaType.Int);
                ops.Add(new QueryCounterOp("cards_exhausted_this_turn", cnt));
                ops.Add(new AddIntOp(new IntExpr.Const(1, Upgradable: false), new IntExpr.Var(cnt), hits));
                ops.Add(new DealDamageOp(enemyTarget, new IntExpr.Const(_rng.Next(4, 8)), new IntExpr.Var(hits), DamageProps.Powered));
            }
            return ops;
        }

        // Direct (rich Skill/Attack idioms + optional GuardWrapper snippets + Fuel/Status conversions + scaling)
        var bodyCount = cardType == CardType.Skill ? _rng.Next(1, 4) : _rng.Next(1, 3);
        var direct = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: bodyCount, forceDamage: cardType == CardType.Attack);
        if (cardType == CardType.Skill
            && registry.GetAllowedPredicates(characterId).Any(p => p.Id == "status")
            && registry.GetAllowedTokens(characterId, DerivedCardCategory.CombatToken).Any(t => t.Id == "fuel" && tracker.TokenSlotWeight("fuel") > 0.0)
            && _rng.Next(6) == 0)
        {
            var bag = new SsaValue(Fresh("st_bag"), SsaType.CardBag);
            direct.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.All, new IntExpr.Const(1), "status", bag));
            direct.Add(new TransformCardsOp(bag, "fuel"));
        }
        else if (cardType == CardType.Skill && direct.Count <= 2 && _rng.Next(3) == 0)
        {
            var variant = _rng.Next(4);
            if (variant == 0)
            {
                // Armaments / Upgrade pattern
                var upgSel = new SsaValue(Fresh("upg_sel"), SsaType.CardBag);
                direct.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", upgSel));
                direct.Add(new UpgradeCardsOp(upgSel));
            }
            else if (variant == 1)
            {
                // Burning Pact / True Grit pattern
                var exSel = new SsaValue(Fresh("ex_sel"), SsaType.CardBag);
                direct.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", exSel));
                direct.Add(new ExhaustCardsOp(exSel));
            }
            else if (variant == 2)
            {
                // Retrieve from Discard pattern
                var retSel = new SsaValue(Fresh("ret_sel"), SsaType.CardBag);
                direct.Add(new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, new IntExpr.Const(1), "any", retSel));
                direct.Add(new MoveCardsOp(retSel, ZoneId.Hand, ExplicitSource: ZoneId.Discard));
            }
            else
            {
                // Composable utility rules (keep block next turn OR next matching Attack/Skill/custom card free)
                if (_rng.Next(2) == 0 && registry.Rules.ContainsKey("keep_block_next_turn"))
                {
                    direct.Add(new ApplyRuleOp("keep_block_next_turn"));
                }
                else
                {
                    var preds = registry.GetAllowedPredicates(characterId)
                        .Where(p => p.Id is not ("any" or "non_attack" or "status" or "gains_block"))
                        .ToArray();
                    if (preds.Length > 0)
                    {
                        var pickedPred = PickWeighted(preds, p => tracker.PredicateSlotWeight(p));
                        direct.Add(new ModifyCardCostRuleOp(pickedPred.Id, new IntExpr.Const(0, false), EventLifetime.Combat, new IntExpr.Const(1)));
                    }
                }
            }
        }
        else if (direct.Count == 1 && _rng.Next(4) == 0)
        {
            if (cardType == CardType.Attack)
            {
                var selfRef = env.First(v => v.Name == "%self");
                direct.Add(new ModifyCardOp(selfRef, CardModKind.DamageDelta, new IntExpr.Const(_rng.Next(3, 6)), CardModLifetime.Combat));
            }
            else
            {
                var samp = new SsaValue(Fresh("rnd"), SsaType.CardBag);
                direct.Add(new SampleZoneOp(ZoneId.Hand, new IntExpr.Const(1), "any", samp));
                direct.Add(new ExhaustCardsOp(samp));
            }
        }
        var wrappers = registry.GetAllowedSnippets(characterId).Where(s => s.Role == SnippetRole.GuardWrapper).ToArray();
        if (wrappers.Length > 0 && direct.Count >= 2 && _rng.Next(4) == 0)
        {
            var wrapper = wrappers[_rng.Next(wrappers.Length)];
            if (_rng.Next(2) == 0)
            {
                // Snippet first, unconditional effect second (e.g. "Ninjutsu N: ... Then ...")
                ops.Add(wrapper.CreateSynthesized(_rng, SsaRegion.FromOps(direct[0])));
                ops.AddRange(direct.Skip(1));
            }
            else
            {
                // Unconditional effect first, Snippet second (e.g. "... Ninjutsu N: ...")
                ops.Add(direct[0]);
                ops.Add(wrapper.CreateSynthesized(_rng, SsaRegion.FromOps(direct.Skip(1).ToArray())));
            }
        }
        else
        {
            ops.AddRange(direct);
        }
        return ops;
    }

    private List<SsaOp> BuildBodyOps(
        TargetExpr player,
        TargetExpr allEnemies,
        TargetExpr enemyTarget,
        IReadOnlyList<SsaValue> scopedParams,
        SsaFrequencyTracker tracker,
        int count,
        bool forceDamage)
    {
        var ops = new List<SsaOp>();
        var cardParam = scopedParams.FirstOrDefault(p => p.Type == SsaType.CardRef);
        var usedChoices = new HashSet<int>();

        var positiveTokens = registry.GetAllowedTokens(characterId, randomSlotOnly: true)
            .Where(t => t.BaseValue > 0 && t.Category != DerivedCardCategory.Status && tracker.TokenSlotWeight(t.Id) > 0.0)
            .ToArray();
        var statusTokens = registry.GetAllowedTokens(characterId, DerivedCardCategory.Status)
            .Where(t => tracker.TokenSlotWeight(t.Id) > 0.0)
            .ToArray();
        var allowedOrbs = registry.GetAllowedOrbs(characterId)
            .Where(o => tracker.OrbSlotWeight(o) > 0.0)
            .ToArray();
        var debuffPowers = registry.GetAllowedPowers(characterId)
            .Where(p => p.IsDebuff && p.Id != "strength_loss_this_turn" && tracker.PowerSlotWeight(p) > 0.0)
            .ToArray();
        var buffPowers = registry.GetAllowedPowers(characterId)
            .Where(p => !p.IsDebuff && p.Id is not ("strength_this_turn" or "strength_gain") && tracker.PowerSlotWeight(p) > 0.0)
            .ToArray();
        var allowedRes = registry.GetAllowedResources(characterId)
            .Where(r => r.AllowRandomGain && tracker.ResourceSlotWeight(r) > 0.0)
            .ToArray();
        var isColorless = string.Equals(characterId, "colorless", StringComparison.OrdinalIgnoreCase);

        var allowSamplePool = isColorless || string.Equals(characterId, "regent", StringComparison.OrdinalIgnoreCase);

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
            if (allowedOrbs.Length > 0 && string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase)) candidates.Add(("orb", 5));
            if (statusTokens.Length > 0 && (string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase) || string.Equals(characterId, "fool", StringComparison.OrdinalIgnoreCase)))
                candidates.Add(("status_draw", 6));
            candidates.Add(("draw", 60));
            if (allowSamplePool) candidates.Add(("sample_pool", 7));
            if (cardParam is not null) candidates.Add(("clone", 8));
            if (tracker.ActionWeight("discard") > 0.0) candidates.Add(("discard", 9));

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
                        : (_rng.Next(2) == 0 ? enemyTarget : allEnemies);
                    ops.Add(new DealDamageOp(tgt, new IntExpr.Const(_rng.Next(5, 11)), new IntExpr.Const(1), DamageProps.Powered));
                    break;
                case 1:
                    ops.Add(new GainBlockOp(player, new IntExpr.Const(_rng.Next(4, 10)), DamageProps.Powered));
                    break;
                case 2 when positiveTokens.Length > 0:
                    var tk = PickWeighted(positiveTokens, t => tracker.TokenSlotWeight(t.Id));
                    var enchants = registry.Enchants.Values.ToArray();
                    var ench = tk.CanBeEnchanted && _rng.Next(3) == 0 ? enchants[_rng.Next(enchants.Length)].Id : null;
                    var bag = new SsaValue(Fresh("tok"), SsaType.CardBag);
                    ops.Add(new InstantiateTokenOp(tk.Id, ench, Upgraded: _rng.Next(4) == 0,
                        new IntExpr.Const(_rng.Next(1, 3)), bag));
                    ops.Add(new MoveCardsOp(bag, ZoneId.Hand));
                    break;
                case 2 when isColorless:
                {
                    var pBag = new SsaValue(Fresh("cpool"), SsaType.CardBag);
                    ops.Add(new SamplePoolOp("colorless_pool", new IntExpr.Const(1), "any", pBag));
                    ops.Add(new MoveCardsOp(pBag, ZoneId.Hand));
                    break;
                }
                case 3 when buffPowers.Length > 0:
                    var bpw = PickWeighted(buffPowers, p => tracker.PowerSlotWeight(p));
                    ops.Add(new ModifyPowerOp(player, bpw.Id, new IntExpr.Const(_rng.Next(1, 3))));
                    break;
                case 30 when debuffPowers.Length > 0:
                    var pw = PickWeighted(debuffPowers, p => tracker.PowerSlotWeight(p));
                    ops.Add(new ModifyPowerOp(_rng.Next(2) == 0 ? allEnemies : enemyTarget, pw.Id,
                        new IntExpr.Const(pw.Id == "doom" ? _rng.Next(4, 10) : _rng.Next(1, 4))));
                    break;
                case 4 when allowedRes.Length > 0:
                    var rs = PickWeighted(allowedRes, r => tracker.ResourceSlotWeight(r));
                    var resAmt = rs.Id switch
                    {
                        "forge" => _rng.Next(4, 9),
                        "osty_summon" => _rng.Next(4, 9),
                        "star" => _rng.Next(1, 3),
                        "orb_slot" => _rng.Next(1, 3),
                        _ => 1
                    };
                    ops.Add(new GainResourceOp(rs.Id, new IntExpr.Const(resAmt)));
                    break;
                case 5 when allowedOrbs.Length > 0:
                    var orb = PickWeighted(allowedOrbs, o => tracker.OrbSlotWeight(o));
                    ops.Add(new ChannelOrbOp(orb.Id, new IntExpr.Const(_rng.Next(1, 3))));
                    break;
                case 6 when statusTokens.Length > 0:
                {
                    var st = PickWeighted(statusTokens, t => tracker.TokenSlotWeight(t.Id));
                    var stBag = new SsaValue(Fresh("status"), SsaType.CardBag);
                    ops.Add(new DrawCardsOp(new IntExpr.Const(2)));
                    ops.Add(new InstantiateTokenOp(st.Id, null, Upgraded: false, new IntExpr.Const(1), stBag));
                    ops.Add(new MoveCardsOp(stBag, st.Id == "sadness" ? ZoneId.Hand : ZoneId.Discard));
                    break;
                }
                case 60:
                    ops.Add(new DrawCardsOp(new IntExpr.Const(1)));
                    break;
                case 7 when allowSamplePool:
                {
                    var pBag = new SsaValue(Fresh("cpool"), SsaType.CardBag);
                    ops.Add(new SamplePoolOp("colorless_pool", new IntExpr.Const(1), "any", pBag));
                    ops.Add(new MoveCardsOp(pBag, ZoneId.Hand));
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

    private string? PickAllowedResource(SsaFrequencyTracker tracker)
    {
        var resources = registry.GetAllowedResources(characterId)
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

    private static bool ContainsImmediateDamage(IReadOnlyList<SsaOp> ops) =>
        ops.Any(op => op is DealDamageOp
            || (op is IfOp ifOp && (ContainsImmediateDamage(ifOp.Then.Operations) || (ifOp.Else is not null && ContainsImmediateDamage(ifOp.Else.Operations))))
            || (op is CallSnippetOp cs && cs.ChildRegions().Any(r => ContainsImmediateDamage(r.Region.Operations))));

    private static bool UsesSelectedEnemy(IReadOnlyList<SsaOp> ops) =>
        ops.Any(op => op.ReferencedValues().Any(v => v.Name == "%target")
            || op.ChildRegions().Any(r => UsesSelectedEnemy(r.Region.Operations)));
}
