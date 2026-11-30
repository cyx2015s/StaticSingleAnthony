using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public readonly record struct BudgetRange(double Min, double Center, double Max);

/// <summary>
/// Rarity × effective-cost budget envelopes and numeric reconciliation pass.
/// Anchors match STS2 calibrated centers (100 units = 1 single-target damage).
/// </summary>
public sealed class SsaBudgetEnvelope(SsaCostModel costModel)
{
    private readonly SsaValuationGraph _valuationGraph = new(costModel.Registry, costModel);

    /// <summary>Unified differentiable valuation graph backing lattice budget allocation.</summary>
    public SsaValuationGraph ValuationGraph => _valuationGraph;

    public static BudgetRange RangeFor(CardRarity rarity, double effectiveCost, bool balanced = true)
    {
        var (zeroCenter, oneCenter) = rarity switch
        {
            CardRarity.Basic => (410.0, 600.0),
            CardRarity.Common => (750.0, 1200.0),
            CardRarity.Uncommon => (1000.0, 1400.0),
            CardRarity.Rare => (1360.0, 1900.0),
            CardRarity.Ancient => (1640.0, 2400.0),
            _ => (1000.0, 1400.0)
        };

        var cost = Math.Max(0.0, effectiveCost);
        var center = cost <= 1.0
            ? zeroCenter + (oneCenter - zeroCenter) * cost
            : oneCenter * Math.Pow(cost, 0.85);

        var min = center * 0.80;
        var max = balanced ? center * 1.25 : center * 1.65;
        return new BudgetRange(min, center, max);
    }

    public static double EffectiveCost(SsaCard card)
    {
        var energy = SsaPrelude.HasEnergyCostX(card.Prelude)
            ? 2.5
            : SsaPrelude.TryMatchFixedEnergyCost(card.Prelude, out var preludeCost)
                ? preludeCost
                : (card.Shell.HasEnergyCostX ? 2.5 : Math.Max(0, card.Shell.Cost));
        var stars = (SsaPrelude.HasStarCostX(card.Prelude) || card.Shell.HasStarCostX)
            ? 1.5
            : Math.Max(0, card.Shell.StarCost) * 0.5;
        return energy + stars;
    }

    public static double EffectiveCost(CardShell shell)
    {
        var energy = shell.HasEnergyCostX ? 2.5 : Math.Max(0, shell.Cost);
        var stars = shell.HasStarCostX ? 1.5 : Math.Max(0, shell.StarCost) * 0.5;
        return energy + stars;
    }

    public static double EffectiveBudgetCost(SsaCard card, SsaCostModel costModel)
    {
        var baseCost = EffectiveCost(card);
        if (!card.Shell.Keywords.Contains(CardKeyword.Sly) || card.Shell.HasEnergyCostX)
            return baseCost;

        var printedEnergy = SsaPrelude.TryMatchFixedEnergyCost(card.Prelude, out var preludeCost)
            ? preludeCost
            : Math.Max(0, card.Shell.Cost);
        var stars = (SsaPrelude.HasStarCostX(card.Prelude) || card.Shell.HasStarCostX)
            ? 1.5
            : Math.Max(0, card.Shell.StarCost) * 0.5;
        if (printedEnergy == 1) return stars;
        if (printedEnergy == 3) return 1.0 + stars;
        if (printedEnergy != 2) return baseCost;

        var val = Math.Max(1.0, costModel.EvaluateDetailed(card).NormalizedValue);
        var c0 = RangeFor(card.Shell.Rarity, stars).Center;
        var c1 = RangeFor(card.Shell.Rarity, 1.0 + stars).Center;
        return Math.Abs(Math.Log(val / Math.Max(1.0, c0))) <= Math.Abs(Math.Log(val / Math.Max(1.0, c1)))
            ? stars
            : 1.0 + stars;
    }

    public static (double ShortCap, double MidCap, double LongCap) HorizonCapsFor(BudgetRange range, bool balanced) =>
        balanced
            ? (range.Max * 1.24, range.Max * 1.18, range.Max * 1.55)
            : (range.Max * 1.55, range.Max * 1.50, range.Max * 2.05);

    public static bool PassesHorizonEnvelope(CostEvaluationBreakdown bd, BudgetRange range, bool balanced, double slack = 1.0)
    {
        if (bd.Horizons is not { } h)
            return true;
        var (shortCap, midCap, longCap) = HorizonCapsFor(range, balanced);
        return h.ShortScore <= shortCap * slack
            && h.MidScore <= midCap * slack
            && h.LongScore <= longCap * slack;
    }

    public bool TryReconcile(SsaCard card, bool balanced, out SsaCard reconciled)
    {
        var range = RangeFor(card.Shell.Rarity, EffectiveBudgetCost(card, costModel), balanced);
        var (shortCap, midCap, longCap) = HorizonCapsFor(range, balanced);
        var candidate = CapExcessiveSelfDamage(card);

        for (var pass = 0; pass < 4; pass++)
        {
            var current = costModel.EvaluateDetailed(candidate);
            var inWeightedRange = current.NormalizedValue >= range.Min && current.NormalizedValue <= range.Max;
            var inHorizonEnvelope = PassesHorizonEnvelope(current, range, balanced);
            if (inWeightedRange && inHorizonEnvelope)
            {
                reconciled = candidate;
                return true;
            }
            var effPos = current.Dimensions is { } dims ? dims.EffectivePositive : current.PositiveValue;
            if (effPos <= 1.0)
            {
                reconciled = card;
                return false;
            }

            // Order-aware horizon reconciliation:
            // - If ShortScore violates shortCap (e.g. 1st-order burst paired with slow 2nd/3rd-order downside),
            //   trim Order-1 immediate ops specifically rather than gutting Order-2/3 scaling.
            // - If LongScore violates longCap (e.g. excessive Order-2/3 scaling), trim Order-2/3 ops specifically.
            SsaRegion scaledBody;
            SsaRegion scaledPassives;
            if (current.Horizons is { } h && !inHorizonEnvelope && (inWeightedRange || h.ShortScore > shortCap))
            {
                if (h.ShortScore > shortCap)
                {
                    var fShort = Math.Clamp((shortCap * 0.94) / Math.Max(1.0, h.ShortScore), 0.35, 0.92);
                    scaledBody = ScaleRegionByOrder(candidate.Body, fShort, targetOrder: 1);
                    scaledPassives = candidate.Passives.Operations.Count > 0
                        ? ScaleRegionByOrder(candidate.Passives, fShort, targetOrder: 1)
                        : candidate.Passives;
                }
                else if (h.LongScore > longCap)
                {
                    var fLong = Math.Clamp((longCap * 0.94) / Math.Max(1.0, h.LongScore), 0.35, 0.92);
                    scaledBody = ScaleRegionByOrder(candidate.Body, fLong, targetOrder: 2);
                    scaledPassives = candidate.Passives.Operations.Count > 0
                        ? ScaleRegionByOrder(candidate.Passives, fLong, targetOrder: 2)
                        : candidate.Passives;
                }
                else
                {
                    var fMid = Math.Clamp((midCap * 0.95) / Math.Max(1.0, h.MidScore), 0.40, 0.92);
                    scaledBody = ScaleRegion(candidate.Body, fMid);
                    scaledPassives = candidate.Passives.Operations.Count > 0
                        ? ScaleRegion(candidate.Passives, fMid)
                        : candidate.Passives;
                }
            }
            else
            {
                var riskMult = current.Dimensions is { } d ? d.RiskDownsideMultiplier : current.DownsideMultiplier;
                var targetRaw = range.Center * riskMult - current.KeywordUtility;
                var effNeg = current.Orders is { } ord ? ord.TotalNegative : current.LinearDownside;
                var targetPositive = targetRaw + effNeg;
                if (targetPositive <= 1.0)
                {
                    reconciled = card;
                    return false;
                }

                var factor = Math.Clamp(targetPositive / Math.Max(1.0, effPos), 0.25, 4.0);
                scaledBody = ScaleRegion(candidate.Body, factor);
                scaledPassives = candidate.Passives.Operations.Count > 0
                    ? ScaleRegion(candidate.Passives, factor)
                    : candidate.Passives;
            }

            var next = candidate with { Body = scaledBody, Passives = scaledPassives };
            if (!SsaValidator.Validate(next).IsValid)
            {
                reconciled = card;
                return false;
            }
            if (SsaCanonicalizer.RegionSignature(next.Body) == SsaCanonicalizer.RegionSignature(candidate.Body)
                && SsaCanonicalizer.RegionSignature(next.Passives) == SsaCanonicalizer.RegionSignature(candidate.Passives))
                break;
            candidate = next;
        }

        var after = costModel.EvaluateDetailed(candidate);
        if (after.NormalizedValue >= range.Min * 0.90
            && after.NormalizedValue <= range.Max * 1.10
            && PassesHorizonEnvelope(after, range, balanced, slack: 1.08))
        {
            reconciled = candidate;
            return true;
        }

        // Differentiable lattice solver handles coupled dataflow chains (e.g. Scry -> CountBag -> GainResource)
        // and non-proportional discrete CustomIntArgSpec domains that multiplicative scaling cannot converge.
        if (_valuationGraph.TrySolveBudget(candidate, range, balanced, out var graphSolved))
        {
            reconciled = graphSolved;
            return true;
        }

        reconciled = card;
        return false;
    }

    /// <summary>
    /// Softly caps total constant immediate self-HP loss on a single card so cross-bred cards
    /// retain risky self-damage flavor without spiking to lethal self-damage totals (e.g. 22+ HP).
    /// </summary>
    public static SsaCard CapExcessiveSelfDamage(SsaCard card)
    {
        var maxSelfHp = card.Shell.Rarity >= CardRarity.Rare ? 12 : 8;
        var totalSelfHp = SumConstantSelfHpLoss(card.Body);
        if (totalSelfHp <= maxSelfHp || totalSelfHp <= 0)
            return card;

        var ratio = (double)maxSelfHp / totalSelfHp;
        var cappedBody = ScaleSelfHpLoss(card.Body, ratio);
        var next = card with { Body = cappedBody };
        return SsaValidator.Validate(next).IsValid ? next : card;
    }

    private static int SumConstantSelfHpLoss(SsaRegion region)
    {
        var sum = 0;
        foreach (var op in region.Operations)
        {
            if (op is DealDamageOp { Amount: IntExpr.Const a } d && d.TargetsOwner())
                sum += Math.Max(0, a.Value) * (d.Hits is IntExpr.Const h ? Math.Max(1, h.Value) : 1);
            else if (op is SpendResourceOp { ResourceId: "hp", Amount: IntExpr.Const hp })
                sum += Math.Max(0, hp.Value);
        }
        return sum;
    }

    private static SsaRegion ScaleSelfHpLoss(SsaRegion region, double ratio) =>
        region with
        {
            Operations = region.Operations.Select(op => op switch
            {
                DealDamageOp { Amount: IntExpr.Const a } d when d.TargetsOwner() =>
                    d with { Amount = a with { Value = Math.Max(1, (int)Math.Round(a.Value * ratio, MidpointRounding.AwayFromZero)) } },
                SpendResourceOp { ResourceId: "hp", Amount: IntExpr.Const hp } sr =>
                    sr with { Amount = hp with { Value = Math.Max(1, (int)Math.Round(hp.Value * ratio, MidpointRounding.AwayFromZero)) } },
                _ => op
            }).ToArray()
        };

    private SsaRegion ScaleRegion(SsaRegion region, double factor) =>
        region with { Operations = region.Operations.Select(op => ScaleOp(op, factor)).ToArray() };

    private SsaRegion ScaleRegionByOrder(SsaRegion region, double factor, int targetOrder) =>
        region with
        {
            Operations = region.Operations.Select(op =>
            {
                var ord = costModel.ClassifyOpOrder(op);
                var matches = targetOrder == 1 ? ord == 1 : ord >= 2;
                return matches ? ScaleOp(op, factor) : op;
            }).ToArray()
        };

    private SsaOp ScaleOp(SsaOp op, double factor)
    {
        int ScaleConst(int v, int min, int max) => Math.Clamp((int)Math.Round(v * factor, MidpointRounding.AwayFromZero), min, max);

        return op switch
        {
            DealDamageOp { Amount: IntExpr.Const { Upgradable: true } a } d when !d.TargetsOwner() =>
                d with { Amount = a with { Value = ScaleConst(a.Value, 2, 45) } },
            GainBlockOp { Amount: IntExpr.Const { Upgradable: true } b } g =>
                g with { Amount = b with { Value = ScaleConst(b.Value, 2, 45) } },
            ModifyPowerOp { Amount: IntExpr.Const { Upgradable: true, Value: > 0 } p, PowerId: not "strength_loss_this_turn" } m =>
                m with
                {
                    Amount = p with
                    {
                        Value = Math.Min(ScaleConst(p.Value,
                                m.PowerId is "doom" or "aim" or "stretch" or "vigor" ? 2 : 1,
                                m.PowerId == "doom" ? 28 : m.PowerId is "aim" or "stretch" or "vigor" ? 24 : 10),
                            costModel.Registry.Powers.GetValueOrDefault(m.PowerId)?.MaxGeneratedStacks ?? int.MaxValue)
                    }
                },
            DrawCardsOp { Count: IntExpr.Const { Upgradable: true } c } dr =>
                dr with { Count = c with { Value = ScaleConst(c.Value, 1, 4) } },
            GainResourceOp { Amount: IntExpr.Const { Upgradable: true } r } gr =>
                gr with
                {
                    Amount = r with
                    {
                        Value = ScaleConst(r.Value,
                            costModel.Registry.Resources.GetValueOrDefault(gr.ResourceId)?.MinScaledAmount ?? 1,
                            costModel.Registry.Resources.GetValueOrDefault(gr.ResourceId)?.MaxScaledAmount ?? 4)
                    }
                },
            AddIntOp { Left: IntExpr.Const { Upgradable: true, Value: > 0 } lc } ai =>
                ai with { Left = lc with { Value = ScaleConst(lc.Value, 2, 35) } },
            ModifyCardOp { Kind: CardModKind.DamageDelta or CardModKind.BlockDelta, Amount: IntExpr.Const { Upgradable: true, Value: > 0 } mca } mc =>
                mc with { Amount = mca with { Value = ScaleConst(mca.Value, 1, 10) } },
            ModifyCardCostRuleOp { MaxCount: IntExpr.Const { Upgradable: true } mc } mr =>
                mr with { MaxCount = mc with { Value = ScaleConst(mc.Value, 1, 3) } },
            DamageMultiplierRuleOp { PercentDelta: IntExpr.Const { Upgradable: true } dp } dr when dp.Value != 0 =>
                dr with
                {
                    PercentDelta = dp with
                    {
                        Value = dp.Value < 0
                            ? -Math.Clamp(((ScaleConst(-dp.Value, 15, 75) + 2) / 5) * 5, 15, 75)
                            : Math.Clamp(((ScaleConst(dp.Value, 10, 100) + 2) / 5) * 5, 10, 100)
                    }
                },
            TurnCardMultiplierOp { PercentDelta: IntExpr.Const { Upgradable: true, Value: > 0 } ordPct } ordRule =>
                ordRule with
                {
                    PercentDelta = ordPct with
                    {
                        Value = Math.Clamp(((ScaleConst(ordPct.Value, 25, 200) + 12) / 25) * 25, 25, 200)
                    }
                },
            IfOp ifOp => ifOp with
            {
                Then = ScaleRegion(ifOp.Then, factor),
                Else = ifOp.Else is null ? null : ScaleRegion(ifOp.Else, factor)
            },
            RepeatOp rep => rep with { Body = ScaleRegion(rep.Body, factor) },
            ForEachOp fe => fe with { Body = ScaleRegion(fe.Body, factor) },
            OnEventOp ev => ev with
            {
                Body = ScaleRegion(ev.Body, factor),
                StateSlots = ev.StateSlots?.Select(s => s.InitialInt is IntExpr.Const { Upgradable: true } ic
                    ? s with { InitialInt = ic with { Value = ScaleConst(ic.Value, 2, 45) } }
                    : s).ToArray()
            },
            CallSnippetOp cs when cs.Regions is not null => cs with
            {
                Regions = cs.Regions.ToDictionary(
                    kv => kv.Key,
                    kv => ScaleRegion(kv.Value, factor),
                    StringComparer.Ordinal)
            },
            CustomOp cu when costModel.Registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var cuHandler) =>
                ScaleCustomOpWithSpecs(cuHandler.TryScaleForBudget(cu, factor, ScaleRegion) ?? cu, cu, cuHandler, factor),
            _ => op
        };
    }

    private static CustomOp ScaleCustomOpWithSpecs(
        CustomOp scaled,
        CustomOp original,
        ICustomOpHandler handler,
        double factor)
    {
        scaled = CustomIntArgSpec.ConstrainRewrite(original, scaled, handler);
        var specs = handler.GetIntArgSpecs(scaled) ?? handler.IntArgSpecs;
        if (specs.Count == 0 || Math.Abs(factor - 1.0) < 0.04)
            return scaled;

        Dictionary<string, IntExpr>? nextArgs = null;
        foreach (var spec in specs)
        {
            if (!spec.AllowBudgetScaling || (spec.AppliesTo is not null && !spec.AppliesTo(scaled)))
                continue;
            if (!scaled.IntArgs.TryGetValue(spec.ArgName, out var sExpr)
                || sExpr is not IntExpr.Const { Upgradable: true } sc)
                continue;
            // Respect custom scaling if TryScaleForBudget already modified this argument.
            if (original.IntArgs.TryGetValue(spec.ArgName, out var oExpr) && !Equals(sExpr, oExpr))
                continue;

            var effFactor = spec.IsCostLike ? 1.0 / Math.Clamp(factor, 0.35, 2.5) : factor;
            int rawTarget;
            if (sc.Value == 0 && spec.IsCostLike && effFactor > 1.25)
                rawTarget = spec.Step;
            else
                rawTarget = (int)Math.Round(sc.Value * effFactor);

            var nextVal = spec.SnapValue(rawTarget);
            if (nextVal == sc.Value)
                continue;

            nextArgs ??= new Dictionary<string, IntExpr>(scaled.IntArgs, StringComparer.Ordinal);
            nextArgs[spec.ArgName] = sc with { Value = nextVal };
        }

        return nextArgs is null ? scaled : scaled with { IntArgs = nextArgs };
    }
}
