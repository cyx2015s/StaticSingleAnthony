using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Recursively lowers CallSnippetOp macro nodes across Prelude and Body into pure primitive SSA IR.
/// Guarantees fresh SSA register names via monotonic counter and preserves region execution order.
/// </summary>
public static class SsaSnippetLowering
{
    public static SsaCard LowerAll(SsaCard card, SsaExtensionRegistry registry)
    {
        var idCounter = 0;
        SsaValue Fresh(string prefix, SsaType type) => new($"%{prefix}_l{idCounter++}", type);

        var loweredPrelude = LowerRegion(card.Prelude, registry, Fresh);
        var loweredPassives = LowerRegion(card.Passives, registry, Fresh);
        var loweredBody = LowerRegion(card.Body, registry, Fresh);
        return card with { Prelude = loweredPrelude, Passives = loweredPassives, Body = loweredBody };
    }

    public static SsaRegion LowerRegion(
        SsaRegion region,
        SsaExtensionRegistry registry,
        Func<string, SsaType, SsaValue> freshVar)
    {
        var ops = new List<SsaOp>(region.Operations.Count);
        foreach (var op in region.Operations)
        {
            if (op is CallSnippetOp cs
                && registry.Snippets.TryGetValue($"{cs.Namespace}:{cs.Opcode}", out var handler)
                && handler.CanLower)
            {
                // Lower nested child regions first, then expand snippet into flat SSA operations.
                var loweredRegions = cs.Regions is null
                    ? new Dictionary<string, SsaRegion>(StringComparer.Ordinal)
                    : cs.Regions.ToDictionary(
                        kv => kv.Key,
                        kv => LowerRegion(kv.Value, registry, freshVar),
                        StringComparer.Ordinal);
                var preparedSnippet = cs with { Regions = loweredRegions };
                var expanded = handler.LowerToSsa(preparedSnippet, freshVar, registry);
                foreach (var ex in expanded)
                    ops.Add(LowerOpChildren(ex, registry, freshVar));
                continue;
            }

            ops.Add(LowerOpChildren(op, registry, freshVar));
        }
        return region with { Operations = ops };
    }

    private static SsaOp LowerOpChildren(
        SsaOp op,
        SsaExtensionRegistry registry,
        Func<string, SsaType, SsaValue> freshVar) => op switch
    {
        IfOp ifOp => ifOp with
        {
            Then = LowerRegion(ifOp.Then, registry, freshVar),
            Else = ifOp.Else is null ? null : LowerRegion(ifOp.Else, registry, freshVar)
        },
        RepeatOp rep => rep with { Body = LowerRegion(rep.Body, registry, freshVar) },
        ForEachOp fe => fe with { Body = LowerRegion(fe.Body, registry, freshVar) },
        OnEventOp ev => ev with { Body = LowerRegion(ev.Body, registry, freshVar) },
        CallSnippetOp cs when cs.Regions is not null => cs with
        {
            Regions = cs.Regions.ToDictionary(
                kv => kv.Key,
                kv => LowerRegion(kv.Value, registry, freshVar),
                StringComparer.Ordinal)
        },
        _ => op
    };
}

/// <summary>
/// Reusable third-party GuardWrapper snippet:
/// "If auto-played or replayed, satisfy for free; otherwise spend N of ResourceId. If satisfied, run body."
/// Works at ANY position in a card's execution order (before, between, or after other effects).
/// </summary>
public sealed class ConditionalResourceGuardSnippet(
    string @namespace,
    string opcode,
    string resourceId,
    string chineseName,
    string englishName,
    int minSynthAmount = 1,
    int maxSynthAmount = 2,
    double autoPlaySynergyProb = 0.18) : ISnippetHandler
{
    public string Namespace => @namespace;
    public string Opcode => opcode;
    public SnippetRole Role => SnippetRole.GuardWrapper;
    public bool CanLower => true;

    public IReadOnlyList<SsaOp> LowerToSsa(
        CallSnippetOp op,
        Func<string, SsaType, SsaValue> freshVar,
        SsaExtensionRegistry registry)
    {
        var amount = op.IntArgs.GetValueOrDefault("amount", new IntExpr.Const(1));
        var body = op.Regions is not null && op.Regions.TryGetValue("body", out var r)
            ? r
            : SsaRegion.FromOps();

        var isAuto = freshVar("sn_auto", SsaType.Bool);
        var isRep = freshVar("sn_rep", SsaType.Bool);
        var isFree = freshVar("sn_free", SsaType.Bool);
        var tTrue = freshVar("sn_true", SsaType.Bool);
        var paidOk = freshVar("sn_paid", SsaType.Bool);
        var gate = freshVar("sn_gate", SsaType.Bool);

        return
        [
            new QueryPlayFlagOp(PlayFlag.IsAutoPlay, isAuto),
            new QueryPlayFlagOp(PlayFlag.IsReplay, isRep),
            new BoolCombineOp(BoolOpKind.Or, isAuto, isRep, isFree),
            new IfOp(
                isFree,
                Then: SsaRegion.FromOps(new BoolConstOp(true, tTrue), new YieldOp(tTrue)),
                Else: SsaRegion.FromOps(new TrySpendResourceOp(resourceId, amount, paidOk), new YieldOp(paidOk)),
                Result: gate),
            new IfOp(gate, Then: body)
        ];
    }

    public double EvaluateCost(
        CallSnippetOp op,
        SsaExtensionRegistry registry,
        Func<SsaRegion, double> evalRegion,
        Func<IntExpr, double> evalInt)
    {
        var amt = op.IntArgs.TryGetValue("amount", out var aExpr) ? evalInt(aExpr) : 1.0;
        var res = registry.Resources.GetValueOrDefault(resourceId);
        var unit = res?.ValuePerPoint ?? 300.0;
        var pool = res?.ExpectedPoolAmount ?? 3.0;
        var body = op.Regions is not null && op.Regions.TryGetValue("body", out var r)
            ? r
            : SsaRegion.FromOps();

        var manualSuccessProb = amt <= 0 ? 1.0 : Math.Clamp(pool / Math.Max(1.0, amt + 1.0), 0.30, 0.85);
        var totalActivationProb = Math.Clamp(autoPlaySynergyProb + (1.0 - autoPlaySynergyProb) * manualSuccessProb, 0.05, 0.98);
        var expectedResourceCost = amt * unit * manualSuccessProb * (1.0 - autoPlaySynergyProb) * 0.70;
        return totalActivationProb * evalRegion(body) - expectedResourceCost;
    }

    public IEnumerable<SnippetUpgrade> GenerateUpgrades(CallSnippetOp op)
    {
        if (op.IntArgs.TryGetValue("amount", out var aExpr)
            && aExpr is IntExpr.Const { Upgradable: true, Value: > 1 } c)
        {
            var nextArgs = new Dictionary<string, IntExpr>(op.IntArgs, StringComparer.Ordinal)
            {
                ["amount"] = c with { Value = c.Value - 1 }
            };
            yield return new SnippetUpgrade(
                "ReduceSnippetThreshold",
                $"{chineseName} {c.Value} -> {c.Value - 1}",
                op with { IntArgs = nextArgs });
        }
    }

    public CallSnippetOp? TryScaleForBudget(CallSnippetOp op, double factor) => null;

    public CallSnippetOp CreateSynthesized(Random rng, SsaRegion? wrappedRegion)
    {
        var amt = rng.Next(minSynthAmount, maxSynthAmount + 1);
        return new CallSnippetOp(
            Namespace,
            Opcode,
            new Dictionary<string, IntExpr>(StringComparer.Ordinal) { ["amount"] = new IntExpr.Const(amt) },
            new Dictionary<string, SsaValue>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["resource"] = resourceId },
            new Dictionary<string, SsaRegion>(StringComparer.Ordinal) { ["body"] = wrappedRegion ?? SsaRegion.FromOps() });
    }

    public string RenderChinese(
        CallSnippetOp op,
        SsaExtensionRegistry registry,
        Func<IntExpr, string> fmtInt,
        Func<SsaRegion, string> renderRegion)
    {
        var amt = op.IntArgs.TryGetValue("amount", out var aExpr) ? fmtInt(aExpr) : "1";
        var body = op.Regions is not null && op.Regions.TryGetValue("body", out var r) ? renderRegion(r) : "";
        return $"{chineseName}{amt}：{body}";
    }

    public string RenderEnglish(
        CallSnippetOp op,
        SsaExtensionRegistry registry,
        Func<IntExpr, string> fmtInt,
        Func<SsaRegion, string> renderRegion)
    {
        var amt = op.IntArgs.TryGetValue("amount", out var aExpr) ? fmtInt(aExpr) : "1";
        var body = op.Regions is not null && op.Regions.TryGetValue("body", out var r) ? renderRegion(r) : "";
        return $"{englishName} {amt}: {body}";
    }
}
