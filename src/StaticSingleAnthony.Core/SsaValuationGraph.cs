using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Lightweight Gaussian random variable $\mathcal{N}(\mu, \sigma^2)$ propagated along the SSA dataflow DAG.
/// Turns comparisons like <c>energy &gt; 4</c> or <c>scry_discarded &gt;= 2</c> into naturally smooth,
/// differentiable trigger probabilities with exact variance propagation across arithmetic ops.
/// </summary>
public readonly record struct SsaRandomVar(double Mean, double StdDev)
{
    public static SsaRandomVar Deterministic(double value) => new(value, 0.0);

    public static SsaRandomVar FromExpected(double mean, double cv = 0.45) =>
        new(mean, Math.Max(0.5, Math.Abs(mean) * cv));

    public static SsaRandomVar Binomial(double n, double p)
    {
        var clampedP = Math.Clamp(p, 0.0, 1.0);
        var count = Math.Max(0.0, n);
        return new(count * clampedP, Math.Sqrt(count * clampedP * (1.0 - clampedP)));
    }

    public static SsaRandomVar Add(SsaRandomVar a, SsaRandomVar b) =>
        new(a.Mean + b.Mean, Math.Sqrt(a.StdDev * a.StdDev + b.StdDev * b.StdDev));

    public static SsaRandomVar Sub(SsaRandomVar a, SsaRandomVar b) =>
        new(a.Mean - b.Mean, Math.Sqrt(a.StdDev * a.StdDev + b.StdDev * b.StdDev));

    public SsaRandomVar Scale(double factor) =>
        new(Mean * factor, StdDev * Math.Abs(factor));

    /// <summary>
    /// Computes $P(	ext{lhs} \mathrel{	ext{op}} 	ext{rhs})$ using Gaussian CDF with $\pm 0.5$ integer
    /// continuity correction (exact 0/1 when both operands are deterministic constants).
    /// </summary>
    public static double CompareProbability(SsaRandomVar lhs, CompareOp op, SsaRandomVar rhs)
    {
        var diffMean = lhs.Mean - rhs.Mean;
        var diffStd = Math.Sqrt(lhs.StdDev * lhs.StdDev + rhs.StdDev * rhs.StdDev);
        if (diffStd <= 1e-6)
        {
            return op switch
            {
                CompareOp.GreaterThan => diffMean > 1e-9 ? 1.0 : 0.0,
                CompareOp.GreaterOrEqual => diffMean >= -1e-9 ? 1.0 : 0.0,
                CompareOp.LessThan => diffMean < -1e-9 ? 1.0 : 0.0,
                CompareOp.LessOrEqual => diffMean <= 1e-9 ? 1.0 : 0.0,
                CompareOp.Equal => Math.Abs(diffMean) <= 1e-9 ? 1.0 : 0.0,
                _ => 0.5
            };
        }

        var raw = op switch
        {
            CompareOp.GreaterThan => 1.0 - NormalCdf((0.5 - diffMean) / diffStd),
            CompareOp.GreaterOrEqual => 1.0 - NormalCdf((-0.5 - diffMean) / diffStd),
            CompareOp.LessThan => NormalCdf((-0.5 - diffMean) / diffStd),
            CompareOp.LessOrEqual => NormalCdf((0.5 - diffMean) / diffStd),
            CompareOp.Equal => NormalCdf((0.5 - diffMean) / diffStd) - NormalCdf((-0.5 - diffMean) / diffStd),
            _ => 0.5
        };
        return Math.Clamp(raw, 0.01, 0.99);
    }

    public static double NormalCdf(double z)
    {
        // Abramowitz & Stegun 7.1.26 erf approximation (max error < 1.5e-7)
        var x = z / Math.Sqrt(2.0);
        var sign = x < 0 ? -1.0 : 1.0;
        var ax = Math.Abs(x);
        const double p = 0.3275911;
        const double a1 = 0.254829592;
        const double a2 = -0.284496736;
        const double a3 = 1.421413741;
        const double a4 = -1.453152027;
        const double a5 = 1.061405429;
        var t = 1.0 / (1.0 + p * ax);
        var poly = ((((a5 * t + a4) * t + a3) * t + a2) * t + a1) * t;
        var erf = sign * (1.0 - poly * Math.Exp(-ax * ax));
        return 0.5 * (1.0 + erf);
    }
}

/// <summary>
/// Functional lens pointing to a single tunable integer parameter node inside an <see cref="SsaCard"/>'s SSA DAG.
/// Unifies built-in SSA ops and third-party <see cref="CustomOp"/> <see cref="CustomIntArgSpec"/> parameters
/// into one uniform discrete lattice so budget allocation and card upgrades share a single engine.
/// </summary>
public sealed record SsaParameterHandle(
    string Id,
    string RewriteKind,
    string Label,
    int CurrentValue,
    int Min,
    int Max,
    int Step,
    int[]? AllowedValues,
    bool IsCostLike,
    int Order,
    Func<SsaCard, int, SsaCard> WithValue,
    bool AllowBudgetScaling = true)
{
    public bool AllowUpgrade { get; init; } = true;
    public bool AllowMultiStepUpgrade { get; init; } = true;

    public int Snap(int raw)
    {
        if (AllowedValues is { Length: > 0 })
        {
            var best = AllowedValues[0];
            var bestDist = Math.Abs(raw - best);
            for (var i = 1; i < AllowedValues.Length; i++)
            {
                var d = Math.Abs(raw - AllowedValues[i]);
                if (d < bestDist)
                {
                    best = AllowedValues[i];
                    bestDist = d;
                }
            }
            return best;
        }
        var step = Math.Max(1, Step);
        var clamped = Math.Clamp(raw, Min, Max);
        if (step <= 1) return clamped;
        var offset = (int)Math.Round((clamped - Min) / (double)step, MidpointRounding.AwayFromZero) * step;
        return Math.Clamp(Min + offset, Min, Max);
    }

    /// <summary>Returns the next valid discrete lattice value above (+1) or below (-1) <see cref="CurrentValue"/>.</summary>
    public int? NextLatticeValue(int direction)
    {
        if (direction == 0) return null;
        if (AllowedValues is { Length: > 0 })
        {
            if (direction > 0)
            {
                foreach (var v in AllowedValues)
                    if (v > CurrentValue && v <= Max) return v;
                return null;
            }
            for (var i = AllowedValues.Length - 1; i >= 0; i--)
                if (AllowedValues[i] < CurrentValue && AllowedValues[i] >= Min) return AllowedValues[i];
            return null;
        }
        var step = Math.Max(1, Step);
        var candidate = CurrentValue + (direction > 0 ? step : -step);
        if (candidate < Min || candidate > Max || candidate == CurrentValue)
            return null;
        return candidate;
    }
}

/// <summary>
/// Discrete forward/backward sensitivity (partial derivative) of a card's valuation with respect to one parameter.
/// Automatically captures nonlinear interactions (e.g., Damage x Hits) and cross-clause dataflow chains
/// (e.g., Scry(n) -> CountBag -> GainResource) via the forward expected-value pass in <see cref="SsaCostModel"/>.
/// </summary>
public sealed record SsaParameterSensitivity(
    SsaParameterHandle Param,
    int? UpValue,
    double MarginalUp,
    int? DownValue,
    double MarginalDown)
{
    public int? BestUpgradeValue =>
        UpValue is not null && MarginalUp > 0 && (DownValue is null || MarginalUp >= MarginalDown)
            ? UpValue
            : (DownValue is not null && MarginalDown > 0 ? DownValue : null);

    public double BestUpgradeGain =>
        BestUpgradeValue == UpValue ? MarginalUp
        : (BestUpgradeValue == DownValue ? MarginalDown : 0.0);

    public int BestUpgradeDirection =>
        BestUpgradeValue == UpValue ? 1
        : (BestUpgradeValue == DownValue ? -1 : 0);
}

/// <summary>
/// Unified Differentiable Valuation Graph over an <see cref="SsaCard"/>'s SSA DAG.
/// Combines:
///  1. Parameter Extraction (single source of truth across all built-in ops &amp; CustomOp IntArgSpecs),
///  2. Discrete Sensitivity / Autodiff ($\Delta V / \Delta \theta_i$) powered by <see cref="SsaCostModel"/>'s forward expected-value flow,
///  3. Coordinate-Ascent Budget Allocation on the discrete parameter lattice, and
///  4. Gradient-Driven Upgrade Direction Sampling (single-parameter &amp; paired multi-parameter steps).
/// </summary>
public sealed class SsaValuationGraph(SsaExtensionRegistry registry, SsaCostModel costModel)
{
    public IReadOnlyList<SsaParameterHandle> ExtractParameters(SsaCard card)
    {
        var list = new List<SsaParameterHandle>();
        ExtractFromRegion(card.Body, "body", r => c => c with { Body = r }, list);
        if (card.Passives.Operations.Count > 0)
            ExtractFromRegion(card.Passives, "passives", r => c => c with { Passives = r }, list);
        return list;
    }

    public IReadOnlyList<SsaParameterSensitivity> ComputeSensitivities(SsaCard card)
    {
        var baseScore = EvaluateScalar(card);
        var parameters = ExtractParameters(card);
        var results = new List<SsaParameterSensitivity>(parameters.Count);

        foreach (var p in parameters)
        {
            var upVal = p.NextLatticeValue(+1);
            var downVal = p.NextLatticeValue(-1);
            var margUp = 0.0;
            var margDown = 0.0;

            if (upVal is { } uv)
                margUp = EvaluateScalar(p.WithValue(card, uv)) - baseScore;
            if (downVal is { } dv)
                margDown = EvaluateScalar(p.WithValue(card, dv)) - baseScore;

            results.Add(new SsaParameterSensitivity(p, upVal, margUp, downVal, margDown));
        }

        return results;
    }

    /// <summary>
    /// Allocates tunable parameter values on the discrete lattice using gradient-guided coordinate stepping
    /// until the card falls within <paramref name="range"/> and passes the multi-horizon envelope.
    /// </summary>
    public bool TrySolveBudget(SsaCard card, BudgetRange range, bool balanced, out SsaCard solved, int maxSteps = 5)
    {
        var candidate = card;
        var (shortCap, midCap, longCap) = SsaBudgetEnvelope.HorizonCapsFor(range, balanced);

        for (var step = 0; step < maxSteps; step++)
        {
            var bd = costModel.EvaluateDetailed(candidate);
            var val = bd.NormalizedValue;
            var inRange = val >= range.Min && val <= range.Max;
            var inHorizon = SsaBudgetEnvelope.PassesHorizonEnvelope(bd, range, balanced);
            if (inRange && inHorizon)
            {
                solved = candidate;
                return true;
            }

            var targetOrderFilter = 0; // 0 = any, 1 = trim Order-1 burst, 2 = trim Order-2/3 scaling
            var needIncrease = val < range.Min;
            if (bd.Horizons is { } h && !inHorizon && (inRange || h.ShortScore > shortCap))
            {
                needIncrease = false;
                if (h.ShortScore > shortCap) targetOrderFilter = 1;
                else if (h.LongScore > longCap) targetOrderFilter = 2;
            }

            var targetDelta = needIncrease
                ? Math.Max(40.0, range.Center - val)
                : Math.Min(-40.0, (bd.Horizons is { } hh && hh.ShortScore > shortCap ? shortCap * 0.94 - hh.ShortScore : range.Center - val));

            var sens = ComputeSensitivities(candidate);
            SsaCard? bestNext = null;
            var bestScore = double.PositiveInfinity;

            foreach (var s in sens)
            {
                if (!s.Param.AllowBudgetScaling) continue;
                if (targetOrderFilter == 1 && s.Param.Order != 1) continue;
                if (targetOrderFilter == 2 && s.Param.Order < 2) continue;

                // Evaluate single-step, proportional jump, and plateau-escape jump for IsCostLike params
                foreach (var (dir, marg) in new[] { (+1, s.MarginalUp), (-1, s.MarginalDown) })
                {
                    var helpful = needIncrease ? marg > 5.0 : marg < -5.0;
                    var plateauEscape = !helpful && s.Param.IsCostLike && ((needIncrease && dir < 0) || (!needIncrease && dir > 0));
                    if (!helpful && !plateauEscape) continue;

                    var trialValues = new HashSet<int>();
                    if (helpful)
                    {
                        var unitSteps = Math.Clamp((int)Math.Round(targetDelta / marg, MidpointRounding.AwayFromZero), 1, 8);
                        if (s.Param.NextLatticeValue(dir) is { } single) trialValues.Add(single);
                        if (unitSteps > 1)
                        {
                            var jumped = s.Param.Snap(s.Param.CurrentValue + dir * unitSteps * Math.Max(1, s.Param.Step));
                            if (jumped != s.Param.CurrentValue) trialValues.Add(jumped);
                        }
                    }
                    else
                    {
                        var mid = s.Param.Snap(dir < 0 ? (s.Param.CurrentValue + s.Param.Min) / 2 : (s.Param.CurrentValue + s.Param.Max) / 2);
                        if (mid != s.Param.CurrentValue) trialValues.Add(mid);
                        var edge = s.Param.Snap(dir < 0 ? s.Param.Min : s.Param.Max);
                        if (edge != s.Param.CurrentValue) trialValues.Add(edge);
                    }

                    foreach (var tv in trialValues)
                    {
                        var trial = s.Param.WithValue(candidate, tv);
                        var tbd = costModel.EvaluateDetailed(trial);
                        var dist = Math.Abs(tbd.NormalizedValue - range.Center);
                        if (!SsaBudgetEnvelope.PassesHorizonEnvelope(tbd, range, balanced))
                            dist += 400.0;
                        if (dist < bestScore)
                        {
                            bestScore = dist;
                            bestNext = trial;
                        }
                    }
                }
            }

            if (bestNext is null)
                break;

            var prevDist = Math.Abs(val - range.Center) + (inHorizon ? 0.0 : 400.0);
            if (bestScore >= prevDist - 1.0)
                break;
            candidate = bestNext;
        }

        var finalBd = costModel.EvaluateDetailed(candidate);
        if (finalBd.NormalizedValue >= range.Min * 0.90
            && finalBd.NormalizedValue <= range.Max * 1.10
            && SsaBudgetEnvelope.PassesHorizonEnvelope(finalBd, range, balanced, slack: 1.08)
            && SsaValidator.Validate(candidate).IsValid)
        {
            solved = candidate;
            return true;
        }

        solved = card;
        return false;
    }

    /// <summary>
    /// Generates gradient-driven upgrade candidates by stepping along every positive-sensitivity parameter direction
    /// (including multi-step advances along small-gradient axes and paired 2-parameter upgrades) toward
    /// <paramref name="targetEfficiencyGain"/>.
    /// </summary>
    public IReadOnlyList<UpgradeCandidate> GenerateGradientUpgradeCandidates(
        SsaCard baseCard,
        double targetEfficiencyGain = 340.0)
    {
        var baseScore = EvaluateScalar(baseCard);
        var sensitivities = ComputeSensitivities(baseCard);
        var candidates = new List<UpgradeCandidate>();
        var seenSigs = new HashSet<string>(StringComparer.Ordinal);

        void TryEmit(string kind, string desc, SsaCard upgraded)
        {
            if (!SsaValidator.Validate(upgraded).IsValid) return;
            var gain = EvaluateScalar(upgraded) - baseScore;
            if (gain <= 15.0) return;
            var sig = $"{SsaCanonicalizer.RegionSignature(upgraded.Body)}|{SsaCanonicalizer.RegionSignature(upgraded.Passives)}";
            if (seenSigs.Add(sig))
                candidates.Add(new UpgradeCandidate(kind, desc, upgraded, gain));
        }

        // 1. Single-parameter gradient advances (1 step, plus multi-step when 1 step is smaller than targetEfficiencyGain)
        var positiveAxes = new List<(SsaParameterSensitivity Sens, int Dir, double UnitGain)>();
        foreach (var s in sensitivities)
        {
            if (!s.Param.AllowUpgrade || s.BestUpgradeDirection == 0 || s.BestUpgradeGain <= 15.0)
                continue;
            var dir = s.BestUpgradeDirection;
            var unitGain = s.BestUpgradeGain;
            positiveAxes.Add((s, dir, unitGain));

            var singleVal = s.BestUpgradeValue!.Value;
            TryEmit(s.Param.RewriteKind, $"{s.Param.Label} {s.Param.CurrentValue} -> {singleVal}",
                s.Param.WithValue(baseCard, singleVal));

            // Walk further along the same gradient direction if a single lattice step under-shoots targetEfficiencyGain
            if (s.Param.AllowMultiStepUpgrade && unitGain < targetEfficiencyGain * 0.85)
            {
                var curVal = singleVal;
                var curCard = s.Param.WithValue(baseCard, curVal);
                var prevGain = unitGain;
                for (var k = 0; k < 5; k++)
                {
                    var probeHandle = s.Param with { CurrentValue = curVal };
                    var nextVal = probeHandle.NextLatticeValue(dir);
                    if (nextVal is null) break;
                    var nextCard = s.Param.WithValue(baseCard, nextVal.Value);
                    if (!SsaValidator.Validate(nextCard).IsValid) break;
                    var nextGain = EvaluateScalar(nextCard) - baseScore;
                    if (nextGain <= prevGain + 5.0) break;

                    // Emit the step closest to targetEfficiencyGain (stop once we cross 1.35x target)
                    if (nextGain <= targetEfficiencyGain * 1.45)
                    {
                        TryEmit(s.Param.RewriteKind, $"{s.Param.Label} {s.Param.CurrentValue} -> {nextVal.Value}", nextCard);
                    }
                    curVal = nextVal.Value;
                    curCard = nextCard;
                    prevGain = nextGain;
                    if (nextGain >= targetEfficiencyGain * 0.95)
                        break;
                }
            }
        }

        // 2. Paired 2-parameter gradient steps (e.g. "+2 dmg & +2 block" or "+1 Scry & +2 block")
        if (positiveAxes.Count >= 2)
        {
            for (var i = 0; i < positiveAxes.Count && i < 4; i++)
            {
                for (var j = i + 1; j < positiveAxes.Count && j < 4; j++)
                {
                    var a = positiveAxes[i];
                    var b = positiveAxes[j];
                    if (a.Sens.BestUpgradeValue is not { } va || b.Sens.BestUpgradeValue is not { } vb)
                        continue;
                    if (a.UnitGain + b.UnitGain > targetEfficiencyGain * 1.8)
                        continue;
                    var step1 = a.Sens.Param.WithValue(baseCard, va);
                    // Re-extract param B on step1 by matching Id so lenses compose cleanly
                    var paramBOnStep1 = ExtractParameters(step1).FirstOrDefault(p => p.Id == b.Sens.Param.Id);
                    if (paramBOnStep1 is null) continue;
                    var paired = paramBOnStep1.WithValue(step1, vb);
                    TryEmit("PairedGradientUpgrade",
                        $"{a.Sens.Param.Label} {a.Sens.Param.CurrentValue}->{va}, {b.Sens.Param.Label} {b.Sens.Param.CurrentValue}->{vb}",
                        paired);
                }
            }
        }

        return candidates;
    }

    private double EvaluateScalar(SsaCard card)
    {
        var bd = costModel.EvaluateDetailed(card);
        return (bd.Horizons?.WeightedScore ?? bd.NormalizedValue) - bd.PrintedCostUnits;
    }

    private void ExtractFromRegion(
        SsaRegion region,
        string pathPrefix,
        Func<SsaRegion, Func<SsaCard, SsaCard>> wrapRegion,
        List<SsaParameterHandle> output)
    {
        for (var i = 0; i < region.Operations.Count; i++)
        {
            var idx = i;
            var op = region.Operations[idx];
            var order = costModel.ClassifyOpOrder(op);
            var opPrefix = $"{pathPrefix}[{idx}]";

            Func<SsaCard, int, SsaCard> MakeOpLens(Func<int, SsaOp> rebuildOp) =>
                (card, newVal) =>
                {
                    var ops = region.Operations.ToArray();
                    ops[idx] = rebuildOp(newVal);
                    return wrapRegion(region with { Operations = ops })(card);
                };

            switch (op)
            {
                case DealDamageOp { Amount: IntExpr.Const { Upgradable: true } a } d when !d.TargetsOwner():
                    output.Add(new SsaParameterHandle(
                        $"{opPrefix}.DealDamage.Amount", "BoostDamage", "Damage",
                        a.Value, 2, 45, 1, null, IsCostLike: false, order,
                        MakeOpLens(v => d with { Amount = a with { Value = v } })));
                    if (d.Hits is IntExpr.Const { Upgradable: true } h)
                    {
                        output.Add(new SsaParameterHandle(
                            $"{opPrefix}.DealDamage.Hits", "BoostHits", "Hits",
                            h.Value, 1, 6, 1, null, IsCostLike: false, order,
                            MakeOpLens(v => d with { Hits = h with { Value = v } }),
                            AllowBudgetScaling: false) { AllowMultiStepUpgrade = false });
                    }
                    break;

                case GainBlockOp { Amount: IntExpr.Const { Upgradable: true } b } g:
                    output.Add(new SsaParameterHandle(
                        $"{opPrefix}.GainBlock.Amount", "BoostBlock", "Block",
                        b.Value, 2, 45, 1, null, IsCostLike: false, order,
                        MakeOpLens(v => g with { Amount = b with { Value = v } })));
                    break;

                case ModifyPowerOp { Amount: IntExpr.Const { Upgradable: true, Value: > 0 } p, PowerId: not "strength_loss_this_turn" } m:
                {
                    var minP = m.PowerId is "doom" or "aim" or "stretch" or "vigor" ? 2 : 1;
                    var maxP = Math.Min(
                        m.PowerId == "doom" ? 28 : m.PowerId is "aim" or "stretch" or "vigor" ? 24 : 10,
                        registry.Powers.GetValueOrDefault(m.PowerId)?.MaxGeneratedStacks ?? int.MaxValue);
                    output.Add(new SsaParameterHandle(
                        $"{opPrefix}.ModifyPower({m.PowerId}).Amount", "BoostPower", m.PowerId,
                        p.Value, minP, Math.Max(minP, maxP), 1, null, IsCostLike: false, order,
                        MakeOpLens(v => m with { Amount = p with { Value = v } })));
                    break;
                }

                case DrawCardsOp { Count: IntExpr.Const { Upgradable: true } c } dr:
                    output.Add(new SsaParameterHandle(
                        $"{opPrefix}.DrawCards.Count", "BoostDraw", "Draw",
                        c.Value, 1, 5, 1, null, IsCostLike: false, order,
                        MakeOpLens(v => dr with { Count = c with { Value = v } })) { AllowMultiStepUpgrade = false });
                    break;

                case GainResourceOp { Amount: IntExpr.Const { Upgradable: true } r } gr:
                {
                    var rd = registry.Resources.GetValueOrDefault(gr.ResourceId);
                    var minR = rd?.MinScaledAmount ?? 1;
                    var maxR = rd?.MaxScaledAmount ?? 4;
                    output.Add(new SsaParameterHandle(
                        $"{opPrefix}.GainResource({gr.ResourceId}).Amount", "BoostResource", gr.ResourceId,
                        r.Value, minR, Math.Max(minR, maxR), 1, null, IsCostLike: false, order,
                        MakeOpLens(v => gr with { Amount = r with { Value = v } })));
                    break;
                }

                case RatioScaleOp rs:
                    if (rs.Multiplier > 0)
                    {
                        output.Add(new SsaParameterHandle(
                            $"{opPrefix}.RatioScale.Multiplier", "RaiseRatioMultiplier", "ScaleMult",
                            rs.Multiplier, 1, 16, 1, null, IsCostLike: false, order,
                            MakeOpLens(v => rs with { Multiplier = v })));
                    }
                    if (rs.Divisor > 1)
                    {
                        output.Add(new SsaParameterHandle(
                            $"{opPrefix}.RatioScale.Divisor", "TightenRatioDivisor", "ScaleDiv",
                            rs.Divisor, 1, 8, 1, null, IsCostLike: true, order,
                            MakeOpLens(v => rs with { Divisor = v } ),
                            AllowBudgetScaling: false) { AllowMultiStepUpgrade = false });
                    }
                    break;

                case CompareIntOp { Right: IntExpr.Const { Upgradable: true } rhs } cmp when cmp.Op is not CompareOp.Equal:
                {
                    var isUpperGate = cmp.Op is CompareOp.GreaterThan or CompareOp.GreaterOrEqual;
                    output.Add(new SsaParameterHandle(
                        $"{opPrefix}.CompareInt.Threshold", "RelaxThreshold", "Threshold",
                        rhs.Value, 0, Math.Max(12, rhs.Value + 4), 1, null, IsCostLike: isUpperGate, order,
                        MakeOpLens(v => cmp with { Right = rhs with { Value = v } }),
                        AllowBudgetScaling: false));
                    break;
                }

                case AddIntOp { Left: IntExpr.Const { Upgradable: true, Value: > 0 } lc } ai:
                    output.Add(new SsaParameterHandle(
                        $"{opPrefix}.AddInt.Left", "BoostBase", "Base",
                        lc.Value, 2, 35, 1, null, IsCostLike: false, order,
                        MakeOpLens(v => ai with { Left = lc with { Value = v } })));
                    break;

                case ModifyCardOp { Kind: CardModKind.DamageDelta or CardModKind.BlockDelta, Amount: IntExpr.Const { Upgradable: true, Value: > 0 } mca } mc:
                    output.Add(new SsaParameterHandle(
                        $"{opPrefix}.ModifyCard.Amount", "BoostCardMod", "CardMod",
                        mca.Value, 1, 10, 1, null, IsCostLike: false, order,
                        MakeOpLens(v => mc with { Amount = mca with { Value = v } })));
                    break;

                case CustomOp cu when registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var cuHandler):
                {
                    if (!cuHandler.PreserveWhole)
                    {
                        var specs = cuHandler.GetIntArgSpecs(cu) ?? cuHandler.IntArgSpecs;
                        foreach (var (argName, argExpr) in cu.IntArgs)
                        {
                            if (argExpr is not IntExpr.Const { Upgradable: true } ac) continue;
                            var spec = specs?.FirstOrDefault(sp =>
                                string.Equals(sp.ArgName, argName, StringComparison.Ordinal)
                                && (sp.AppliesTo is null || sp.AppliesTo(cu)));
                            if (spec is { Mutable: false } or { AllowBudgetScaling: false, AllowAutomaticUpgrade: false }) continue;
                            var minV = spec?.Min ?? 1;
                            var maxV = spec?.Max ?? 12;
                            var stepV = spec?.Step ?? 1;
                            var domain = spec?.AllowedValues is { Length: > 0 } ? spec.ResolveDomain() : null;
                            var isCost = spec?.IsCostLike ?? false;
                            var capturedArg = argName;
                            var capturedConst = ac;
                            output.Add(new SsaParameterHandle(
                                $"{opPrefix}.Custom({cu.Namespace}:{cu.Opcode}).{capturedArg}",
                                "CustomOpGradient",
                                $"{cu.Opcode}.{capturedArg}",
                                capturedConst.Value, minV, Math.Max(minV, maxV), stepV, domain, isCost, order,
                                MakeOpLens(v =>
                                {
                                    var nextArgs = new Dictionary<string, IntExpr>(cu.IntArgs, StringComparer.Ordinal)
                                    {
                                        [capturedArg] = capturedConst with { Value = v }
                                    };
                                    return cu with { IntArgs = nextArgs };
                                }),
                                AllowBudgetScaling: spec?.AllowBudgetScaling ?? true)
                            {
                                AllowUpgrade = spec?.AllowAutomaticUpgrade ?? true,
                                AllowMultiStepUpgrade = spec?.AllowMultiStepUpgrade ?? true
                            });
                        }
                    }
                    break;
                }
            }

            // Recurse into child regions cleanly (respecting PreserveWhole & CustomRegionSpec.AllowSlotMutation)
            switch (op)
            {
                case IfOp ifOp:
                    ExtractFromRegion(ifOp.Then, $"{opPrefix}.then",
                        childR => card => MakeOpLens(_ => ifOp with { Then = childR })(card, 0), output);
                    if (ifOp.Else is not null)
                        ExtractFromRegion(ifOp.Else, $"{opPrefix}.else",
                            childR => card => MakeOpLens(_ => ifOp with { Else = childR })(card, 0), output);
                    break;
                case RepeatOp rep:
                    ExtractFromRegion(rep.Body, $"{opPrefix}.repeat",
                        childR => card => MakeOpLens(_ => rep with { Body = childR })(card, 0), output);
                    break;
                case ForEachOp fe:
                    ExtractFromRegion(fe.Body, $"{opPrefix}.foreach",
                        childR => card => MakeOpLens(_ => fe with { Body = childR })(card, 0), output);
                    break;
                case OnEventOp ev:
                    ExtractFromRegion(ev.Body, $"{opPrefix}.event",
                        childR => card => MakeOpLens(_ => ev with { Body = childR })(card, 0), output);
                    break;
                case CustomOp cu when cu.Regions is { Count: > 0 }:
                {
                    registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var cuHandler);
                    if (cuHandler is { PreserveWhole: true }) break;
                    var rSpecs = cuHandler?.GetRegionSpecs(cu);
                    foreach (var (rKey, childReg) in cu.Regions)
                    {
                        var rSpec = rSpecs?.FirstOrDefault(rs => string.Equals(rs.RegionKey, rKey, StringComparison.Ordinal));
                        if (rSpec is { AllowSlotMutation: false }) continue;
                        var capturedKey = rKey;
                        ExtractFromRegion(childReg, $"{opPrefix}.region({capturedKey})",
                            childR => card => MakeOpLens(_ =>
                            {
                                var nextRegs = new Dictionary<string, SsaRegion>(cu.Regions, StringComparer.Ordinal)
                                {
                                    [capturedKey] = childR
                                };
                                return cu with { Regions = nextRegs };
                            })(card, 0), output);
                    }
                    break;
                }
            }
        }
    }
}
