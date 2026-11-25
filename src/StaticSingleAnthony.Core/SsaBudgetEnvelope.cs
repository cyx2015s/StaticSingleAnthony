using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public readonly record struct BudgetRange(double Min, double Center, double Max);

/// <summary>
/// Rarity × effective-cost budget envelopes and numeric reconciliation pass.
/// Anchors match STS2 calibrated centers (100 units = 1 single-target damage).
/// </summary>
public sealed class SsaBudgetEnvelope(SsaCostModel costModel)
{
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
            ? 2.0
            : SsaPrelude.TryMatchFixedEnergyCost(card.Prelude, out var preludeCost)
                ? preludeCost
                : (card.Shell.HasEnergyCostX ? 2.0 : Math.Max(0, card.Shell.Cost));
        var stars = card.Shell.HasStarCostX ? 2.0 : Math.Max(0, card.Shell.StarCost) * 0.5;
        return energy + stars;
    }

    public static double EffectiveCost(CardShell shell)
    {
        var energy = shell.HasEnergyCostX ? 2.0 : Math.Max(0, shell.Cost);
        var stars = shell.HasStarCostX ? 2.0 : Math.Max(0, shell.StarCost) * 0.5;
        return energy + stars;
    }

    public bool TryReconcile(SsaCard card, bool balanced, out SsaCard reconciled)
    {
        var range = RangeFor(card.Shell.Rarity, EffectiveCost(card), balanced);
        var current = costModel.Evaluate(card);
        if (current.EffectValue >= range.Min && current.EffectValue <= range.Max)
        {
            reconciled = card;
            return true;
        }
        if (current.EffectValue <= 1.0)
        {
            reconciled = card;
            return false;
        }

        // Target the center (with slight headroom inside [Min, Max]) and scale scalable constants proportionally.
        var factor = range.Center / current.EffectValue;
        var scaledBody = ScaleRegion(card.Body, factor);
        var candidate = card with { Body = scaledBody };
        if (!SsaValidator.Validate(candidate).IsValid)
        {
            reconciled = card;
            return false;
        }

        var after = costModel.Evaluate(candidate);
        if (after.EffectValue >= range.Min * 0.90 && after.EffectValue <= range.Max * 1.10)
        {
            reconciled = candidate;
            return true;
        }

        reconciled = card;
        return false;
    }

    private static SsaRegion ScaleRegion(SsaRegion region, double factor) =>
        region with { Operations = region.Operations.Select(op => ScaleOp(op, factor)).ToArray() };

    private static SsaOp ScaleOp(SsaOp op, double factor)
    {
        int ScaleConst(int v, int min, int max) => Math.Clamp((int)Math.Round(v * factor, MidpointRounding.AwayFromZero), min, max);

        return op switch
        {
            DealDamageOp { Amount: IntExpr.Const { Upgradable: true } a } d =>
                d with { Amount = a with { Value = ScaleConst(a.Value, 2, 45) } },
            GainBlockOp { Amount: IntExpr.Const { Upgradable: true } b } g =>
                g with { Amount = b with { Value = ScaleConst(b.Value, 2, 45) } },
            ModifyPowerOp { Amount: IntExpr.Const { Upgradable: true } p } m =>
                m with { Amount = p with { Value = ScaleConst(p.Value, 1, 10) } },
            DrawCardsOp { Count: IntExpr.Const { Upgradable: true } c } dr =>
                dr with { Count = c with { Value = ScaleConst(c.Value, 1, 4) } },
            GainResourceOp { Amount: IntExpr.Const { Upgradable: true } r } gr =>
                gr with { Amount = r with { Value = ScaleConst(r.Value, 1, 4) } },
            AddIntOp { Left: IntExpr.Const { Upgradable: true, Value: > 0 } lc } ai =>
                ai with { Left = lc with { Value = ScaleConst(lc.Value, 2, 35) } },
            ModifyCardCostRuleOp { MaxCount: IntExpr.Const { Upgradable: true } mc } mr =>
                mr with { MaxCount = mc with { Value = ScaleConst(mc.Value, 1, 3) } },
            DamageMultiplierRuleOp { PercentDelta: IntExpr.Const { Upgradable: true, Value: > 0 } dp } dr =>
                dr with { PercentDelta = dp with { Value = ScaleConst(dp.Value, 10, 100) } },
            TurnCardMultiplierOp { PercentDelta: IntExpr.Const { Upgradable: true, Value: > 0 } ordPct } ordRule =>
                ordRule with { PercentDelta = ordPct with { Value = ScaleConst(ordPct.Value, 25, 200) } },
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
            _ => op
        };
    }
}
