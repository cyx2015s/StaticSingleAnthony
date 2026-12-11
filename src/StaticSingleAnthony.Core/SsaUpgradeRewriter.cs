using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record UpgradeCandidate(
    string RewriteKind,
    string Description,
    SsaCard UpgradedCard,
    double EfficiencyGain);

/// <summary>
/// Models card upgrades as local SSA/Shell rewrites validated by SsaValidator and ranked by SsaCostModel.
/// No hardcoded per-template upgrade branches: any rewrite that passes static invariants and strictly raises
/// card EfficiencyScore is a valid upgrade candidate.
/// </summary>
public sealed class SsaUpgradeRewriter(SsaExtensionRegistry registry, SsaCostModel costModel)
{
    private readonly SsaValuationGraph _valuationGraph = new(registry, costModel);

    /// <summary>Unified differentiable valuation graph backing gradient-driven upgrade sampling.</summary>
    public SsaValuationGraph ValuationGraph => _valuationGraph;

    public IReadOnlyList<UpgradeCandidate> GenerateCandidates(SsaCard baseCard) =>
        GenerateCandidates(baseCard, learnedModel: null);

    public IReadOnlyList<UpgradeCandidate> GenerateCandidates(SsaCard baseCard, SsaUpgradeDiffModel? learnedModel)
    {
        var baseBd = costModel.EvaluateDetailed(baseCard);
        var baseHorizonScore = (baseBd.Horizons?.WeightedScore ?? baseBd.NormalizedValue) - baseBd.PrintedCostUnits;
        var candidates = new List<UpgradeCandidate>();

        // 1. Local SSA operation rewrites inside Body & Passives
        CollectRegionRewrites(baseCard, baseCard.Body, rewrittenBody => baseCard with { Body = rewrittenBody },
            baseHorizonScore, candidates);
        if (baseCard.Passives.Operations.Count > 0)
        {
            CollectRegionRewrites(baseCard, baseCard.Passives, rewrittenPassives => baseCard with { Passives = rewrittenPassives },
                baseHorizonScore, candidates);
        }

        // 2. Pattern-matched Prelude cost reduction (naturally skips X-cost cards whose Prelude has SpendAllResourceOp)
        var currentCost = SsaPrelude.TryMatchFixedEnergyCost(baseCard.Prelude, out var matchedCost)
            ? matchedCost
            : baseCard.Shell.Cost;
        if (!baseCard.Shell.Keywords.Contains(CardKeyword.Sly)
            && SsaPrelude.TryMatchFixedEnergyCost(baseCard.Prelude, out _)
            && currentCost > 0
            && SsaPrelude.TryRewriteFixedEnergyCost(baseCard, c => c - 1, out var reduced))
        {
            TryAdd("ReduceCost", $"Cost {currentCost} -> {currentCost - 1}", reduced, baseHorizonScore, candidates);
        }

        // 3. Keyword additions/removals (Innate, Retain, Ethereal, Exhaust)
        var kws = baseCard.Shell.Keywords;
        if (!kws.Contains(CardKeyword.Innate))
            TryAdd("AddKeyword", "+Innate", baseCard with { Shell = baseCard.Shell with { Keywords = [.. kws, CardKeyword.Innate] } }, baseHorizonScore, candidates);
        if (!kws.Contains(CardKeyword.Retain) && !kws.Contains(CardKeyword.Ethereal))
            TryAdd("AddKeyword", "+Retain", baseCard with { Shell = baseCard.Shell with { Keywords = [.. kws, CardKeyword.Retain] } }, baseHorizonScore, candidates);
        if (kws.Contains(CardKeyword.Exhaust))
            TryAdd("RemoveKeyword", "-Exhaust", baseCard with { Shell = baseCard.Shell with { Keywords = kws.Where(k => k != CardKeyword.Exhaust).ToArray() } }, baseHorizonScore, candidates);
        if (kws.Contains(CardKeyword.Ethereal))
            TryAdd("RemoveKeyword", "-Ethereal", baseCard with { Shell = baseCard.Shell with { Keywords = kws.Where(k => k != CardKeyword.Ethereal).ToArray() } }, baseHorizonScore, candidates);

        if (learnedModel is not null)
        {
            for (var i = 0; i < baseCard.Body.Operations.Count; i++)
            {
                if (baseCard.Body.Operations[i] is not CustomOp cu)
                    continue;
                var specs = registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var cuHandler)
                    ? (cuHandler.GetIntArgSpecs(cu) ?? cuHandler.IntArgSpecs)
                    : null;

                foreach (var (argName, argExpr) in cu.IntArgs)
                {
                    if (argExpr is not IntExpr.Const { Upgradable: true } ac)
                        continue;

                    var spec = specs?.FirstOrDefault(sp =>
                        string.Equals(sp.ArgName, argName, StringComparison.Ordinal)
                        && (sp.AppliesTo is null || sp.AppliesTo(cu)));
                    if (spec is { AllowAutomaticUpgrade: false }) continue;
                    var minVal = spec?.Min ?? 0;
                    var maxVal = spec?.Max ?? int.MaxValue;
                    var triedVals = new HashSet<int>();

                    void EmitLearnedDelta(string kind, string label, int delta)
                    {
                        if (delta == 0)
                            return;
                        var clamped = Math.Clamp(ac.Value + delta, minVal, maxVal);
                        var nextVal = spec is not null ? spec.SnapValue(clamped) : clamped;
                        if (nextVal == ac.Value || !triedVals.Add(nextVal))
                            return;
                        var nextArgs = new Dictionary<string, IntExpr>(cu.IntArgs, StringComparer.Ordinal)
                        {
                            [argName] = ac with { Value = nextVal }
                        };
                        var nextOps = baseCard.Body.Operations.ToList();
                        nextOps[i] = cu with { IntArgs = nextArgs };
                        TryAdd(kind, label,
                            baseCard with { Body = baseCard.Body with { Operations = nextOps } },
                            baseHorizonScore, candidates);
                    }

                    var targetKey = $"Custom:{cu.Namespace}:{cu.Opcode}:{argName}";
                    var patKey = $"CustomOpDelta|{targetKey}";
                    if (learnedModel.Patterns.TryGetValue(patKey, out var pat) && pat.IntDelta != 0)
                    {
                        EmitLearnedDelta("LearnedCustomOpDelta", pat.Detail, pat.IntDelta);
                        var propDelta = learnedModel.ComputeProportionalDelta("CustomOpDelta", targetKey, ac.Value);
                        if (propDelta != 0 && propDelta != pat.IntDelta)
                            EmitLearnedDelta("LearnedCustomOpProportionalDelta", $"{cu.Namespace}:{cu.Opcode}.{argName} {propDelta:+#;-#;0} (scaled)", propDelta);
                    }
                }
            }
        }

        if (learnedModel is not null && candidates.Count > 1)
        {
            for (var ci = 0; ci < candidates.Count; ci++)
            {
                var c = candidates[ci];
                var support = c.RewriteKind switch
                {
                    "ReduceCost" => learnedModel.GetSupport("ReduceCost", "Shell.Cost"),
                    "BoostDamage" => learnedModel.GetSupport("ConstDelta", "DealDamage.Amount"),
                    "BoostHits" => learnedModel.GetSupport("ConstDelta", "DealDamage.Hits"),
                    "BoostBlock" => learnedModel.GetSupport("ConstDelta", "GainBlock.Amount"),
                    "BoostDraw" => learnedModel.GetSupport("ConstDelta", "DrawCards.Count"),
                    "TightenRatioDivisor" => learnedModel.GetSupport("RatioDivDelta", "RatioScale.Divisor"),
                    "RaiseRatioMultiplier" => learnedModel.GetSupport("RatioMultDelta", "RatioScale.Multiplier"),
                    "BoostPower" => learnedModel.GetSupport("ConstDelta", $"ModifyPower:{HeadToken(c.Description)}"),
                    "BoostResource" => learnedModel.GetSupport("ConstDelta", $"GainResource:{HeadToken(c.Description)}"),
                    "BoostRuleAmount" => learnedModel.GetSupport("ConstDelta", $"ApplyRule:{HeadToken(c.Description)}"),
                    "BoostReplay" => learnedModel.GetSupport("ConstDelta", "ReplayCard.ExtraTimes"),
                    "UpgradeBeforeAutoPlay" => learnedModel.GetSupport("InsertOpBefore", "AutoPlay"),
                    "WidenSelectToAll" => learnedModel.GetSupport("WidenSelectToAll", "SelectCards:Hand"),
                    "AddKeyword" => learnedModel.GetSupport("AddKeyword", $"Keyword:{c.Description.TrimStart('+')}"),
                    "RemoveKeyword" => learnedModel.GetSupport("RemoveKeyword", $"Keyword:{c.Description.TrimStart('-')}"),
                    "LearnedCustomOpDelta" or "LearnedCustomOpProportionalDelta" => ScoreLearnedCustomOpSupport(learnedModel, c.Description),
                    _ => 0
                };
                if (support > 0)
                    candidates[ci] = c with { EfficiencyGain = c.EfficiencyGain + Math.Min(120.0, support * 25.0) };
            }
        }

        // 4. Unified gradient-driven upgrade directions from SsaValuationGraph:
        // Always include CustomOp gradient steps (e.g. Scry(n) -> Kela, Ninjutsu cost) and add general
        // gradient/paired steps when the card has few local rewrites.
        var existingSigs = new HashSet<string>(
            candidates.Select(c => $"{SsaCanonicalizer.RegionSignature(c.UpgradedCard.Body)}|{SsaCanonicalizer.RegionSignature(c.UpgradedCard.Passives)}|{SsaPrelude.GetDisplayEnergyCost(c.UpgradedCard)}|{string.Join(',', c.UpgradedCard.Shell.Keywords)}"),
            StringComparer.Ordinal);
        var hasCustomOps = baseCard.Body.Operations.Any(o => o is CustomOp) || baseCard.Passives.Operations.Any(o => o is CustomOp);
        if (hasCustomOps || candidates.Count <= 2)
        {
            foreach (var gc in _valuationGraph.GenerateGradientUpgradeCandidates(baseCard))
            {
                if (!hasCustomOps || gc.RewriteKind is "CustomOpGradient" or "PairedGradientUpgrade" || candidates.Count <= 2)
                {
                    var sig = $"{SsaCanonicalizer.RegionSignature(gc.UpgradedCard.Body)}|{SsaCanonicalizer.RegionSignature(gc.UpgradedCard.Passives)}|{SsaPrelude.GetDisplayEnergyCost(gc.UpgradedCard)}|{string.Join(',', gc.UpgradedCard.Shell.Keywords)}";
                    if (existingSigs.Add(sig))
                        candidates.Add(gc);
                }
            }
        }

        return RankCandidatesForVariety(baseCard, currentCost, candidates);
    }

    private static string HeadToken(string description)
    {
        var sp = description.IndexOf(' ');
        return sp > 0 ? description[..sp] : description;
    }

    private static int ScoreLearnedCustomOpSupport(SsaUpgradeDiffModel learnedModel, string description)
    {
        var head = HeadToken(description);
        var dot = head.IndexOf('.');
        if (dot <= 0 || dot >= head.Length - 1)
            return 0;
        var opName = head[..dot];
        var argName = head[(dot + 1)..];
        return (int)Math.Round(4.0 * learnedModel.GetCustomOpConditionalRate(
            "CustomOpDelta", $"Custom:{opName}:{argName}", $"Custom:{opName}"));
    }

    private static IReadOnlyList<UpgradeCandidate> RankCandidatesForVariety(
        SsaCard baseCard,
        int currentCost,
        List<UpgradeCandidate> raw)
    {
        if (raw.Count <= 1) return raw;

        static bool IsMetaUpgrade(UpgradeCandidate c) => c.RewriteKind is "ReduceCost" or "AddKeyword" or "RemoveKeyword";

        var effectUpgrades = raw
            .Where(c => !IsMetaUpgrade(c))
            .OrderByDescending(c => c.EfficiencyGain)
            .ToList();
        var metaUpgrades = raw
            .Where(IsMetaUpgrade)
            .OrderByDescending(c => c.EfficiencyGain)
            .ToList();

        // Only allow ReduceCost to lead when there are no effect upgrades (e.g. pure Rule/Power),
        // or deterministically on ~25% of >=2-cost cards and ~10% of 1-cost utility cards so upgrades aren't monotonically "-1 Cost".
        if (effectUpgrades.Count == 0)
            return metaUpgrades;

        var hash = DeterministicIdHash(baseCard.Shell.Id);
        var reduceCostCandidate = metaUpgrades.FirstOrDefault(c => c.RewriteKind == "ReduceCost");
        var preferCostReduction = reduceCostCandidate is not null && currentCost switch
        {
            >= 2 => (hash % 6) == 0,   // ~17% on high-cost cards (deterministic across processes)
            1 => (hash % 12) == 0,     // ~8% on 1-cost cards
            _ => false
        };

        if (preferCostReduction && reduceCostCandidate is not null)
            return [reduceCostCandidate, .. effectUpgrades, .. metaUpgrades.Where(c => c != reduceCostCandidate)];

        // Add subtle variety among multi-clause effect upgrades (e.g. upgrading secondary Block/Power/Draw/-Exhaust on ~25% of cards).
        if (effectUpgrades.Count >= 2 && (hash % 4) == 1)
        {
            var rotated = effectUpgrades.ToList();
            (rotated[0], rotated[1]) = (rotated[1], rotated[0]);
            return [.. rotated, .. metaUpgrades];
        }

        return [.. effectUpgrades, .. metaUpgrades];
    }

    private static uint DeterministicIdHash(string id)
    {
        unchecked
        {
            uint hash = 2166136261u;
            foreach (var ch in id)
            {
                hash ^= ch;
                hash *= 16777619u;
            }
            return hash;
        }
    }

    private void CollectRegionRewrites(
        SsaCard root,
        SsaRegion region,
        Func<SsaRegion, SsaCard> rebuildCard,
        double baseScore,
        List<UpgradeCandidate> candidates)
    {
        for (var i = 0; i < region.Operations.Count; i++)
        {
            var op = region.Operations[i];
            void EmitOpRewrite(string kind, string desc, SsaOp replacement)
            {
                var nextOps = region.Operations.ToArray();
                nextOps[i] = replacement;
                var rebuilt = rebuildCard(region with { Operations = nextOps });
                TryAdd(kind, desc, rebuilt, baseScore, candidates);
            }

            switch (op)
            {
                case RatioScaleOp ratio:
                    if (ratio.UpgradableDivisor && ratio.Divisor > 2)
                    {
                        var nextDiv = Math.Max(1, (int)Math.Floor(ratio.Divisor * 0.7));
                        if (nextDiv == ratio.Divisor) nextDiv = ratio.Divisor - 1;
                        EmitOpRewrite("TightenRatioDivisor", $"Divisor {ratio.Divisor} -> {nextDiv}",
                            ratio with { Divisor = nextDiv });
                    }
                    if (ratio.UpgradableMultiplier)
                    {
                        EmitOpRewrite("RaiseRatioMultiplier", $"Multiplier {ratio.Multiplier} -> {ratio.Multiplier + 1}",
                            ratio with { Multiplier = ratio.Multiplier + 1 });
                    }
                    break;

                case SelectCardsOp sel:
                {
                    // Discard retrieval stays fixed at 1 card (Hologram/Headbutt/CosmicIndifference): never jump from 1 -> All or 1 -> 2!
                    if (sel.Zone == ZoneId.Discard)
                        break;

                    var usedForUpgrade = region.Operations.Any(o => o is UpgradeCardsOp upg && upg.Cards.Name == sel.Result.Name);
                    if (sel.Mode == SelectionMode.Exact)
                    {
                        if (usedForUpgrade)
                        {
                            EmitOpRewrite("WidenSelectToAll", "Selection Exact -> All",
                                sel with { Mode = SelectionMode.All });
                        }
                        if (sel.Count is IntExpr.Const { Upgradable: true, Value: >= 2 } c)
                        {
                            EmitOpRewrite("WidenSelectCount", $"Selection {c.Value} -> {c.Value + 1}",
                                sel with { Count = c with { Value = c.Value + 1 } });
                        }
                    }
                    else if (sel.Mode == SelectionMode.UpTo && sel.Count is IntExpr.Const { Upgradable: true } cu)
                    {
                        EmitOpRewrite("WidenSelectCount", $"UpTo {cu.Value} -> {cu.Value + 1}",
                            sel with { Count = cu with { Value = cu.Value + 1 } });
                    }
                    break;
                }

                case DealDamageOp dmg when !dmg.TargetsOwner():
                    if (dmg.Amount is IntExpr.Const { Upgradable: true } da)
                    {
                        var delta = Math.Max(da.Value >= 5 ? 3 : 2, (int)Math.Ceiling(da.Value * 0.35));
                        EmitOpRewrite("BoostDamage", $"Damage {da.Value} -> {da.Value + delta}",
                            dmg with { Amount = da with { Value = da.Value + delta } });
                    }
                    if (dmg.Hits is IntExpr.Const { Upgradable: true, Value: >= 2 } dh)
                    {
                        EmitOpRewrite("BoostHits", $"Hits {dh.Value} -> {dh.Value + 1}",
                            dmg with { Hits = dh with { Value = dh.Value + 1 } });
                    }
                    break;

                case GainBlockOp blk when blk.Amount is IntExpr.Const { Upgradable: true } ba:
                {
                    var delta = Math.Max(ba.Value >= 5 ? 3 : 2, (int)Math.Ceiling(ba.Value * 0.35));
                    EmitOpRewrite("BoostBlock", $"Block {ba.Value} -> {ba.Value + delta}",
                        blk with { Amount = ba with { Value = ba.Value + delta } });
                    break;
                }

                case SampleZoneOp sz:
                {
                    if (sz.Count is IntExpr.Const { Upgradable: true, Value: >= 1 } szc)
                    {
                        EmitOpRewrite("BoostSampleCount", $"Sample {szc.Value} -> {szc.Value + 1}",
                            sz with { Count = szc with { Value = szc.Value + 1 } });
                    }
                    var fixedCount = sz.Count is IntExpr.Const szfc ? szfc with { Upgradable = false } : sz.Count;
                    var chosen = new SelectCardsOp(sz.Zone, SelectionMode.Exact, fixedCount, sz.PredicateId, sz.Result);
                    EmitOpRewrite("ChooseInsteadOfRandom", $"Random -> Choose ({sz.PredicateId})", chosen);

                    // Paired upgrade (True Grit idiom): smaller primary stat boost (+2) + random -> chosen
                    for (var j = 0; j < region.Operations.Count; j++)
                    {
                        if (j == i) continue;
                        if (region.Operations[j] is GainBlockOp pairedBlk && pairedBlk.Amount is IntExpr.Const { Upgradable: true, Value: >= 5 } pba)
                        {
                            var pairedOps = region.Operations.ToArray();
                            pairedOps[i] = chosen;
                            pairedOps[j] = pairedBlk with { Amount = pba with { Value = pba.Value + 2 } };
                            TryAdd("BoostBlockAndChoose", $"Block {pba.Value} -> {pba.Value + 2}, Random -> Choose",
                                rebuildCard(region with { Operations = pairedOps }), baseScore, candidates);
                        }
                        else if (region.Operations[j] is DealDamageOp pairedDmg && !pairedDmg.TargetsOwner() && pairedDmg.Amount is IntExpr.Const { Upgradable: true, Value: >= 5 } pda)
                        {
                            var pairedOps = region.Operations.ToArray();
                            pairedOps[i] = chosen;
                            pairedOps[j] = pairedDmg with { Amount = pda with { Value = pda.Value + 2 } };
                            TryAdd("BoostDamageAndChoose", $"Damage {pda.Value} -> {pda.Value + 2}, Random -> Choose",
                                rebuildCard(region with { Operations = pairedOps }), baseScore, candidates);
                        }
                    }
                    break;
                }

                case DrawCardsOp drw when drw.Count is IntExpr.Const { Upgradable: true } dc:
                    EmitOpRewrite("BoostDraw", $"Draw {dc.Value} -> {dc.Value + 1}",
                        drw with { Count = dc with { Value = dc.Value + 1 } });
                    break;

                case ModifyPowerOp pwr when pwr.Amount is IntExpr.Const { Upgradable: true } pa:
                {
                    if (pa.Value < 0)
                    {
                        var nextVal = pwr.Target is TargetExpr.PlayerSelf
                            ? Math.Min(0, pa.Value + 1)
                            : pa.Value - 1;
                        if (nextVal != pa.Value)
                        {
                            EmitOpRewrite("TunePower", $"{pwr.PowerId} {pa.Value} -> {nextVal}",
                                pwr with { Amount = pa with { Value = nextVal } });
                        }
                    }
                    else
                    {
                        var delta = pa.Value >= 4 ? 2 : 1;
                        var next = Math.Min(pa.Value + delta,
                            registry.Powers.GetValueOrDefault(pwr.PowerId)?.MaxGeneratedStacks ?? int.MaxValue);
                        if (next > pa.Value)
                            EmitOpRewrite("BoostPower", $"{pwr.PowerId} {pa.Value} -> {next}",
                                pwr with { Amount = pa with { Value = next } });
                    }
                    break;
                }

                case EvokeOrbOp eo when eo.Times is IntExpr.Const { Upgradable: true } eoc:
                    EmitOpRewrite("BoostEvokeOrb", $"Evoke {eo.ScopeId} {eoc.Value} -> {eoc.Value + 1}",
                        eo with { Times = eoc with { Value = eoc.Value + 1 } });
                    break;

                case TriggerOrbPassiveOp to when to.Times is IntExpr.Const { Upgradable: true } toc:
                    EmitOpRewrite("BoostTriggerPassive", $"Trigger {to.ScopeId} {toc.Value} -> {toc.Value + 1}",
                        to with { Times = toc with { Value = toc.Value + 1 } });
                    break;

                case GainResourceOp res when res.Amount is IntExpr.Const { Upgradable: true } ra:
                    EmitOpRewrite("BoostResource", $"{res.ResourceId} {ra.Value} -> {ra.Value + 1}",
                        res with { Amount = ra with { Value = ra.Value + 1 } });
                    break;

                case ModifyCardOp mc when mc.Kind is CardModKind.DamageDelta or CardModKind.BlockDelta or CardModKind.AddReplay
                    && mc.Amount is IntExpr.Const { Upgradable: true, Value: > 0 } ma:
                {
                    var delta = mc.Kind == CardModKind.AddReplay ? 1 : Math.Max(1, (int)Math.Ceiling(ma.Value * 0.4));
                    EmitOpRewrite($"Boost{mc.Kind}", $"{mc.Kind} +{ma.Value} -> +{ma.Value + delta}",
                        mc with { Amount = ma with { Value = ma.Value + delta } });
                    break;
                }

                case SpendResourceOp sp when sp.ResourceId != "hp"
                    && sp.Amount is IntExpr.Const { Upgradable: true, Value: > 1 } sa:
                    EmitOpRewrite("ReduceSpendCost", $"Spend {sp.ResourceId} {sa.Value} -> {sa.Value - 1}",
                        sp with { Amount = sa with { Value = sa.Value - 1 } });
                    break;

                case CompareIntOp cmp when cmp.Right is IntExpr.Const { Upgradable: true, Value: > 1 } thr
                    && cmp.Op is CompareOp.GreaterThan or CompareOp.GreaterOrEqual:
                    EmitOpRewrite("LowerGateThreshold", $"Threshold {thr.Value} -> {thr.Value - 1}",
                        cmp with { Right = thr with { Value = thr.Value - 1 } });
                    break;

                case InstantiateTokenOp tk:
                    if (!tk.Upgraded && registry.Tokens.TryGetValue(tk.TokenId, out var td) && td.UpgradedValue > td.BaseValue)
                    {
                        EmitOpRewrite("UpgradeToken", $"Token {tk.TokenId} -> {tk.TokenId}+",
                            tk with { Upgraded = true });
                    }
                    if (tk.Count is IntExpr.Const { Upgradable: true } tc)
                    {
                        EmitOpRewrite("BoostTokenCount", $"Token {tk.TokenId} {tc.Value} -> {tc.Value + 1}",
                            tk with { Count = tc with { Value = tc.Value + 1 } });
                    }
                    break;

                case ConditionalCostModOp ccm:
                    if (!ccm.SetAbsolute && ccm.Amount is IntExpr.Const { Upgradable: true, Value: < 0 and >= -3 } ccmConst)
                    {
                        var nextVal = ccmConst.Value - 1;
                        EmitOpRewrite("BoostConditionalCostDiscount", $"Conditional cost {ccmConst.Value} -> {nextVal}",
                            ccm with { Amount = ccmConst with { Value = nextVal } });
                    }
                    break;

                case OnEventOp ev:
                    if (ev.StateSlots is { Count: > 0 } slots)
                    {
                        if (slots is [{ Name: "every_n", InitialInt: IntExpr.Const { Value: >= 3 } enConst } enSlot])
                        {
                            var nextN = enConst.Value - 1;
                            var nextBody = RewriteEveryNReset(ev.Body, nextN);
                            if (nextBody is not null)
                            {
                                var nextSlots = new[] { enSlot with { InitialInt = enConst with { Value = nextN } } };
                                EmitOpRewrite("ReduceEveryNThreshold", $"Every {enConst.Value} -> Every {nextN}",
                                    ev with { StateSlots = nextSlots, Body = nextBody });
                            }
                        }
                        for (var si = 0; si < slots.Count; si++)
                        {
                            var slot = slots[si];
                            if (slot.InitialInt is IntExpr.Const { Upgradable: true, Value: > 0 } ic)
                            {
                                var delta = slot.Name == "turns_left"
                                    ? 1
                                    : (ic.Value <= 2 ? 1 : Math.Max(2, (int)Math.Ceiling(ic.Value * 0.35)));
                                var nextSlots = slots.ToArray();
                                nextSlots[si] = slot with { InitialInt = ic with { Value = ic.Value + delta } };
                                EmitOpRewrite("BoostPowerState", $"State {slot.Name} {ic.Value} -> {ic.Value + delta}",
                                    ev with { StateSlots = nextSlots });
                            }
                        }
                    }
                    break;

                case SamplePoolOp sp:
                {
                    if (sp.Count is IntExpr.Const { Upgradable: true, Value: >= 1 } spc)
                    {
                        EmitOpRewrite("BoostSamplePoolCount", $"Generate {spc.Value} -> {spc.Value + 1}",
                            sp with { Count = spc with { Value = spc.Value + 1 } });
                    }
                    var selectFollowup = i + 1 < region.Operations.Count
                        && region.Operations[i + 1] is SelectFromBagOp sfb
                        && sfb.SourceBag.Name == sp.Result.Name
                        ? sfb
                        : null;
                    var upgradeTarget = selectFollowup?.Result ?? sp.Result;
                    var insertAt = selectFollowup is null ? i + 1 : i + 2;
                    if (!region.Operations.Any(o => o is UpgradeCardsOp upg
                        && (upg.Cards.Name == sp.Result.Name || upg.Cards.Name == upgradeTarget.Name)))
                    {
                        var nextOps = region.Operations.ToList();
                        nextOps.Insert(insertAt, new UpgradeCardsOp(upgradeTarget));
                        TryAdd("UpgradeSampledCards", "Upgrade generated cards before moving",
                            rebuildCard(region with { Operations = nextOps }), baseScore, candidates);
                    }
                    break;
                }

                case AutoPlayOp au:
                    if (au.CardOrBag.Type == SsaType.CardBag
                        && region.Operations.Take(i).Any(o => o is FilterZoneOp fz && fz.Result.Name == au.CardOrBag.Name)
                        && !region.Operations.Take(i).Any(o => o is UpgradeCardsOp upg && upg.Cards.Name == au.CardOrBag.Name))
                    {
                        var nextOps = region.Operations.ToList();
                        nextOps.Insert(i, new UpgradeCardsOp(au.CardOrBag));
                        TryAdd("UpgradeBeforeAutoPlay", "Upgrade cards before auto-playing",
                            rebuildCard(region with { Operations = nextOps }), baseScore, candidates);
                    }
                    break;

                case TransformCardsOp trc:
                    if (!region.Operations.Any(o => o is UpgradeCardsOp upg && upg.Cards.Name == trc.TransformedResult?.Name))
                    {
                        var resVal = trc.TransformedResult ?? new SsaValue($"%upg_tr_{i}", SsaType.CardBag);
                        var nextOps = region.Operations.ToList();
                        nextOps[i] = trc with { TransformedResult = resVal };
                        nextOps.Insert(i + 1, new UpgradeCardsOp(resVal));
                        TryAdd("UpgradeTransformedCards", "Upgrade transformed cards",
                            rebuildCard(region with { Operations = nextOps }), baseScore, candidates);
                    }
                    break;

                case ApplyRuleOp ar when ar.Amount is IntExpr.Const { Upgradable: true } ara:
                {
                    var delta = ara.Value >= 10 ? 10 : 1;
                    EmitOpRewrite("BoostRuleAmount", $"{ar.RuleId} {ara.Value} -> {ara.Value + delta}",
                        ar with { Amount = ara with { Value = ara.Value + delta } });
                    break;
                }

                case ModifyCardCostRuleOp mcRule when mcRule.MaxCount is IntExpr.Const { Upgradable: true } mrc:
                    EmitOpRewrite("BoostCostRuleCount", $"{mcRule.PredicateId} free count {mrc.Value} -> {mrc.Value + 1}",
                        mcRule with { MaxCount = mrc with { Value = mrc.Value + 1 } });
                    break;

                case DamageMultiplierRuleOp dmgRule when dmgRule.PercentDelta is IntExpr.Const { Upgradable: true } dp:
                {
                    var next = dp.Value < 0 ? Math.Max(-100, dp.Value - 15) : dp.Value + 15;
                    EmitOpRewrite("BoostDamageMultiplier", $"{dp.Value}% -> {next}%",
                        dmgRule with { PercentDelta = dp with { Value = next } });
                    break;
                }

                case TurnActionLimitOp limRule when limRule.MaxRemaining is IntExpr.Const { Upgradable: true } lr:
                    EmitOpRewrite("BoostTurnActionLimit", $"{limRule.Action} limit {lr.Value} -> {lr.Value + 1}",
                        limRule with { MaxRemaining = lr with { Value = lr.Value + 1 } });
                    break;

                case TurnCardMultiplierOp ordRule when ordRule.PercentDelta is IntExpr.Const { Upgradable: true } opPct:
                    EmitOpRewrite("BoostTurnCardMultiplier", $"{opPct.Value}% -> {opPct.Value + 25}%",
                        ordRule with { PercentDelta = opPct with { Value = opPct.Value + 25 } });
                    break;

                case AddIntOp ai:
                {
                    if (ai.Left is IntExpr.Const { Upgradable: true, Value: > 0 } lc)
                    {
                        var delta = Math.Max(2, (int)Math.Ceiling(lc.Value * 0.3));
                        EmitOpRewrite("BoostAddBase", $"Base {lc.Value} -> {lc.Value + delta}",
                            ai with { Left = lc with { Value = lc.Value + delta } });
                    }
                    else if (ai.Right is IntExpr.Const { Upgradable: true, Value: > 0 } rc)
                    {
                        var delta = Math.Max(2, (int)Math.Ceiling(rc.Value * 0.3));
                        EmitOpRewrite("BoostAddBase", $"Base {rc.Value} -> {rc.Value + delta}",
                            ai with { Right = rc with { Value = rc.Value + delta } });
                    }
                    break;
                }

                case SubIntOp si when si.Left is IntExpr.Const { Upgradable: true, Value: > 0 } slc:
                {
                    var delta = Math.Max(2, (int)Math.Ceiling(slc.Value * 0.3));
                    EmitOpRewrite("BoostSubBase", $"Base {slc.Value} -> {slc.Value + delta}",
                        si with { Left = slc with { Value = slc.Value + delta } });
                    break;
                }

                case ChannelOrbOp ch when ch.Count is IntExpr.Const { Upgradable: true } cc:
                    EmitOpRewrite("BoostOrbs", $"Orbs {cc.Value} -> {cc.Value + 1}",
                        ch with { Count = cc with { Value = cc.Value + 1 } });
                    break;

                case AutoPlayFromDrawOp fromDraw when fromDraw.Count is IntExpr.Var x && x.Value == SsaPrelude.EnergyXValue:
                {
                    var plus = new SsaValue($"%x_plus_{i}", SsaType.Int);
                    var next = region.Operations.ToList();
                    next[i] = fromDraw with { Count = new IntExpr.Var(plus) };
                    next.Insert(i, new AddIntOp(fromDraw.Count, new IntExpr.Const(1), plus));
                    TryAdd("BoostAutoPlayXAdd", "Play X+1 cards from the draw pile",
                        rebuildCard(region with { Operations = next }), baseScore, candidates);
                    break;
                }

                case PeekZoneOp pz:
                    if (pz.Count is IntExpr.Const { Upgradable: true, Value: >= 1 } pzc)
                    {
                        EmitOpRewrite("BoostPeekCount", $"Peek {pzc.Value} -> {pzc.Value + 1}",
                            pz with { Count = pzc with { Value = pzc.Value + 1 } });
                    }
                    else if (pz.Count is IntExpr.Var pzv && pzv.Value.Name == SsaPrelude.EnergyXValue.Name)
                    {
                        var plusVar = new SsaValue($"%x_plus_{i}", SsaType.Int);
                        var nextOps = region.Operations.ToList();
                        nextOps[i] = pz with { Count = new IntExpr.Var(plusVar) };
                        nextOps.Insert(i, new AddIntOp(pz.Count, new IntExpr.Const(1), plusVar));
                        TryAdd("BoostPeekXAdd", "Peek X -> X+1",
                            rebuildCard(region with { Operations = nextOps }), baseScore, candidates);
                    }
                    break;

                case ModifyCardOp mc when mc.Amount is IntExpr.Const { Upgradable: true, Value: > 0 } mca
                    && mc.Kind is CardModKind.DamageDelta or CardModKind.BlockDelta:
                {
                    var delta = Math.Max(2, (int)Math.Ceiling(mca.Value * 0.4));
                    EmitOpRewrite("BoostCardMod", $"{mc.Kind} +{mca.Value} -> +{mca.Value + delta}",
                        mc with { Amount = mca with { Value = mca.Value + delta } });
                    break;
                }

                case ReplayCardOp rep when rep.ExtraTimes is IntExpr.Const { Upgradable: true } re:
                    EmitOpRewrite("BoostReplay", $"Replay {re.Value} -> {re.Value + 1}",
                        rep with { ExtraTimes = re with { Value = re.Value + 1 } });
                    break;

                case CallSnippetOp cs when registry.Snippets.TryGetValue($"{cs.Namespace}:{cs.Opcode}", out var snHandler):
                    foreach (var upg in snHandler.GenerateUpgrades(cs))
                        EmitOpRewrite(upg.RewriteKind, upg.Description, upg.Rewritten);
                    break;

                case CustomOp cu when registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var cuHandler):
                {
                    var specs = cuHandler.GetIntArgSpecs(cu) ?? cuHandler.IntArgSpecs;
                    var emittedArgKeys = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var (rk, desc, rew) in cuHandler.GenerateUpgrades(cu, _ => []))
                    {
                        var constrained = CustomIntArgSpec.ConstrainRewrite(cu, rew, cuHandler);
                        EmitOpRewrite(rk, desc, constrained);
                        foreach (var spec in specs)
                        {
                            if (constrained.IntArgs.TryGetValue(spec.ArgName, out var rExpr)
                                && rExpr is IntExpr.Const rc)
                            {
                                emittedArgKeys.Add($"{spec.ArgName}:{rc.Value}");
                            }
                        }
                    }
                    foreach (var spec in specs)
                    {
                        if (!spec.AllowAutomaticUpgrade || (spec.AppliesTo is not null && !spec.AppliesTo(cu)))
                            continue;
                        if (!cu.IntArgs.TryGetValue(spec.ArgName, out var aExpr)
                            || aExpr is not IntExpr.Const { Upgradable: true } ac)
                            continue;

                        if (spec.UpgradeDeltas is { Count: > 0 } specDeltas)
                        {
                            foreach (var d in specDeltas)
                            {
                                if (d == 0)
                                    continue;
                                var clamped = Math.Clamp(ac.Value + d, spec.Min, spec.Max);
                                var targetVal = spec.SnapValue(clamped);
                                if (targetVal == ac.Value || !emittedArgKeys.Add($"{spec.ArgName}:{targetVal}"))
                                    continue;
                                var nextArgs = new Dictionary<string, IntExpr>(cu.IntArgs, StringComparer.Ordinal)
                                {
                                    [spec.ArgName] = ac with { Value = targetVal }
                                };
                                EmitOpRewrite("SpecCustomOpDelta", $"{cu.Namespace}:{cu.Opcode}.{spec.ArgName} {d:+#;-#;0}", cu with { IntArgs = nextArgs });
                            }
                            continue;
                        }

                        foreach (var targetVal in EnumerateCustomArgUpgradeTargets(ac.Value, spec))
                        {
                            if (!emittedArgKeys.Add($"{spec.ArgName}:{targetVal}"))
                                continue;
                            var nextArgs = new Dictionary<string, IntExpr>(cu.IntArgs, StringComparer.Ordinal)
                            {
                                [spec.ArgName] = ac with { Value = targetVal }
                            };
                            var kind = spec.IsCostLike ? "CustomOpSpecReduce" : "CustomOpSpecBoost";
                            EmitOpRewrite(kind, $"{cu.Opcode}.{spec.ArgName} {ac.Value}->{targetVal}", cu with { IntArgs = nextArgs });
                        }
                    }
                    break;
                }
            }

            // Recurse into child regions
            switch (op)
            {
                case IfOp ifOp:
                    CollectRegionRewrites(root, ifOp.Then, sub =>
                    {
                        var nextOps = region.Operations.ToArray();
                        nextOps[i] = ifOp with { Then = sub };
                        return rebuildCard(region with { Operations = nextOps });
                    }, baseScore, candidates);
                    if (ifOp.Else is not null)
                    {
                        CollectRegionRewrites(root, ifOp.Else, sub =>
                        {
                            var nextOps = region.Operations.ToArray();
                            nextOps[i] = ifOp with { Else = sub };
                            return rebuildCard(region with { Operations = nextOps });
                        }, baseScore, candidates);
                    }
                    break;
                case RepeatOp rep:
                    CollectRegionRewrites(root, rep.Body, sub =>
                    {
                        var nextOps = region.Operations.ToArray();
                        nextOps[i] = rep with { Body = sub };
                        return rebuildCard(region with { Operations = nextOps });
                    }, baseScore, candidates);
                    break;
                case ForEachOp fe:
                    CollectRegionRewrites(root, fe.Body, sub =>
                    {
                        var nextOps = region.Operations.ToArray();
                        nextOps[i] = fe with { Body = sub };
                        return rebuildCard(region with { Operations = nextOps });
                    }, baseScore, candidates);
                    break;
                case OnEventOp ev:
                    CollectRegionRewrites(root, ev.Body, sub =>
                    {
                        var nextOps = region.Operations.ToArray();
                        nextOps[i] = ev with { Body = sub };
                        return rebuildCard(region with { Operations = nextOps });
                    }, baseScore, candidates);
                    break;
                case CallSnippetOp cs when cs.Regions is { Count: > 0 }:
                    foreach (var kv in cs.Regions)
                    {
                        var rKey = kv.Key;
                        CollectRegionRewrites(root, kv.Value, sub =>
                        {
                            var nextOps = region.Operations.ToArray();
                            var nextRegions = new Dictionary<string, SsaRegion>(cs.Regions, StringComparer.Ordinal)
                            {
                                [rKey] = sub
                            };
                            nextOps[i] = cs with { Regions = nextRegions };
                            return rebuildCard(region with { Operations = nextOps });
                        }, baseScore, candidates);
                    }
                    break;
                case CustomOp cu when cu.Regions is { Count: > 0 }:
                    foreach (var kv in cu.Regions)
                    {
                        var rKey = kv.Key;
                        CollectRegionRewrites(root, kv.Value, sub =>
                        {
                            var nextOps = region.Operations.ToArray();
                            var nextRegions = new Dictionary<string, SsaRegion>(cu.Regions, StringComparer.Ordinal)
                            {
                                [rKey] = sub
                            };
                            nextOps[i] = cu with { Regions = nextRegions };
                            return rebuildCard(region with { Operations = nextOps });
                        }, baseScore, candidates);
                    }
                    break;
            }
        }
    }

    private static IEnumerable<int> EnumerateCustomArgUpgradeTargets(int current, CustomIntArgSpec spec)
    {
        var step = Math.Max(1, spec.Step);
        if (spec.IsCostLike)
        {
            if (current <= spec.Min)
                yield break;

            var maxDrop = Math.Max(step, (int)Math.Ceiling(current * 0.5));
            var minAllowed = Math.Max(spec.Min, current - maxDrop);

            var vSingle = spec.SnapValue(Math.Max(minAllowed, current - step));
            if (vSingle < current) yield return vSingle;

            if (current - spec.Min >= 2 * step)
            {
                var midDrop = Math.Max(2 * step, (int)Math.Round(current * 0.25));
                var vMid = spec.SnapValue(Math.Max(minAllowed, current - midDrop));
                if (vMid < current && vMid != vSingle) yield return vMid;
            }
            if (current - spec.Min >= 3 * step)
            {
                var highDrop = Math.Max(3 * step, (int)Math.Round(current * 0.40));
                var vHigh = spec.SnapValue(Math.Max(minAllowed, current - highDrop));
                if (vHigh < current && vHigh != vSingle) yield return vHigh;
            }
        }
        else
        {
            if (current >= spec.Max)
                yield break;

            var delta = Math.Max(step, (int)Math.Ceiling(Math.Max(1, current) * 0.30));
            var next = spec.SnapValue(Math.Min(spec.Max, current + delta));
            if (next <= current)
                next = spec.SnapValue(Math.Min(spec.Max, current + step));
            if (next > current)
                yield return next;
        }
    }

    private void TryAdd(string kind, string desc, SsaCard candidate, double baseScore, List<UpgradeCandidate> list)
    {
        if (!SsaValidator.Validate(candidate).IsValid) return;
        var bd = costModel.EvaluateDetailed(candidate);
        var score = (bd.Horizons?.WeightedScore ?? bd.NormalizedValue) - bd.PrintedCostUnits;
        if (score > baseScore + 1e-6)
            list.Add(new UpgradeCandidate(kind, desc, candidate, score - baseScore));
    }

    private static SsaRegion? RewriteEveryNReset(SsaRegion region, int nextPeriod)
    {
        var changed = false;
        var nextOps = new SsaOp[region.Operations.Count];
        for (var i = 0; i < region.Operations.Count; i++)
        {
            var op = region.Operations[i];
            if (op is WriteStateOp { SlotName: "every_n", Value: IntExpr.Const wc } ws)
            {
                nextOps[i] = ws with { Value = wc with { Value = nextPeriod } };
                changed = true;
            }
            else if (op is IfOp ifOp)
            {
                var nextThen = RewriteEveryNReset(ifOp.Then, nextPeriod);
                var nextElse = ifOp.Else is null ? null : RewriteEveryNReset(ifOp.Else, nextPeriod);
                if (nextThen is not null || nextElse is not null)
                {
                    nextOps[i] = ifOp with { Then = nextThen ?? ifOp.Then, Else = nextElse ?? ifOp.Else };
                    changed = true;
                }
                else
                {
                    nextOps[i] = op;
                }
            }
            else
            {
                nextOps[i] = op;
            }
        }
        return changed ? region with { Operations = nextOps } : null;
    }
}
