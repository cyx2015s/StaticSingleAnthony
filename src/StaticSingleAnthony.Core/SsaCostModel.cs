using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record CostEvaluation(
    double EffectValue,
    double CostBudget,
    double KeywordAdjustment,
    double EfficiencyScore)
{
    public double NormalizedValue => EffectValue + KeywordAdjustment;
}

public sealed record MultiDimCostVector(
    double ImmediatePositive,
    double PersistentPositive,
    double OneShotImmediateDivisor,
    double ReusableScalingMultiplier,
    double RiskDownsideMultiplier)
{
    public double EffectivePositive =>
        (ImmediatePositive / Math.Max(0.01, OneShotImmediateDivisor))
        + (PersistentPositive * ReusableScalingMultiplier);
}

public readonly record struct OrderCostVector(
    double Order1Positive,
    double Order1Negative,
    double Order2Positive,
    double Order2Negative,
    double Order3Positive,
    double Order3Negative,
    double MetaPositive,
    double MetaNegative)
{
    public double TotalPositive => Order1Positive + Order2Positive + Order3Positive;
    public double TotalNegative => Order1Negative + Order2Negative + Order3Negative;

    public static OrderCostVector operator +(OrderCostVector a, OrderCostVector b) => new(
        a.Order1Positive + b.Order1Positive,
        a.Order1Negative + b.Order1Negative,
        a.Order2Positive + b.Order2Positive,
        a.Order2Negative + b.Order2Negative,
        a.Order3Positive + b.Order3Positive,
        a.Order3Negative + b.Order3Negative,
        a.MetaPositive + b.MetaPositive,
        a.MetaNegative + b.MetaNegative);

    public OrderCostVector Scale(double factor) => new(
        Order1Positive * factor,
        Order1Negative * factor,
        Order2Positive * factor,
        Order2Negative * factor,
        Order3Positive * factor,
        Order3Negative * factor,
        MetaPositive * factor,
        MetaNegative * factor);
}

public readonly record struct HorizonCostProfile(
    double ShortScore,
    double MidScore,
    double LongScore,
    double WeightedScore,
    double PeakScore,
    string DominantHorizon,
    double ZeroOrderSlotTax);

public sealed record CostEvaluationBreakdown(
    double RawEffectValue,
    double PositiveValue,
    double LinearDownside,
    double KeywordUtility,
    double DownsideMultiplier,
    double NormalizedValue,
    double PrintedCostUnits,
    double EfficiencyScore,
    MultiDimCostVector? Dimensions = null,
    OrderCostVector? Orders = null,
    HorizonCostProfile? Horizons = null);

/// <summary>
/// Abstract-interpretation cost model over the SSA IR.
/// Understands ratio scaling (divisors/multipliers), card-bag cardinalities, If/Else probabilities,
/// Repeat multipliers, ForEach cardinalities, and OnEvent cadences in one unified recursive pass.
/// </summary>
public sealed class SsaCostModel(SsaExtensionRegistry registry)
{
    public SsaExtensionRegistry Registry => registry;
    private const double ExpectedHandSize = 4.0;
    private const double ExpectedPileSize = 4.0;
    private const double ExpectedPlayerBlock = 10.0;
    private const double ExpectedEnemyCount = 2.0;
    public const double ExpectedXValue = 4.0;

    private sealed class SymbolicEnv
    {
        public Dictionary<string, double> IntExpectation { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, double> IntStdDev { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, double> BoolProbability { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, double> BagCardinality { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, double> BagStdDev { get; } = new(StringComparer.Ordinal);

        public void SetIntRv(string name, SsaRandomVar rv)
        {
            IntExpectation[name] = rv.Mean;
            IntStdDev[name] = rv.StdDev;
        }

        public void SetBagRv(string name, SsaRandomVar rv)
        {
            BagCardinality[name] = Math.Max(0.0, rv.Mean);
            BagStdDev[name] = Math.Max(0.0, rv.StdDev);
        }
        public Dictionary<string, double> CardUnitValue { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, double> StateExpectation { get; } = new(StringComparer.Ordinal);
        public HashSet<string> FatalVars { get; } = new(StringComparer.Ordinal);
        public HashSet<string> HandSpaceVars { get; } = new(StringComparer.Ordinal);
        public HashSet<string> RandomZoneBags { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, (ZoneId Zone, string PredicateId)> FilterSources { get; } = new(StringComparer.Ordinal);

        public SymbolicEnv Clone()
        {
            var copy = new SymbolicEnv();
            foreach (var kv in IntExpectation) copy.IntExpectation[kv.Key] = kv.Value;
            foreach (var kv in IntStdDev) copy.IntStdDev[kv.Key] = kv.Value;
            foreach (var kv in BoolProbability) copy.BoolProbability[kv.Key] = kv.Value;
            foreach (var kv in BagCardinality) copy.BagCardinality[kv.Key] = kv.Value;
            foreach (var kv in BagStdDev) copy.BagStdDev[kv.Key] = kv.Value;
            foreach (var kv in CardUnitValue) copy.CardUnitValue[kv.Key] = kv.Value;
            foreach (var kv in StateExpectation) copy.StateExpectation[kv.Key] = kv.Value;
            foreach (var fv in FatalVars) copy.FatalVars.Add(fv);
            foreach (var hv in HandSpaceVars) copy.HandSpaceVars.Add(hv);
            foreach (var rb in RandomZoneBags) copy.RandomZoneBags.Add(rb);
            foreach (var fs in FilterSources) copy.FilterSources[fs.Key] = fs.Value;
            return copy;
        }
    }

    public CostEvaluation Evaluate(SsaCard card)
    {
        var bd = EvaluateDetailed(card);
        return new CostEvaluation(
            bd.RawEffectValue,
            bd.PrintedCostUnits,
            bd.NormalizedValue - bd.RawEffectValue,
            bd.EfficiencyScore);
    }

    public CostEvaluationBreakdown EvaluateDetailed(SsaCard card)
    {
        var env = new SymbolicEnv();
        foreach (var p in card.EnvParameters)
        {
            if (p.Type == SsaType.Int)
                env.IntExpectation[p.Name] = ExpectedXValue;
            else if (p.Type == SsaType.CardRef)
                env.CardUnitValue[p.Name] = 500.0;
            else if (p.Type == SsaType.Bool)
                env.BoolProbability[p.Name] = 0.65;
        }
        // Prelude binds %x_energy and %x_star outside EnvParameters; seed ExpectedXValue explicitly so CostModel never falls back to 1.
        if (SsaPrelude.HasEnergyCostX(card.Prelude) || card.Shell.HasEnergyCostX)
            env.IntExpectation[SsaPrelude.EnergyXValue.Name] = ExpectedXValue;
        if (SsaPrelude.HasStarCostX(card.Prelude) || card.Shell.HasStarCostX)
            env.IntExpectation[SsaPrelude.StarXValue.Name] = ExpectedXValue;

        var prePlayCostUnits = 0.0;
        if (card.Shell.PrePlayCosts is { } prePlayCosts)
        {
            foreach (var p in prePlayCosts)
            {
                var res = registry.Resources.GetValueOrDefault(p.ResourceId);
                var unit = res?.ValuePerPoint ?? 300;
                var pool = res?.ExpectedPoolAmount ?? 3.0;
                if (p.Kind == PrePlayCostKind.FixedGate)
                {
                    var prob = p.FixedAmount == 0 ? 1.0 : Math.Clamp(pool / Math.Max(1.0, p.FixedAmount + 1.0), 0.35, 0.85);
                    if (!string.IsNullOrEmpty(p.BoundActivatedVar))
                        env.BoolProbability[p.BoundActivatedVar] = prob;
                    if (!string.IsNullOrEmpty(p.BoundAmountVar))
                        env.IntExpectation[p.BoundAmountVar] = p.FixedAmount;
                    prePlayCostUnits += p.FixedAmount * unit * prob * 0.75;
                }
                else if (p.Kind == PrePlayCostKind.SpendAllX)
                {
                    if (!string.IsNullOrEmpty(p.BoundActivatedVar))
                        env.BoolProbability[p.BoundActivatedVar] = 0.80;
                    if (!string.IsNullOrEmpty(p.BoundAmountVar))
                        env.IntExpectation[p.BoundAmountVar] = pool;
                    prePlayCostUnits += pool * unit * 0.75;
                }
            }
        }

        var evalPassives = EvaluateRegionWithBreakdown(card.Passives, env.Clone());
        var evalBody = EvaluateRegionWithBreakdown(card.Body, env);
        var immediatePositive = evalPassives.ImmediatePositive + evalBody.ImmediatePositive;
        var persistentPositive = evalPassives.PersistentPositive + evalBody.PersistentPositive;
        var positive = immediatePositive + persistentPositive;
        var linearDownside = evalPassives.LinearDownside + evalBody.LinearDownside + prePlayCostUnits;
        var rawEffectValue = positive - linearDownside;
        var costUnits = EstimatePrintedCostUnits(card);
        var kwUtility = EstimateKeywordUtility(card);

        var rawOrders = evalPassives.Orders + evalBody.Orders;
        if (prePlayCostUnits > 0.0)
            rawOrders = rawOrders with { Order1Negative = rawOrders.Order1Negative + prePlayCostUnits };

        // Multi-dimensional reusability vs one-shot matching + Inflame+/Demon Form+ ratio calibration:
        // - Persistent combat stats carry a 1.07x base permanent-value boost.
        // - Powers and Exhaust cards are single-use (1.0x persistent multiplier); Exhaust applies a stronger 1.55x
        //   immediate-burst divisor without diluting persistent Strength/Dexterity/Focus stacks.
        // - Non-Exhaust Attacks/Skills are cyclic/reusable across reshuffles, so persistent buffs pay a 1.85x tax.
        var isPower = card.Shell.Type == CardType.Power;
        var isExhaust = card.Shell.Keywords.Contains(CardKeyword.Exhaust);
        var isSingleUse = isPower || isExhaust;
        var oneShotImmediateDivisor = !isPower && isExhaust ? 1.55 : 1.0;
        var reusableScalingMultiplier = isSingleUse ? 1.0 : 1.85;
        var scaledPersistentPositive = persistentPositive * 1.07;
        var riskMultiplier = EstimateRiskDownsideMultiplier(card, evalPassives.DownsideMultiplier * evalBody.DownsideMultiplier);
        var dims = new MultiDimCostVector(
            immediatePositive,
            scaledPersistentPositive,
            oneShotImmediateDivisor,
            reusableScalingMultiplier,
            riskMultiplier);

        // Apply reusability / one-shot adjustments per order before 3-horizon discounted projection:
        // Order 1 immediate bursts are divided by oneShotImmediateDivisor; Order 2/3 persistent scaling
        // pays reusableScalingMultiplier when the card can cycle across reshuffles.
        var effO1Pos = rawOrders.Order1Positive / Math.Max(0.01, oneShotImmediateDivisor);
        var effO2Pos = rawOrders.Order2Positive * 1.07 * reusableScalingMultiplier;
        var effO3Pos = rawOrders.Order3Positive * 1.07 * reusableScalingMultiplier;
        var effOrders = new OrderCostVector(
            effO1Pos,
            rawOrders.Order1Negative,
            effO2Pos,
            rawOrders.Order2Negative,
            effO3Pos,
            rawOrders.Order3Negative,
            rawOrders.MetaPositive,
            rawOrders.MetaNegative);

        // Self-return-to-hand reusability pricing (Particle Wall style; no hard ban on infinites):
        // Cards returning themselves directly to Hand after play can be replayed multiple times per turn.
        var selfReturnsToHand = card.Body.Operations.Any(o =>
            o is MoveCardsOp { Cards.Name: "%self", Destination: ZoneId.Hand });
        if (selfReturnsToHand && !isSingleUse)
        {
            var effPlayCost = SsaBudgetEnvelope.EffectiveCost(card);
            var returnReuseMult = effPlayCost <= 0.01 ? 1.85 : (effPlayCost <= 1.01 ? 1.18 : 1.06);
            effOrders = effOrders with
            {
                Order1Positive = effOrders.Order1Positive * returnReuseMult,
                Order2Positive = effOrders.Order2Positive * returnReuseMult
            };
        }

        var slotTax = EstimateZeroOrderSlotTax(card);
        var horizons = ProjectThreeHorizons(effOrders, kwUtility, riskMultiplier, slotTax);

        // Single source of truth: NormalizedValue is unified to the 3-horizon weighted projection.
        var normalized = horizons.WeightedScore;
        var effectiveDownsideMult = oneShotImmediateDivisor * riskMultiplier;
        var efficiency = normalized - costUnits;
        return new CostEvaluationBreakdown(
            rawEffectValue,
            positive,
            linearDownside,
            kwUtility,
            effectiveDownsideMult,
            normalized,
            costUnits,
            efficiency,
            dims,
            effOrders,
            horizons);
    }

    private readonly record struct RegionEvalParts(
        double ImmediatePositive,
        double PersistentPositive,
        double LinearDownside,
        double DownsideMultiplier,
        OrderCostVector Orders)
    {
        public double Positive => ImmediatePositive + PersistentPositive;
    }

    // 3-Horizon discounted integral multipliers (discount gamma = 0.88):
    // Short (T=3 hallway), Mid (T=6 elite), Long (T=10 boss), weighted (0.35 / 0.40 / 0.25).
    // Positive multipliers are normalized so 0.35*Short + 0.40*Mid + 0.25*Long == 1.000 per order.
    // Negative Order 2/3 multipliers are discounted conservatively in Short (T=3) to prevent
    // short-fight arbitrage ("huge 1st-order burst + slow 2nd/3rd-order downside").
    private const double WeightShort = 0.35;
    private const double WeightMid = 0.40;
    private const double WeightLong = 0.25;

    private const double O2PosShort = 0.629;
    private const double O2PosMid = 1.058;
    private const double O2PosLong = 1.426;

    private const double O3PosShort = 0.239;
    private const double O3PosMid = 0.936;
    private const double O3PosLong = 2.167;

    private const double O2NegShort = 0.420;
    private const double O2NegMid = 1.000;
    private const double O2NegLong = 1.426;

    private const double O3NegShort = 0.160;
    private const double O3NegMid = 0.936;
    private const double O3NegLong = 2.167;

    private static double EstimateZeroOrderSlotTax(SsaCard card) => card.Shell.Rarity switch
    {
        CardRarity.Basic => 410.0,
        CardRarity.Common => 750.0,
        CardRarity.Uncommon => 1000.0,
        CardRarity.Rare => 1360.0,
        CardRarity.Ancient => 1640.0,
        _ => 1000.0
    };

    private static HorizonCostProfile ProjectThreeHorizons(
        OrderCostVector orders,
        double kwUtility,
        double riskMultiplier,
        double slotTax)
    {
        double EvalHorizon(double o2p, double o3p, double o2n, double o3n)
        {
            var pos = orders.Order1Positive + orders.Order2Positive * o2p + orders.Order3Positive * o3p;
            var neg = orders.Order1Negative + orders.Order2Negative * o2n + orders.Order3Negative * o3n;
            var net = (pos - neg) + kwUtility;
            var scaled = net > 0.0 ? net / Math.Max(1.0, riskMultiplier) : net;
            return scaled + orders.MetaPositive * 0.35 - orders.MetaNegative * 0.35;
        }

        var sShort = EvalHorizon(O2PosShort, O3PosShort, O2NegShort, O3NegShort);
        var sMid = EvalHorizon(O2PosMid, O3PosMid, O2NegMid, O3NegMid);
        var sLong = EvalHorizon(O2PosLong, O3PosLong, O2NegLong, O3NegLong);
        var weighted = WeightShort * sShort + WeightMid * sMid + WeightLong * sLong;

        var peak = sShort;
        var dominant = "Short";
        if (sMid > peak) { peak = sMid; dominant = "Mid"; }
        if (sLong > peak) { peak = sLong; dominant = "Long"; }

        return new HorizonCostProfile(sShort, sMid, sLong, weighted, peak, dominant, slotTax);
    }

    private double EvaluateRegion(SsaRegion region, SymbolicEnv outerEnv) =>
        EvaluateRegionWithEnv(region, outerEnv.Clone());

    private double EvaluateRegionWithEnv(SsaRegion region, SymbolicEnv env)
    {
        var parts = EvaluateRegionWithBreakdown(region, env);
        var net = parts.Positive - parts.LinearDownside;
        return parts.DownsideMultiplier > 1.0 && net > 0.0
            ? net / parts.DownsideMultiplier
            : net;
    }

    private RegionEvalParts EvaluateRegionWithBreakdown(SsaRegion region, SymbolicEnv env)
    {
        foreach (var p in region.Parameters)
        {
            if (p.Type == SsaType.CardRef && !env.CardUnitValue.ContainsKey(p.Name))
                env.CardUnitValue[p.Name] = 550.0;
            else if (p.Type == SsaType.Int && !env.IntExpectation.ContainsKey(p.Name))
                env.IntExpectation[p.Name] = 1.0;
        }

        var immediatePositive = 0.0;
        var persistentPositive = 0.0;
        var linearDownside = 0.0;
        var downsideMult = 1.0;
        var o1Pos = 0.0;
        var o1Neg = 0.0;
        var o2Pos = 0.0;
        var o2Neg = 0.0;
        var o3Pos = 0.0;
        var o3Neg = 0.0;
        var metaPos = 0.0;
        var metaNeg = 0.0;

        for (var i = 0; i < region.Operations.Count; i++)
        {
            var op = region.Operations[i];
            if (op is TurnActionLimitOp lim && lim.Action == TurnActionKind.CardDraw && EvalInt(lim.MaxRemaining, env) <= 0.5)
            {
                downsideMult *= 1.36;
                continue;
            }
            if (op is ModifyCardOp mc && mc.Kind == CardModKind.CostDelta)
            {
                var delta = EvalInt(mc.Amount, env);
                if (delta > 0.0)
                {
                    if (mc.Lifetime == CardModLifetime.Combat)
                    {
                        // Permanent cost increase is a 2nd-order deck-pollution penalty across reshuffles
                        // (eventually turning the card unplayable).
                        o2Neg += delta * 280.0;
                    }
                    else
                    {
                        o1Neg += delta * 180.0;
                    }
                    downsideMult *= delta <= 1.5 ? 1.24 : delta <= 2.5 ? 1.66 : 2.26;
                    continue;
                }
            }
            if (op is DiscardCardsOp di && env.FilterSources.TryGetValue(di.Cards.Name, out var ds) && ds.Zone == ZoneId.Hand)
            {
                if (di.DiscardedResult is not null)
                    env.BagCardinality[di.DiscardedResult.Name] = BagCount(di.Cards, env);
                downsideMult *= 1.50;
                continue;
            }
            if (op is ExhaustCardsOp ex && env.FilterSources.TryGetValue(ex.Cards.Name, out var es)
                && es.Zone == ZoneId.Hand && es.PredicateId is "any" or "non_attack"
                && !(ex.ExhaustedResult is not null && i + 1 < region.Operations.Count
                     && region.Operations[i + 1] is ForEachOp fe && fe.Items.Name == ex.ExhaustedResult.Name))
            {
                if (ex.ExhaustedResult is not null)
                    env.BagCardinality[ex.ExhaustedResult.Name] = BagCount(ex.Cards, env);
                downsideMult *= 1.36;
                continue;
            }
            if (op is InstantiateTokenOp tkFill
                && tkFill.Count is IntExpr.Var hvFill
                && env.HandSpaceVars.Contains(hvFill.Value.Name)
                && i + 1 < region.Operations.Count
                && region.Operations[i + 1] is MoveCardsOp mvFill
                && mvFill.Cards.Name == tkFill.Result.Name
                && mvFill.Destination == ZoneId.Hand)
            {
                var fillDesc = registry.Tokens.GetValueOrDefault(tkFill.TokenId);
                var isNegativeFill = fillDesc is null
                    || fillDesc.BaseValue <= 0
                    || fillDesc.Category is DerivedCardCategory.Status or DerivedCardCategory.Curse;
                if (isNegativeFill)
                {
                    // Negative Fill-Hand (e.g. Crash Landing Debris / Burn / Dazed):
                    // 3.00x downside multiplier + Order-2 deck-pollution penalty.
                    downsideMult *= 3.00;
                    o2Neg += 550.0;
                }
                else
                {
                    // Positive Fill-Hand (e.g. Shivs / Souls / Miracles / The Shot):
                    // Genuine Order-1 burst value proportional to expected hand space (~5 cards).
                    var fillVal = 5.0 * fillDesc!.BaseValue * (tkFill.Upgraded ? 1.25 : 1.0) * 0.78;
                    immediatePositive += fillVal;
                    o1Pos += fillVal;
                }
                i++;
                continue;
            }

            if (op is IfOp ifOp)
            {
                var p = Math.Clamp(env.BoolProbability.GetValueOrDefault(ifOp.Condition.Name, 0.5), 0.05, 0.95);
                var thenEnv = env.Clone();
                var elseEnv = env.Clone();
                var thenParts = EvaluateRegionWithBreakdown(ifOp.Then, thenEnv);
                var elseParts = ifOp.Else is null ? default : EvaluateRegionWithBreakdown(ifOp.Else, elseEnv);
                if (ifOp.Result is { } res)
                {
                    var tYield = ifOp.Then.Operations.LastOrDefault() as YieldOp;
                    var eYield = ifOp.Else?.Operations.LastOrDefault() as YieldOp;
                    if (res.Type == SsaType.Bool)
                    {
                        var tp = tYield is not null ? thenEnv.BoolProbability.GetValueOrDefault(tYield.Value.Name, 0.5) : 0.5;
                        var ep = eYield is not null ? elseEnv.BoolProbability.GetValueOrDefault(eYield.Value.Name, 0.5) : 0.5;
                        env.BoolProbability[res.Name] = p * tp + (1.0 - p) * ep;
                    }
                    else if (res.Type == SsaType.Int)
                    {
                        var ti = tYield is not null ? thenEnv.IntExpectation.GetValueOrDefault(tYield.Value.Name, 1.0) : 0.0;
                        var ei = eYield is not null ? elseEnv.IntExpectation.GetValueOrDefault(eYield.Value.Name, 1.0) : 0.0;
                        env.IntExpectation[res.Name] = p * ti + (1.0 - p) * ei;
                    }
                }
                var tScale = 1.0 / Math.Max(1.0, thenParts.DownsideMultiplier);
                var eScale = 1.0 / Math.Max(1.0, elseParts.DownsideMultiplier);
                immediatePositive += p * (thenParts.ImmediatePositive * tScale)
                    + (1.0 - p) * (elseParts.ImmediatePositive * eScale);
                persistentPositive += p * (thenParts.PersistentPositive * tScale)
                    + (1.0 - p) * (elseParts.PersistentPositive * eScale);
                linearDownside += p * thenParts.LinearDownside + (1.0 - p) * elseParts.LinearDownside;
                o1Pos += p * (thenParts.Orders.Order1Positive * tScale) + (1.0 - p) * (elseParts.Orders.Order1Positive * eScale);
                o1Neg += p * thenParts.Orders.Order1Negative + (1.0 - p) * elseParts.Orders.Order1Negative;
                o2Pos += p * (thenParts.Orders.Order2Positive * tScale) + (1.0 - p) * (elseParts.Orders.Order2Positive * eScale);
                o2Neg += p * thenParts.Orders.Order2Negative + (1.0 - p) * elseParts.Orders.Order2Negative;
                o3Pos += p * (thenParts.Orders.Order3Positive * tScale) + (1.0 - p) * (elseParts.Orders.Order3Positive * eScale);
                o3Neg += p * thenParts.Orders.Order3Negative + (1.0 - p) * elseParts.Orders.Order3Negative;
                metaPos += p * thenParts.Orders.MetaPositive + (1.0 - p) * elseParts.Orders.MetaPositive;
                metaNeg += p * thenParts.Orders.MetaNegative + (1.0 - p) * elseParts.Orders.MetaNegative;
                continue;
            }

            var val = EvaluateOp(op, env);
            var order = ClassifyOpOrder(op, env);
            if (val >= 0.0)
            {
                if (IsPersistentCombatOp(op))
                    persistentPositive += val;
                else
                    immediatePositive += val;

                switch (order)
                {
                    case 3: o3Pos += val; break;
                    case 2: o2Pos += val; break;
                    case 4: metaPos += val; break;
                    default: o1Pos += val; break;
                }
            }
            else
            {
                var mag = -val;
                linearDownside += mag;
                switch (order)
                {
                    case 3: o3Neg += mag; break;
                    case 2: o2Neg += mag; break;
                    case 4: metaNeg += mag; break;
                    default: o1Neg += mag; break;
                }
            }
        }

        var orders = new OrderCostVector(o1Pos, o1Neg, o2Pos, o2Neg, o3Pos, o3Neg, metaPos, metaNeg);
        return new RegionEvalParts(immediatePositive, persistentPositive, linearDownside, downsideMult, orders);
    }

    /// <summary>
    /// Classifies an SSA op into its asymptotic time/cycle order:
    /// 1 = O(1) immediate / single-turn flow,
    /// 2 = O(T) combat-long linear / multiplicative / deck-topology,
    /// 3 = O(T^2) quadratic / compounding (e.g. Demon Form, Rolling Boulder),
    /// 4 = Meta cross-combat progression (e.g. max HP, gold, extra rewards).
    /// </summary>
    public int ClassifyOpOrder(SsaOp op) => ClassifyOpOrder(op, null);

    private int ClassifyOpOrder(SsaOp op, SymbolicEnv? env)
    {
        switch (op)
        {
            case GainResourceOp gr when gr.ResourceId is "max_hp" or "gold":
            case SpendResourceOp sr when sr.ResourceId is "max_hp" or "gold":
                return 4;

            case CustomOp cu when cu.Opcode is "gain_max_hp" or "gain_gold" or "extra_card_reward" or "upgrade_deck_card":
                return 4;

            case OnEventOp ev:
                if (ev.Lifetime != EventLifetime.Combat)
                    return 1;
                // Bounded NextNTurns (turns_left <= 2) or one-shot countdown finishes within Short fights (Order 1/bounded)
                if (ev.StateSlots is { Count: > 0 } evSlots)
                {
                    if (evSlots is [{ Name: "turns_left", InitialInt: IntExpr.Const { Value: <= 2 } }])
                        return 1;
                    if (ContainsOp<RemoveSelfPowerOp>(ev.Body) && !evSlots.Any(s => s.Name == "turns_left"))
                        return 1;
                    // Self-growing state counter (e.g. Rolling Boulder: deal X and increase X by +5 each turn) => O(T^2) Order 3
                    if (env is not null && evSlots.Any(s => EstimateStateDeltaPerTrigger(ev.Body, s.Name, env) > 0.0))
                        return 3;
                }
                // Combat event wrapping 2nd-order persistent combat effects (e.g. Demon Form: turn_start -> +Strength) => Order 3
                if (HasPersistentCombatOps(ev.Body) || HasOrder2NegativeOps(ev.Body))
                    return 3;
                return 2;

            case ModifyPowerOp mp:
                if (!registry.Powers.TryGetValue(mp.PowerId, out var pd))
                    return 1;
                if (!pd.DiminishingDuration && pd.IsPersistent)
                    return 2;
                return 1;

            case GainResourceOp gr when IsPersistentResource(gr.ResourceId):
            case SpendResourceOp sr when IsPersistentResource(sr.ResourceId):
            case ApplyRuleOp ar when registry.Rules.GetValueOrDefault(ar.RuleId)?.IsPersistent == true:
            case ModifyCardCostRuleOp { Lifetime: EventLifetime.Combat }:
            case DamageMultiplierRuleOp { Lifetime: EventLifetime.Combat }:
            case TurnCardMultiplierOp { Lifetime: EventLifetime.Combat }:
            case ExhaustCardsOp:
            case TransformCardsOp:
            case UpgradeCardsOp:
            case ModifyCardOp { Lifetime: CardModLifetime.Combat }:
                return 2;

            case MoveCardsOp mv when mv.Destination is ZoneId.Draw or ZoneId.Discard:
                return 2;

            case InstantiateTokenOp tk when registry.Tokens.TryGetValue(tk.TokenId, out var td)
                && td.Category is DerivedCardCategory.Status or DerivedCardCategory.Curse:
                return 2;

            default:
                return 1;
        }
    }

    private bool HasOrder2NegativeOps(SsaRegion region) =>
        region.Operations.Any(op =>
            (op is ModifyPowerOp mp && registry.Powers.TryGetValue(mp.PowerId, out var pd) && !pd.DiminishingDuration && pd.IsPersistent && pd.IsDebuff)
            || (op is SpendResourceOp sr && IsPersistentResource(sr.ResourceId))
            || op.ChildRegions().Any(c => HasOrder2NegativeOps(c.Region)));

    private bool IsPersistentResource(string resourceId) =>
        registry.Resources.TryGetValue(resourceId, out var rd) && rd.IsPersistentSlot;

    public bool IsPersistentCombatOp(SsaOp op) => IsPersistentCombatOp(op, registry);

    internal static bool IsPersistentCombatOp(SsaOp op, SsaExtensionRegistry registry) => op switch
    {
        ModifyPowerOp mp => mp.Target is TargetExpr.PlayerSelf
            && registry.Powers.TryGetValue(mp.PowerId, out var pd)
            && pd.IsOngoingBuff,
        GainResourceOp gr => registry.Resources.GetValueOrDefault(gr.ResourceId)?.IsPersistentSlot == true,
        ApplyRuleOp ar => registry.Rules.GetValueOrDefault(ar.RuleId)?.IsPersistent == true,
        OnEventOp ev => ev.Lifetime == EventLifetime.Combat,
        ModifyCardCostRuleOp mr => mr.Lifetime == EventLifetime.Combat,
        DamageMultiplierRuleOp dr => dr.Lifetime == EventLifetime.Combat,
        TurnCardMultiplierOp tr => tr.Lifetime == EventLifetime.Combat,
        _ => false
    };

    private double EvaluateOp(SsaOp op, SymbolicEnv env)
    {
        switch (op)
        {
            case QueryStatOp q:
                if (q.StatId == "hand_space")
                {
                    env.IntExpectation[q.Result.Name] = 5.0;
                    env.HandSpaceVars.Add(q.Result.Name);
                    return 0.0;
                }
                if (q.StatId == "event_amount" && env.IntExpectation.TryGetValue("__event_amount", out var evAmtVal))
                {
                    env.IntExpectation[q.Result.Name] = evAmtVal;
                    return 0.0;
                }
                env.SetIntRv(q.Result.Name, SsaRandomVar.FromExpected(
                    registry.Stats.TryGetValue(q.StatId, out var statDesc) ? statDesc.ExpectedValue : 8.0, cv: 0.50));
                return 0.0;

            case QueryResourceOp q:
                env.SetIntRv(q.Result.Name, SsaRandomVar.FromExpected(
                    registry.Resources.TryGetValue(q.ResourceId, out var rd) ? rd.ExpectedPoolAmount : 3.0, cv: 0.45));
                return 0.0;

            case QueryPowerOp qp:
                env.SetIntRv(qp.Result.Name, SsaRandomVar.FromExpected(
                    registry.Powers.TryGetValue(qp.PowerId, out var qpd) ? qpd.ExpectedQueryAmount : 2.0, cv: 0.55));
                return 0.0;

            case QueryCounterOp qc:
                env.SetIntRv(qc.Result.Name, SsaRandomVar.FromExpected(
                    registry.Counters.TryGetValue(qc.CounterId, out var cDesc) ? cDesc.ExpectedValue : 1.5, cv: 0.55));
                return 0.0;

            case AddIntOp ai:
                env.SetIntRv(ai.Result.Name, SsaRandomVar.Add(EvalRandomVar(ai.Left, env), EvalRandomVar(ai.Right, env)));
                return 0.0;

            case SubIntOp si:
                env.SetIntRv(si.Result.Name, SsaRandomVar.Sub(EvalRandomVar(si.Left, env), EvalRandomVar(si.Right, env)));
                return 0.0;

            case RequireResourceOp rr:
            {
                var req = EvalInt(rr.Amount, env);
                var pool = registry.Resources.TryGetValue(rr.ResourceId, out var rDesc) ? rDesc.ExpectedPoolAmount : 3.0;
                env.BoolProbability[rr.Result.Name] = req <= 0 ? 1.0 : Math.Clamp(pool / Math.Max(1.0, req), 0.15, 0.95);
                return 0.0;
            }

            case SpendAllResourceOp sa:
                env.IntExpectation[sa.Result.Name] = registry.Resources.TryGetValue(sa.ResourceId, out var saDesc)
                    ? saDesc.ExpectedPoolAmount
                    : ExpectedXValue;
                return 0.0;

            case RequireGateOp:
                return 0.0;

            case RatioScaleOp r:
            {
                var inputRv = new SsaRandomVar(
                    env.IntExpectation.GetValueOrDefault(r.Input.Name, 1.0),
                    env.IntStdDev.GetValueOrDefault(r.Input.Name, 0.0));
                env.SetIntRv(r.Result.Name, inputRv.Scale((double)r.Multiplier / r.Divisor));
                return 0.0;
            }

            case HasOrbOp h:
                env.BoolProbability[h.Result.Name] = 0.55;
                return 0.0;

            case CompareIntOp c:
            {
                if (c.Left is IntExpr.Var fv && env.FatalVars.Contains(fv.Value.Name)
                    && c.Op == CompareOp.GreaterThan && EvalInt(c.Right, env) <= 0.5)
                {
                    env.BoolProbability[c.Result.Name] = 0.18;
                    return 0.0;
                }
                var lhsRv = EvalRandomVar(c.Left, env);
                var rhsRv = EvalRandomVar(c.Right, env);
                env.BoolProbability[c.Result.Name] = SsaRandomVar.CompareProbability(lhsRv, c.Op, rhsRv);
                return 0.0;
            }

            case FilterZoneOp f:
            {
                var baseCount = ZoneExpectedSize(f.Zone);
                var frac = registry.Predicates.TryGetValue(f.PredicateId, out var pred)
                    ? pred.ExpectedZoneFraction
                    : 0.5;
                env.BagCardinality[f.Result.Name] = Math.Max(0.5, baseCount * frac);
                env.CardUnitValue[f.Result.Name] = f.PredicateId == "status" ? -350.0 : 500.0;
                env.FilterSources[f.Result.Name] = (f.Zone, f.PredicateId);
                return 0.0;
            }

            case SelectCardsOp s:
            {
                var zoneMax = ZoneExpectedSize(s.Zone);
                var frac = registry.Predicates.TryGetValue(s.PredicateId, out var pred)
                    ? pred.ExpectedZoneFraction
                    : 0.5;
                var avail = Math.Max(1.0, zoneMax * frac);
                var count = s.Mode switch
                {
                    SelectionMode.All => avail,
                    SelectionMode.UpTo => Math.Min(avail, EvalInt(s.Count, env)) * 0.9,
                    _ => Math.Min(avail, EvalInt(s.Count, env))
                };
                // UpTo / All strictly adds flexibility over fixed Exact when count matches or expands
                var flexibility = s.Mode == SelectionMode.UpTo ? 1.08 : s.Mode == SelectionMode.All ? 1.05 : 1.0;
                env.BagCardinality[s.Result.Name] = count * flexibility;
                env.CardUnitValue[s.Result.Name] = s.PredicateId == "status" ? -350.0 : 500.0;
                return 0.0;
            }

            case SampleZoneOp sz:
            {
                var zoneMax = ZoneExpectedSize(sz.Zone);
                var frac = registry.Predicates.TryGetValue(sz.PredicateId, out var pred)
                    ? pred.ExpectedZoneFraction
                    : 0.5;
                var cnt = Math.Min(Math.Max(0.5, zoneMax * frac), EvalInt(sz.Count, env));
                env.BagCardinality[sz.Result.Name] = cnt;
                env.CardUnitValue[sz.Result.Name] = sz.PredicateId == "status" ? -350.0 : 500.0;
                env.RandomZoneBags.Add(sz.Result.Name);
                return 0.0;
            }

            case PeekZoneOp pz:
            {
                var maxPeek = pz.Zone == ZoneId.Draw ? 10.0 : ZoneExpectedSize(pz.Zone);
                env.BagCardinality[pz.Result.Name] = Math.Min(maxPeek, EvalInt(pz.Count, env));
                env.CardUnitValue[pz.Result.Name] = 500.0;
                return 0.0;
            }

            case SamplePoolOp sp:
                env.BagCardinality[sp.Result.Name] = EvalInt(sp.Count, env);
                env.CardUnitValue[sp.Result.Name] = sp.PoolId == "colorless_pool" ? 855.0 : 500.0;
                return 0.0;

            case SelectFromBagOp sfb:
                env.BagCardinality[sfb.Result.Name] = EvalInt(sfb.Count, env);
                env.CardUnitValue[sfb.Result.Name] = env.CardUnitValue.GetValueOrDefault(sfb.SourceBag.Name, 520.0);
                // Choosing 1 from N offered candidates is meaningfully stronger than 1 blind sample
                return Math.Min(180.0, Math.Max(0.0, (env.BagCardinality.GetValueOrDefault(sfb.SourceBag.Name, 1.0) - EvalInt(sfb.Count, env)) * 60.0));

            case CheckCardOp chk:
                env.BoolProbability[chk.Result.Name] = registry.Predicates.TryGetValue(chk.PredicateId, out var chkPred)
                    ? chkPred.ExpectedZoneFraction
                    : 0.4;
                return 0.0;

            case InstantiateTokenOp tk:
            {
                var count = EvalInt(tk.Count, env);
                var unit = 540.0;
                if (registry.Tokens.TryGetValue(tk.TokenId, out var td))
                    unit = tk.Upgraded ? td.UpgradedValue : td.BaseValue;
                if (tk.EnchantId is not null && registry.Enchants.TryGetValue(tk.EnchantId, out var ed))
                    unit *= ed.ValueMultiplier;
                env.BagCardinality[tk.Result.Name] = count;
                env.CardUnitValue[tk.Result.Name] = unit;
                return 0.0;
            }

            case CloneCardOp cl:
            {
                var srcCount = cl.SourceCardOrBag.Type == SsaType.CardBag
                    ? env.BagCardinality.GetValueOrDefault(cl.SourceCardOrBag.Name, 1.0)
                    : 1.0;
                var copies = EvalInt(cl.Copies, env);
                env.BagCardinality[cl.Result.Name] = srcCount * copies;
                env.CardUnitValue[cl.Result.Name] = env.CardUnitValue.GetValueOrDefault(cl.SourceCardOrBag.Name, 600.0);
                return 0.0;
            }

            case CountBagOp cb:
                env.SetIntRv(cb.Result.Name, new SsaRandomVar(
                    env.BagCardinality.GetValueOrDefault(cb.Bag.Name, 1.0),
                    env.BagStdDev.GetValueOrDefault(cb.Bag.Name, 0.7)));
                return 0.0;

            case DealDamageOp d:
            {
                var amt = EvalInt(d.Amount, env);
                var hits = EvalInt(d.Hits, env);
                var targetMult = d.Target is TargetExpr.AllEnemies ? 1.55 : 1.0;
                var unitDmg = d.Props == DamageProps.Unblockable ? 115.0 : 100.0;
                var val = amt * hits * unitDmg * targetMult;
                if (d.DealtResult is not null) env.IntExpectation[d.DealtResult.Name] = amt * hits;
                if (d.FatalCountResult is not null)
                {
                    env.IntExpectation[d.FatalCountResult.Name] = 0.18;
                    env.FatalVars.Add(d.FatalCountResult.Name);
                }
                if (d.TargetsOwner())
                {
                    var hpValue = registry.Resources.GetValueOrDefault("hp")?.ValuePerPoint ?? 220;
                    return -Math.Max(0.0, amt) * Math.Max(0.0, hits)
                        * (d.Props == DamageProps.Unblockable ? hpValue : unitDmg);
                }
                return val;
            }

            case GainBlockOp b:
            {
                var amt = EvalInt(b.Amount, env);
                var val = amt * 120.0;
                if (b.GainedResult is not null) env.IntExpectation[b.GainedResult.Name] = amt;
                return val;
            }

            case DrawCardsOp dr:
            {
                var count = EvalInt(dr.Count, env);
                if (dr.DrawnResult is not null)
                {
                    env.BagCardinality[dr.DrawnResult.Name] = count;
                    env.CardUnitValue[dr.DrawnResult.Name] = 450.0;
                }
                return count * 450.0;
            }

            case DrawUntilOp du:
            {
                var expectedDraws = 1.85;
                if (du.DrawnResult is not null)
                {
                    env.BagCardinality[du.DrawnResult.Name] = expectedDraws;
                    env.CardUnitValue[du.DrawnResult.Name] = 450.0;
                }
                return expectedDraws * 450.0;
            }

            case DiscardCardsOp di:
            {
                var count = BagCount(di.Cards, env);
                if (di.DiscardedResult is not null) env.BagCardinality[di.DiscardedResult.Name] = count;
                var penalty = env.RandomZoneBags.Contains(di.Cards.Name) ? 400.0 : 260.0;
                return -count * penalty;
            }

            case ExhaustCardsOp ex:
            {
                var count = BagCount(ex.Cards, env);
                if (ex.ExhaustedResult is not null) env.BagCardinality[ex.ExhaustedResult.Name] = count;
                // Exhausting arbitrary whole hand/pile or random card is a real cost; chosen single exhaust is mild utility/neutral
                if (env.RandomZoneBags.Contains(ex.Cards.Name))
                    return -count * 220.0;
                return count >= 3.0 ? -count * 180.0 : -count * 60.0;
            }

            case MoveCardsOp mv:
            {
                var count = BagCount(mv.Cards, env);
                var unit = env.CardUnitValue.GetValueOrDefault(mv.Cards.Name, 500.0);
                var zoneMult = mv.Destination switch
                {
                    ZoneId.Hand => 1.0,
                    ZoneId.Draw => 0.85,
                    ZoneId.Discard => 0.55,
                    _ => 0.4
                };
                var agencyBonus = env.RandomZoneBags.Contains(mv.Cards.Name) ? 0.0 : count * 40.0;
                return count * unit * zoneMult + agencyBonus;
            }

            case UpgradeCardsOp up:
                return BagCount(up.Cards, env) * 240.0;

            case TransformCardsOp tc:
            {
                var cnt = BagCount(tc.Cards, env);
                var srcVal = env.CardUnitValue.GetValueOrDefault(tc.Cards.Name, 500.0);
                var dstVal = tc.TargetCardOrBag is { } targetRef
                    ? (targetRef.Name == "%self" ? 700.0 : env.CardUnitValue.GetValueOrDefault(targetRef.Name, 650.0))
                    : (registry.Tokens.TryGetValue(tc.TokenId, out var tDesc) ? tDesc.BaseValue : 650.0);
                if (tc.TransformedResult is not null)
                {
                    env.BagCardinality[tc.TransformedResult.Name] = cnt;
                    env.CardUnitValue[tc.TransformedResult.Name] = dstVal;
                }
                return cnt * Math.Max(80.0, dstVal - srcVal);
            }

            case ModifyCardOp mc:
            {
                var cnt = BagCount(mc.CardOrBag, env);
                var amt = EvalInt(mc.Amount, env);
                var lifetimeMult = mc.Lifetime == CardModLifetime.Combat ? 1.8 : 1.0;
                return mc.Kind switch
                {
                    CardModKind.DamageDelta or CardModKind.BlockDelta => cnt * amt * 110.0 * lifetimeMult,
                    CardModKind.CostDelta => cnt * (-amt) * 520.0 * lifetimeMult,
                    CardModKind.MakeFree => cnt * 1050.0 * lifetimeMult,
                    CardModKind.SetCost => cnt * Math.Max(0.0, 2.0 - amt) * 450.0 * lifetimeMult,
                    CardModKind.AddEthereal => -cnt * 120.0,
                    CardModKind.AddRetain => cnt * 240.0 * (mc.Lifetime == CardModLifetime.Combat ? 1.25 : 0.9),
                    CardModKind.AddSly => cnt * 280.0 * (mc.Lifetime == CardModLifetime.Combat ? 1.35 : 1.0),
                    CardModKind.AddReplay => cnt * amt * 650.0 * (mc.Lifetime == CardModLifetime.Combat ? 1.35 : 1.0),
                    _ => 0.0
                };
            }

            case ModifyPowerOp pw:
            {
                var amt = EvalInt(pw.Amount, env);
                if (!registry.Powers.TryGetValue(pw.PowerId, out var pd)) return amt * 200.0;
                var effectiveAmt = pd.DiminishingDuration ? Math.Sqrt(Math.Max(0.0, amt)) : amt;
                var targetMult = pw.Target is TargetExpr.AllEnemies ? 1.55 : 1.0;
                // Debuff on enemy = positive; debuff on player = negative
                var sign = pd.IsDebuff
                    ? (pw.Target is TargetExpr.PlayerSelf ? -1.0 : 1.0)
                    : (pw.Target is TargetExpr.PlayerSelf ? 1.0 : -1.0);
                return sign * effectiveAmt * pd.ValuePerStack * targetMult;
            }

            case GainResourceOp gr:
            {
                var amt = EvalInt(gr.Amount, env);
                var unit = registry.Resources.TryGetValue(gr.ResourceId, out var gainRes) ? gainRes.ValuePerPoint : 300;
                return amt * unit;
            }

            case SpendResourceOp sr:
            {
                var amt = EvalInt(sr.Amount, env);
                var unit = registry.Resources.TryGetValue(sr.ResourceId, out var spendRes) ? spendRes.ValuePerPoint : 300;
                if (sr.PaidResult is not null) env.IntExpectation[sr.PaidResult.Name] = amt;
                return -amt * unit * (sr.OptionalGate ? 0.75 : 1.0);
            }

            case TrySpendResourceOp tsr:
            {
                var amt = EvalInt(tsr.Amount, env);
                var res = registry.Resources.GetValueOrDefault(tsr.ResourceId);
                var unit = res?.ValuePerPoint ?? 300;
                var pool = res?.ExpectedPoolAmount ?? 3.0;
                var prob = amt <= 0 ? 1.0 : Math.Clamp(pool / Math.Max(1.0, amt + 1.0), 0.30, 0.85);
                env.BoolProbability[tsr.ActivatedResult.Name] = prob;
                return -amt * unit * prob * 0.75;
            }

            case QueryPlayFlagOp qpf:
                env.BoolProbability[qpf.Result.Name] = qpf.Flag switch
                {
                    PlayFlag.IsAutoPlay => 0.10,
                    PlayFlag.IsReplay => 0.15,
                    PlayFlag.IsTriggered => 0.15,
                    _ => 0.10
                };
                return 0.0;

            case BoolConstOp bc:
                env.BoolProbability[bc.Result.Name] = bc.Value ? 1.0 : 0.0;
                return 0.0;

            case BoolCombineOp bco:
            {
                var l = env.BoolProbability.GetValueOrDefault(bco.Left.Name, 0.5);
                var r = bco.Right is null ? 0.5 : env.BoolProbability.GetValueOrDefault(bco.Right.Name, 0.5);
                env.BoolProbability[bco.Result.Name] = bco.Kind switch
                {
                    BoolOpKind.And => l * r,
                    BoolOpKind.Or => 1.0 - (1.0 - l) * (1.0 - r),
                    BoolOpKind.Not => 1.0 - l,
                    _ => 0.5
                };
                return 0.0;
            }

            case ChannelOrbOp ch:
            {
                var count = EvalInt(ch.Count, env);
                var unit = ch.OrbId == "random"
                    ? 540
                    : (registry.Orbs.TryGetValue(ch.OrbId, out var od) ? od.ChannelValue : 500);
                return count * unit;
            }

            case EvokeOrbOp evOrb:
            {
                var times = EvalInt(evOrb.Times, env);
                var scopeMult = evOrb.ScopeId == "all" ? 2.0 : 1.0;
                return times * scopeMult * 580.0;
            }

            case TriggerOrbPassiveOp trOrb:
            {
                var times = EvalInt(trOrb.Times, env);
                var baseVal = trOrb.ScopeId switch
                {
                    "dark" => 780.0,
                    "lightning" => 820.0,
                    "all" => 950.0,
                    _ => 580.0
                };
                return times * baseVal;
            }

            case AutoPlayFromDrawOp fromDraw:
                return EvalInt(fromDraw.Count, env) * 900.0;

            case AutoPlayOp au:
                return BagCount(au.CardOrBag, env) * 900.0;

            case ReplayCardOp rc:
                return BagCount(rc.CardOrBag, env) * EvalInt(rc.ExtraTimes, env) * 700.0;

            case ApplyRuleOp ar:
            {
                if (!registry.Rules.TryGetValue(ar.RuleId, out var rule)) return 500.0;
                var amt = ar.Amount is null ? 0.0 : EvalInt(ar.Amount, env);
                return rule.BaseValue + amt * rule.ValuePerStack;
            }

            case ConditionalCostModOp ccm:
            {
                var prob = Math.Clamp(env.BoolProbability.GetValueOrDefault(ccm.Condition.Name, 0.45), 0.15, 0.90);
                var amt = EvalInt(ccm.Amount, env);
                var discount = ccm.SetAbsolute
                    ? Math.Max(0.0, 2.0 - amt)
                    : -amt;
                return prob * discount * 520.0;
            }

            case ModifyCardCostRuleOp mcRule:
            {
                var predSel = registry.Predicates.TryGetValue(mcRule.PredicateId, out var pd) ? pd.ExpectedZoneFraction : 0.45;
                var newCost = EvalInt(mcRule.NewCost, env);
                var costSav = newCost == 0 ? 1.0 : Math.Max(0.2, 1.0 - newCost * 0.4);
                var lifetimeMult = mcRule.Lifetime == EventLifetime.ThisTurn ? 0.65 : 1.0;
                if (mcRule.MaxCount is not null)
                {
                    var cnt = EvalInt(mcRule.MaxCount, env);
                    return cnt * Math.Max(450.0, 900.0 * Math.Clamp(predSel * 2.0, 0.5, 1.4)) * costSav * lifetimeMult;
                }
                return 7800.0 * predSel * costSav * lifetimeMult;
            }

            case DamageMultiplierRuleOp dmgRule:
            {
                var pct = EvalInt(dmgRule.PercentDelta, env);
                var condSel = dmgRule.ActorConditionId == "any" ? 1.0 : 0.55;
                var lifetimeMult = dmgRule.Lifetime switch
                {
                    EventLifetime.ThisTurn or EventLifetime.UntilEnemyTurnEnd => 0.45,
                    _ => 1.0
                };
                // Incoming reduction (negative PercentDelta) is beneficial; outgoing bonus (positive PercentDelta) is beneficial
                var playerValue = dmgRule.Side == DamageSide.Incoming ? -pct : pct;
                return playerValue * 30.0 * condSel * lifetimeMult;
            }

            case TurnActionLimitOp limRule:
            {
                var max = Math.Max(0.0, EvalInt(limRule.MaxRemaining, env));
                var basePenalty = limRule.Action == TurnActionKind.CardDraw ? -620.0 : -520.0;
                return basePenalty / (max + 1.0);
            }

            case TurnCardMultiplierOp ordRule:
            {
                var pct = EvalInt(ordRule.PercentDelta, env);
                var maxCards = Math.Max(1.0, EvalInt(ordRule.MaxCardsPerTurn, env));
                var predSel = registry.Predicates.TryGetValue(ordRule.PredicateId, out var pd) ? pd.ExpectedZoneFraction : 0.45;
                var lifetimeMult = ordRule.Lifetime == EventLifetime.ThisTurn ? 0.45 : 1.0;
                return (pct / 100.0) * 2800.0 * Math.Min(3.0, maxCards) * Math.Clamp(predSel * 2.0, 0.7, 1.2) * lifetimeMult;
            }

            case IfOp ifOp:
            {
                var p = Math.Clamp(env.BoolProbability.GetValueOrDefault(ifOp.Condition.Name, 0.5), 0.05, 0.95);
                var thenEnv = env.Clone();
                var elseEnv = env.Clone();
                var thenVal = EvaluateRegionWithEnv(ifOp.Then, thenEnv);
                var elseVal = ifOp.Else is null ? 0.0 : EvaluateRegionWithEnv(ifOp.Else, elseEnv);
                if (ifOp.Result is { } res)
                {
                    var tYield = ifOp.Then.Operations.LastOrDefault() as YieldOp;
                    var eYield = ifOp.Else?.Operations.LastOrDefault() as YieldOp;
                    if (res.Type == SsaType.Bool)
                    {
                        var tp = tYield is not null ? thenEnv.BoolProbability.GetValueOrDefault(tYield.Value.Name, 0.5) : 0.5;
                        var ep = eYield is not null ? elseEnv.BoolProbability.GetValueOrDefault(eYield.Value.Name, 0.5) : 0.5;
                        env.BoolProbability[res.Name] = p * tp + (1.0 - p) * ep;
                    }
                    else if (res.Type == SsaType.Int)
                    {
                        var ti = tYield is not null ? thenEnv.IntExpectation.GetValueOrDefault(tYield.Value.Name, 1.0) : 0.0;
                        var ei = eYield is not null ? elseEnv.IntExpectation.GetValueOrDefault(eYield.Value.Name, 1.0) : 0.0;
                        env.IntExpectation[res.Name] = p * ti + (1.0 - p) * ei;
                    }
                }
                return p * thenVal + (1.0 - p) * elseVal;
            }

            case RepeatOp rep:
            {
                var times = EvalInt(rep.Times, env);
                return times * EvaluateRegion(rep.Body, env);
            }

            case ForEachOp fe:
            {
                var count = BagCount(fe.Items, env);
                return count * EvaluateRegion(fe.Body, env);
            }

            case OnEventOp ev:
            {
                var cadence = EstimateEventCadence(ev);
                if (ev.Lifetime == EventLifetime.Combat && HasPersistentCombatOps(ev.Body))
                {
                    // Per-turn / Combat-listener persistent stacking (e.g. Demon Form+ turn_start -> +4 Strength):
                    // Turn-delayed periodic events ramp over active turns (1.60 * 1.20 * 1.35 = 2.592x),
                    // aligning Demon Form+ (4 Str/turn) vs Inflame+ (3 Str) to the 3c Rare / 1c Uncommon budget ratio (~3.45x);
                    // other combat events already carry 1.20x in EstimateEventCadence and multiply once more by 1.35x.
                    cadence = (ev.EventId is "turn_start" or "turn_end" ? 1.60 * 1.20 : cadence) * 1.35;
                }
                var bodyEnv = env.Clone();
                bodyEnv.IntExpectation["__event_amount"] = ev.EventId switch
                {
                    "attack_damages_enemy" or "attack_unblocked_damage" or "owner_or_pet_attack_damage" => 8.0,
                    "energy_spent" or "star_gained_or_spent" => 1.5,
                    _ => 1.0
                };
                if (ev.StateSlots is not { Count: > 0 } slots)
                    return cadence * EvaluateRegionWithEnv(ev.Body, bodyEnv);

                // Unwrap optional outer CheckCardOp predicate so cadence guards (uses_left / every_n)
                // price their inner payload at the exact effective trigger rate without double-discounting.
                var evalRegion = ev.Body;
                var predProb = 1.0;
                if (evalRegion.Operations is [CheckCardOp predChk, IfOp { Else: null } predIf]
                    && predIf.Condition.Name == predChk.Result.Name)
                {
                    predProb = registry.Predicates.TryGetValue(predChk.PredicateId, out var cpd)
                        ? Math.Clamp(cpd.ExpectedZoneFraction, 0.10, 1.0)
                        : 0.45;
                    evalRegion = predIf.Then;
                }

                if (SsaEventTriggerComposer.TryMatchUsesLeftGuard(ev, evalRegion, out var maxUsesPerTurn, out var ulPayload))
                {
                    var expectedMatched = cadence * predProb;
                    var turnCap = ev.Lifetime == EventLifetime.ThisTurn ? maxUsesPerTurn : maxUsesPerTurn * 3.0;
                    var effectiveCadence = Math.Min(expectedMatched, turnCap);
                    return effectiveCadence * EvaluateRegionWithEnv(ulPayload, bodyEnv);
                }

                if (SsaEventTriggerComposer.TryMatchEveryNGuard(ev, evalRegion, out var periodN, out var enPayload))
                {
                    var expectedMatched = cadence * predProb;
                    var effectiveCadence = Math.Max(0.25, expectedMatched / Math.Max(2, periodN));
                    return effectiveCadence * EvaluateRegionWithEnv(enPayload, bodyEnv);
                }

                if (SsaEventTriggerComposer.TryMatchNextNTriggersGuard(ev, evalRegion, out var triggerLimit, out var limitedPayload))
                {
                    var effectiveCadence = Math.Min(cadence * predProb, triggerLimit);
                    return effectiveCadence * EvaluateRegionWithEnv(limitedPayload, bodyEnv);
                }

                foreach (var slot in slots)
                {
                    var initVal = slot.InitialInt is null ? 0.0 : EvalInt(slot.InitialInt, bodyEnv);
                    var deltaPerTrigger = EstimateStateDeltaPerTrigger(ev.Body, slot.Name, bodyEnv);
                    bodyEnv.StateExpectation[slot.Name] = deltaPerTrigger > 0
                        ? initVal + deltaPerTrigger * Math.Max(0.0, cadence - 1.0) * 0.5
                        : initVal;
                }

                // One-shot countdown powers (like The Bomb) fire their payload once when countdown finishes.
                if (ContainsOp<RemoveSelfPowerOp>(ev.Body))
                {
                    var turns = slots.FirstOrDefault()?.InitialInt is { } initTurns
                        ? Math.Max(1.0, EvalInt(initTurns, bodyEnv))
                        : 1.0;
                    var finishFactor = cadence >= turns ? 1.0 : Math.Max(0.25, cadence / turns);
                    return finishFactor * EvaluateOneShotPayload(ev.Body, bodyEnv);
                }

                return cadence * EvaluateRegionWithEnv(ev.Body, bodyEnv);
            }

            case ReadStateOp rs:
                env.IntExpectation[rs.Result.Name] = env.StateExpectation.GetValueOrDefault(rs.SlotName, 1.0);
                return 0.0;

            case WriteStateOp:
            case RemoveSelfPowerOp:
                return 0.0;

            case CallSnippetOp cs:
                return registry.Snippets.TryGetValue($"{cs.Namespace}:{cs.Opcode}", out var snHandler)
                    ? snHandler.EvaluateCost(cs, registry, r => EvaluateRegion(r, env), e => EvalInt(e, env))
                    : 400.0;

            case CustomOp cu:
                if (!registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var handler))
                    return 400.0;
                if (cu.Result is { } cuRes)
                {
                    if (handler.EstimateResultExpectation(cu, e => EvalInt(e, env)) is { } expected)
                    {
                        switch (cuRes.Type)
                        {
                            case SsaType.CardBag:
                                env.SetBagRv(cuRes.Name, new SsaRandomVar(Math.Max(0.0, expected), Math.Sqrt(Math.Max(0.25, Math.Max(0.0, expected) * 0.55))));
                                break;
                            case SsaType.Int:
                                env.SetIntRv(cuRes.Name, SsaRandomVar.FromExpected(expected, cv: 0.45));
                                break;
                            case SsaType.Bool:
                                env.BoolProbability[cuRes.Name] = Math.Clamp(expected, 0.0, 1.0);
                                break;
                        }
                    }
                    else if (cuRes.Type == SsaType.Bool
                        && handler.EstimateBoolResultProbability(cu) is { } probability)
                    {
                        env.BoolProbability[cuRes.Name] = Math.Clamp(probability, 0.0, 1.0);
                    }
                }
                return handler.EvaluateCost(cu, r => EvaluateRegion(r, env), e => EvalInt(e, env));

            default:
                return 0.0;
        }
    }

    private double EstimateEventCadence(OnEventOp ev)
    {
        if (!registry.Events.TryGetValue(ev.EventId, out var desc)) return 1.0;
        var baseCadence = ev.Lifetime switch
        {
            EventLifetime.Immediate => 1.0,
            EventLifetime.ThisTurn => desc.ExpectedTriggersThisTurn * 0.72,
            EventLifetime.Combat => desc.ExpectedTriggersPerCombat * 1.20,
            EventLifetime.WhileInZone => desc.ExpectedTriggersPerCombat * 0.45,
            _ => 1.0
        };
        if (ev.RequiredSelfZone is not null)
            baseCadence *= 0.45;
        return Math.Max(0.2, baseCadence);
    }

    private bool HasPersistentCombatOps(SsaRegion region) =>
        region.Operations.Any(op => IsPersistentCombatOp(op) || op.ChildRegions().Any(c => HasPersistentCombatOps(c.Region)));

    private static SsaRandomVar EvalRandomVar(IntExpr expr, SymbolicEnv env) => expr switch
    {
        IntExpr.Const c => SsaRandomVar.Deterministic(c.Value),
        IntExpr.XParam => SsaRandomVar.FromExpected(ExpectedXValue, cv: 0.45),
        IntExpr.Var v => new SsaRandomVar(
            env.IntExpectation.GetValueOrDefault(v.Value.Name, 1.0),
            env.IntStdDev.GetValueOrDefault(v.Value.Name, 0.5)),
        _ => SsaRandomVar.Deterministic(1.0)
    };

    private static double EvalInt(IntExpr expr, SymbolicEnv env) => expr switch
    {
        IntExpr.Const c => c.Value,
        IntExpr.XParam => ExpectedXValue,
        IntExpr.Var v => env.IntExpectation.GetValueOrDefault(v.Value.Name, 1.0),
        _ => 1.0
    };

    private static double EstimateStateDeltaPerTrigger(SsaRegion body, string slotName, SymbolicEnv env)
    {
        var readVars = new HashSet<string>(StringComparer.Ordinal);
        var addDeltas = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var op in body.Operations)
        {
            if (op is ReadStateOp rs && rs.SlotName == slotName)
                readVars.Add(rs.Result.Name);
            else if (op is AddIntOp ai && ai.Left is IntExpr.Var lv && readVars.Contains(lv.Value.Name))
                addDeltas[ai.Result.Name] = EvalInt(ai.Right, env);
            else if (op is WriteStateOp ws && ws.SlotName == slotName && ws.Value is IntExpr.Var wv
                && addDeltas.TryGetValue(wv.Value.Name, out var delta))
            {
                return delta;
            }
        }
        return 0.0;
    }

    private double EvaluateOneShotPayload(SsaRegion region, SymbolicEnv env)
    {
        foreach (var op in region.Operations)
        {
            if (op is IfOp ifOp)
            {
                if (ContainsOp<RemoveSelfPowerOp>(ifOp.Then))
                    return EvaluateRegionWithEnv(ifOp.Then, env.Clone());
                if (ifOp.Else is not null && ContainsOp<RemoveSelfPowerOp>(ifOp.Else))
                    return EvaluateRegionWithEnv(ifOp.Else, env.Clone());
            }
        }
        return EvaluateRegionWithEnv(region, env.Clone());
    }

    private static bool ContainsOp<TOp>(SsaRegion region) where TOp : SsaOp =>
        region.Operations.Any(op => op is TOp || op.ChildRegions().Any(c => ContainsOp<TOp>(c.Region)));

    private static double BagCount(SsaValue val, SymbolicEnv env) =>
        val.Type == SsaType.CardRef ? 1.0 : env.BagCardinality.GetValueOrDefault(val.Name, 1.0);

    private static double ZoneExpectedSize(ZoneId zone) => zone switch
    {
        ZoneId.Hand => ExpectedHandSize,
        ZoneId.Discard or ZoneId.Draw => ExpectedPileSize,
        ZoneId.Exhaust => 2.5,
        ZoneId.AllCombatPiles => ExpectedHandSize + ExpectedPileSize * 2.0,
        ZoneId.OutsideExhaust => ZoneExpectedSize(ZoneId.AllCombatPiles) + ZoneExpectedSize(ZoneId.Play),
        ZoneId.OutsideHand => ExpectedPileSize * 2.0 + ZoneExpectedSize(ZoneId.Exhaust),
        _ => 1.0
    };

    private static double EstimatePrintedCostUnits(SsaCard card)
    {
        var e = SsaPrelude.HasEnergyCostX(card.Prelude)
            ? ExpectedXValue
            : SsaPrelude.TryMatchFixedEnergyCost(card.Prelude, out var preludeCost)
                ? preludeCost
                : (card.Shell.HasEnergyCostX ? ExpectedXValue : Math.Max(0, card.Shell.Cost));
        var s = (SsaPrelude.HasStarCostX(card.Prelude) || card.Shell.HasStarCostX)
            ? ExpectedXValue * 0.5
            : Math.Max(0, card.Shell.StarCost) * 0.5;
        return (e + s) * 850.0;
    }

    private double EstimateKeywordUtility(SsaCard card)
    {
        var shell = card.Shell;
        var effectiveCost = SsaPrelude.GetDisplayEnergyCost(card);
        var util = 0.0;
        foreach (var kw in shell.Keywords)
        {
            util += kw switch
            {
                CardKeyword.Innate => 200.0,
                CardKeyword.Retain => effectiveCost == 0 ? 180.0 : 400.0,
                // Printed 1..3 Sly cards are budgeted against their 0/1 template cost coordinate; only 0-cost Sly needs a flat fee.
                CardKeyword.Sly => effectiveCost == 0 ? 120.0 : 0.0,
                _ => 0.0
            };
        }
        foreach (var ck in shell.CustomKeywords)
        {
            if (registry.CustomKeywords.TryGetValue(ck, out var desc))
                util += desc.EfficiencyAdjustment;
        }
        return util;
    }

    private static double EstimateRiskDownsideMultiplier(SsaCard card, double operationMultiplier)
    {
        var mult = Math.Max(1.0, operationMultiplier);
        var kws = card.Shell.Keywords;
        var hasExhaust = kws.Contains(CardKeyword.Exhaust) && card.Shell.Type != CardType.Power;
        var hasEthereal = kws.Contains(CardKeyword.Ethereal);
        if (hasExhaust && hasEthereal)
            mult *= 2.26 / 1.55;
        else if (hasEthereal)
            mult *= 1.07;

        if (kws.Contains(CardKeyword.Eternal))
            mult *= 1.10;
        if (kws.Contains(CardKeyword.Unplayable))
            mult *= 1.35;
        return mult;
    }
}
