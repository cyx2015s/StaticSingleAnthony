using System.Globalization;
using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record SsaOpPreview(
    int EnchantedAmount,
    int PreviewAmount,
    int? CalculatedBaseAmount = null,
    int? CalculatedPreviewAmount = null,
    int? DynamicHits = null,
    int EnchantedBonusOutsideCombat = 0)
{
    public string FormatConstValue(bool highlightCombatDiff) =>
        highlightCombatDiff && PreviewAmount != EnchantedAmount
            ? $"[{(PreviewAmount > EnchantedAmount ? "green" : "red")}]{PreviewAmount}[/{(PreviewAmount > EnchantedAmount ? "green" : "red")}]"
            : EnchantedAmount.ToString(CultureInfo.InvariantCulture);

    public string FormatCalculatedValue(bool highlightCombatDiff)
    {
        if (CalculatedPreviewAmount is not { } calcPreview)
            return "";
        var calcBase = CalculatedBaseAmount ?? calcPreview;
        return highlightCombatDiff && calcPreview != calcBase
            ? $"[{(calcPreview > calcBase ? "green" : "red")}]{calcPreview}[/{(calcPreview > calcBase ? "green" : "red")}]"
            : calcPreview.ToString(CultureInfo.InvariantCulture);
    }
}

public sealed class SsaCardPreviewMap(
    IReadOnlyDictionary<SsaOp, SsaOpPreview> ops,
    bool inCombat,
    bool highlightCombatDiff)
{
    public IReadOnlyDictionary<SsaOp, SsaOpPreview> Ops { get; } = ops;
    public bool InCombat { get; } = inCombat;
    public bool HighlightCombatDiff { get; } = highlightCombatDiff;

    public bool TryGet(SsaOp op, out SsaOpPreview preview) => Ops.TryGetValue(op, out preview!);
}

/// <summary>
/// AST/SSA pretty-printer with pure-expression inlining.
/// Eliminates legacy dummy-0-damage anchors and post-hoc regex sentence rewriting.
/// </summary>
public sealed class SsaPrettyPrinter(SsaExtensionRegistry registry)
{
    private sealed record ExprText(string Zh, string En, bool IsPlural = false, bool? BoolConstant = null, bool IsGainedBlock = false);

    public string RenderChinese(
        SsaCard card,
        bool includeBuiltInKeywords = true,
        bool highlightKeywords = false,
        SsaCardPreviewMap? previewMap = null,
        IReadOnlySet<string>? suppressedCustomKeywords = null) =>
        RenderCard(card, chinese: true, includeBuiltInKeywords, highlightKeywords, previewMap, suppressedCustomKeywords);

    public string RenderEnglish(
        SsaCard card,
        bool includeBuiltInKeywords = true,
        bool highlightKeywords = false,
        SsaCardPreviewMap? previewMap = null,
        IReadOnlySet<string>? suppressedCustomKeywords = null) =>
        RenderCard(card, chinese: false, includeBuiltInKeywords, highlightKeywords, previewMap, suppressedCustomKeywords);

    private static string Gold(string text, bool highlight) =>
        !highlight || string.IsNullOrEmpty(text) || text.StartsWith("[gold]", StringComparison.Ordinal)
            ? text
            : $"[gold]{text}[/gold]";

    private string RenderCard(
        SsaCard card,
        bool chinese,
        bool includeBuiltInKeywords = true,
        bool highlightKeywords = false,
        SsaCardPreviewMap? previewMap = null,
        IReadOnlySet<string>? suppressedCustomKeywords = null)
    {
        var env = new Dictionary<string, ExprText>(StringComparer.Ordinal)
        {
            ["%self"] = new("此牌", "this card"),
            ["%x_energy"] = card.Shell is { HasEnergyCostX: true, HasStarCostX: true } ? new("已花费的能量", "Energy spent") : new("X", "X"),
            ["%x_star"] = card.Shell is { HasEnergyCostX: true, HasStarCostX: true } ? new("已花费的蓝星", "Stars spent") : new("X", "X"),
        };

        if (card.Shell.PrePlayCosts is { } prePlayCosts)
        {
            foreach (var p in prePlayCosts)
            {
                var rd = registry.Resources.GetValueOrDefault(p.ResourceId);
                var rName = rd is null || rd.AutoHighlightName
                    ? Gold(chinese ? (rd?.ChineseName ?? p.ResourceId) : (rd?.EnglishName ?? p.ResourceId), highlightKeywords)
                    : (chinese ? rd.ChineseName : rd.EnglishName);
                if (!string.IsNullOrEmpty(p.BoundActivatedVar))
                {
                    var txtZh = p.Kind == PrePlayCostKind.SpendAllX
                        ? $"消耗所有{rName}"
                        : $"触发{p.Id}({p.FixedAmount}{rName})";
                    var txtEn = p.Kind == PrePlayCostKind.SpendAllX
                        ? $"spend all {rName}"
                        : $"{p.Id}({p.FixedAmount} {rName})";
                    env[p.BoundActivatedVar] = new(txtZh, txtEn);
                }
                if (!string.IsNullOrEmpty(p.BoundAmountVar))
                    env[p.BoundAmountVar] = new("X", "X");
            }
        }

        var lines = new List<string>();
        if (includeBuiltInKeywords)
        {
            foreach (var kw in card.Shell.Keywords)
            {
                if (kw is CardKeyword.Innate or CardKeyword.Retain or CardKeyword.Ethereal or CardKeyword.Unplayable or CardKeyword.Sly)
                    lines.Add(KeywordText(kw, chinese, highlightKeywords));
            }
        }
        foreach (var ck in card.Shell.CustomKeywords)
        {
            if (suppressedCustomKeywords is not null && suppressedCustomKeywords.Contains(ck))
                continue;
            if (registry.CustomKeywords.TryGetValue(ck, out var ckd) && !ckd.ShowInCardTitleInsteadOfBody)
                lines.Add(Gold(chinese ? ckd.ChineseName : ckd.EnglishName, highlightKeywords) + (chinese ? "。" : "."));
        }

        lines.AddRange(RenderPreludeExtraGuards(card.Prelude, env, chinese, highlightKeywords));
        if (card.Passives.Operations.Count > 0)
            lines.AddRange(RenderRegion(card.Passives, env, chinese, highlightKeywords));
        lines.AddRange(RenderRegion(card.Body, env, chinese, highlightKeywords, previewMap));

        if (includeBuiltInKeywords)
        {
            if (card.Shell.Keywords.Contains(CardKeyword.Exhaust))
                lines.Add(KeywordText(CardKeyword.Exhaust, chinese, highlightKeywords));
            if (card.Shell.Keywords.Contains(CardKeyword.Eternal))
                lines.Add(KeywordText(CardKeyword.Eternal, chinese, highlightKeywords));
        }

        return string.Join("\n", lines);
    }

    private IReadOnlyList<string> RenderPreludeExtraGuards(
        SsaRegion prelude,
        IReadOnlyDictionary<string, ExprText> outerExprs,
        bool chinese,
        bool highlightKeywords = false)
    {
        if (!HasExtraGate(prelude)) return [];
        // Preserve control flow around user-defined guards. Only the canonical cost branches
        // inserted by SsaPrelude.FromShell belong exclusively to the card frame.
        var guards = prelude with { Operations = prelude.Operations.Where(op => !IsShellCostBranch(op)).ToArray() };
        return RenderRegion(guards, outerExprs, chinese, highlightKeywords);

        static bool HasExtraGate(SsaRegion region) => region.Operations.Any(op =>
            op is RequireGateOp { Condition.Name: not ("%pre_can_energy" or "%pre_can_star" or "%pre_unplayable") }
            || op.ChildRegions().Any(child => HasExtraGate(child.Region)));

        static bool IsShellCostBranch(SsaOp op) => op is IfOp branch
            && branch.Condition.Name is "%pre_manual" or "%pre_bypass"
            && (branch.Result?.Name is "%x_energy" or "%x_star"
                || branch.Then.Operations.OfType<RequireGateOp>().Any(gate =>
                    gate.Condition.Name is "%pre_can_energy" or "%pre_can_star" or "%pre_unplayable"))
            && !HasExtraGate(branch.Then) && (branch.Else is null || !HasExtraGate(branch.Else));
    }

    private static Dictionary<string, int> CountCardRefUses(SsaRegion region)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        void VisitRegion(SsaRegion r)
        {
            foreach (var op in r.Operations)
            {
                foreach (var v in op.ReferencedValues())
                {
                    if (v.Type is SsaType.CardRef or SsaType.CardBag)
                        counts[v.Name] = counts.GetValueOrDefault(v.Name) + 1;
                }
                foreach (var (_, child) in op.ChildRegions())
                    VisitRegion(child);
            }
        }
        VisitRegion(region);
        return counts;
    }

    private IReadOnlyList<string> RenderRegion(
        SsaRegion region,
        IReadOnlyDictionary<string, ExprText> outerExprs,
        bool chinese,
        bool highlightKeywords = false,
        SsaCardPreviewMap? previewMap = null,
        Action<ExprText>? onYield = null)
    {
        string G(string? text) => Gold(text ?? "", highlightKeywords);
        var exprs = new Dictionary<string, ExprText>(outerExprs, StringComparer.Ordinal);
        var describedBags = new HashSet<string>(StringComparer.Ordinal);
        var sourceZoneMentionedBags = new HashSet<string>(StringComparer.Ordinal);
        var cardRefUses = CountCardRefUses(region);
        var sentences = new List<string>();
        void BindBagOrEmit(string varName, ExprText phrase, string emitZhVerb, string emitEnVerb, bool mentionsSourceZone = false)
        {
            if (mentionsSourceZone)
                sourceZoneMentionedBags.Add(varName);
            if (cardRefUses.GetValueOrDefault(varName) >= 2)
            {
                sentences.Add(chinese
                    ? $"{emitZhVerb}{phrase.Zh}。"
                    : $"{emitEnVerb} {phrase.En}.");
                exprs[varName] = phrase.IsPlural
                    ? new("这些牌", "those cards", IsPlural: true)
                    : new("该牌", "that card", IsPlural: false);
            }
            else
            {
                exprs[varName] = phrase;
            }
        }
        ExprText ConsumeBagText(string varName, string fallbackZh = "该牌", string fallbackEn = "that card")
        {
            if (!exprs.TryGetValue(varName, out var txt))
                return new(fallbackZh, fallbackEn);
            if (describedBags.Add(varName))
                return txt;
            return txt.IsPlural
                ? new("这些牌", "them", IsPlural: true)
                : new("该牌", "it", IsPlural: false);
        }
        bool DescribeScaledBonus(IntExpr amount, Func<IntExpr.Const, SsaOp> withBaseAmount)
        {
            if (amount is not IntExpr.Var total
                || FindOpByResult(region, total.Value.Name) is not AddIntOp { Left: IntExpr.Const baseAmount, Right: IntExpr.Var bonus }
                || !TryFormatCountBagOrScale(region, bonus, exprs, chinese, highlightKeywords, out var basis, out var perGroup))
                return false;
            var baseEffect = RenderRegion(SsaRegion.FromOps(withBaseAmount(baseAmount)), exprs, chinese, highlightKeywords)[0].TrimEnd('。', '.');
            sentences.Add(chinese ? $"{baseEffect}，{basis}，额外增加{perGroup}。" : $"{baseEffect}, plus {perGroup} more {basis}.");
            return true;
        }
        foreach (var p in region.Parameters)
        {
            if (!exprs.ContainsKey(p.Name))
                exprs[p.Name] = new ExprText("该牌", "that card");
        }

        for (var i = 0; i < region.Operations.Count; i++)
        {
            var op = region.Operations[i];
            switch (op)
            {
                case QueryStatOp q:
                    exprs[q.Result.Name] = registry.Stats.TryGetValue(q.StatId, out var statDesc)
                        ? new(statDesc.ChineseText, statDesc.EnglishText) : new(q.StatId, q.StatId);
                    break;

                case QueryResourceOp q:
                {
                    var rd = registry.Resources.GetValueOrDefault(q.ResourceId);
                    var zhN = rd is null || rd.AutoHighlightName ? G(rd?.ChineseName ?? q.ResourceId) : rd.ChineseName;
                    var enN = rd is null || rd.AutoHighlightName ? G(rd?.EnglishName ?? q.ResourceId) : rd.EnglishName;
                    exprs[q.Result.Name] = new(zhN, enN);
                    break;
                }

                case QueryPowerOp qp:
                {
                    var pd = registry.Powers.GetValueOrDefault(qp.PowerId);
                    var ownerZh = qp.Target is TargetExpr.PlayerSelf ? "你的" : "目标的";
                    var ownerEn = qp.Target is TargetExpr.PlayerSelf ? "your " : "the target's ";
                    var zhN = pd is null || pd.AutoHighlightName ? G(pd?.ChineseName ?? qp.PowerId) : pd.ChineseName;
                    var enN = pd is null || pd.AutoHighlightName ? G(pd?.EnglishName ?? qp.PowerId) : pd.EnglishName;
                    exprs[qp.Result.Name] = new($"{ownerZh}{zhN}层数", $"{ownerEn}{enN}");
                    break;
                }

                case QueryCounterOp qc:
                {
                    var cd = registry.Counters.GetValueOrDefault(qc.CounterId);
                    var zhN = HighlightQuotedLabels(cd?.ChineseName ?? qc.CounterId, highlightKeywords);
                    exprs[qc.Result.Name] = new(zhN, cd?.EnglishName ?? qc.CounterId);
                    break;
                }

                case AddIntOp ai:
                {
                    var lZh = FmtInt(ai.Left, exprs, true);
                    var lEn = FmtInt(ai.Left, exprs, false);
                    if (ai.Left is IntExpr.Const left && ai.Right is IntExpr.Const right)
                    {
                        var sum = (left.Value + right.Value).ToString(CultureInfo.InvariantCulture);
                        exprs[ai.Result.Name] = new(sum, sum);
                    }
                    else if (ai.Right is IntExpr.Const delta && lZh == "X" && lEn == "X")
                    {
                        var offset = delta.Value == 0 ? "" : delta.Value.ToString("+0;-0", CultureInfo.InvariantCulture);
                        exprs[ai.Result.Name] = new("X" + offset, "X" + offset);
                    }
                    else if (ai.Right is IntExpr.Const { Value: < 0 } neg)
                    {
                        var absVal = (-neg.Value).ToString(CultureInfo.InvariantCulture);
                        exprs[ai.Result.Name] = new($"{lZh}（-{absVal}）", $"{lEn} (-{absVal})");
                    }
                    else
                    {
                        var rZh = FmtInt(ai.Right, exprs, true);
                        var rEn = FmtInt(ai.Right, exprs, false);
                        exprs[ai.Result.Name] = new($"{lZh}（+{rZh}）", $"{lEn} (+{rEn})");
                    }
                    break;
                }

                case SubIntOp si:
                {
                    var lZh = FmtInt(si.Left, exprs, true);
                    var lEn = FmtInt(si.Left, exprs, false);
                    var rZh = FmtInt(si.Right, exprs, true);
                    var rEn = FmtInt(si.Right, exprs, false);
                    exprs[si.Result.Name] = new($"{lZh}（-{rZh}）", $"{lEn} (-{rEn})");
                    break;
                }

                case RatioScaleOp r:
                {
                    var input = exprs.GetValueOrDefault(r.Input.Name, new(r.Input.Name, r.Input.Name));
                    exprs[r.Result.Name] = r.Divisor switch
                    {
                        1 when r.Multiplier == 1 => input,
                        1 when r.Multiplier == 2 => new($"{input.Zh}翻倍", $"double {input.En}"),
                        1 => new($"（{input.Zh} × {r.Multiplier}）", $"({input.En} × {r.Multiplier})"),
                        _ => new($"（{input.Zh} × {r.Multiplier} ÷ {r.Divisor}，舍去小数）",
                            $"({input.En} × {r.Multiplier} ÷ {r.Divisor}, discarding fractions)")
                    };
                    break;
                }

                case HasOrbOp h:
                {
                    var orb = registry.Orbs.GetValueOrDefault(h.OrbId);
                    exprs[h.Result.Name] = new(
                        $"你有{G(orb?.ChineseName ?? h.OrbId)}充能球",
                        $"you have {G(orb?.EnglishName ?? h.OrbId)}");
                    break;
                }

                case CompareIntOp c:
                {
                    if (c.Left is IntExpr.Var lfv
                        && region.Operations.OfType<DealDamageOp>().Any(d => d.FatalCountResult?.Name == lfv.Value.Name)
                        && c.Op == CompareOp.GreaterThan && c.Right is IntExpr.Const { Value: 0 })
                    {
                        exprs[c.Result.Name] = new(G("致命"), G("Fatal"));
                        break;
                    }
                    if (TryFormatPresenceCondition(region, c, highlightKeywords) is { } presence)
                    {
                        exprs[c.Result.Name] = presence;
                        break;
                    }
                    if (c.Op == CompareOp.Equal
                        && c.Left is IntExpr.Var clv && c.Right is IntExpr.Var crv
                        && TryMatchMultiplePair(region, clv.Value.Name, crv.Value.Name, out var baseVarName, out var modDivisor))
                    {
                        var baseTxt = exprs.GetValueOrDefault(baseVarName, new(baseVarName, baseVarName));
                        exprs[c.Result.Name] = new($"{baseTxt.Zh}是{modDivisor}的倍数", $"{baseTxt.En} is a multiple of {modDivisor}");
                        break;
                    }
                    var lZh = FmtInt(c.Left, exprs, true);
                    var rZh = FmtInt(c.Right, exprs, true);
                    var lEn = FmtInt(c.Left, exprs, false);
                    var rEn = FmtInt(c.Right, exprs, false);
                    var (opZh, opEn) = c.Op switch
                    {
                        CompareOp.GreaterThan => ("大于", "more than"),
                        CompareOp.GreaterOrEqual => ("不小于", "at least"),
                        CompareOp.LessThan => ("小于", "fewer than"),
                        CompareOp.LessOrEqual => ("不大于", "at most"),
                        _ => ("等于", "equal to")
                    };
                    exprs[c.Result.Name] = new($"{lZh}{opZh}{rZh}", $"{lEn} is {opEn} {rEn}");
                    break;
                }

                case FilterZoneOp f:
                {
                    var zZh = ZoneName(f.Zone, true);
                    var zEn = ZoneName(f.Zone, false);
                    var pred = registry.Predicates.GetValueOrDefault(f.PredicateId);
                    var adjZh = FormatPredicateAdjective(f.PredicateId, pred, true, highlightKeywords);
                    var adjEn = FormatPredicateAdjective(f.PredicateId, pred, false, highlightKeywords);
                    exprs[f.Result.Name] = new(
                        $"{zZh}中所有{adjZh}牌",
                        $"all {CardNoun(pred, adjEn, true, highlightKeywords)} in your {zEn}",
                        IsPlural: true);
                    sourceZoneMentionedBags.Add(f.Result.Name);
                    break;
                }

                case SelectCardsOp s:
                {
                    var zZh = ZoneName(s.Zone, true);
                    var zEn = ZoneName(s.Zone, false);
                    var pred = registry.Predicates.GetValueOrDefault(s.PredicateId);
                    var adjZh = FormatPredicateAdjective(s.PredicateId, pred, true, highlightKeywords);
                    var adjEn = FormatPredicateAdjective(s.PredicateId, pred, false, highlightKeywords);
                    var cnt = FmtInt(s.Count, exprs, chinese);
                    if (s.Mode == SelectionMode.All)
                    {
                        BindBagOrEmit(s.Result.Name, new(
                            string.IsNullOrEmpty(adjZh) ? $"{zZh}中的所有牌" : $"{zZh}中的所有{adjZh}牌",
                            $"ALL {CardNoun(pred, adjEn, true, highlightKeywords)} in your {zEn}",
                            IsPlural: true), "选定", "Select", mentionsSourceZone: true);
                    }
                    else if (s.Mode == SelectionMode.UpTo && s.Count is IntExpr.Const { Value: >= 99 })
                    {
                        BindBagOrEmit(s.Result.Name, new(
                            string.IsNullOrEmpty(adjZh) ? $"{zZh}中的任意张牌" : $"{zZh}中的任意张{adjZh}牌",
                            $"any number of {CardNoun(pred, adjEn, true, highlightKeywords)} in your {zEn}",
                            IsPlural: true), "选择", "Choose", mentionsSourceZone: true);
                    }
                    else
                    {
                        var upToZh = s.Mode == SelectionMode.UpTo ? "至多" : "";
                        var upToEn = s.Mode == SelectionMode.UpTo ? "up to " : "";
                        var isPl = cnt != "1";
                        BindBagOrEmit(s.Result.Name, new(
                            $"{zZh}中的{upToZh}{cnt}张{adjZh}牌",
                            $"{upToEn}{cnt} {CardNoun(pred, adjEn, isPl, highlightKeywords)} in your {zEn}",
                            IsPlural: isPl), "选择", "Choose", mentionsSourceZone: true);
                    }
                    break;
                }

                case PeekZoneOp pz:
                {
                    var zZh = ZoneName(pz.Zone, true);
                    var zEn = ZoneName(pz.Zone, false);
                    var cnt = FmtInt(pz.Count, exprs, chinese);
                    var edgeZh = pz.Edge == ZoneEdge.Top ? "顶部" : pz.Edge == ZoneEdge.Bottom ? "底部" : "";
                    var edgeEn = pz.Edge == ZoneEdge.Top ? "top " : pz.Edge == ZoneEdge.Bottom ? "bottom " : "";
                    var isPl = cnt != "1";
                    BindBagOrEmit(pz.Result.Name, new(
                        $"{zZh}{edgeZh}的{cnt}张牌",
                        $"the {edgeEn}{cnt} {(isPl ? "cards" : "card")} of your {zEn}",
                        isPl), "查看", "Look at", mentionsSourceZone: true);
                    break;
                }

                case SampleZoneOp sz:
                {
                    var zZh = ZoneName(sz.Zone, true);
                    var zEn = ZoneName(sz.Zone, false);
                    var pred = registry.Predicates.GetValueOrDefault(sz.PredicateId);
                    var adjZh = FormatPredicateAdjective(sz.PredicateId, pred, true, highlightKeywords);
                    var adjEn = FormatPredicateAdjective(sz.PredicateId, pred, false, highlightKeywords);
                    var cnt = FmtInt(sz.Count, exprs, chinese);
                    var isPl = cnt != "1";
                    BindBagOrEmit(sz.Result.Name, new(
                        $"{zZh}中随机{cnt}张{adjZh}牌",
                        $"{cnt} random {CardNoun(pred, adjEn, isPl, highlightKeywords)} in your {zEn}",
                        isPl), "选定", "Pick", mentionsSourceZone: true);
                    break;
                }

                case CountBagOp cb:
                {
                    var b = exprs.GetValueOrDefault(cb.Bag.Name, new("这些牌", "those cards"));
                    exprs[cb.Result.Name] = new($"{b.Zh}的数量", $"number of {b.En}");
                    break;
                }

                case SamplePoolOp sp:
                {
                    var cnt = FmtInt(sp.Count, exprs, chinese);
                    var isPl = cnt != "1";
                    var pred = registry.Predicates.GetValueOrDefault(sp.PredicateId);
                    var adjZh = FormatPredicateAdjective(sp.PredicateId, pred, true, highlightKeywords);
                    var adjEn = FormatPredicateAdjective(sp.PredicateId, pred, false, highlightKeywords);
                    var poolDesc = registry.Pools.GetValueOrDefault(sp.PoolId);
                    var poolAdjZh = poolDesc?.ChineseAdjective ?? "";
                    var poolAdjEn = poolDesc?.EnglishAdjective ?? "";
                    var upZh = sp.Upgraded ? "已升级的" : "";
                    var upEn = sp.Upgraded ? "upgraded" : "";
                    var pZh = $"随机{poolAdjZh}{upZh}{(poolAdjZh == adjZh ? "" : adjZh)}牌";
                    var enParts = new[] { "random", upEn, poolAdjEn, CardNoun(pred, poolAdjEn == adjEn ? "" : adjEn, isPl, highlightKeywords), poolDesc?.EnglishSourcePhrase ?? "" };
                    var pEn = string.Join(' ', enParts.Where(part => part.Length > 0));
                    BindBagOrEmit(sp.Result.Name, new($"{cnt}张{pZh}", $"{cnt} {pEn}", IsPlural: isPl), "生成", "Generate");
                    break;
                }

                case SelectFromBagOp sfb:
                {
                    var src = ConsumeBagText(sfb.SourceBag.Name, "这些牌", "those cards");
                    var cnt = FmtInt(sfb.Count, exprs, chinese);
                    var limitZh = sfb.CanSkip ? $"至多{cnt}" : cnt;
                    var limitEn = sfb.CanSkip ? $"up to {cnt}" : cnt;
                    var isPl = cnt != "1";
                    var srcMentionedZone = sourceZoneMentionedBags.Contains(sfb.SourceBag.Name);
                    if (cardRefUses.GetValueOrDefault(sfb.Result.Name) == 1
                        && i + 1 < region.Operations.Count
                        && region.Operations[i + 1] is MoveCardsOp nextMv
                        && nextMv.Cards.Name == sfb.Result.Name)
                    {
                        var dstZh = ZoneName(nextMv.Destination, true);
                        var dstEn = ZoneName(nextMv.Destination, false);
                        var verbZh = nextMv.ExplicitSource is null ? "加入" : "放入";
                        var verbEn = nextMv.ExplicitSource is null ? "add to" : "put into";
                        var posZh = nextMv.Destination == ZoneId.Draw && nextMv.DestinationPosition == ZoneEdge.Top
                            ? "顶端"
                            : (nextMv.Destination == ZoneId.Draw && nextMv.DestinationPosition == ZoneEdge.Bottom ? "底端" : "");
                        var posEn = nextMv.Destination == ZoneId.Draw && nextMv.DestinationPosition == ZoneEdge.Top
                            ? "the top of "
                            : (nextMv.Destination == ZoneId.Draw && nextMv.DestinationPosition == ZoneEdge.Bottom ? "the bottom of " : "");
                        var objEn = isPl ? "them" : "it";
                        sentences.Add(chinese
                            ? $"从{src.Zh}中选择{limitZh}张牌{verbZh}{dstZh}{posZh}。"
                            : $"Choose {limitEn} of {src.En} to {verbEn} {posEn}your {dstEn}.");
                        _ = objEn;
                        i++;
                        break;
                    }
                    if (cardRefUses.GetValueOrDefault(sfb.Result.Name) >= 2)
                    {
                        sentences.Add(chinese
                            ? $"从{src.Zh}中选择{limitZh}张牌。"
                            : $"Choose {limitEn} of {src.En}.");
                        exprs[sfb.Result.Name] = isPl
                            ? new("这些牌", "those cards", IsPlural: true)
                            : new("该牌", "that card", IsPlural: false);
                    }
                    else
                    {
                        exprs[sfb.Result.Name] = new(
                            $"从{src.Zh}中选择的{limitZh}张牌",
                            $"{limitEn} of {src.En}",
                            IsPlural: isPl);
                    }
                    if (srcMentionedZone)
                        sourceZoneMentionedBags.Add(sfb.Result.Name);
                    break;
                }

                case CheckCardOp chk:
                {
                    var cTxt = exprs.GetValueOrDefault(chk.Card.Name, new("该牌", "that card"));
                    var pred = registry.Predicates.GetValueOrDefault(chk.PredicateId);
                    var adjZh = FormatPredicateAdjective(chk.PredicateId, pred, true, highlightKeywords);
                    var adjEn = FormatPredicateAdjective(chk.PredicateId, pred, false, highlightKeywords);
                    var cardNoun = CardNoun(pred, adjEn, false, highlightKeywords);
                    exprs[chk.Result.Name] = new(
                        $"{cTxt.Zh}是{adjZh}牌",
                        $"{cTxt.En} is {IndefiniteArticle(cardNoun)} {cardNoun}");
                    break;
                }

                case InstantiateTokenOp tk:
                {
                    var cnt = FmtInt(tk.Count, exprs, chinese);
                    var isPl = cnt != "1";
                    var td = registry.Tokens.GetValueOrDefault(tk.TokenId);
                    var ed = tk.EnchantId is null ? null : registry.Enchants.GetValueOrDefault(tk.EnchantId);
                    var plus = tk.Upgraded ? "+" : "";
                    var zhPrefix = ed is null ? "" : G(ed.ChinesePrefix);
                    var zhBase = G(td?.ChineseName ?? tk.TokenId);
                    var zhName = $"{zhPrefix}{zhBase}{plus}";
                    var enPrefix = ed is null ? "" : G(ed.EnglishPrefix) + " ";
                    var enBase = G(isPl ? (td?.EnglishPlural ?? tk.TokenId) : (td?.EnglishSingular ?? tk.TokenId));
                    var enName = $"{enPrefix}{enBase}{plus}";

                    if (cardRefUses.GetValueOrDefault(tk.Result.Name) == 1
                        && tk.Count is IntExpr.Var hv
                        && FindOpByResult(region, hv.Value.Name) is QueryStatOp { StatId: "hand_space" }
                        && i + 1 < region.Operations.Count
                        && region.Operations[i + 1] is MoveCardsOp mvFill
                        && mvFill.Cards.Name == tk.Result.Name
                        && mvFill.Destination == ZoneId.Hand)
                    {
                        sentences.Add(chinese
                            ? $"将{zhName}加入你的手牌，直到手牌已满。"
                            : $"Add {enPrefix}{G(td?.EnglishPlural ?? tk.TokenId)}{plus} into your Hand until your Hand is full.");
                        i++;
                        break;
                    }

                    BindBagOrEmit(tk.Result.Name, new($"{cnt}张{zhName}", $"{cnt} {enName}", IsPlural: isPl), "生成", "Create");
                    break;
                }

                case CloneCardOp cl:
                {
                    var src = ConsumeBagText(cl.SourceCardOrBag.Name);
                    var cnt = FmtInt(cl.Copies, exprs, chinese);
                    var isPl = cnt != "1";
                    BindBagOrEmit(cl.Result.Name, new(
                        $"{src.Zh}的{cnt}张复制品",
                        isPl ? $"{cnt} copies of {src.En}" : $"a copy of {src.En}",
                        IsPlural: isPl), "生成", "Create");
                    break;
                }

                case DealDamageOp d:
                {
                    if (d.DealtResult is { } dealt)
                        exprs[dealt.Name] = new("所造成伤害", "damage dealt");
                    if (d.FatalCountResult is { } defeated)
                        exprs[defeated.Name] = new("本次攻击击杀的敌人数", "the number of enemies killed by this attack");
                    var dPrev = previewMap is not null && previewMap.TryGet(d, out var dp) ? dp : null;
                    var tgtZh = d.Target switch
                    {
                        TargetExpr.AllEnemies => "对所有敌人",
                        TargetExpr.AllOtherEnemies => "对所有其他敌人",
                        TargetExpr.RandomEnemy => "随机对敌人",
                        TargetExpr.LowestHpEnemy => "对生命值最低的敌人",
                        TargetExpr.PlayerSelf => "对自己",
                        TargetExpr.BoundActor => "对该生物",
                        _ => ""
                    };
                    var tgtEn = d.Target switch
                    {
                        TargetExpr.AllEnemies => " to ALL enemies",
                        TargetExpr.AllOtherEnemies => " to ALL other enemies",
                        TargetExpr.RandomEnemy => " to a random enemy",
                        TargetExpr.LowestHpEnemy => " to the enemy with the lowest HP",
                        TargetExpr.PlayerSelf => " to yourself",
                        TargetExpr.BoundActor => " to that creature",
                        _ => ""
                    };

                    if (d.Props == DamageProps.Unblockable)
                    {
                        var evStat = d.Amount is IntExpr.Var uev && FindOpByResult(region, uev.Value.Name) is QueryStatOp { StatId: "event_amount" };
                        var uAmt = d.Amount is IntExpr.Const && dPrev is not null
                            ? dPrev.FormatConstValue(previewMap!.HighlightCombatDiff)
                            : FmtInt(d.Amount, exprs, chinese);
                        var line = d.Target switch
                        {
                            TargetExpr.PlayerSelf when evStat => chinese ? "你失去等量生命。" : "Lose that much HP.",
                            TargetExpr.PlayerSelf => chinese ? $"失去{uAmt}点生命。" : $"Lose {uAmt} HP.",
                            TargetExpr.AllEnemies when evStat => chinese ? "所有敌人失去等量生命。" : "ALL enemies lose that much HP.",
                            TargetExpr.AllEnemies => chinese ? $"所有敌人失去{uAmt}点生命。" : $"ALL enemies lose {uAmt} HP.",
                            TargetExpr.RandomEnemy => chinese ? $"随机一名敌人失去{uAmt}点生命。" : $"A random enemy loses {uAmt} HP.",
                            TargetExpr.LowestHpEnemy => chinese ? $"生命值最低的敌人失去{uAmt}点生命。" : $"The enemy with the lowest HP loses {uAmt} HP.",
                            TargetExpr.AllOtherEnemies when evStat => chinese ? "所有其他敌人失去等量生命。" : "ALL other enemies lose that much HP.",
                            TargetExpr.AllOtherEnemies => chinese ? $"所有其他敌人失去{uAmt}点生命。" : $"ALL other enemies lose {uAmt} HP.",
                            _ when evStat => chinese ? "该敌人失去等量生命。" : "The enemy loses that much HP.",
                            _ => chinese ? $"该敌人失去{uAmt}点生命。" : $"The enemy loses {uAmt} HP."
                        };
                        if (d.Hits is not IntExpr.Const { Value: 1 })
                        {
                            var hits = FmtInt(d.Hits, exprs, chinese);
                            line = chinese ? $"重复{hits}次：{line}" : $"Repeat {hits} times: {LowerFirst(line)}";
                        }
                        if (d.Amount is not IntExpr.Const)
                            line = AppendDamagePreviewSuffix(line, dPrev, previewMap, chinese, hpLossOnly: true);
                        sentences.Add(line);
                        break;
                    }

                    // Check if Amount came directly from a RatioScaleOp (special readable phrasing)
                    if (d.Hits is IntExpr.Const { Value: 1 }
                        && d.Amount is IntExpr.Var dv && FindOpByResult(region, dv.Value.Name) is RatioScaleOp rScale
                        && CanRenderPerGroup(rScale))
                    {
                        var inp = exprs.GetValueOrDefault(rScale.Input.Name, new(rScale.Input.Name, rScale.Input.Name));
                        var basis = FormatScaleBasis(region, rScale.Input, inp, rScale.Divisor, chinese);
                        var line = chinese
                            ? $"{basis}，{tgtZh}造成{rScale.Multiplier}点伤害。"
                            : $"Deal {rScale.Multiplier} damage{tgtEn} {basis}.";
                        sentences.Add(AppendDamagePreviewSuffix(line, dPrev, previewMap, chinese));
                        break;
                    }

                    // Clean 2-sentence collapse: AddIntOp / SubIntOp (baseConst, RatioScaleOp(...)) -> "Deal A damage. Deal M additional/less damage for each ..."
                    if (d.Amount is IntExpr.Var dva
                        && FindOpByResult(region, dva.Value.Name) is AddIntOp { Left: IntExpr.Const baseAmt, Right: IntExpr.Var rhs }
                        && FindOpByResult(region, rhs.Value.Name) is RatioScaleOp addScale && CanRenderPerGroup(addScale) && d.Hits is IntExpr.Const { Value: 1 })
                    {
                        var inp = exprs.GetValueOrDefault(addScale.Input.Name, new(addScale.Input.Name, addScale.Input.Name));
                        var basis = FormatScaleBasis(region, addScale.Input, inp, addScale.Divisor, chinese);
                        var hitsTxtZh = d.Hits is IntExpr.Const { Value: > 1 } hc ? $"{hc.Value}次" : "";
                        var hitsTxtEn = d.Hits is IntExpr.Const { Value: > 1 } hce ? $" {hce.Value} times" : "";
                        var baseStr = dPrev is not null
                            ? dPrev.FormatConstValue(previewMap!.HighlightCombatDiff && previewMap is { InCombat: false })
                            : baseAmt.Value.ToString(CultureInfo.InvariantCulture);
                        var line = chinese
                            ? $"{tgtZh}造成{baseStr}点伤害{hitsTxtZh}。\n{basis}，额外造成{addScale.Multiplier}点伤害。"
                            : $"Deal {baseStr} damage{tgtEn}{hitsTxtEn}.\nDeals {addScale.Multiplier} additional damage {basis}.";
                        sentences.Add(AppendDamagePreviewSuffix(line, dPrev, previewMap, chinese));
                        break;
                    }
                    if (d.Amount is IntExpr.Var dvs
                        && FindOpByResult(region, dvs.Value.Name) is SubIntOp { Left: IntExpr.Const subBaseAmt, Right: IntExpr.Var srhs }
                        && FindOpByResult(region, srhs.Value.Name) is RatioScaleOp subScale && CanRenderPerGroup(subScale) && d.Hits is IntExpr.Const { Value: 1 })
                    {
                        var inp = exprs.GetValueOrDefault(subScale.Input.Name, new(subScale.Input.Name, subScale.Input.Name));
                        var basis = FormatScaleBasis(region, subScale.Input, inp, subScale.Divisor, chinese);
                        var baseStr = dPrev is not null
                            ? dPrev.FormatConstValue(previewMap!.HighlightCombatDiff && previewMap is { InCombat: false })
                            : subBaseAmt.Value.ToString(CultureInfo.InvariantCulture);
                        var line = chinese
                            ? $"{tgtZh}造成{baseStr}点伤害。\n{basis}，这张牌的伤害降低{subScale.Multiplier}点。"
                            : $"Deal {baseStr} damage{tgtEn}.\nDeal {subScale.Multiplier} less damage {basis}.";
                        sentences.Add(AppendDamagePreviewSuffix(line, dPrev, previewMap, chinese));
                        break;
                    }

                    var amtStr = d.Amount is IntExpr.Const && dPrev is not null
                        ? dPrev.FormatConstValue(previewMap!.HighlightCombatDiff)
                        : FmtInt(d.Amount, exprs, chinese);

                    // Clean multi-hit collapse: AddIntOp(1, Counter | YieldIf) -> "Deal A damage. Attack K additional time(s) ..."
                    if (d.Hits is IntExpr.Var hvAdd
                        && FindOpByResult(region, hvAdd.Value.Name) is AddIntOp { Left: IntExpr.Const { Value: 1 }, Right: IntExpr.Var ctrVar })
                    {
                        if (FindOpByResult(region, ctrVar.Value.Name) is IfOp condYield
                            && TryGetConditionalExtraCount(condYield, exprs, out var extraCount))
                        {
                            var cy = exprs.GetValueOrDefault(condYield.Condition.Name, new(condYield.Condition.Name, condYield.Condition.Name));
                            var line = chinese
                                ? $"{tgtZh}造成{amtStr}点伤害。\n如果{cy.Zh}，则额外攻击{extraCount}次。"
                                : $"Deal {amtStr} damage{tgtEn}.\nIf {cy.En}, attack {extraCount} additional {(extraCount == 1 ? "time" : "times")}.";
                            if (dPrev?.DynamicHits is { } ch1 && previewMap is { InCombat: true })
                                line = AppendHitsPreviewSuffix(line, ch1, chinese);
                            sentences.Add(line);
                            break;
                        }
                        if (FindOpByResult(region, ctrVar.Value.Name) is QueryCounterOp or QueryStatOp)
                        {
                            var inp = exprs.GetValueOrDefault(ctrVar.Value.Name, new(ctrVar.Value.Name, ctrVar.Value.Name));
                            var basis = FormatScaleBasis(region, ctrVar.Value, inp, 1, chinese);
                            var line2 = chinese
                                ? $"{tgtZh}造成{amtStr}点伤害。\n{basis}，再造成1次伤害。"
                                : $"Deal {amtStr} damage{tgtEn}.\nAttack 1 additional time {basis}.";
                            if (dPrev?.DynamicHits is { } ch2 && previewMap is { InCombat: true })
                                line2 = AppendHitsPreviewSuffix(line2, ch2, chinese);
                            sentences.Add(line2);
                            break;
                        }
                        if (TryFormatCountBagOrScale(region, ctrVar, exprs, chinese, highlightKeywords, out var hitBasis, out var extraHits))
                        {
                            var line = chinese ? $"{tgtZh}造成{amtStr}点伤害。\n{hitBasis}，额外攻击{extraHits}次。"
                                : $"Deal {amtStr} damage{tgtEn}.\nAttack {extraHits} additional {(extraHits == 1 ? "time" : "times")} {hitBasis}.";
                            if (dPrev?.DynamicHits is { } extra && previewMap is { InCombat: true })
                                line = AppendHitsPreviewSuffix(line, extra, chinese);
                            sentences.Add(line);
                            break;
                        }
                    }

                    // Clean direct counter/stat hit count: QueryCounterOp/QueryStatOp -> "for each ..., deal A damage."
                    if (d.Hits is IntExpr.Var hvDirect
                        && FindOpByResult(region, hvDirect.Value.Name) is QueryCounterOp or QueryStatOp)
                    {
                        var inp = exprs.GetValueOrDefault(hvDirect.Value.Name, new(hvDirect.Value.Name, hvDirect.Value.Name));
                        var basis = FormatScaleBasis(region, hvDirect.Value, inp, 1, chinese);
                        var line = chinese
                            ? $"{basis}，{tgtZh}造成{amtStr}点伤害。"
                            : $"Deal {amtStr} damage{tgtEn} {basis}.";
                        if (dPrev?.DynamicHits is { } dh && previewMap is { InCombat: true })
                            line = AppendHitsPreviewSuffix(line, dh, chinese);
                        sentences.Add(line);
                        break;
                    }

                    var hitsStr = d.Hits is IntExpr.Const { Value: 1 } ? "" : FmtInt(d.Hits, exprs, chinese);
                    if (d.Hits is IntExpr.Const { Value: 1 } && d.Amount is IntExpr.Var dvEq && (FindOpByResult(region, dvEq.Value.Name) is DealDamageOp or CustomOp { Namespace: "sts2", Opcode: "shoot_arrow" }
                        || (exprs.TryGetValue(dvEq.Value.Name, out var dvTxt) && dvTxt.Zh == "所造成伤害")))
                    {
                        var eqLine = chinese
                            ? $"{tgtZh}造成等量伤害。"
                            : $"Deal that much damage{tgtEn}.";
                        sentences.Add(AppendDamagePreviewSuffix(eqLine, dPrev, previewMap, chinese));
                        break;
                    }
                    var isExprAmt = d.Amount is IntExpr.Var v && FindOpByResult(region, v.Value.Name) is QueryStatOp or QueryCounterOp or QueryPowerOp;
                    string dmgLine;
                    if (chinese)
                    {
                        var valZh = isExprAmt ? $"等同于{amtStr}的" : $"{amtStr}点";
                        var hitZh = string.IsNullOrEmpty(hitsStr) ? "" : $"{hitsStr}次";
                        dmgLine = $"{tgtZh}造成{valZh}伤害{hitZh}。";
                    }
                    else
                    {
                        var valEn = isExprAmt ? $"damage equal to {amtStr}" : $"{amtStr} damage";
                        var hitEn = string.IsNullOrEmpty(hitsStr) ? "" : $" {hitsStr} times";
                        dmgLine = $"Deal {valEn}{tgtEn}{hitEn}.";
                    }
                    if (d.Amount is not IntExpr.Const)
                        dmgLine = AppendDamagePreviewSuffix(dmgLine, dPrev, previewMap, chinese);
                    else if (d.Hits is not IntExpr.Const && dPrev?.DynamicHits is { } dynH && previewMap is { InCombat: true })
                        dmgLine = AppendHitsPreviewSuffix(dmgLine, dynH, chinese);
                    sentences.Add(dmgLine);

                    break;
                }

                case GainBlockOp b:
                {
                    var bPrev = previewMap is not null && previewMap.TryGet(b, out var bp) ? bp : null;
                    var blkZh = G("格挡");
                    var blkEn = G("Block");
                    var amt = b.Amount is IntExpr.Const && bPrev is not null
                        ? bPrev.FormatConstValue(previewMap!.HighlightCombatDiff)
                        : FmtInt(b.Amount, exprs, chinese);
                    if (b.GainedResult is { } gained)
                        exprs[gained.Name] = b.Amount is IntExpr.Const ? new(amt, amt)
                            : new("这次实际获得的格挡", "the Block actually gained this way", IsGainedBlock: true);
                    if (b.Target is not TargetExpr.PlayerSelf)
                    {
                        var (targetZh, targetEn) = b.Target switch
                        {
                            TargetExpr.AllEnemies => ("所有敌人", "ALL enemies"),
                            TargetExpr.AllOtherEnemies => ("所有其他敌人", "ALL other enemies"),
                            TargetExpr.RandomEnemy => ("一名随机敌人", "a random enemy"),
                            TargetExpr.LowestHpEnemy => ("生命值最低的敌人", "the enemy with the lowest HP"),
                            TargetExpr.BoundActor => ("该生物", "that creature"),
                            _ => ("目标敌人", "the targeted enemy")
                        };
                        sentences.Add(chinese ? $"给予{targetZh}{amt}点{blkZh}。" : $"Give {amt} {blkEn} to {targetEn}.");
                        break;
                    }
                    if (b.Amount is IntExpr.Var bv && FindOpByResult(region, bv.Value.Name) is RatioScaleOp rScale
                        && CanRenderPerGroup(rScale))
                    {
                        if (rScale.Divisor == 1 && FindOpByResult(region, rScale.Input.Name) is QueryStatOp { StatId: "osty_max_hp" })
                        {
                            var oLine = chinese
                                ? $"获得等同于{G("奥斯提")}最大生命值{rScale.Multiplier}倍的{blkZh}。"
                                : $"Gain {blkEn} equal to {rScale.Multiplier} times {G("Osty")}'s Max HP.";
                            sentences.Add(AppendBlockPreviewSuffix(oLine, bPrev, previewMap, chinese, G));
                            break;
                        }
                        var inp = exprs.GetValueOrDefault(rScale.Input.Name, new(rScale.Input.Name, rScale.Input.Name));
                        var basis = FormatScaleBasis(region, rScale.Input, inp, rScale.Divisor, chinese, highlightKeywords);
                        var multTxt = FmtInt(new IntExpr.Const(rScale.Multiplier), exprs, chinese);
                        var rLine = chinese
                            ? $"{basis}，获得{multTxt}点{blkZh}。"
                            : $"Gain {multTxt} {blkEn} {basis}.";
                        sentences.Add(AppendBlockPreviewSuffix(rLine, bPrev, previewMap, chinese, G));
                        break;
                    }
                    if (b.Amount is IntExpr.Var bva
                        && FindOpByResult(region, bva.Value.Name) is AddIntOp { Left: IntExpr.Const baseBlk, Right: IntExpr.Var brhs }
                        && FindOpByResult(region, brhs.Value.Name) is RatioScaleOp bAddScale && CanRenderPerGroup(bAddScale))
                    {
                        var inp = exprs.GetValueOrDefault(bAddScale.Input.Name, new(bAddScale.Input.Name, bAddScale.Input.Name));
                        var basis = FormatScaleBasis(region, bAddScale.Input, inp, bAddScale.Divisor, chinese, highlightKeywords);
                        var baseStr = bPrev is not null
                            ? bPrev.FormatConstValue(previewMap!.HighlightCombatDiff && previewMap is { InCombat: false })
                            : baseBlk.Value.ToString(CultureInfo.InvariantCulture);
                        var bAddLine = chinese
                            ? $"获得{baseStr}点{blkZh}。\n{basis}，额外获得{bAddScale.Multiplier}点{blkZh}。"
                            : $"Gain {baseStr} {blkEn}.\nGain {bAddScale.Multiplier} additional {blkEn} {basis}.";
                        sentences.Add(AppendBlockPreviewSuffix(bAddLine, bPrev, previewMap, chinese, G));
                        break;
                    }
                    if (b.Amount is IntExpr.Var bvEv && (exprs.GetValueOrDefault(bvEv.Value.Name)?.IsGainedBlock == true
                        || FindOpByResult(region, bvEv.Value.Name) is QueryStatOp { StatId: "event_amount" }))
                    {
                        sentences.Add(chinese ? $"获得等量{blkZh}。" : $"Gain that much {blkEn}.");
                        break;
                    }
                    if (b.Amount is IntExpr.Var bcb && FindOpByResult(region, bcb.Value.Name) is CountBagOp
                        && TryFormatCountBagOrScale(region, b.Amount, exprs, chinese, highlightKeywords, out var blkBasis, out var blkMult))
                    {
                        var cbBlkLine = chinese
                            ? $"{blkBasis}，获得{blkMult}点{blkZh}。"
                            : $"Gain {blkMult} {blkEn} {blkBasis}.";
                        sentences.Add(AppendBlockPreviewSuffix(cbBlkLine, bPrev, previewMap, chinese, G));
                        break;
                    }
                    var isStatBlk = b.Amount is IntExpr.Var bvs && FindOpByResult(region, bvs.Value.Name) is QueryStatOp or DealDamageOp or QueryCounterOp;
                    var blkLine = isStatBlk
                        ? (chinese ? $"获得等同于{amt}的{blkZh}。" : $"Gain {blkEn} equal to {amt}.")
                        : (chinese ? $"获得{amt}点{blkZh}。" : $"Gain {amt} {blkEn}.");
                    if (b.Amount is not IntExpr.Const)
                        blkLine = AppendBlockPreviewSuffix(blkLine, bPrev, previewMap, chinese, G);
                    sentences.Add(blkLine);
                    break;
                }

                case DrawCardsOp dr:
                {
                    if (dr.DrawnResult is { } drawn)
                        exprs[drawn.Name] = new("本次抽到的牌", "the cards just drawn", IsPlural: true);
                    if (dr.Count is IntExpr.Var dvc && FindOpByResult(region, dvc.Value.Name) is CountBagOp)
                    {
                        TryFormatCountBagOrScale(region, dr.Count, exprs, chinese, highlightKeywords, out var drawBasis, out _);
                        sentences.Add(chinese ? $"{drawBasis}，抽1张牌。" : $"Draw 1 card {drawBasis}.");
                        break;
                    }
                    if (dr.Count is IntExpr.Var space && FindOpByResult(region, space.Value.Name) is QueryStatOp { StatId: "hand_space" })
                    {
                        sentences.Add(chinese ? "抽牌直到手牌已满。" : "Draw until your Hand is full.");
                        break;
                    }
                    if (dr.Count is IntExpr.Var dvs && FindOpByResult(region, dvs.Value.Name) is QueryStatOp or QueryCounterOp)
                    {
                        var fallbackCnt = FmtInt(dr.Count, exprs, chinese);
                        var basis = FormatScaleBasis(region, dvs.Value, new(fallbackCnt, fallbackCnt), 1, chinese);
                        sentences.Add(chinese ? $"{basis}，抽1张牌。" : $"Draw 1 card {basis}.");
                        break;
                    }
                    var cnt = FmtInt(dr.Count, exprs, chinese);
                    var pl = cnt != "1";
                    sentences.Add(chinese ? $"抽{cnt}张牌。" : $"Draw {cnt} {(pl ? "cards" : "card")}.");
                    break;
                }

                case DrawUntilOp du:
                {
                    if (du.DrawnResult is { } drawn)
                        exprs[drawn.Name] = new("本次抽到的牌", "the cards just drawn", IsPlural: true);
                    var pred = registry.Predicates.GetValueOrDefault(du.PredicateId);
                    var adjZh = FormatPredicateAdjective(du.PredicateId, pred, true, highlightKeywords);
                    var adjEn = FormatPredicateAdjective(du.PredicateId, pred, false, highlightKeywords);
                    var card = CardNoun(pred, adjEn, false, highlightKeywords);
                    var article = IndefiniteArticle(card);
                    var limit = du.MaxSafetyLimit is { } cap
                        ? (chinese ? $"（最多抽{cap}张）" : $" (draw up to {cap})")
                        : (chinese ? "或手牌已满" : " or your Hand is full");
                    sentences.Add(chinese ? $"抽牌直到抽到一张{adjZh}牌{limit}。" : $"Draw until you draw {article} {card}{limit}.");
                    break;
                }

                case DiscardCardsOp di:
                {
                    var card = ConsumeBagText(di.Cards.Name);
                    if (di.DiscardedResult is { } dr)
                        exprs[dr.Name] = new("被丢弃的牌", "the discarded cards", IsPlural: true);
                    sentences.Add(chinese ? $"丢弃{card.Zh}。" : $"Discard {card.En}.");
                    break;
                }

                case ExhaustCardsOp ex:
                {
                    var card = ConsumeBagText(ex.Cards.Name);
                    var exhZh = G("消耗");
                    var exhEn = G("Exhaust");
                    // If next op is ForEach(%exhausted), combine cleanly as "消耗...，每张牌，..."
                    if (ex.ExhaustedResult is not null && i + 1 < region.Operations.Count
                        && cardRefUses.GetValueOrDefault(ex.ExhaustedResult.Name) == 1
                        && region.Operations[i + 1] is ForEachOp fe && fe.Items.Name == ex.ExhaustedResult.Name)
                    {
                        var innerEnv = new Dictionary<string, ExprText>(exprs, StringComparer.Ordinal)
                        {
                            [fe.Body.Parameters[0].Name] = new("该牌", "each")
                        };
                        var inner = JoinClauses(RenderRegion(fe.Body, innerEnv, chinese, highlightKeywords, previewMap), chinese);
                        sentences.Add(chinese
                            ? $"{exhZh}{card.Zh}，每{exhZh}一张，{inner}"
                            : $"{exhEn} {card.En}; for each card exhausted, {LowerFirst(inner)}");
                        i++;
                        break;
                    }
                    if (ex.ExhaustedResult is { } er)
                        exprs[er.Name] = new("被消耗的牌", "the exhausted cards", IsPlural: true);
                    sentences.Add(chinese ? $"{exhZh}{card.Zh}。" : $"{exhEn} {card.En}.");
                    break;
                }

                case MoveCardsOp mv:
                {
                    var card = ConsumeBagText(mv.Cards.Name);
                    var dstZh = ZoneName(mv.Destination, true);
                    var dstEn = ZoneName(mv.Destination, false);
                    var srcZh = mv.ExplicitSource is { } src
                        && src != ZoneId.Play
                        && !sourceZoneMentionedBags.Contains(mv.Cards.Name)
                        && !card.Zh.Contains(ZoneName(src, true), StringComparison.Ordinal)
                        ? $"从{ZoneName(src, true)}"
                        : "";
                    if (mv.Destination == ZoneId.Draw && mv.DestinationPosition == ZoneEdge.Top)
                    {
                        sentences.Add(chinese
                            ? $"将{card.Zh}{srcZh}放到{dstZh}顶端。"
                            : $"Put {card.En} on top of your {dstEn}.");
                        break;
                    }
                    if (mv.Destination == ZoneId.Draw && mv.DestinationPosition == ZoneEdge.Bottom)
                    {
                        sentences.Add(chinese
                            ? $"将{card.Zh}{srcZh}放到{dstZh}底端。"
                            : $"Put {card.En} on the bottom of your {dstEn}.");
                        break;
                    }
                    if (mv.Cards.Name == "%self" && mv.ExplicitSource == ZoneId.Play && mv.Destination == ZoneId.Hand)
                    {
                        sentences.Add(chinese
                            ? $"将{card.Zh}放回{dstZh}。"
                            : $"Return {card.En} to your {dstEn}.");
                        break;
                    }
                    var verbZh = mv.ExplicitSource is null ? "加入" : "放入";
                    var verbEn = mv.ExplicitSource is null ? "Add" : "Put";
                    sentences.Add(chinese
                        ? $"将{card.Zh}{srcZh}{verbZh}{dstZh}。"
                        : $"{verbEn} {card.En} into your {dstEn}.");
                    break;
                }

                case UpgradeCardsOp up:
                {
                    var card = ConsumeBagText(up.Cards.Name);
                    if (i + 1 < region.Operations.Count
                        && region.Operations[i + 1] is AutoPlayOp nextAuto
                        && nextAuto.CardOrBag.Name == up.Cards.Name)
                    {
                        if (nextAuto.Target is TargetExpr.SelectedEnemy)
                            sentences.Add(chinese ? $"升级{card.Zh}，并将其对该敌人打出。" : $"Upgrade {card.En}, then play them against that enemy.");
                        else
                            sentences.Add(chinese ? $"升级{card.Zh}，并将其打出。" : $"Upgrade {card.En}, then play them.");
                        i++;
                        break;
                    }
                    sentences.Add(chinese ? $"升级{card.Zh}。" : $"Upgrade {card.En}.");
                    break;
                }

                case TransformCardsOp tc:
                {
                    var card = ConsumeBagText(tc.Cards.Name);
                    if (tc.TargetCardOrBag is not null)
                    {
                        var targetTxt = tc.TargetCardOrBag.Name == "%self"
                            ? new ExprText("此牌的复制品", "a copy of this card")
                            : ConsumeBagText(tc.TargetCardOrBag.Name);
                        sentences.Add(chinese
                            ? $"将{card.Zh}转化为{targetTxt.Zh}。"
                            : $"Transform {card.En} into {targetTxt.En}.");
                        if (tc.TransformedResult is { } trDyn) exprs[trDyn.Name] = targetTxt;
                        break;
                    }
                    var td = registry.Tokens.GetValueOrDefault(tc.TokenId);
                    var tokZh = G(td?.ChineseName ?? tc.TokenId);
                    var tokEn = G(td?.EnglishSingular ?? tc.TokenId);
                    sentences.Add(chinese ? $"将{card.Zh}转化为{tokZh}。" : $"Transform {card.En} into {tokEn}.");
                    if (tc.TransformedResult is { } trTok) exprs[trTok.Name] = new(tokZh, tokEn);
                    break;
                }

                case ModifyCardOp mc:
                {
                    var card = mc.CardOrBag.Name == "%self"
                        ? new ExprText("此牌", "this card")
                        : ConsumeBagText(mc.CardOrBag.Name, "此牌", "this card");
                    var amt = FmtInt(mc.Amount, exprs, chinese);
                    var (scopeZh, scopeEn) = mc.Lifetime switch
                    {
                        CardModLifetime.ThisTurn => ("本回合", "this turn"),
                        CardModLifetime.UntilPlayed => ("下次打出前，", "until played"),
                        _ => ("本场战斗", "this combat")
                    };
                    var subjectEn = card.En == "them" ? "they" : card.En;
                    var capEn = subjectEn.Length > 0 ? char.ToUpperInvariant(subjectEn[0]) + subjectEn[1..] : subjectEn;
                    var costVerb = card.IsPlural ? "cost" : "costs";
                    var gainVerb = card.IsPlural ? "gain" : "gains";
                    if (mc.Kind == CardModKind.CostDelta && mc.Amount is IntExpr.Var mcv)
                    {
                        var negSource = FindOpByResult(region, mcv.Value.Name) is SubIntOp { Left: IntExpr.Const { Value: 0 }, Right: IntExpr.Var subRhs }
                            ? FindOpByResult(region, subRhs.Value.Name)
                            : FindOpByResult(region, mcv.Value.Name);
                        if (negSource is RatioScaleOp rScale
                            && (FindOpByResult(region, mcv.Value.Name) is SubIntOp || rScale.Multiplier < 0))
                        {
                            var absMult = Math.Abs(rScale.Multiplier);
                            var inp = exprs.GetValueOrDefault(rScale.Input.Name, new(rScale.Input.Name, rScale.Input.Name));
                            var basis = FormatScaleBasis(region, rScale.Input, inp, rScale.Divisor, chinese);
                            sentences.Add(chinese
                                ? $"{basis}，{scopeZh}{card.Zh}的耗能减少{absMult}。"
                                : $"Costs {absMult} less {basis} {scopeEn}.");
                            break;
                        }
                        if (FindOpByResult(region, mcv.Value.Name) is SubIntOp { Left: IntExpr.Const { Value: 0 } } negSub)
                        {
                            var negAmt = FmtInt(negSub.Right, exprs, chinese);
                            sentences.Add(chinese ? $"{scopeZh}{card.Zh}的耗能减少{negAmt}。" : $"Reduce the cost of {card.En} by {negAmt} {scopeEn}.");
                            break;
                        }
                    }
                    sentences.Add(mc.Kind switch
                    {
                        CardModKind.SetCost => chinese ? $"{scopeZh}{card.Zh}的耗能变为{amt}。" : $"{capEn} {costVerb} {amt} Energy {scopeEn}.",
                        CardModKind.MakeFree when mc.Lifetime == CardModLifetime.ThisTurn => chinese
                            ? $"使{card.Zh}本回合免费打出。免除首次打出的固定耗能，并在本回合内免除固定蓝星费用。"
                            : $"Make {card.En} free to play this turn. Waive fixed Energy on its first play and fixed Star costs for the whole turn.",
                        CardModKind.MakeFree => chinese
                            ? $"使{card.Zh}在本场战斗中免费打出，免除固定耗能与固定蓝星费用。"
                            : $"Make {card.En} free to play this combat, waiving fixed Energy and Star costs.",
                        CardModKind.CostDelta when mc.Amount is IntExpr.Const { Value: > 0 } pos =>
                            chinese ? $"{scopeZh}{card.Zh}的耗能+{pos.Value}。" : $"Increase the cost of {card.En} by {pos.Value} {scopeEn}.",
                        CardModKind.CostDelta when mc.Amount is IntExpr.Const { Value: < 0 } neg =>
                            chinese ? $"{scopeZh}{card.Zh}的耗能-{(-neg.Value)}。" : $"Reduce the cost of {card.En} by {(-neg.Value)} {scopeEn}.",
                        CardModKind.CostDelta => chinese ? $"{scopeZh}{card.Zh}的耗能变化{amt}。" : $"Modify the cost of {card.En} by {amt} {scopeEn}.",
                        CardModKind.DamageDelta => chinese ? $"{scopeZh}{card.Zh}伤害+{amt}。" : $"Increase {card.En} damage by {amt} {scopeEn}.",
                        CardModKind.BlockDelta => chinese ? $"{scopeZh}{card.Zh}{G("格挡")}+{amt}。" : $"Increase {card.En} {G("Block")} by {amt} {scopeEn}.",
                        CardModKind.AddEthereal => chinese ? $"{scopeZh}使{card.Zh}获得{G("虚无")}。" : $"{capEn} {gainVerb} {G("Ethereal")} {scopeEn}.",
                        CardModKind.AddRetain => chinese ? $"{scopeZh}使{card.Zh}获得{G("保留")}。" : $"{capEn} {gainVerb} {G("Retain")} {scopeEn}.",
                        CardModKind.AddSly => chinese ? $"{scopeZh}使{card.Zh}获得{G("奇巧")}。" : $"{capEn} {gainVerb} {G("Sly")} {scopeEn}.",
                        CardModKind.AddReplay => chinese ? $"{scopeZh}使{card.Zh}获得{G("重放")}{amt}。" : $"{capEn} {gainVerb} {G("Replay")} {amt} {scopeEn}.",
                        _ => $"{mc.Kind} {amt}"
                    });
                    break;
                }

                case ModifyPowerOp pw:
                {
                    if (DescribeScaledBonus(pw.Amount, value => pw with { Amount = value })) break;
                    var pd = registry.Powers.GetValueOrDefault(pw.PowerId);
                    var amt = FmtInt(pw.Amount, exprs, chinese);
                    var hlPw = pd is null || pd.AutoHighlightName;
                    var nameZh = hlPw ? G(pd?.ChineseName ?? pw.PowerId) : pd!.ChineseName;
                    var nameEn = hlPw ? G(pd?.EnglishName ?? pw.PowerId) : pd!.EnglishName;
                    var unitZh = pd?.ChineseUnit ?? "层";
                    var (recipientZh, recipientEn) = pw.Target switch
                    {
                        TargetExpr.RandomEnemy => ("一名随机敌人", "a random enemy"),
                        TargetExpr.LowestHpEnemy => ("生命值最低的敌人", "the enemy with the lowest HP"),
                        TargetExpr.AllEnemies => ("所有敌人", "ALL enemies"),
                        TargetExpr.AllOtherEnemies => ("所有其他敌人", "ALL other enemies"),
                        TargetExpr.BoundActor => ("该生物", "that creature"),
                        TargetExpr.PlayerSelf => ("自身", "yourself"),
                        _ => ("", "")
                    };
                    var toEn = recipientEn.Length == 0 ? "" : $" to {recipientEn}";
                    if (pw.Amount is IntExpr.Var stacksToDouble
                        && FindOpByResult(region, stacksToDouble.Value.Name) is QueryPowerOp existingPower
                        && existingPower.PowerId == pw.PowerId && existingPower.Target == pw.Target
                        && pw.Target is TargetExpr.PlayerSelf or TargetExpr.SelectedEnemy)
                    {
                        var self = pw.Target is TargetExpr.PlayerSelf;
                        sentences.Add(chinese ? $"使{(self ? "你的" : "目标的")}{nameZh}层数翻倍。"
                            : $"Double {(self ? "your" : "the target's")} {nameEn}.");
                        break;
                    }
                    if (pw.PowerId == "strength_loss_this_turn" || pw.Amount is IntExpr.Const { Value: < 0 }
                        || pw.Amount is IntExpr.Var negVar && FindOpByResult(region, negVar.Value.Name) is SubIntOp { Left: IntExpr.Const { Value: 0 } })
                    {
                        var temporary = pw.PowerId == "strength_loss_this_turn";
                        var quantity = pw.Amount switch
                        {
                            IntExpr.Const n when !temporary => Math.Abs((long)n.Value).ToString(CultureInfo.InvariantCulture),
                            IntExpr.Var v when !temporary && FindOpByResult(region, v.Value.Name) is SubIntOp diff
                                => FmtInt(diff.Right, exprs, chinese),
                            _ => amt
                        };
                        var plural = pw.Target is TargetExpr.AllEnemies or TargetExpr.AllOtherEnemies;
                        var self = pw.Target is TargetExpr.PlayerSelf;
                        var zh = self ? "" : recipientZh.Length == 0 ? "目标" : recipientZh;
                        var en = self ? "Lose" : (recipientEn.Length == 0 ? "The enemy" : char.ToUpperInvariant(recipientEn[0]) + recipientEn[1..]) + (plural ? " lose" : " loses");
                        sentences.Add(chinese
                            ? $"{(temporary ? "本回合" : "")}{zh}失去{quantity}{(temporary ? "点" : unitZh)}{(temporary ? G("力量") : nameZh)}。"
                            : $"{en} {quantity} {(temporary ? G("Strength") : nameEn)}{(temporary ? " this turn" : "")}.");
                        break;
                    }
                    if (pw.Target is TargetExpr.PlayerSelf && pw.PowerId == "block_next_turn"
                        && pw.Amount is IntExpr.Var pbv && (exprs.GetValueOrDefault(pbv.Value.Name)?.IsGainedBlock == true
                            || FindOpByResult(region, pbv.Value.Name) is QueryStatOp))
                    {
                        sentences.Add(chinese ? $"下回合获得等同于{amt}的{G("格挡")}。" : $"Next turn, gain {G("Block")} equal to {amt}.");
                        break;
                    }
                    if (pw.Target is TargetExpr.PlayerSelf && pd?.SelfGainChineseTemplate is not null)
                    {
                        var plural = amt != "1";
                        var tpl = chinese
                            ? pd.SelfGainChineseTemplate
                            : (plural && pd.PluralSelfGainEnglishTemplate is not null ? pd.PluralSelfGainEnglishTemplate : pd.SelfGainEnglishTemplate ?? $"Gain {{0}} {nameEn}.");
                        if (highlightKeywords && pd.Id == "block_next_turn")
                            tpl = chinese ? tpl.Replace("格挡", G("格挡"), StringComparison.Ordinal) : tpl.Replace("Block", G("Block"), StringComparison.Ordinal);
                        sentences.Add(string.Format(tpl, amt));
                        break;
                    }
                    if (pw.Target is TargetExpr.PlayerSelf && pd is { IsDebuff: false }
                        && pw.Amount is IntExpr.Var stacks && FindOpByResult(region, stacks.Value.Name) is QueryPowerOp)
                    {
                        sentences.Add(chinese ? $"获得等同于{amt}的{nameZh}。" : $"Gain {nameEn} equal to {amt}.");
                        break;
                    }
                    if (pw.Amount is IntExpr.Var pvv && (FindOpByResult(region, pvv.Value.Name) is DealDamageOp or CustomOp { Namespace: "sts2", Opcode: "shoot_arrow" }
                        || (exprs.TryGetValue(pvv.Value.Name, out var pvvTxt) && pvvTxt.Zh == "所造成伤害")))
                    {
                        sentences.Add(chinese
                            ? $"给予{recipientZh}等同于{amt}的{nameZh}。"
                            : $"Apply {nameEn} equal to {amt}{toEn}.");
                        break;
                    }
                    if (pw.Amount is IntExpr.Var pev && FindOpByResult(region, pev.Value.Name) is QueryStatOp { StatId: "event_amount" })
                    {
                        sentences.Add(pw.Target switch
                        {
                            TargetExpr.AllEnemies => chinese ? $"给予所有敌人等量{nameZh}。" : $"Apply that much {nameEn} to ALL enemies.",
                            TargetExpr.BoundActor => chinese ? $"给予该敌人等量{nameZh}。" : $"Apply that much {nameEn} to that enemy.",
                            TargetExpr.PlayerSelf => chinese ? $"获得等量{nameZh}。" : $"Gain that much {nameEn}.",
                            _ => chinese ? $"给予等量{nameZh}。" : $"Apply that much {nameEn}."
                        });
                        break;
                    }
                    if (TryFormatCountBagOrScale(region, pw.Amount, exprs, chinese, highlightKeywords, out var pwBasis, out var pwMult))
                    {
                        var pwMultStr = pwMult.ToString(CultureInfo.InvariantCulture);
                        if (pw.Target is TargetExpr.PlayerSelf)
                        {
                            sentences.Add(pd is { IsDebuff: true }
                                ? (chinese ? $"{pwBasis}，给予自身{pwMultStr}{unitZh}{nameZh}。" : $"Apply {pwMultStr} {nameEn} to yourself {pwBasis}.")
                                : (chinese ? $"{pwBasis}，获得{pwMultStr}{unitZh}{nameZh}。" : $"Gain {pwMultStr} {nameEn} {pwBasis}."));
                        }
                        else
                            sentences.Add(chinese ? $"{pwBasis}，给予{recipientZh}{pwMultStr}{unitZh}{nameZh}。" : $"Apply {pwMultStr} {nameEn}{toEn} {pwBasis}.");
                        break;
                    }
                    if (pw.Target is TargetExpr.PlayerSelf)
                    {
                        if (pd is { IsDebuff: true })
                            sentences.Add(chinese ? $"给予自身{amt}{unitZh}{nameZh}。" : $"Apply {amt} {nameEn} to yourself.");
                        else
                            sentences.Add(chinese ? $"获得{amt}{unitZh}{nameZh}。" : $"Gain {amt} {nameEn}.");
                    }
                    else
                        sentences.Add(chinese ? $"给予{recipientZh}{amt}{unitZh}{nameZh}。" : $"Apply {amt} {nameEn}{toEn}.");
                    break;
                }

                case GainResourceOp gr:
                {
                    if (DescribeScaledBonus(gr.Amount, value => gr with { Amount = value })) break;
                    if (gr.ResourceId == "energy"
                        && gr.Amount is IntExpr.Var grev
                        && FindOpByResult(region, grev.Value.Name) is QueryResourceOp { ResourceId: "energy" })
                    {
                        sentences.Add(chinese ? $"将你的{G("能量")}翻倍。" : $"Double your {G("Energy")}.");
                        break;
                    }
                    var rd = registry.Resources.GetValueOrDefault(gr.ResourceId);
                    var hlRes = rd is null || rd.AutoHighlightName;
                    var resZh = hlRes ? G(rd?.ChineseName ?? gr.ResourceId) : rd!.ChineseName;
                    var resEn = hlRes
                        ? G(gr.Amount is not IntExpr.Const { Value: 1 } && gr.ResourceId == "star" ? "Stars" : rd?.EnglishName ?? gr.ResourceId)
                        : rd!.EnglishName;
                    if (TryFormatCountBagOrScale(region, gr.Amount, exprs, chinese, highlightKeywords, out var grBasis, out var grMult))
                    {
                        var multStr = grMult.ToString(CultureInfo.InvariantCulture);
                        if (chinese && rd?.GainChineseTemplate is not null)
                        {
                            var tpl = rd.GainChineseTemplate.Replace("{0}", multStr);
                            if (hlRes && !string.IsNullOrEmpty(rd.ChineseName))
                                tpl = tpl.Replace(rd.ChineseName, resZh, StringComparison.Ordinal);
                            sentences.Add($"{grBasis}，{tpl}");
                            break;
                        }
                        if (!chinese && rd?.GainEnglishTemplate is not null)
                        {
                            var slotWord = multStr == "1" ? "Slot" : "Slots";
                            var tpl = rd.GainEnglishTemplate.Replace("{0}", multStr).Replace("{slot}", slotWord).TrimEnd('.');
                            if (hlRes && !string.IsNullOrEmpty(rd.EnglishName))
                                tpl = tpl.Replace(rd.EnglishName, resEn, StringComparison.Ordinal);
                            sentences.Add($"{tpl} {grBasis}.");
                            break;
                        }
                        var grResEnUnit = hlRes
                            ? G(grMult != 1 && gr.ResourceId == "star" ? "Stars" : rd?.EnglishName ?? gr.ResourceId)
                            : rd!.EnglishName;
                        sentences.Add(chinese
                            ? $"{grBasis}，获得{multStr}点{resZh}。"
                            : $"Gain {multStr} {grResEnUnit} {grBasis}.");
                        break;
                    }
                    var amt = FmtInt(gr.Amount, exprs, chinese);
                    if (gr.Amount is IntExpr.Var grd && FindOpByResult(region, grd.Value.Name) is DealDamageOp)
                    {
                        sentences.Add(chinese
                            ? $"获得等同于{amt}的{resZh}。"
                            : $"Gain {resEn} equal to {amt}.");
                        break;
                    }
                    if (chinese && rd?.GainChineseTemplate is not null)
                    {
                        var tpl = rd.GainChineseTemplate.Replace("{0}", amt);
                        if (hlRes && !string.IsNullOrEmpty(rd.ChineseName))
                            tpl = tpl.Replace(rd.ChineseName, resZh, StringComparison.Ordinal);
                        sentences.Add(tpl);
                        break;
                    }
                    if (!chinese && rd?.GainEnglishTemplate is not null)
                    {
                        var slotWord = amt == "1" ? "Slot" : "Slots";
                        var tpl = rd.GainEnglishTemplate.Replace("{0}", amt).Replace("{slot}", slotWord);
                        if (hlRes && !string.IsNullOrEmpty(rd.EnglishName))
                            tpl = tpl.Replace(rd.EnglishName, resEn, StringComparison.Ordinal);
                        sentences.Add(tpl);
                        break;
                    }
                    sentences.Add(chinese
                        ? $"获得{amt}点{resZh}。"
                        : $"Gain {amt} {resEn}.");
                    break;
                }

                case SpendResourceOp sr:
                {
                    var rd = registry.Resources.GetValueOrDefault(sr.ResourceId);
                    var hlRes = rd is null || rd.AutoHighlightName;
                    var resZh = hlRes ? G(rd?.ChineseName ?? sr.ResourceId) : rd!.ChineseName;
                    var resEn = hlRes ? G(rd?.EnglishName ?? sr.ResourceId) : rd!.EnglishName;
                    var amt = FmtInt(sr.Amount, exprs, chinese);
                    if (chinese && rd?.SpendChineseTemplate is not null)
                    {
                        var tpl = rd.SpendChineseTemplate.Replace("{0}", amt);
                        if (hlRes && !string.IsNullOrEmpty(rd.ChineseName))
                            tpl = tpl.Replace(rd.ChineseName, resZh, StringComparison.Ordinal);
                        sentences.Add(tpl);
                        break;
                    }
                    if (!chinese && rd?.SpendEnglishTemplate is not null)
                    {
                        var tpl = rd.SpendEnglishTemplate.Replace("{0}", amt);
                        if (hlRes && !string.IsNullOrEmpty(rd.EnglishName))
                            tpl = tpl.Replace(rd.EnglishName, resEn, StringComparison.Ordinal);
                        sentences.Add(tpl);
                        break;
                    }
                    var isHp = sr.ResourceId == "hp" && !sr.OptionalGate;
                    var verbZh = isHp ? "失去" : (sr.OptionalGate ? "支付" : "消耗");
                    var verbEn = isHp ? "Lose" : (sr.OptionalGate ? "Pay" : "Spend");
                    sentences.Add(chinese
                        ? $"{verbZh}{amt}点{resZh}。"
                        : $"{verbEn} {amt} {resEn}.");
                    break;
                }

                case RequireResourceOp rr:
                {
                    var resource = registry.Resources.GetValueOrDefault(rr.ResourceId);
                    exprs[rr.Result.Name] = new(
                        $"你至少有{FmtInt(rr.Amount, exprs, true)}点{G(resource?.ChineseName ?? rr.ResourceId)}",
                        $"you have at least {FmtInt(rr.Amount, exprs, false)} {G(resource?.EnglishName ?? rr.ResourceId)}");
                    break;
                }

                case SpendAllResourceOp spendAll:
                {
                    if (spendAll.Result.Name is "%x_energy" or "%x_star")
                        break;
                    var resource = registry.Resources.GetValueOrDefault(spendAll.ResourceId);
                    var zh = G(resource?.ChineseName ?? spendAll.ResourceId);
                    var en = G(resource?.EnglishName ?? spendAll.ResourceId);
                    sentences.Add(chinese ? $"花费所有{zh}。" : $"Spend all your {en}.");
                    exprs[spendAll.Result.Name] = new($"以此方式花费的{zh}数量", $"the amount of {en} spent this way");
                    break;
                }

                case TrySpendResourceOp tsr:
                {
                    var rd = registry.Resources.GetValueOrDefault(tsr.ResourceId);
                    var hlRes = rd is null || rd.AutoHighlightName;
                    var resZh = hlRes ? G(rd?.ChineseName ?? tsr.ResourceId) : rd!.ChineseName;
                    var resEn = hlRes ? G(rd?.EnglishName ?? tsr.ResourceId) : rd!.EnglishName;
                    exprs[tsr.ActivatedResult.Name] = new(
                        $"消耗{FmtInt(tsr.Amount, exprs, true)}点{resZh}",
                        $"you spend {FmtInt(tsr.Amount, exprs, false)} {resEn}");
                    break;
                }

                case QueryPlayFlagOp qpf:
                    exprs[qpf.Result.Name] = qpf.Flag switch
                    {
                        PlayFlag.IsAutoPlay => new("自动打出", "auto-played"),
                        PlayFlag.IsReplay => new("重放", "replayed"),
                        PlayFlag.IsTriggered => new("被触发", "triggered"),
                        _ => new(qpf.Flag.ToString(), qpf.Flag.ToString())
                    };
                    break;

                case BoolConstOp bc:
                    exprs[bc.Result.Name] = new(bc.Value ? "条件成立" : "条件不成立", bc.Value ? "true" : "false", BoolConstant: bc.Value);
                    break;

                case BoolCombineOp bco:
                {
                    var l = exprs.GetValueOrDefault(bco.Left.Name, new(bco.Left.Name, bco.Left.Name));
                    var r = bco.Right is null ? new("", "") : exprs.GetValueOrDefault(bco.Right.Name, new(bco.Right.Name, bco.Right.Name));
                    exprs[bco.Result.Name] = bco.Kind switch
                    {
                        BoolOpKind.And => new($"（{l.Zh}且{r.Zh}）", $"({l.En} and {r.En})"),
                        BoolOpKind.Or => new($"（{l.Zh}或{r.Zh}）", $"({l.En} or {r.En})"),
                        BoolOpKind.Not => new($"并非（{l.Zh}）", $"not ({l.En})"),
                        _ => l
                    };
                    break;
                }

                case ChannelOrbOp ch:
                {
                    var cnt = FmtInt(ch.Count, exprs, chinese);
                    if (ch.OrbId == "random")
                    {
                        sentences.Add(chinese ? $"生成{cnt}个随机充能球。" : $"{G("Channel")} {cnt} random {(ch.Count is IntExpr.Const { Value: 1 } ? "Orb" : "Orbs")}.");
                        break;
                    }
                    var od = registry.Orbs.GetValueOrDefault(ch.OrbId);
                    if (TryFormatCountBagOrScale(region, ch.Count, exprs, chinese, highlightKeywords, out var orbBasis, out var orbMult))
                    {
                        var orbMultStr = orbMult.ToString(CultureInfo.InvariantCulture);
                        sentences.Add(chinese
                            ? $"{orbBasis}，生成{orbMultStr}个{G(od?.ChineseName ?? ch.OrbId)}充能球。"
                            : $"{G("Channel")} {orbMultStr} {G(od?.EnglishName ?? ch.OrbId)} {orbBasis}.");
                    }
                    else if (ch.Count is IntExpr.Var)
                    {
                        sentences.Add(chinese
                            ? $"生成等同于{cnt}的{G(od?.ChineseName ?? ch.OrbId)}充能球。"
                            : $"{G("Channel")} {G(od?.EnglishName ?? ch.OrbId)} equal to {cnt}.");
                    }
                    else
                    {
                        sentences.Add(chinese
                            ? $"生成{cnt}个{G(od?.ChineseName ?? ch.OrbId)}充能球。"
                            : $"{G("Channel")} {cnt} {G(od?.EnglishName ?? ch.OrbId)}.");
                    }
                    break;
                }

                case EvokeOrbOp evOrb:
                {
                    var times = FmtInt(evOrb.Times, exprs, chinese);
                    var scopeZh = evOrb.ScopeId switch
                    {
                        "leftmost" => "最左侧的充能球",
                        "all" => "所有充能球",
                        _ => "最右侧的充能球"
                    };
                    var scopeEn = evOrb.ScopeId switch
                    {
                        "leftmost" => "your leftmost Orb",
                        "all" => "all Orbs",
                        _ => "your rightmost Orb"
                    };
                    sentences.Add(chinese
                        ? $"{G("激发")}{scopeZh}{times}次。"
                        : $"{G("Evoke")} {scopeEn} {times} {(times == "1" ? "time" : "times")}.");
                    break;
                }

                case TriggerOrbPassiveOp trOrb:
                {
                    var times = FmtInt(trOrb.Times, exprs, chinese);
                    var scopeZh = trOrb.ScopeId switch
                    {
                        "rightmost" => "最右侧充能球",
                        "all" => "所有充能球",
                        _ => $"所有{G(registry.Orbs.GetValueOrDefault(trOrb.ScopeId)?.ChineseName ?? trOrb.ScopeId)}充能球"
                    };
                    var scopeEn = trOrb.ScopeId switch
                    {
                        "rightmost" => "your rightmost Orb",
                        "all" => "all Orbs",
                        _ => $"all {G(registry.Orbs.GetValueOrDefault(trOrb.ScopeId)?.EnglishName ?? trOrb.ScopeId)} Orbs"
                    };
                    var tgtZh = trOrb.Target is TargetExpr.SelectedEnemy ? "对该敌人" : "";
                    var tgtEn = trOrb.Target is TargetExpr.SelectedEnemy ? " on that enemy" : "";
                    sentences.Add(trOrb.Times is IntExpr.Const { Value: 1 }
                        ? (chinese ? $"{tgtZh}触发{scopeZh}的被动能力。" : $"Trigger the Passive of {scopeEn}{tgtEn}.")
                        : (chinese ? $"{tgtZh}触发{scopeZh}的被动能力{times}次。" : $"Trigger the passive ability of {scopeEn}{tgtEn} {times} times."));
                    break;
                }

                case AutoPlayFromDrawOp fromDraw:
                {
                    var count = FmtInt(fromDraw.Count, exprs, chinese);
                    var one = fromDraw.Count is IntExpr.Const { Value: 1 };
                    var cards = one ? "the top card" : $"the top {count} cards";
                    var exhaust = fromDraw.ForceExhaust;
                    sentences.Add(chinese
                        ? $"打出抽牌堆顶的{count}张牌{(exhaust ? "并将其消耗" : "")}。"
                        : $"Play {cards} of your Draw Pile{(exhaust ? (one ? " and Exhaust it" : " and Exhaust them") : "")}.");
                    break;
                }

                case AutoPlayOp au:
                {
                    var card = ConsumeBagText(au.CardOrBag.Name);
                    if (au.Target is TargetExpr.SelectedEnemy)
                        sentences.Add(chinese ? $"将{card.Zh}对该敌人打出。" : $"Play {card.En} against that enemy.");
                    else if (au.Target is TargetExpr.RandomEnemy)
                        sentences.Add(chinese ? $"对一名随机敌人打出{card.Zh}。" : $"Play {card.En} against a random enemy.");
                    else
                        sentences.Add(chinese ? $"打出{card.Zh}。" : $"Play {card.En}.");
                    break;
                }

                case ReplayCardOp rc:
                {
                    var card = ConsumeBagText(rc.CardOrBag.Name);
                    var cnt = FmtInt(rc.ExtraTimes, exprs, chinese);
                    sentences.Add(chinese ? $"使{card.Zh}额外打出{cnt}次。" : $"Replay {card.En} {cnt} extra {(rc.ExtraTimes is IntExpr.Const { Value: 1 } ? "time" : "times")}.");
                    break;
                }

                case ApplyRuleOp ar:
                {
                    if (registry.Rules.TryGetValue(ar.RuleId, out var rule))
                    {
                        var amt = ar.Amount is null ? "1" : FmtInt(ar.Amount, exprs, chinese);
                        var wording = amt == "1" ? rule.SingularText : null;
                        var template = chinese ? wording?.Chinese ?? rule.ChineseTemplate : wording?.English ?? rule.EnglishTemplate;
                        sentences.Add(string.Format(CultureInfo.InvariantCulture, template, amt));
                    }
                    break;
                }

                case ConditionalCostModOp ccm:
                {
                    var condTxt = exprs.GetValueOrDefault(ccm.Condition.Name, new(ccm.Condition.Name, ccm.Condition.Name));
                    var amtStr = FmtInt(ccm.Amount, exprs, chinese);
                    if (ccm.SetAbsolute)
                    {
                        sentences.Add(chinese
                            ? $"如果{condTxt.Zh}，此牌耗能变为{amtStr}。"
                            : $"This card costs {amtStr} Energy if {condTxt.En}.");
                    }
                    else if (ccm.Amount is IntExpr.Const { Value: < 0 } negCcm)
                    {
                        var abs = (-negCcm.Value).ToString(CultureInfo.InvariantCulture);
                        sentences.Add(chinese
                            ? $"如果{condTxt.Zh}，此牌耗能减少{abs}。"
                            : $"Costs {abs} less if {condTxt.En}.");
                    }
                    else if (ccm.Amount is IntExpr.Var delta
                        && FindOpByResult(region, delta.Value.Name) is SubIntOp { Left: IntExpr.Const { Value: 0 } } discount)
                    {
                        if (discount.Right is IntExpr.Var count
                            && FindOpByResult(region, count.Value.Name) is QueryCounterOp
                            && FindOpByResult(region, ccm.Condition.Name) is CompareIntOp { Left: IntExpr.Var checkedCount, Op: CompareOp.GreaterThan, Right: IntExpr.Const { Value: 0 } }
                            && count.Value == checkedCount.Value)
                        {
                            var label = exprs[count.Value.Name];
                            var perCard = FormatScaleBasis(region, count.Value, label, 1, chinese, highlightKeywords);
                            sentences.Add(chinese ? $"{perCard}，此牌耗能减少1。" : $"Costs 1 less {perCard}.");
                            break;
                        }
                        if (discount.Right is IntExpr.Var rhs
                            && FindOpByResult(region, rhs.Value.Name) is RatioScaleOp { Multiplier: > 0, Divisor: 1 } scale
                            && FindOpByResult(region, ccm.Condition.Name) is CompareIntOp { Left: IntExpr.Var basis, Op: CompareOp.GreaterThan, Right: IntExpr.Const { Value: 0 } }
                            && scale.Input == basis.Value)
                        {
                            var label = exprs.GetValueOrDefault(scale.Input.Name, new(scale.Input.Name, scale.Input.Name));
                            var perGroup = FormatScaleBasis(region, scale.Input, label, 1, chinese, highlightKeywords);
                            sentences.Add(chinese ? $"{perGroup}，此牌耗能减少{scale.Multiplier}。" : $"Costs {scale.Multiplier} less {perGroup}.");
                        }
                        else
                        {
                            var discountText = FmtInt(discount.Right, exprs, chinese);
                            sentences.Add(chinese ? $"如果{condTxt.Zh}，此牌耗能减少{discountText}。" : $"Costs {discountText} less if {condTxt.En}.");
                        }
                    }
                    else
                    {
                        sentences.Add(chinese
                            ? $"如果{condTxt.Zh}，此牌耗能增加{amtStr}。"
                            : $"Costs {amtStr} more if {condTxt.En}.");
                    }
                    break;
                }

                case ModifyCardCostRuleOp mcRule:
                {
                    var cost = FmtInt(mcRule.NewCost, exprs, chinese);
                    var pred = registry.Predicates.GetValueOrDefault(mcRule.PredicateId);
                    var adjZh = string.IsNullOrEmpty(pred?.ChineseAdjective) ? "" : pred.ChineseAdjective;
                    var adjEn = FormatPredicateAdjective(mcRule.PredicateId, pred, false, highlightKeywords);
                    var scopeZh = mcRule.Lifetime == EventLifetime.ThisTurn ? "本回合" : "";
                    var scopeEn = mcRule.Lifetime == EventLifetime.ThisTurn ? " this turn" : "";
                    if (mcRule.MaxCount is not null)
                    {
                        var max = FmtInt(mcRule.MaxCount, exprs, chinese);
                        var eligibleZh = mcRule.HandOrPlayOnly ? "（仅限手牌和出牌区）" : "";
                        var eligibleEn = mcRule.HandOrPlayOnly ? " (in your Hand or play area)" : "";
                        sentences.Add(chinese
                            ? $"{scopeZh}你打出的下{max}张{adjZh}牌耗能变为{cost}{eligibleZh}。"
                            : (max == "1"
                                ? $"Your next {CardNoun(pred, adjEn, false, highlightKeywords)} costs {cost} Energy{scopeEn}{eligibleEn}."
                                : $"Your next {max} {CardNoun(pred, adjEn, true, highlightKeywords)} cost {cost} Energy{scopeEn}{eligibleEn}."));
                    }
                    else
                    {
                        sentences.Add(chinese
                            ? $"{scopeZh}{adjZh}牌的耗能变为{cost}。"
                            : $"All {CardNoun(pred, adjEn, true, highlightKeywords)} cost {cost} Energy{scopeEn}.");
                    }
                    break;
                }

                case DamageMultiplierRuleOp dmgRule:
                {
                    var scopeZh = dmgRule.Lifetime switch
                    {
                        EventLifetime.UntilEnemyTurnEnd => "在敌方回合结束前，",
                        EventLifetime.ThisTurn => "在本回合中，",
                        _ => ""
                    };
                    var scopeEn = dmgRule.Lifetime switch
                    {
                        EventLifetime.UntilEnemyTurnEnd => " until the end of the enemy turn",
                        EventLifetime.ThisTurn => " this turn",
                        _ => ""
                    };
                    var rawPct = dmgRule.PercentDelta;
                    var isNeg = rawPct is IntExpr.Const { Value: < 0 };
                    var pctStr = isNeg
                        ? (-((IntExpr.Const)rawPct).Value).ToString(CultureInfo.InvariantCulture)
                        : FmtInt(rawPct, exprs, chinese);
                    var verbZh = isNeg ? "降低" : "增加";
                    var verbEn = isNeg ? "less" : "more";
                    var condPow = registry.Powers.GetValueOrDefault(dmgRule.ActorConditionId);
                    var hlCond = condPow is null || condPow.AutoHighlightName;
                    var condZhName = hlCond ? G(condPow?.ChineseName ?? dmgRule.ActorConditionId) : condPow!.ChineseName;
                    var condEnName = hlCond ? G(condPow?.EnglishName ?? dmgRule.ActorConditionId) : condPow!.EnglishName;
                    var condZh = dmgRule.ActorConditionId == "any"
                        ? (dmgRule.Side == DamageSide.Incoming ? "敌人" : "所有敌人")
                        : $"拥有{condZhName}状态的敌人";
                    var condEn = dmgRule.ActorConditionId == "any"
                        ? (dmgRule.Side == DamageSide.Incoming ? "Enemies" : "ALL enemies")
                        : $"{condEnName} enemies";
                    sentences.Add(dmgRule.Side == DamageSide.Outgoing
                        ? (chinese ? $"{scopeZh}{condZh}受到的伤害{verbZh}{pctStr}%。" : $"{condEn} take {pctStr}% {verbEn} damage{scopeEn}.")
                        : (chinese ? $"{scopeZh}{condZh}对你造成的伤害{verbZh}{pctStr}%。" : $"{condEn} deal {pctStr}% {verbEn} damage to you{scopeEn}."));
                    break;
                }

                case TurnActionLimitOp limRule:
                {
                    var max = FmtInt(limRule.MaxRemaining, exprs, chinese);
                    var scopeZh = limRule.Lifetime == EventLifetime.ThisTurn ? "本回合" : "每回合";
                    var scopeEn = limRule.Lifetime == EventLifetime.ThisTurn ? " this turn" : " per turn";
                    var verbZh = limRule.Action == TurnActionKind.CardDraw ? "抽" : "打出";
                    var verbEn = limRule.Action == TurnActionKind.CardDraw ? "draw" : "play";
                    if (limRule.MaxRemaining is IntExpr.Const { Value: 0 })
                    {
                        sentences.Add(chinese
                            ? $"{scopeZh}不能再{verbZh}任何牌。"
                            : $"You cannot {verbEn} additional cards{scopeEn}.");
                    }
                    else
                    {
                        sentences.Add(chinese
                            ? $"{scopeZh}还能再{verbZh}{max}张牌。"
                            : $"You may {verbEn} at most {max} more {(max == "1" ? "card" : "cards")}{scopeEn}.");
                    }
                    break;
                }

                case TurnCardMultiplierOp ordRule:
                {
                    var isNeg = ordRule.PercentDelta is IntExpr.Const { Value: < 0 };
                    var pct = isNeg
                        ? (-((IntExpr.Const)ordRule.PercentDelta).Value).ToString(CultureInfo.InvariantCulture)
                        : FmtInt(ordRule.PercentDelta, exprs, chinese);
                    var max = FmtInt(ordRule.MaxCardsPerTurn, exprs, chinese);
                    var pred = registry.Predicates.GetValueOrDefault(ordRule.PredicateId);
                    var adjZh = FormatPredicateAdjective(ordRule.PredicateId, pred, true, highlightKeywords);
                    var adjEnRaw = FormatPredicateAdjective(ordRule.PredicateId, pred, false, highlightKeywords);
                    var statZh = ordRule.Stat == CombatStatKind.Block ? G("格挡") : "伤害";
                    var statEn = ordRule.Stat == CombatStatKind.Block ? G("Block") : "damage";
                    var actionZh = ordRule.Stat == CombatStatKind.Block ? "获得的" : "造成的";
                    var deltaZh = isNeg ? "降低" : "增加";
                    var actionEn = ordRule.Stat == CombatStatKind.Block
                        ? (max == "1" ? "grants" : "grant")
                        : (max == "1" ? "deals" : "deal");
                    var scopeZh = ordRule.Lifetime == EventLifetime.ThisTurn ? "本回合" : "每回合";
                    var scopeEn = ordRule.Lifetime == EventLifetime.ThisTurn ? "this turn" : "each turn";
                    var ordZh = max == "1" ? "第1张" : $"前{max}张";
                    var ordEn = max == "1" ? "first" : $"first {max}";
                    sentences.Add(chinese
                        ? $"{scopeZh}打出的{ordZh}{adjZh}牌{actionZh}{statZh}{deltaZh}{pct}%。"
                        : $"The {ordEn} {CardNoun(pred, adjEnRaw, max != "1", highlightKeywords)} you play {scopeEn} {actionEn} {pct}% {(isNeg ? "less" : "more")} {statEn}.");
                    break;
                }

                case IfOp ifOp:
                {
                    var cond = exprs.GetValueOrDefault(ifOp.Condition.Name, new(ifOp.Condition.Name, ifOp.Condition.Name));
                    ExprText? thenValue = null;
                    ExprText? elseValue = null;
                    var thenLines = RenderRegion(ifOp.Then, exprs, chinese, highlightKeywords, previewMap, value => thenValue = value);
                    IReadOnlyList<string> elseLines = ifOp.Else is null
                        ? []
                        : RenderRegion(ifOp.Else, exprs, chinese, highlightKeywords, previewMap, value => elseValue = value);
                    if (cond.BoolConstant is { } always)
                    {
                        var selected = always ? thenValue : elseValue;
                        if (ifOp.Result is { } output && selected is not null)
                            exprs[output.Name] = selected;
                        sentences.AddRange(always ? thenLines : elseLines);
                        break;
                    }
                    if (ifOp.Result is { } res && thenValue is not null && elseValue is not null)
                    {
                        exprs[res.Name] = res.Type == SsaType.Bool
                            ? (thenValue.BoolConstant, elseValue.BoolConstant) switch
                            {
                                (true, false) => cond,
                                (true, _) => new($"（{cond.Zh}或{elseValue.Zh}）", $"({cond.En} or {elseValue.En})"),
                                (_, false) => new($"（{cond.Zh}且{thenValue.Zh}）", $"({cond.En} and {thenValue.En})"),
                                _ => new($"（若{cond.Zh}则{thenValue.Zh}，否则{elseValue.Zh}）",
                                    $"({thenValue.En} if {cond.En}, otherwise {elseValue.En})")
                            }
                            : new($"（若{cond.Zh}则为{thenValue.Zh}，否则为{elseValue.Zh}）",
                                $"({thenValue.En} if {cond.En}, otherwise {elseValue.En})", thenValue.IsPlural || elseValue.IsPlural);
                    }
                    if (thenLines.Count == 0 && elseLines.Count == 0)
                        break;
                    var thenStr = JoinClauses(thenLines, chinese);
                    if (thenLines.Count == 0)
                    {
                        var otherwise = JoinClauses(elseLines, chinese);
                        sentences.Add(chinese ? $"如果并非（{cond.Zh}），则{otherwise}" : $"If not ({cond.En}), {LowerFirst(otherwise)}");
                        break;
                    }
                    if (elseLines.Count > 0)
                    {
                        var elseStr = JoinClauses(elseLines, chinese);
                        sentences.Add(chinese
                            ? $"如果{cond.Zh}，则{thenStr}反之，{elseStr}"
                            : $"If {cond.En}, {LowerFirst(thenStr)} Otherwise, {LowerFirst(elseStr)}");
                    }
                    else
                    {
                        sentences.Add(chinese
                            ? $"如果{cond.Zh}，则{thenStr}"
                            : $"If {cond.En}, {LowerFirst(thenStr)}");
                    }
                    break;
                }

                case YieldOp yield:
                    onYield?.Invoke(exprs.GetValueOrDefault(yield.Value.Name, new(yield.Value.Name, yield.Value.Name)));
                    break;

                case RepeatOp rep:
                {
                    if (rep.Times is IntExpr.Const { Value: <= 0 })
                        break;
                    var times = FmtInt(rep.Times, exprs, chinese);
                    if (rep.Times is IntExpr.Var repetitions)
                    {
                        var source = repetitions.Value;
                        var hasBase = false;
                        if (rep.Body.Operations is [GainBlockOp] && FindOpByResult(region, source.Name) is AddIntOp { Left: IntExpr.Const { Value: 1 }, Right: IntExpr.Var additional })
                        {
                            hasBase = true;
                            source = additional.Value;
                        }
                        if (FindOpByResult(region, source.Name) is QueryCounterOp or QueryStatOp)
                        {
                            var basis = FormatScaleBasis(region, source, exprs[source.Name], 1, chinese, highlightKeywords);
                            var inner = JoinClauses(RenderRegion(rep.Body, exprs, chinese, highlightKeywords, previewMap), chinese);
                            if (hasBase) sentences.Add(inner);
                            sentences.Add(chinese ? $"{basis}，{(hasBase ? "再" : "")}{inner}" : $"{char.ToUpperInvariant(basis[0])}{basis[1..]}, {LowerFirst(inner)}");
                            break;
                        }
                    }
                    // Collapse conditional extra block repeats: AddIntOp(1, YieldIf) { GainBlockOp }
                    if (rep.Times is IntExpr.Var rva
                        && FindOpByResult(region, rva.Value.Name) is AddIntOp { Left: IntExpr.Const { Value: 1 }, Right: IntExpr.Var rhsCond }
                        && FindOpByResult(region, rhsCond.Value.Name) is IfOp repCond
                        && TryGetConditionalExtraCount(repCond, exprs, out var extraN)
                        && rep.Body.Operations is [GainBlockOp { Target: TargetExpr.PlayerSelf } rBlk])
                    {
                        var rPrev = previewMap is not null && previewMap.TryGet(rBlk, out var rp) ? rp : null;
                        var cy = exprs.GetValueOrDefault(repCond.Condition.Name, new(repCond.Condition.Name, repCond.Condition.Name));
                        var blkAmt = rBlk.Amount is IntExpr.Const && rPrev is not null
                            ? rPrev.FormatConstValue(previewMap!.HighlightCombatDiff)
                            : FmtInt(rBlk.Amount, exprs, chinese);
                        sentences.Add(chinese
                            ? (extraN > 1
                                ? $"获得{blkAmt}点{G("格挡")}。\n如果{cy.Zh}，则额外获得{extraN}次{G("格挡")}。"
                                : $"获得{blkAmt}点{G("格挡")}。\n如果{cy.Zh}，则再获得{blkAmt}点{G("格挡")}。")
                            : (extraN > 1
                                ? $"Gain {blkAmt} {G("Block")}.\nIf {cy.En}, gain {G("Block")} {extraN} additional times."
                                : $"Gain {blkAmt} {G("Block")}.\nIf {cy.En}, gain {blkAmt} additional {G("Block")}."));
                        break;
                    }
                    // Collapse Osty multi-hit repeats: AddIntOp(1, QueryCounterOp) { VanillaOp("osty_damage") }
                    if (rep.Times is IntExpr.Var rvc
                        && FindOpByResult(region, rvc.Value.Name) is AddIntOp { Left: IntExpr.Const { Value: 1 }, Right: IntExpr.Var rhsCtr }
                        && FindOpByResult(region, rhsCtr.Value.Name) is QueryCounterOp or QueryStatOp
                        && rep.Body.Operations is [CustomOp { Namespace: "sts2", Opcode: "vanilla_dmg_op" } ostyVop]
                        && ostyVop.SymbolArgs.GetValueOrDefault("id") == "osty_damage")
                    {
                        var oPrev = previewMap is not null && previewMap.TryGet(ostyVop, out var opv) ? opv : null;
                        var ostyAmt = ostyVop.IntArgs.TryGetValue("amount", out var oa)
                            ? (oa is IntExpr.Const && oPrev is not null ? oPrev.FormatConstValue(previewMap!.HighlightCombatDiff) : FmtInt(oa, exprs, chinese))
                            : "0";
                        var inp = exprs.GetValueOrDefault(rhsCtr.Value.Name, new(rhsCtr.Value.Name, rhsCtr.Value.Name));
                        var basis = FormatScaleBasis(region, rhsCtr.Value, inp, 1, chinese, highlightKeywords);
                        var oLine = chinese
                            ? $"{G("奥斯提")}造成{ostyAmt}点伤害。\n{basis}，额外攻击1次。"
                            : $"{G("Osty")} deals {ostyAmt} damage.\nAttack 1 additional time {basis}.";
                        if (oPrev?.DynamicHits is { } oh && previewMap is { InCombat: true })
                            oLine = AppendHitsPreviewSuffix(oLine, oh, chinese);
                        sentences.Add(oLine);
                        break;
                    }
                    // Collapse AutoPlay N times cleanly
                    if (rep.Body.Operations is [AutoPlayOp { Target: null } repAuto])
                    {
                        var card = ConsumeBagText(repAuto.CardOrBag.Name);
                        sentences.Add(chinese ? $"打出{card.Zh}{times}次。" : $"Play {card.En} {times} times.");
                        break;
                    }
                    // Collapse single ChannelOrb(1) cleanly
                    if (rep.Body.Operations.Count == 1 && rep.Body.Operations[0] is ChannelOrbOp { Count: IntExpr.Const { Value: 1 } } ch)
                    {
                        var od = registry.Orbs.GetValueOrDefault(ch.OrbId);
                        sentences.Add(chinese
                            ? $"生成{times}个{G(od?.ChineseName ?? ch.OrbId)}充能球。"
                            : $"{G("Channel")} {times} {G(od?.EnglishName ?? ch.OrbId)}.");
                    }
                    else
                    {
                        var inner = JoinClauses(RenderRegion(rep.Body, exprs, chinese, highlightKeywords, previewMap), chinese);
                        sentences.Add(chinese
                            ? $"重复{times}次：{inner}"
                            : $"Repeat {times} times: {LowerFirst(inner)}");
                    }
                    break;
                }

                case ForEachOp fe:
                {
                    var items = ConsumeBagText(fe.Items.Name, "这些牌", "those cards");
                    var item = fe.Body.Parameters[0];
                    // Effects on an optional single card can name that card directly. Keep
                    // the guard if the loop also has effects independent of the item.
                    var inlineItem = !items.IsPlural && fe.Body.Operations.All(action => action switch
                    {
                        MoveCardsOp move => move.Cards == item,
                        UpgradeCardsOp upgrade => upgrade.Cards == item,
                        ModifyCardOp modify => modify.CardOrBag == item,
                        AutoPlayOp play => play.CardOrBag == item,
                        _ => false
                    });
                    var innerEnv = new Dictionary<string, ExprText>(exprs, StringComparer.Ordinal)
                    {
                        [item.Name] = inlineItem ? items : new("该牌", "that card")
                    };
                    var inner = JoinClauses(RenderRegion(fe.Body, innerEnv, chinese, highlightKeywords, previewMap), chinese);
                    if (!string.IsNullOrWhiteSpace(inner))
                    {
                        sentences.Add(inlineItem ? inner : !items.IsPlural
                            ? (chinese ? $"若存在{items.Zh}，{inner}" : $"If there is {items.En}, {LowerFirst(inner)}")
                            : (chinese ? $"逐张处理{items.Zh}：{inner}" : $"For each of {items.En}, {LowerFirst(inner)}"));
                    }
                    break;
                }

                case OnEventOp ev:
                {
                    var ed = registry.Events.GetValueOrDefault(ev.EventId);
                    var head = chinese ? (ed?.ChineseClause ?? ev.EventId) : (ed?.EnglishClause ?? ev.EventId);
                    head = HighlightQuotedLabels(head, highlightKeywords);
                    if (ev.Lifetime == EventLifetime.ThisTurn)
                    {
                        head = ev.EventId == "turn_end"
                            ? (chinese ? "在本回合结束时" : "At the end of this turn")
                            : (chinese ? $"在本回合中，{head}" : $"This turn, {LowerFirst(head)}");
                    }
                    var eventExprs = new Dictionary<string, ExprText>(exprs, StringComparer.Ordinal);
                    if (ev.StateSlots is { Count: > 0 } slots)
                    {
                        foreach (var slot in slots)
                        {
                            var initTxt = slot.InitialInt is null ? "0" : FmtInt(slot.InitialInt, eventExprs, chinese);
                            eventExprs[$"__state_{slot.Name}"] = new(initTxt, initTxt);
                        }
                    }

                    // Natural phrasing collapse: OnEvent("card_played"/"card_drawn") { CheckCard(%ev_card, pred); If(%chk) { ... } }
                    var bodyRegion = ev.Body;
                    var eventPredicateZh = "";
                    var eventCardEn = "card";
                    var eventCardsEn = "cards";
                    if (ev.Body.Operations is [CheckCardOp chk, IfOp { Else: null, Result: null } guardIf]
                        && chk.Card == ev.Body.Parameters.FirstOrDefault(p => p.Type == SsaType.CardRef)
                        && guardIf.Condition == chk.Result
                        && registry.Predicates.TryGetValue(chk.PredicateId, out var cpd)
                        && (chinese ? head.Contains("一张牌", StringComparison.Ordinal) : head.Contains("a card", StringComparison.Ordinal)))
                    {
                        var adjZh = eventPredicateZh = FormatPredicateAdjective(chk.PredicateId, cpd, true, highlightKeywords);
                        var adjEn = FormatPredicateAdjective(chk.PredicateId, cpd, false, highlightKeywords);
                        eventCardEn = CardNoun(cpd, adjEn, false, highlightKeywords);
                        eventCardsEn = CardNoun(cpd, adjEn, true, highlightKeywords);
                        head = chinese
                            ? head.Replace("一张牌", $"一张{adjZh}牌", StringComparison.Ordinal)
                            : head.Replace("a card", $"{IndefiniteArticle(eventCardEn)} {eventCardEn}", StringComparison.Ordinal);
                        bodyRegion = guardIf.Then;
                    }

                    if (ev.RequiredSelfZone is { } rz)
                    {
                        var zZh = ZoneName(rz, true);
                        var zEn = ZoneName(rz, false);
                        if (ev.EventId is "turn_start" or "turn_end" or "self_drawn" or "self_discarded" or "self_exhausted")
                            head += chinese ? $"，如果此牌在你的{zZh}中" : $", if this card is in your {zEn}";
                        else
                            head = chinese ? $"当此牌在你的{zZh}中时，{head}" : $"While this card is in your {zEn}, {LowerFirst(head)}";
                    }

                    if (ev.ExcludedSelfZone is { } excluded)
                    {
                        head = chinese
                            ? $"当此牌不在你的{ZoneName(excluded, true)}中时，{head}"
                            : $"While this card is outside your {ZoneName(excluded, false)}, {LowerFirst(head)}";
                    }

                    // Collapse Bomb-like countdown state slot into clean "At the end of N turns, ..."
                    if (ev.EventId is "turn_start" or "turn_end" && ev.RequiredSelfZone is null && ev.ExcludedSelfZone is null
                        && ev.StateSlots is [{ Name: "countdown", ResetAtTurnEnd: false } cdSlot]
                        && bodyRegion.Operations is [ReadStateOp, AddIntOp { Right: IntExpr.Const { Value: -1 } }, WriteStateOp, CompareIntOp, IfOp { Else: null } cdIf])
                    {
                        var initTurns = cdSlot.InitialInt is null ? "3" : FmtInt(cdSlot.InitialInt, eventExprs, chinese);
                        var trimmedCdOps = cdIf.Then.Operations.Count > 1 && cdIf.Then.Operations[^1] is RemoveSelfPowerOp
                            ? cdIf.Then with { Operations = [.. cdIf.Then.Operations.Take(cdIf.Then.Operations.Count - 1)] }
                            : cdIf.Then;
                        var innerCd = JoinClauses(RenderRegion(trimmedCdOps, eventExprs, chinese, highlightKeywords), chinese);
                        sentences.Add(chinese
                            ? $"在{initTurns}个回合后，{innerCd}"
                            : $"At the end of {initTurns} turns, {LowerFirst(innerCd)}");
                        break;
                    }

                    if (ev.EventId is "card_played" or "card_drawn"
                        && ev.Lifetime == EventLifetime.Combat && ev.RequiredSelfZone is null && ev.ExcludedSelfZone is null
                        && SsaEventTriggerComposer.TryMatchNextNTriggersGuard(ev, bodyRegion, out var charges, out var limitedPayload))
                    {
                        var cardPhrase = charges == 1 ? eventCardEn : eventCardsEn;
                        var countEn = charges == 1 ? "" : charges.ToString(CultureInfo.InvariantCulture) + " ";
                        var action = ev.EventId == "card_played" ? "打出" : "抽到";
                        var subject = $"The next {countEn}{cardPhrase} you {(ev.EventId == "card_played" ? "play" : "draw")}";
                        if (limitedPayload.Operations is [ReplayCardOp { ExtraTimes: IntExpr.Const { Value: 1 } } replay]
                            && ev.Body.Parameters.Contains(replay.CardOrBag))
                        {
                            sentences.Add(chinese
                                ? $"你接下来{action}的{charges}张{eventPredicateZh}牌{(charges == 1 ? "" : "各")}额外打出一次。"
                                : $"{subject} {(charges == 1 ? "is" : "are each")} played an extra time.");
                            break;
                        }
                        var effect = JoinClauses(RenderRegion(limitedPayload, eventExprs, chinese, highlightKeywords, previewMap), chinese);
                        sentences.Add(chinese
                            ? $"接下来每{action}一张{eventPredicateZh}牌，{effect}共触发{charges}次。"
                            : $"For {LowerFirst(subject)}, {LowerFirst(effect)}");
                        break;
                    }

                    // Collapse next-N-turns turns_left guard into "At the start/end of your next N turns, ..."
                    if (SsaEventTriggerComposer.TryMatchNextNTurnsGuard(ev, bodyRegion, out var nextTurns, out var ntPayload))
                    {
                        var innerNt = JoinClauses(RenderRegion(ntPayload, eventExprs, chinese, highlightKeywords), chinese);
                        var isEnd = ev.EventId == "turn_end";
                        if (nextTurns == 1)
                        {
                            sentences.Add(chinese
                                ? $"在你的下一回合{(isEnd ? "结束" : "开始")}时，{innerNt}"
                                : $"At the {(isEnd ? "end" : "start")} of your next turn, {LowerFirst(innerNt)}");
                        }
                        else
                        {
                            sentences.Add(chinese
                                ? $"在接下来的{nextTurns}个回合{(isEnd ? "结束" : "开始")}时，{innerNt}"
                                : $"At the {(isEnd ? "end" : "start")} of your next {nextTurns} turns, {LowerFirst(innerNt)}");
                        }
                        break;
                    }

                    // Collapse one-shot turn_start/turn_end RemoveSelfPowerOp into "At the start/end of your next turn"
                    if (ev.EventId is "turn_start" or "turn_end"
                        && ev.Lifetime == EventLifetime.Combat
                        && ev.RequiredSelfZone is null && ev.ExcludedSelfZone is null
                        && bodyRegion.Operations.Count > 1
                        && bodyRegion.Operations[^1] is RemoveSelfPowerOp)
                    {
                        head = ev.EventId == "turn_start"
                            ? (chinese ? "在你的下一回合开始时" : "At the start of your next turn")
                            : (chinese ? "在你的下一回合结束时" : "At the end of your next turn");
                        bodyRegion = bodyRegion with { Operations = [.. bodyRegion.Operations.Take(bodyRegion.Operations.Count - 1)] };
                    }

                    if (ev.EventId == "card_played"
                        && ev.Lifetime == EventLifetime.WhileInZone
                        && ev.RequiredSelfZone is null && ev.ExcludedSelfZone == ZoneId.Hand
                        && eventPredicateZh == "技能"
                        && bodyRegion.Operations is
                        [
                            QueryCounterOp { CounterId: "skills_played_this_turn" } count,
                            CompareIntOp { Left: IntExpr.Var positive, Op: CompareOp.GreaterThan, Right: IntExpr.Const { Value: 0 } } test,
                            IfOp { Else: null, Result: null } guard
                        ]
                        && positive.Value == count.Result && guard.Condition == test.Result
                        && guard.Then.Operations is
                        [
                            RatioScaleOp { Multiplier: 1, Divisor: > 1 } group,
                            RatioScaleOp { Divisor: 1 } product,
                            CompareIntOp { Left: IntExpr.Var total, Op: CompareOp.Equal, Right: IntExpr.Var multiple } equality,
                            IfOp { Else: null, Result: null } reward
                        ]
                        && group.Input == count.Result && product.Input == group.Result && product.Multiplier == group.Divisor
                        && total.Value == count.Result && multiple.Value == product.Result && reward.Condition == equality.Result)
                    {
                        var payoff = JoinClauses(RenderRegion(reward.Then, eventExprs, chinese, highlightKeywords, previewMap), chinese);
                        sentences.Add(chinese
                            ? $"此牌不在你的手牌中时，本回合每打出{group.Divisor}张技能牌，{payoff}"
                            : $"While this card is outside your Hand, whenever you play {group.Divisor} Skills in a turn, {LowerFirst(payoff)}");
                        break;
                    }

                    // Collapse cumulative per-N-resource threshold trigger pattern (e.g. Orbit: spend 4 Energy -> gain 1 Energy)
                    if (ev.EventId is "energy_spent" or "star_gained_or_spent"
                        && ev.Lifetime == EventLifetime.Combat && ev.RequiredSelfZone is null && ev.ExcludedSelfZone is null
                        && bodyRegion.Operations.OfType<RatioScaleOp>().FirstOrDefault(r => r.Multiplier == 1 && r.Divisor > 1) is { } stepScale
                        && bodyRegion.Operations.OfType<WriteStateOp>().Any()
                        && bodyRegion.Operations.OfType<SubIntOp>().Any()
                        && (bodyRegion.Operations.OfType<RepeatOp>().FirstOrDefault()
                            ?? bodyRegion.Operations.OfType<IfOp>().FirstOrDefault()?.Then.Operations.OfType<RepeatOp>().FirstOrDefault()) is { } repTrig)
                    {
                        foreach (var rso in bodyRegion.Operations.OfType<ReadStateOp>())
                        {
                            if (eventExprs.TryGetValue($"__state_{rso.SlotName}", out var stateTxt))
                                eventExprs[rso.Result.Name] = stateTxt;
                        }
                        var innerBody = JoinClauses(RenderRegion(repTrig.Body, eventExprs, chinese, highlightKeywords), chinese);
                        var unitZh = ev.EventId == "energy_spent" ? "点能量" : "点蓝星";
                        var verbZh = ev.EventId == "energy_spent" ? "花费" : "获得或花费";
                        var verbEn = ev.EventId == "energy_spent" ? "spend" : "gain or spend";
                        var unitEn = ev.EventId == "energy_spent" ? "Energy" : "Stars";
                        sentences.Add(chinese
                            ? $"你每{verbZh}{stepScale.Divisor}{unitZh}，就{innerBody}"
                            : $"Each time you {verbEn} a total of {stepScale.Divisor} {unitEn}, {LowerFirst(innerBody)}");
                        break;
                    }

                    // Collapse general every_n countdown-reset cadence guard across ANY event (and optional card predicate)
                    if (ev.Lifetime == EventLifetime.Combat && ev.RequiredSelfZone is null && ev.ExcludedSelfZone is null
                        && SsaEventTriggerComposer.TryMatchEveryNGuard(ev, bodyRegion, out var everyN, out var everyNPayload))
                    {
                        var payload = JoinClauses(RenderRegion(everyNPayload, eventExprs, chinese, highlightKeywords, previewMap), chinese);
                        var perTurn = ev.StateSlots![0].ResetAtTurnEnd;
                        var zhScope = perTurn ? "每回合" : "";
                        var enScope = perTurn ? " in a turn" : "";
                        var zhTrigger = ev.EventId switch
                        {
                            "card_drawn" => $"每抽到{everyN}张{eventPredicateZh}牌",
                            "card_played" => $"每打出{everyN}张{eventPredicateZh}牌",
                            _ => $"每触发{everyN}次（{head}）"
                        };
                        var enTrigger = ev.EventId switch
                        {
                            "card_drawn" => $"For every {everyN} {eventCardsEn} you draw{enScope}",
                            "card_played" => $"For every {everyN} {eventCardsEn} you play{enScope}",
                            _ => $"After every {everyN} occurrences of this trigger{enScope} ({head})"
                        };
                        sentences.Add(chinese ? $"{zhScope}{zhTrigger}，{payload}" : $"{enTrigger}, {LowerFirst(payload)}");
                        break;
                    }

                    // Collapse per-turn uses_left cap into natural "first N times each turn"
                    if (SsaEventTriggerComposer.TryMatchUsesLeftGuard(ev, bodyRegion, out var maxUsesVal, out var ulPayload))
                    {
                        var maxUses = maxUsesVal.ToString(CultureInfo.InvariantCulture);
                        var limitZh = maxUsesVal == 1 ? "每回合首次" : $"每回合前{maxUses}次";
                        var limitEn = maxUsesVal == 1 ? "The first time each turn" : $"For the first {maxUses} times each turn";
                        if (chinese)
                        {
                            head = head.Contains("每当你", StringComparison.Ordinal)
                                ? head.Replace("每当你", maxUsesVal == 1 ? "本回合首次" : $"你每回合前{maxUses}次", StringComparison.Ordinal)
                                : (head.Contains("每当", StringComparison.Ordinal)
                                    ? head.Replace("每当", limitZh, StringComparison.Ordinal)
                                    : $"{limitZh}{head}");
                        }
                        else
                        {
                            head = $"{limitEn}, {LowerFirst(head)}";
                        }
                        bodyRegion = ulPayload;
                    }

                    var body = JoinClauses(RenderRegion(bodyRegion, eventExprs, chinese, highlightKeywords, previewMap), chinese);
                    if (string.IsNullOrWhiteSpace(body))
                        break;
                    sentences.Add(chinese ? $"{head}，{body}" : $"{head}, {LowerFirst(body)}");
                    break;
                }

                case ReadStateOp rs:
                {
                    var val = exprs.GetValueOrDefault($"__state_{rs.SlotName}", new(rs.SlotName, rs.SlotName));
                    exprs[rs.Result.Name] = val;
                    break;
                }

                case WriteStateOp ws:
                {
                    var cur = exprs.GetValueOrDefault($"__state_{ws.SlotName}", new(ws.SlotName, ws.SlotName));
                    if (ws.Value is IntExpr.Var wv && FindOpByResult(region, wv.Value.Name) is AddIntOp ai)
                    {
                        if (ai.Right is IntExpr.Const { Value: < 0 } neg)
                        {
                            var abs = (-neg.Value).ToString(CultureInfo.InvariantCulture);
                            sentences.Add(chinese ? $"使该数值-{abs}（初始为{cur.Zh}）。" : $"Decrease it by {abs} (starts at {cur.En}).");
                        }
                        else
                        {
                            var dStr = FmtInt(ai.Right, exprs, chinese);
                            sentences.Add(chinese ? $"使该数值+{dStr}（初始为{cur.Zh}）。" : $"Increase it by {dStr} (starts at {cur.En}).");
                        }
                    }
                    else
                    {
                        var valStr = FmtInt(ws.Value, exprs, chinese);
                        sentences.Add(chinese ? $"将计数{ws.SlotName}设为{valStr}。" : $"Set {ws.SlotName} to {valStr}.");
                    }
                    break;
                }

                case RemoveSelfPowerOp:
                    sentences.Add(chinese ? "触发后移除此效果。" : "Remove this effect after triggering.");
                    break;

                case RequireGateOp rg:
                {
                    if (rg.Condition.Name is not ("%pre_can_energy" or "%pre_can_star" or "%pre_unplayable")
                        && exprs.TryGetValue(rg.Condition.Name, out var condTxt))
                    {
                        sentences.Add(chinese
                            ? $"只有当{condTxt.Zh}时才能打出。"
                            : $"Can only be played if {condTxt.En}.");
                    }
                    break;
                }

                case CallSnippetOp cs when registry.Snippets.TryGetValue($"{cs.Namespace}:{cs.Opcode}", out var snHandler):
                    sentences.Add(chinese
                        ? snHandler.RenderChinese(cs, registry, e => FmtInt(e, exprs, true), r => JoinClauses(RenderRegion(r, exprs, true, highlightKeywords, previewMap), true))
                        : snHandler.RenderEnglish(cs, registry, e => FmtInt(e, exprs, false), r => JoinClauses(RenderRegion(r, exprs, false, highlightKeywords, previewMap), false)));
                    break;

                case CustomOp { Namespace: "sts2", Opcode: "vanilla_dmg_op" } ostyScaled
                    when ostyScaled.SymbolArgs.GetValueOrDefault("id") == "osty_damage"
                        && ostyScaled.IntArgs.TryGetValue("amount", out var ostyExpr)
                        && ostyExpr is IntExpr.Var ova
                        && FindOpByResult(region, ova.Value.Name) is AddIntOp { Left: IntExpr.Const ostyBase, Right: IntExpr.Var oRhs }
                        && FindOpByResult(region, oRhs.Value.Name) is RatioScaleOp ostyScale:
                {
                    var oPrev = previewMap is not null && previewMap.TryGet(ostyScaled, out var opv) ? opv : null;
                    var inp = exprs.GetValueOrDefault(ostyScale.Input.Name, new(ostyScale.Input.Name, ostyScale.Input.Name));
                    var basis = FormatScaleBasis(region, ostyScale.Input, inp, ostyScale.Divisor, chinese, highlightKeywords);
                    var baseStr = oPrev is not null
                        ? oPrev.FormatConstValue(previewMap!.HighlightCombatDiff && previewMap is { InCombat: false })
                        : ostyBase.Value.ToString(CultureInfo.InvariantCulture);
                    var line = chinese
                        ? $"{G("奥斯提")}造成{baseStr}点伤害。\n{basis}，额外造成{ostyScale.Multiplier}点伤害。"
                        : $"{G("Osty")} deals {baseStr} damage.\nDeals {ostyScale.Multiplier} additional damage {basis}.";
                    sentences.Add(AppendDamagePreviewSuffix(line, oPrev, previewMap, chinese));
                    break;
                }

                case CustomOp { Namespace: "sts2", Opcode: "vanilla_dmg_op" } ostyStatScaled
                    when ostyStatScaled.SymbolArgs.GetValueOrDefault("id") == "osty_damage"
                        && ostyStatScaled.IntArgs.TryGetValue("amount", out var oStatExpr)
                        && oStatExpr is IntExpr.Var osva
                        && FindOpByResult(region, osva.Value.Name) is AddIntOp { Left: IntExpr.Const ostyStatBase, Right: IntExpr.Var oStatRhs }
                        && FindOpByResult(region, oStatRhs.Value.Name) is QueryStatOp qsOsty:
                {
                    var oPrev = previewMap is not null && previewMap.TryGet(ostyStatScaled, out var opv) ? opv : null;
                    var statTxt = exprs.GetValueOrDefault(qsOsty.Result.Name, new(qsOsty.StatId, qsOsty.StatId));
                    var baseStr = oPrev is not null
                        ? oPrev.FormatConstValue(previewMap!.HighlightCombatDiff && previewMap is { InCombat: false })
                        : ostyStatBase.Value.ToString(CultureInfo.InvariantCulture);
                    var line = chinese
                        ? $"{G("奥斯提")}造成{baseStr}点伤害（额外附加{statTxt.Zh}）。"
                        : $"{G("Osty")} deals {baseStr} damage plus {statTxt.En}.";
                    sentences.Add(AppendDamagePreviewSuffix(line, oPrev, previewMap, chinese));
                    break;
                }

                case CustomOp cu when registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var chHandler):
                {
                    if (cu.Result is { } cuRes)
                    {
                        var label = chHandler.DescribeResult(cu);
                        exprs[cuRes.Name] = label is { } text ? new(text.Zh, text.En)
                            : cuRes.Type == SsaType.Bool ? new("条件成立", "the condition is met")
                            : cuRes.Type == SsaType.CardBag ? new("被丢弃的牌", "those cards")
                            : new("所造成伤害", "damage dealt");
                    }
                    var cPrev = previewMap is not null && previewMap.TryGet(cu, out var cpv) ? cpv : null;
                    var cuConstExpr = (cu.IntArgs.TryGetValue("amount", out var cua) && cua is IntExpr.Const)
                        ? cua
                        : (cu.IntArgs.TryGetValue("damage", out var cud) && cud is IntExpr.Const ? cud : null);
                    string FmtCuInt(IntExpr e, bool zh) =>
                        cPrev is not null && ReferenceEquals(e, cuConstExpr)
                            ? cPrev.FormatConstValue(previewMap!.HighlightCombatDiff)
                            : FmtInt(e, exprs, zh);
                    var cuLine = chinese
                        ? chHandler.RenderChinese(cu, e => FmtCuInt(e, true), r => JoinClauses(RenderRegion(r, exprs, true, highlightKeywords, previewMap), true))
                        : chHandler.RenderEnglish(cu, e => FmtCuInt(e, false), r => JoinClauses(RenderRegion(r, exprs, false, highlightKeywords, previewMap), false));
                    if (cuConstExpr is null)
                        cuLine = AppendDamagePreviewSuffix(cuLine, cPrev, previewMap, chinese);
                    sentences.Add(cuLine);
                    break;
                }
            }
        }
        return sentences;
    }

    private static string AppendDamagePreviewSuffix(
        string text,
        SsaOpPreview? prev,
        SsaCardPreviewMap? map,
        bool chinese,
        bool hpLossOnly = false)
    {
        if (map is { InCombat: true } && prev?.CalculatedPreviewAmount is not null)
        {
            var calc = prev.FormatCalculatedValue(map.HighlightCombatDiff);
            if (hpLossOnly)
                return chinese ? $"{text}\n（失去{calc}点生命。）" : $"{text}\n(Loses {calc} HP.)";
            if (prev.DynamicHits is { } dynHits)
                return chinese ? $"{text}\n（造成{calc}点伤害 × {dynHits}。）" : $"{text}\n(Deals {calc} damage × {dynHits}.)";
            return chinese ? $"{text}\n（造成{calc}点伤害。）" : $"{text}\n(Deals {calc} damage.)";
        }
        if (map is { InCombat: false } && prev is { EnchantedBonusOutsideCombat: > 0 })
            return chinese ? $"{text}（附魔 +{prev.EnchantedBonusOutsideCombat}）" : $"{text} (+{prev.EnchantedBonusOutsideCombat} enchanted)";
        return text;
    }

    private static string AppendBlockPreviewSuffix(
        string text,
        SsaOpPreview? prev,
        SsaCardPreviewMap? map,
        bool chinese,
        Func<string?, string> gold)
    {
        if (map is { InCombat: true } && prev?.CalculatedPreviewAmount is not null)
        {
            var calc = prev.FormatCalculatedValue(map.HighlightCombatDiff);
            return chinese ? $"{text}\n（获得{calc}点{gold("格挡")}。）" : $"{text}\n(Gains {calc} {gold("Block")}.)";
        }
        if (map is { InCombat: false } && prev is { EnchantedBonusOutsideCombat: > 0 })
            return chinese ? $"{text}（附魔 +{prev.EnchantedBonusOutsideCombat}）" : $"{text} (+{prev.EnchantedBonusOutsideCombat} enchanted)";
        return text;
    }

    private static string AppendHitsPreviewSuffix(string text, int hits, bool chinese) =>
        chinese ? $"{text}\n（攻击{hits}次。）" : $"{text}\n(Hits {hits} times.)";

    private bool TryGetConditionalExtraCount(IfOp branch, IReadOnlyDictionary<string, ExprText> exprs, out int count)
    {
        count = 0;
        return branch.Result is { Type: SsaType.Int } && branch.Else is { } elseRegion
            && TryReadYieldedConstant(elseRegion, exprs, out var whenFalse) && whenFalse == 0
            && TryReadYieldedConstant(branch.Then, exprs, out count) && count > 0;
    }

    private bool TryReadYieldedConstant(SsaRegion region, IReadOnlyDictionary<string, ExprText> exprs, out int value)
    {
        value = 0;
        if (region.Operations.Any(op => op is not YieldOp && !op.IsPure))
            return false;
        ExprText? result = null;
        RenderRegion(region, exprs, chinese: false, onYield: text => result = text);
        return int.TryParse(result?.En, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private string FormatPredicateAdjective(string predId, CardPredicateDescriptor? pred, bool chinese, bool highlightKeywords)
    {
        var raw = chinese ? (pred?.ChineseAdjective ?? "") : (pred?.EnglishAdjective ?? "");
        if (string.IsNullOrEmpty(raw) || !highlightKeywords)
            return raw;

        if (chinese && raw.Contains('“', StringComparison.Ordinal))
            return HighlightQuotedLabels(raw, highlightKeywords: true);

        return predId switch
        {
            "wah" or "cho" or "ki" or "wah_or_cho" or "cho_or_ki" or "wah_or_ki"
                or "melody" or "shiv" or "ethereal" or "minion" or "shoot"
                or "soul" or "sadness" or "status" or "curse" or "strike"
                => Gold(raw, highlightKeywords),
            _ => raw
        };
    }

    private ExprText? TryFormatPresenceCondition(SsaRegion region, CompareIntOp comparison, bool highlight)
    {
        if (comparison.Left is not IntExpr.Var variable || comparison.Right is not IntExpr.Const threshold)
            return null;
        var positive = (comparison.Op, threshold.Value) is (CompareOp.GreaterThan, 0) or (CompareOp.GreaterOrEqual, 1);
        if (!positive && (comparison.Op, threshold.Value) != (CompareOp.Equal, 0))
            return null;

        var source = FindOpByResult(region, variable.Value.Name);
        var wording = source switch
        {
            QueryStatOp stat when registry.Stats.TryGetValue(stat.StatId, out var d)
                => positive ? d.PositiveCondition : d.ZeroCondition,
            QueryCounterOp counter when positive && registry.Counters.TryGetValue(counter.CounterId, out var d)
                => d.PositiveCondition,
            _ => null
        };
        if (wording is { } phrase)
            return new(LocalizedPhrase(phrase.Chinese, highlight), LocalizedPhrase(phrase.English, highlight));

        if (positive && source is QueryPowerOp power && power.Target is TargetExpr.PlayerSelf or TargetExpr.SelectedEnemy
            && registry.Powers.TryGetValue(power.PowerId, out var descriptor))
        {
            var zh = Gold(descriptor.ChineseName, highlight && descriptor.AutoHighlightName);
            var en = Gold(descriptor.EnglishName, highlight && descriptor.AutoHighlightName);
            var self = power.Target is TargetExpr.PlayerSelf;
            return descriptor.IsDebuff
                ? new(self ? $"你有{zh}" : $"目标有{zh}", self ? $"you have {en}" : $"the target has {en}")
                : new(self ? $"你至少有1{descriptor.ChineseUnit}{zh}" : $"目标至少有1{descriptor.ChineseUnit}{zh}",
                    self ? $"you have at least 1 {en}" : $"the target has at least 1 {en}");
        }
        if (source is CountBagOp count && FindOpByResult(region, count.Bag.Name) is FilterZoneOp filter)
        {
            var zoneZh = ZoneName(filter.Zone, true);
            var zoneEn = ZoneName(filter.Zone, false);
            if (filter.PredicateId == "any" && filter.Zone != ZoneId.AllCombatPiles)
                return positive
                    ? new($"{zoneZh}中有牌", $"your {zoneEn} contains a card")
                    : new($"{zoneZh}为空", $"your {zoneEn} is empty");
            if (registry.Predicates.TryGetValue(filter.PredicateId, out var predicate))
            {
                var adjZh = FormatPredicateAdjective(filter.PredicateId, predicate, true, highlight);
                var adjEn = FormatPredicateAdjective(filter.PredicateId, predicate, false, highlight);
                var englishCards = CardNoun(predicate, adjEn, true, highlight);
                return positive
                    ? new($"{zoneZh}中有{adjZh}牌", $"you have one or more {englishCards} in your {zoneEn}")
                    : new($"{zoneZh}中没有{adjZh}牌", $"you have no {englishCards} in your {zoneEn}");
            }
        }
        return null;
    }

    private static string LocalizedPhrase(string phrase, bool highlight) => highlight
        ? HighlightQuotedLabels(phrase, true)
        : phrase.Replace("[gold]", "", StringComparison.Ordinal).Replace("[/gold]", "", StringComparison.Ordinal);

    private static string HighlightQuotedLabels(string text, bool highlightKeywords)
    {
        if (!highlightKeywords || string.IsNullOrEmpty(text) || !text.Contains('“', StringComparison.Ordinal))
            return text;
        var sb = new System.Text.StringBuilder(text.Length + 16);
        var i = 0;
        while (i < text.Length)
        {
            var open = text.IndexOf('“', i);
            if (open < 0)
            {
                sb.Append(text, i, text.Length - i);
                break;
            }
            var close = text.IndexOf('”', open + 1);
            if (close < 0)
            {
                sb.Append(text, i, text.Length - i);
                break;
            }
            sb.Append(text, i, open - i + 1);
            var inner = text[(open + 1)..close];
            sb.Append(Gold(inner, true));
            sb.Append('”');
            i = close + 1;
        }
        return sb.ToString();
    }

    private string FormatScaleBasis(SsaRegion region, SsaValue sourceVar, ExprText fallback, int divisor, bool chinese, bool highlightKeywords = false)
    {
        var srcOp = FindOpByResult(region, sourceVar.Name);
        var scaling = srcOp switch
        {
            QueryCounterOp counter => registry.Counters.GetValueOrDefault(counter.CounterId)?.Scaling,
            QueryStatOp stat => registry.Stats.GetValueOrDefault(stat.StatId)?.Scaling,
            _ => null
        };
        if (scaling is not null)
        {
            var phrase = chinese ? scaling.Chinese : (divisor == 1 ? scaling.EnglishSingle : scaling.EnglishMultiple);
            return LocalizedPhrase(phrase.Replace("{0}", divisor.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal), highlightKeywords);
        }
        if (srcOp is QueryPowerOp qp)
        {
            var pd = registry.Powers.GetValueOrDefault(qp.PowerId);
            var hlPw = pd is null || pd.AutoHighlightName;
            var unitZh = pd?.ChineseUnit ?? "层";
            var pNameZh = hlPw ? Gold(pd?.ChineseName ?? qp.PowerId, highlightKeywords) : pd!.ChineseName;
            var pNameEn = hlPw ? Gold(pd?.EnglishName ?? qp.PowerId, highlightKeywords) : pd!.EnglishName;
            if (chinese)
                return qp.Target is TargetExpr.PlayerSelf ? $"你每有{divisor}{unitZh}{pNameZh}" : $"目标每有{divisor}{unitZh}{pNameZh}";
            return qp.Target is TargetExpr.PlayerSelf
                ? $"for every {divisor} {pNameEn} you have"
                : $"for every {divisor} {pNameEn} on the enemy";
        }
        if (srcOp is CountBagOp cb)
        {
            if (FindOpByResult(region, cb.Bag.Name) is FilterZoneOp filter)
            {
                var predicate = registry.Predicates.GetValueOrDefault(filter.PredicateId);
                var adj = FormatPredicateAdjective(filter.PredicateId, predicate, chinese, highlightKeywords);
                var zone = ZoneName(filter.Zone, chinese);
                return chinese
                    ? $"{zone}中每有{divisor}张{adj}牌"
                    : $"for {(divisor == 1 ? "each" : $"every {divisor}")} {CardNoun(predicate, adj, divisor != 1, highlightKeywords)} in your {zone}";
            }
            var bagZh = fallback.Zh.EndsWith("的数量", StringComparison.Ordinal) ? fallback.Zh[..^3] : fallback.Zh;
            var bagEn = fallback.En.StartsWith("number of ", StringComparison.Ordinal) ? fallback.En["number of ".Length..] : fallback.En;
            if (chinese)
            {
                if (FindOpByResult(region, cb.Bag.Name) is DrawCardsOp)
                    return divisor == 1 ? "本次每抽到1张牌" : $"本次每抽到{divisor}张牌";
                if (bagZh.Contains("被丢弃", StringComparison.Ordinal))
                    return divisor == 1 ? "每丢弃1张牌" : $"每丢弃{divisor}张牌";
                if (bagZh.Contains("被消耗", StringComparison.Ordinal))
                    return divisor == 1 ? $"每{Gold("消耗", highlightKeywords)}1张牌" : $"每{Gold("消耗", highlightKeywords)}{divisor}张牌";
                return divisor == 1 ? $"每有1张{bagZh}" : $"每有{divisor}张{bagZh}";
            }
            if (FindOpByResult(region, cb.Bag.Name) is DrawCardsOp)
                return divisor == 1 ? "for each card just drawn" : $"for every {divisor} cards just drawn";
            if (bagEn.Contains("discarded", StringComparison.OrdinalIgnoreCase))
                return divisor == 1 ? "for each card discarded" : $"for every {divisor} cards discarded";
            if (bagEn.Contains("exhausted", StringComparison.OrdinalIgnoreCase))
                return divisor == 1 ? $"for each card {Gold("Exhausted", highlightKeywords)}" : $"for every {divisor} cards {Gold("Exhausted", highlightKeywords)}";
            return divisor == 1 ? $"for each card in {bagEn}" : $"for every {divisor} cards in {bagEn}";
        }
        return chinese ? $"每有{divisor}点{fallback.Zh}" : $"for every {divisor} {fallback.En}";
    }

    private static bool CanRenderPerGroup(RatioScaleOp scale) =>
        scale.Divisor == 1 || scale.Multiplier == 1;

    private bool TryFormatCountBagOrScale(
        SsaRegion region,
        IntExpr expr,
        IReadOnlyDictionary<string, ExprText> exprs,
        bool chinese,
        bool highlightKeywords,
        out string basis,
        out int multiplier)
    {
        if (expr is IntExpr.Var v)
        {
            var src = FindOpByResult(region, v.Value.Name);
            if (src is CountBagOp cb)
            {
                var fb = exprs.GetValueOrDefault(cb.Result.Name, new("这些牌的数量", "number of those cards"));
                basis = FormatScaleBasis(region, cb.Result, fb, 1, chinese, highlightKeywords);
                multiplier = 1;
                return true;
            }
            if (src is RatioScaleOp rs && CanRenderPerGroup(rs))
            {
                // floor(n / d) * k is a reward of k per complete group of d.
                var groups = rs.Divisor == 1 ? FindOpByResult(region, rs.Input.Name) as RatioScaleOp : null;
                var source = groups is { Multiplier: 1 } ? groups.Input : rs.Input;
                var divisor = groups is { Multiplier: 1 } ? groups.Divisor : rs.Divisor;
                var fb = exprs.GetValueOrDefault(source.Name, new(source.Name, source.Name));
                basis = FormatScaleBasis(region, source, fb, divisor, chinese, highlightKeywords);
                multiplier = rs.Multiplier;
                return true;
            }
        }
        basis = "";
        multiplier = 1;
        return false;
    }

    private static string CardNoun(CardPredicateDescriptor? predicate, string adjective, bool plural, bool highlight)
    {
        if (predicate?.EnglishCardPhrase is { } phrase)
            return LocalizedPhrase(plural ? phrase.Plural : phrase.Singular, highlight);
        var noun = plural ? "cards" : "card";
        return adjective.Length == 0 ? noun : $"{adjective} {noun}";
    }

    private static string IndefiniteArticle(string phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase)) return "a";
        var trimmed = phrase.Replace("[gold]", "", StringComparison.Ordinal).TrimStart('"', '“', '\'');
        if (trimmed.Length == 0) return "a";
        var ch = char.ToLowerInvariant(trimmed[0]);
        return ch is 'a' or 'e' or 'i' or 'o' or 'u' ? "an" : "a";
    }

    private static SsaOp? FindOpByResult(SsaRegion region, string name) =>
        region.Operations.FirstOrDefault(op => op.DefinedValues().Any(v => v.Name == name));

    private static bool TryMatchMultiplePair(
        SsaRegion region,
        string leftVar,
        string rightVar,
        out string baseVar,
        out int divisor)
    {
        foreach (var (candidateSum, candidateBase) in new[] { (rightVar, leftVar), (leftVar, rightVar) })
        {
            if (FindOpByResult(region, candidateSum) is RatioScaleOp { Divisor: 1, Multiplier: > 1 } outer
                && FindOpByResult(region, outer.Input.Name) is RatioScaleOp { Multiplier: 1 } inner
                && inner.Divisor == outer.Multiplier
                && inner.Input.Name == candidateBase)
            {
                baseVar = candidateBase;
                divisor = inner.Divisor;
                return true;
            }
        }
        baseVar = "";
        divisor = 1;
        return false;
    }

    private static string FmtInt(IntExpr expr, IReadOnlyDictionary<string, ExprText> exprs, bool chinese) => expr switch
    {
        IntExpr.Const c => c.Value.ToString(CultureInfo.InvariantCulture),
        IntExpr.XParam x when exprs.TryGetValue($"%x_{x.ResourceId}", out var spent) => chinese ? spent.Zh : spent.En,
        IntExpr.XParam => "X",
        IntExpr.Var v => exprs.TryGetValue(v.Value.Name, out var t) ? (chinese ? t.Zh : t.En) : v.Value.Name,
        _ => "?"
    };

    private static string JoinClauses(IReadOnlyList<string> clauses, bool chinese)
    {
        if (clauses.Count == 0) return "";
        if (clauses.Count == 1) return clauses[0];
        if (chinese)
            return string.Join("，并且", clauses.Select((c, idx) => idx < clauses.Count - 1 ? c.TrimEnd('。') : c));
        return string.Join(" and ", clauses.Select((c, idx) =>
        {
            var s = idx < clauses.Count - 1 ? c.TrimEnd('.') : c;
            return idx == 0 ? s : LowerFirst(s);
        }));
    }

    private static string LowerFirst(string text) =>
        string.IsNullOrEmpty(text)
        || char.IsLower(text[0])
        || (text.Length >= 2 && char.IsUpper(text[1]))
            ? text
            : char.ToLowerInvariant(text[0]) + text[1..];

    private static string ZoneName(ZoneId zone, bool chinese) => (zone, chinese) switch
    {
        (ZoneId.Play, true) => "出牌区",
        (ZoneId.Play, false) => "play area",
        (ZoneId.Hand, true) => "手牌",
        (ZoneId.Hand, false) => "Hand",
        (ZoneId.Draw, true) => "抽牌堆",
        (ZoneId.Draw, false) => "Draw Pile",
        (ZoneId.Discard, true) => "弃牌堆",
        (ZoneId.Discard, false) => "Discard Pile",
        (ZoneId.Exhaust, true) => "消耗牌堆",
        (ZoneId.Exhaust, false) => "Exhaust Pile",
        (ZoneId.OutsideHand, true) => "手牌以外的牌堆",
        (ZoneId.OutsideHand, false) => "piles outside your Hand",
        (ZoneId.OutsideExhaust, true) => "手牌、抽牌堆、弃牌堆和打出区",
        (ZoneId.OutsideExhaust, false) => "Hand, Draw Pile, Discard Pile, and play area",
        (ZoneId.AllCombatPiles, true) => "抽牌堆、手牌和弃牌堆",
        (ZoneId.AllCombatPiles, false) => "Draw Pile, Hand, and Discard Pile",
        _ => zone.ToString()
    };

    private static string KeywordText(CardKeyword kw, bool chinese, bool highlightKeywords = false)
    {
        var label = (kw, chinese) switch
        {
            (CardKeyword.Innate, true) => "固有",
            (CardKeyword.Innate, false) => "Innate",
            (CardKeyword.Retain, true) => "保留",
            (CardKeyword.Retain, false) => "Retain",
            (CardKeyword.Ethereal, true) => "虚无",
            (CardKeyword.Ethereal, false) => "Ethereal",
            (CardKeyword.Exhaust, true) => "消耗",
            (CardKeyword.Exhaust, false) => "Exhaust",
            (CardKeyword.Sly, true) => "奇巧",
            (CardKeyword.Sly, false) => "Sly",
            (CardKeyword.Unplayable, true) => "不能被打出",
            (CardKeyword.Unplayable, false) => "Unplayable",
            (CardKeyword.Eternal, true) => "永恒",
            (CardKeyword.Eternal, false) => "Eternal",
            _ => kw.ToString()
        };
        return Gold(label, highlightKeywords) + (chinese ? "。" : ".");
    }
}
