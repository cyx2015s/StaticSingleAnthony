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
public sealed class SsaSynthesizer(SsaExtensionRegistry registry, SsaCostModel costModel, int seed)
{
    private readonly Random _rng = new(seed);
    private readonly HashSet<string> _seenSignatures = new(StringComparer.Ordinal);
    private readonly SsaBudgetEnvelope _budget = new(costModel);
    private readonly SsaUpgradeRewriter _upgrader = new(registry, costModel);
    private int _varCounter;

    private string Fresh(string prefix) => $"%{prefix}_{_varCounter++}";

    public SsaCard SynthesizeValidCard(CardType cardType, CardRarity rarity, int cost)
    {
        var tracker = new SsaFrequencyTracker(SsaFrequencyTracker.BuildDefaultSeedCorpus(), registry);
        return SynthesizeWithPolicy(cardType, rarity, cost, tracker, balanced: true, out _).BaseCard;
    }

    public GeneratedPoolReport GeneratePool(
        IReadOnlyList<(CardRarity Rarity, CardType Type, int Cost)> shellPlan,
        IReadOnlyList<SsaCorpusEntry>? corpus = null,
        bool balanced = true) =>
        GeneratePoolWithTracker(shellPlan,
            new SsaFrequencyTracker(corpus ?? SsaFrequencyTracker.BuildDefaultSeedCorpus(), registry),
            balanced);

    public GeneratedPoolReport GeneratePoolFromCards(
        IReadOnlyList<(CardRarity Rarity, CardType Type, int Cost)> shellPlan,
        IEnumerable<SsaCard> referenceCards,
        bool balanced = true) =>
        GeneratePoolWithTracker(shellPlan,
            SsaFrequencyTracker.FromSsaCards(referenceCards, registry),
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
        for (var attempt = 0; attempt < 256; attempt++)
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
            var actualType = requestedType == CardType.Power
                ? CardType.Power
                : ContainsImmediateDamage(ops) ? CardType.Attack : CardType.Skill;

            if (actualType == CardType.Attack && target == TargetMode.SingleEnemy && !UsesSelectedEnemy(ops))
                continue;
            if (actualType != CardType.Attack && target == TargetMode.SingleEnemy)
                continue;

            var customKeywords = new List<string>();
            var finalCost = baseCost;
            foreach (var ck in registry.CustomKeywords.Values)
            {
                if (_rng.Next(6) == 0)
                {
                    customKeywords.Add(ck.Id);
                    finalCost = Math.Max(finalCost, ck.MinEnergyCost);
                }
            }

            var shell = new CardShell($"gen_{seed}_{attempt}", "随机生成牌", "Generated Card",
                finalCost, actualType, target, rarity, [], customKeywords);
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
            var events = cardType == CardType.Power
                ? registry.Events.Values.Where(e => e.AllowInRandomEventSlot).ToArray()
                : registry.Events.Values.Where(e => e.AllowInRandomEventSlot && e.ExpectedTriggersThisTurn > 0).ToArray();
            var evDesc = PickWeighted(events, e => tracker.EventSlotWeight(e.Id));
            var lifetime = cardType == CardType.Power ? EventLifetime.Combat : EventLifetime.ThisTurn;
            var bodyOps = BuildBodyOps(player, allEnemies, new TargetExpr.RandomEnemy(), evDesc.PayloadParameters,
                tracker, count: _rng.Next(1, 3), forceDamage: false);
            ops.Add(new OnEventOp(evDesc.Id, lifetime, new SsaRegion(evDesc.PayloadParameters, bodyOps)));
            return ops;
        }

        if (pattern == SsaPatternKind.ExhaustForEach)
        {
            var predicates = registry.Predicates.Values.ToArray();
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
            var resources = registry.Resources.Values.Where(r => r.AllowRandomThreshold).ToArray();
            var res = resources[_rng.Next(resources.Length)];
            var rVal = new SsaValue(Fresh("res"), SsaType.Int);
            var cmpVal = new SsaValue(Fresh("cond"), SsaType.Bool);
            var threshold = res.Id == "gold" ? 100 : 2;
            ops.Add(new QueryResourceOp(player, res.Id, rVal));
            ops.Add(new CompareIntOp(new IntExpr.Var(rVal), CompareOp.GreaterThan, new IntExpr.Const(threshold), cmpVal));
            var thenOps = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: 1, forceDamage: cardType == CardType.Attack);
            var elseOps = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: 1, forceDamage: false);
            ops.Add(new IfOp(cmpVal, SsaRegion.FromOps(thenOps.ToArray()), SsaRegion.FromOps(elseOps.ToArray())));
            return ops;
        }

        if (pattern == SsaPatternKind.RepeatOrRatio && cardType == CardType.Attack)
        {
            var variant = _rng.Next(3);
            if (variant == 0)
            {
                var gold = new SsaValue(Fresh("gold"), SsaType.Int);
                var scaled = new SsaValue(Fresh("scaled"), SsaType.Int);
                ops.Add(new QueryResourceOp(player, "gold", gold));
                ops.Add(new RatioScaleOp(gold, Multiplier: 1, Divisor: _rng.Next(8, 16), scaled));
                ops.Add(new DealDamageOp(enemyTarget, new IntExpr.Var(scaled), new IntExpr.Const(1), DamageProps.Powered));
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

        // Direct (with optional GuardWrapper snippets and rich Ironclad/generic statements)
        var direct = BuildBodyOps(player, allEnemies, enemyTarget, [], tracker, count: _rng.Next(1, 3), forceDamage: cardType == CardType.Attack);
        if (direct.Count == 1 && _rng.Next(4) == 0)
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
        var wrappers = registry.Snippets.Values.Where(s => s.Role == SnippetRole.GuardWrapper).ToArray();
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
        var prevChoice = -1;

        for (var i = 0; i < count; i++)
        {
            var maxChoice = cardParam is not null ? 6 : 5;
            var choice = (forceDamage && i == 0) ? 0 : _rng.Next(maxChoice);
            // Avoid accidentally sampling consecutive identical statement templates (while leaving Canonicalizer sound!)
            if (choice == prevChoice && i > 0)
                choice = (choice + 1 + _rng.Next(maxChoice - 1)) % maxChoice;
            prevChoice = choice;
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
                case 2:
                    var tokens = registry.Tokens.Values.Where(t => t.BaseValue > 0 && t.AllowInRandomTokenSlot).ToArray();
                    var tk = PickWeighted(tokens, t => tracker.TokenSlotWeight(t.Id));
                    var enchants = registry.Enchants.Values.ToArray();
                    var ench = tk.CanBeEnchanted && _rng.Next(3) == 0 ? enchants[_rng.Next(enchants.Length)].Id : null;
                    var bag = new SsaValue(Fresh("tok"), SsaType.CardBag);
                    ops.Add(new InstantiateTokenOp(tk.Id, ench, Upgraded: _rng.Next(4) == 0,
                        new IntExpr.Const(_rng.Next(1, 3)), bag));
                    ops.Add(new MoveCardsOp(bag, ZoneId.Hand));
                    break;
                case 3:
                    var powers = registry.Powers.Values.Where(p => p.IsDebuff).ToArray();
                    var pw = powers[_rng.Next(powers.Length)];
                    ops.Add(new ModifyPowerOp(_rng.Next(2) == 0 ? allEnemies : enemyTarget, pw.Id,
                        new IntExpr.Const(_rng.Next(1, 4))));
                    break;
                case 4:
                    var resList = registry.Resources.Values.Where(r => r.AllowRandomGain).ToArray();
                    var rs = resList[_rng.Next(resList.Length)];
                    ops.Add(new GainResourceOp(rs.Id, new IntExpr.Const(1)));
                    break;
                case 5 when cardParam is not null:
                    var cp = new SsaValue(Fresh("copy"), SsaType.CardBag);
                    ops.Add(new CloneCardOp(cardParam, new IntExpr.Const(1), cp));
                    ops.Add(new MoveCardsOp(cp, ZoneId.Hand));
                    break;
            }
        }
        return ops;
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
