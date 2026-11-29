using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record LearnedUpgradePattern(
    string Kind,
    string TargetKey,
    string Detail,
    int IntDelta = 0,
    int SupportCount = 1,
    double RelativeDeltaSum = 0.0)
{
    public double AverageRelativeDelta => SupportCount > 0 ? RelativeDeltaSum / SupportCount : 0.0;
}

/// <summary>
/// Learns structural and numeric card-upgrade rewrite patterns directly from (Base, Upgraded) SSA card pairs
/// (vanilla STS2 catalogs or 3rd-party mod catalogs) via structural SSA tree diffing.
/// </summary>
public sealed class SsaUpgradeDiffModel
{
    public Dictionary<string, LearnedUpgradePattern> Patterns { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> CustomOpObservations { get; } = new(StringComparer.Ordinal);
    public int TrainedPairCount { get; private set; }

    public static SsaUpgradeDiffModel LearnFromPairs(IEnumerable<(SsaCard Base, SsaCard Upgraded)> pairs)
    {
        var model = new SsaUpgradeDiffModel();
        model.IngestPairs(pairs);
        return model;
    }

    public void IngestPairs(IEnumerable<(SsaCard Base, SsaCard Upgraded)> pairs)
    {
        foreach (var (baseCard, upgradedCard) in pairs)
            IngestPair(baseCard, upgradedCard);
    }

    /// <summary>
    /// Bootstraps an upgrade diff model directly from a corpus of base SSA cards by sampling
    /// representative cards and ingesting their top validated rewrites.
    /// </summary>
    public static SsaUpgradeDiffModel LearnFromCorpus(
        IEnumerable<SsaCard> cards,
        SsaUpgradeRewriter upgrader,
        int maxSampleCards = 48)
    {
        var model = new SsaUpgradeDiffModel();
        var list = cards as IReadOnlyList<SsaCard> ?? cards.ToArray();
        if (list.Count == 0) return model;
        var step = Math.Max(1, list.Count / Math.Max(1, maxSampleCards));
        for (var i = 0; i < list.Count && model.TrainedPairCount < maxSampleCards; i += step)
        {
            var cands = upgrader.GenerateCandidates(list[i], learnedModel: null);
            if (cands.Count > 0)
                model.IngestPair(list[i], cands[0].UpgradedCard);
        }
        return model;
    }

    public void IngestPair(SsaCard baseCard, SsaCard upgradedCard)
    {
        TrainedPairCount++;

        // 1. Printed cost delta
        var baseCost = SsaPrelude.GetDisplayEnergyCost(baseCard);
        var upgCost = SsaPrelude.GetDisplayEnergyCost(upgradedCard);
        if (upgCost < baseCost)
            Record("ReduceCost", "Shell.Cost", $"Cost {baseCost}->{upgCost}", upgCost - baseCost);

        // 2. Keyword additions / removals
        foreach (var kw in upgradedCard.Shell.Keywords)
            if (!baseCard.Shell.Keywords.Contains(kw))
                Record("AddKeyword", $"Keyword:{kw}", $"+{kw}");
        foreach (var kw in baseCard.Shell.Keywords)
            if (!upgradedCard.Shell.Keywords.Contains(kw))
                Record("RemoveKeyword", $"Keyword:{kw}", $"-{kw}");

        // 3. Structural & numeric region diff on Body and Passives
        DiffRegion(baseCard.Body, upgradedCard.Body);
        DiffRegion(baseCard.Passives, upgradedCard.Passives);
    }

    private void DiffRegion(SsaRegion baseRegion, SsaRegion upgRegion)
    {
        var bOps = baseRegion.Operations;
        var uOps = upgRegion.Operations;

        // Detect structural op insertion immediately before an existing op (e.g. Knife Trap+ inserts UpgradeCardsOp before AutoPlayOp)
        if (uOps.Count == bOps.Count + 1)
        {
            for (var i = 0; i < uOps.Count; i++)
            {
                var withoutI = uOps.Where((_, idx) => idx != i).ToArray();
                if (withoutI.Length == bOps.Count
                    && Enumerable.Range(0, bOps.Count).All(k => bOps[k].GetType() == withoutI[k].GetType()))
                {
                    var insertedKey = SsaCorpusModel.OpSemanticKey(uOps[i]);
                    var anchorKey = i + 1 < uOps.Count ? SsaCorpusModel.OpSemanticKey(uOps[i + 1]) : "RegionEnd";
                    Record("InsertOpBefore", anchorKey, $"Insert {insertedKey} before {anchorKey}");
                    break;
                }
            }
        }

        // Pairwise same-index diff for numeric deltas, selection widening, and CustomOp arg deltas
        var n = Math.Min(bOps.Count, uOps.Count);
        for (var i = 0; i < n; i++)
        {
            var b = bOps[i];
            var u = uOps[i];
            if (b.GetType() != u.GetType()) continue;

            switch (b, u)
            {
                case (DealDamageOp bd, DealDamageOp ud):
                    if (bd.Amount is IntExpr.Const bda && ud.Amount is IntExpr.Const uda && uda.Value != bda.Value)
                        Record("ConstDelta", "DealDamage.Amount", $"Damage +{uda.Value - bda.Value}", uda.Value - bda.Value);
                    if (bd.Hits is IntExpr.Const bdh && ud.Hits is IntExpr.Const udh && udh.Value != bdh.Value)
                        Record("ConstDelta", "DealDamage.Hits", $"Hits {udh.Value - bdh.Value:+#;-#;0}", udh.Value - bdh.Value);
                    break;

                case (GainBlockOp bg, GainBlockOp ug) when bg.Amount is IntExpr.Const bga && ug.Amount is IntExpr.Const uga && uga.Value != bga.Value:
                    Record("ConstDelta", "GainBlock.Amount", $"Block +{uga.Value - bga.Value}", uga.Value - bga.Value);
                    break;

                case (RatioScaleOp br, RatioScaleOp ur):
                    if (ur.Multiplier != br.Multiplier)
                        Record("RatioMultDelta", "RatioScale.Multiplier", $"Multiplier {br.Multiplier}->{ur.Multiplier}", ur.Multiplier - br.Multiplier);
                    if (ur.Divisor != br.Divisor)
                        Record("RatioDivDelta", "RatioScale.Divisor", $"Divisor {br.Divisor}->{ur.Divisor}", ur.Divisor - br.Divisor);
                    break;

                case (ModifyPowerOp bp, ModifyPowerOp up) when bp.PowerId == up.PowerId && bp.Amount is IntExpr.Const bpa && up.Amount is IntExpr.Const upa && upa.Value != bpa.Value:
                    Record("ConstDelta", $"ModifyPower:{bp.PowerId}", $"{bp.PowerId} {upa.Value - bpa.Value:+#;-#;0}", upa.Value - bpa.Value);
                    break;

                case (GainResourceOp bgr, GainResourceOp ugr) when bgr.ResourceId == ugr.ResourceId && bgr.Amount is IntExpr.Const bra && ugr.Amount is IntExpr.Const ura && ura.Value != bra.Value:
                    Record("ConstDelta", $"GainResource:{bgr.ResourceId}", $"{bgr.ResourceId} {ura.Value - bra.Value:+#;-#;0}", ura.Value - bra.Value);
                    break;

                case (ApplyRuleOp bar, ApplyRuleOp uar) when bar.RuleId == uar.RuleId && bar.Amount is IntExpr.Const brla && uar.Amount is IntExpr.Const urla && urla.Value != brla.Value:
                    Record("ConstDelta", $"ApplyRule:{bar.RuleId}", $"{bar.RuleId} {urla.Value - brla.Value:+#;-#;0}", urla.Value - brla.Value);
                    break;

                case (ReplayCardOp brep, ReplayCardOp urep) when brep.ExtraTimes is IntExpr.Const brt && urep.ExtraTimes is IntExpr.Const urt && urt.Value != brt.Value:
                    Record("ConstDelta", "ReplayCard.ExtraTimes", $"Replay {urt.Value - brt.Value:+#;-#;0}", urt.Value - brt.Value);
                    break;

                case (DrawCardsOp bdr, DrawCardsOp udr) when bdr.Count is IntExpr.Const ba && udr.Count is IntExpr.Const ua && ua.Value != ba.Value:
                    Record("ConstDelta", "DrawCards.Count", $"Draw +{ua.Value - ba.Value}", ua.Value - ba.Value);
                    break;

                case (SelectCardsOp bs, SelectCardsOp us) when bs.Mode == SelectionMode.Exact && us.Mode == SelectionMode.All:
                    Record("WidenSelectToAll", $"SelectCards:{bs.Zone}", $"Exact -> All in {bs.Zone}");
                    break;

                case (OnEventOp be, OnEventOp ue) when be.StateSlots is { Count: > 0 } bSlots && ue.StateSlots is { Count: > 0 } uSlots:
                    for (var si = 0; si < Math.Min(bSlots.Count, uSlots.Count); si++)
                    {
                        if (bSlots[si].Name == uSlots[si].Name
                            && bSlots[si].InitialInt is IntExpr.Const bi
                            && uSlots[si].InitialInt is IntExpr.Const ui
                            && ui.Value != bi.Value)
                        {
                            Record("StateSlotDelta", $"StateSlot:{bSlots[si].Name}", $"{bSlots[si].Name} {ui.Value - bi.Value:+#;-#;0}", ui.Value - bi.Value);
                        }
                    }
                    break;

                case (CustomOp bc, CustomOp uc) when bc.Namespace == uc.Namespace && bc.Opcode == uc.Opcode:
                {
                    var opKey = $"Custom:{bc.Namespace}:{bc.Opcode}";
                    CustomOpObservations[opKey] = CustomOpObservations.GetValueOrDefault(opKey) + 1;
                    foreach (var (argName, bExpr) in bc.IntArgs)
                    {
                        if (uc.IntArgs.TryGetValue(argName, out var uExpr)
                            && bExpr is IntExpr.Const bi && uExpr is IntExpr.Const ui && ui.Value != bi.Value)
                        {
                            var delta = ui.Value - bi.Value;
                            var rel = (double)delta / Math.Max(1, Math.Abs(bi.Value));
                            Record("CustomOpDelta", $"{opKey}:{argName}",
                                $"{bc.Namespace}:{bc.Opcode}.{argName} {delta:+#;-#;0}", delta, rel);
                        }
                    }
                    break;
                }
            }

            // Recurse into matching child regions (IfOp Then/Else, ForEachOp, RepeatOp, OnEventOp, etc.)
            var bChildren = b.ChildRegions().ToArray();
            var uChildren = u.ChildRegions().ToArray();
            for (var ci = 0; ci < Math.Min(bChildren.Length, uChildren.Length); ci++)
            {
                if (bChildren[ci].Name == uChildren[ci].Name)
                    DiffRegion(bChildren[ci].Region, uChildren[ci].Region);
            }
        }
    }

    public bool HasPattern(string kind, string targetKey) =>
        Patterns.ContainsKey($"{kind}|{targetKey}");

    public int GetSupport(string kind, string targetKey) =>
        Patterns.TryGetValue($"{kind}|{targetKey}", out var p) ? p.SupportCount : 0;

    public int ComputeProportionalDelta(string kind, string targetKey, int currentValue)
    {
        if (!Patterns.TryGetValue($"{kind}|{targetKey}", out var pat) || pat.IntDelta == 0)
            return 0;
        var rel = pat.AverageRelativeDelta;
        if (Math.Abs(rel) < 1e-6) return pat.IntDelta;
        var scaled = (int)Math.Round(Math.Abs(currentValue * rel) * 0.75);
        return Math.Sign(pat.IntDelta) * Math.Max(1, scaled);
    }

    public double GetCustomOpConditionalRate(string kind, string targetKey, string opKey)
    {
        var sup = GetSupport(kind, targetKey);
        if (sup <= 0) return 0.0;
        var obs = Math.Max(sup, CustomOpObservations.GetValueOrDefault(opKey, sup));
        return (double)sup / obs;
    }

    private void Record(string kind, string targetKey, string detail, int intDelta = 0, double relativeDelta = 0.0)
    {
        var key = $"{kind}|{targetKey}";
        if (Patterns.TryGetValue(key, out var existing))
            Patterns[key] = existing with
            {
                SupportCount = existing.SupportCount + 1,
                RelativeDeltaSum = existing.RelativeDeltaSum + relativeDelta
            };
        else
            Patterns[key] = new LearnedUpgradePattern(kind, targetKey, detail, intDelta, SupportCount: 1, RelativeDeltaSum: relativeDelta);
    }
}
