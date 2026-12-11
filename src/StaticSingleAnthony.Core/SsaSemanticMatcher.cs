using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record SsaCardFeatureProfile(
    IReadOnlySet<string> Schemas,
    IReadOnlySet<string> OpFamilies,
    string? PrimarySchema,
    string? PrimaryFamily);

/// <summary>
/// Shared structural SSA IR similarity & ranking helpers used by both SsaCardNameGenerator
/// and SsaPortraitSelector. Compares SSA op trees by semantic schema, opcode family,
/// primary beneficial effect, and printed Energy/Star cost without legacy component templates.
/// </summary>
public static class SsaSemanticMatcher
{
    public static SsaCardFeatureProfile ExtractProfile(SsaCard card)
    {
        var schemas = new HashSet<string>(StringComparer.Ordinal);
        var families = new HashSet<string>(StringComparer.Ordinal);
        string? primarySchema = null;
        string? primaryFamily = null;
        var bestWeight = double.NegativeInfinity;

        void WalkRegion(SsaRegion region, bool inEventOrCondition)
        {
            foreach (var op in region.Operations)
            {
                var (schema, family, weight) = DescribeOp(op);
                if (!string.IsNullOrEmpty(schema)) schemas.Add(schema);
                if (!string.IsNullOrEmpty(family)) families.Add(family);

                if (!inEventOrCondition && IsPrimaryCandidate(op) && weight > bestWeight)
                {
                    bestWeight = weight;
                    primarySchema = schema;
                    primaryFamily = family;
                }

                var childDefer = inEventOrCondition || op is OnEventOp or IfOp;
                foreach (var (_, child) in op.ChildRegions())
                    WalkRegion(child, childDefer);
            }
        }

        WalkRegion(card.Passives, inEventOrCondition: true);
        WalkRegion(card.Body, inEventOrCondition: false);

        if (primarySchema is null)
        {
            // Fallback for pure Passives or Power trigger cards: inspect first trigger payload ops.
            void WalkFallback(SsaRegion region)
            {
                foreach (var op in region.Operations)
                {
                    var (schema, family, weight) = DescribeOp(op);
                    if (IsPrimaryCandidate(op) && weight > bestWeight)
                    {
                        bestWeight = weight;
                        primarySchema = schema;
                        primaryFamily = family;
                    }
                    foreach (var (_, child) in op.ChildRegions())
                        WalkFallback(child);
                }
            }
            WalkFallback(card.Body);
            WalkFallback(card.Passives);
        }

        return new SsaCardFeatureProfile(schemas, families, primarySchema, primaryFamily);
    }

    public static int DiceSimilarity(IReadOnlySet<string> left, IReadOnlySet<string> right)
    {
        if (left.Count == 0 || right.Count == 0) return 0;
        var intersection = left.Count <= right.Count
            ? left.Count(right.Contains)
            : right.Count(left.Contains);
        return 200 * intersection / (left.Count + right.Count);
    }

    public static int DescriptionSimilarity(SsaCardFeatureProfile left, SsaCardFeatureProfile right) =>
        DiceSimilarity(left.Schemas, right.Schemas) * 1_000
        + DiceSimilarity(left.OpFamilies, right.OpFamilies);

    public static int PrimaryEffectSimilarity(SsaCardFeatureProfile left, SsaCardFeatureProfile right)
    {
        if (left.PrimarySchema is null || right.PrimarySchema is null) return 0;
        if (left.PrimarySchema == right.PrimarySchema) return 3;
        if (left.PrimaryFamily is not null && left.PrimaryFamily == right.PrimaryFamily) return 2;
        var lTop = left.PrimaryFamily?.Split(':')[0];
        var rTop = right.PrimaryFamily?.Split(':')[0];
        return !string.IsNullOrEmpty(lTop) && lTop == rTop ? 1 : 0;
    }

    public static bool SamePrintedCost(SsaCard left, SsaCard right)
    {
        if (left.Shell.HasEnergyCostX != right.Shell.HasEnergyCostX) return false;
        if (!left.Shell.HasEnergyCostX && left.Shell.Cost != right.Shell.Cost) return false;
        if (left.Shell.HasStarCostX != right.Shell.HasStarCostX) return false;
        return left.Shell.HasStarCostX || left.Shell.StarCost == right.Shell.StarCost;
    }

    private static string TargetTag(TargetExpr target) => target switch
    {
        TargetExpr.PlayerSelf => "self",
        TargetExpr.AllEnemies => "all",
        TargetExpr.AllOtherEnemies => "other_enemies",
        TargetExpr.RandomEnemy => "rnd",
        TargetExpr.LowestHpEnemy => "low_hp",
        TargetExpr.SelectedEnemy => "single",
        TargetExpr.BoundActor => "bound",
        _ => "other"
    };

    private static bool IsPrimaryCandidate(SsaOp op) => op is
        DealDamageOp
        or GainBlockOp
        or ModifyPowerOp
        or GainResourceOp
        or ChannelOrbOp
        or InstantiateTokenOp
        or TransformCardsOp
        or DrawCardsOp
        or ApplyRuleOp
        or ModifyCardCostRuleOp
        or DamageMultiplierRuleOp
        or TurnCardMultiplierOp
        or AutoPlayOp
        or ReplayCardOp
        or CustomOp;

    private static (string Schema, string Family, double Weight) DescribeOp(SsaOp op) => op switch
    {
        DealDamageOp d => (
            $"dmg:{TargetTag(d.Target)}:{d.Props}:{(d.Hits is IntExpr.Const { Value: > 1 } or IntExpr.Var or IntExpr.XParam ? "multi" : "one")}",
            d.Target is TargetExpr.AllEnemies ? "damage:aoe" : "damage",
            d.Target is TargetExpr.AllEnemies ? 950 : 900),

        GainBlockOp b => (
            $"blk:{b.Props}",
            "block",
            850),

        ModifyPowerOp pw => (
            $"pwr:{pw.PowerId}:{TargetTag(pw.Target)}",
            pw.PowerId is "poison" or "doom" or "vulnerable" or "weak" or "strength" or "dexterity" or "focus"
                ? $"power:{pw.PowerId}"
                : "power",
            pw.PowerId is "energy_next_turn" or "block_next_turn" or "draw_next_turn" ? 650 : 800),

        GainResourceOp gr => (
            $"res_gain:{gr.ResourceId}",
            $"resource:{gr.ResourceId}",
            gr.ResourceId == "forge" ? 780 : 760),

        SpendResourceOp sr => (
            $"res_spend:{sr.ResourceId}",
            $"resource:{sr.ResourceId}",
            200),

        ChannelOrbOp ch => (
            $"orb:{ch.OrbId}",
            "orb",
            820),

        EvokeOrbOp eo => ($"orb_evoke:{eo.ScopeId}", "orb", 760),
        TriggerOrbPassiveOp to => ($"orb_passive:{to.ScopeId}", "orb", 740),

        InstantiateTokenOp tk => (
            $"tok:{tk.TokenId}:{tk.EnchantId ?? "-"}",
            $"token:{tk.TokenId}",
            780),

        TransformCardsOp tc => (
            $"xfrm:{tc.TokenId}",
            $"token:{tc.TokenId}",
            790),

        DrawCardsOp => ("draw", "draw", 720),
        DrawUntilOp du => ($"draw_until:{du.PredicateId}", "draw", 730),
        DiscardCardsOp => ("discard", "discard", 150),
        ExhaustCardsOp => ("exhaust", "exhaust", 160),
        MoveCardsOp mv => ($"move:{mv.ExplicitSource}->{mv.Destination}", "move", 680),
        UpgradeCardsOp => ("upgrade", "upgrade", 650),
        CloneCardOp => ("clone", "clone", 670),
        AutoPlayFromDrawOp => ("auto_play_from_draw", "play", 860),
        AutoPlayOp => ("auto_play", "play", 860),
        ReplayCardOp => ("replay", "play", 840),
        ModifyCardOp mc => ($"mod_card:{mc.Kind}:{mc.Lifetime}", "modify_card", 540),
        ModifyCardCostRuleOp mcr => ($"cost_rule:{mcr.PredicateId}:{mcr.Lifetime}", "rule", 810),
        DamageMultiplierRuleOp dmr => ($"dmg_mult:{dmr.Side}:{dmr.ActorConditionId}", "rule", 820),
        TurnCardMultiplierOp tcm => ($"turn_mult:{tcm.Stat}:{tcm.PredicateId}", "rule", 810),
        TurnActionLimitOp tal => ($"turn_limit:{tal.Action}", "rule", 200),
        ApplyRuleOp ar => ($"rule:{ar.RuleId}", "rule", 770),
        OnEventOp ev => ($"ev:{ev.EventId}:{ev.Lifetime}", $"event:{ev.EventId}", 300),
        QueryCounterOp qc => ($"ctr:{qc.CounterId}", "counter", 250),
        QueryStatOp qs => ($"stat:{qs.StatId}", "stat", 250),
        QueryPowerOp qp => ($"q_pwr:{qp.PowerId}", $"power:{qp.PowerId}", 240),
        RatioScaleOp rs => ($"ratio:{rs.Multiplier}/{rs.Divisor}", "scale", 220),
        FilterZoneOp fz => ($"filter:{fz.Zone}:{fz.PredicateId}", "zone", 200),
        SelectCardsOp sc => ($"select:{sc.Zone}:{sc.PredicateId}", "zone", 220),
        SamplePoolOp sp => ($"pool:{sp.PoolId}:{sp.PredicateId}", "pool", 700),
        SelectFromBagOp => ("choose_bag", "pool", 360),
        CustomOp cu => (
            $"cu:{cu.Namespace}:{cu.Opcode}:{cu.SymbolArgs.GetValueOrDefault("id", "-")}",
            $"custom:{cu.Opcode}",
            cu.Opcode is "shoot_arrow" or "vanilla_dmg_op" ? 880 : 750),
        _ => (op.GetType().Name, op.GetType().Name, 100)
    };
}
