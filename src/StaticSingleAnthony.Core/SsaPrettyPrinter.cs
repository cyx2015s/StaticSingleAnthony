using System.Globalization;
using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>
/// AST/SSA pretty-printer with pure-expression inlining.
/// Eliminates legacy dummy-0-damage anchors and post-hoc regex sentence rewriting.
/// </summary>
public sealed class SsaPrettyPrinter(SsaExtensionRegistry registry)
{
    private sealed record ExprText(string Zh, string En, bool IsPlural = false);

    public string RenderChinese(SsaCard card, bool includeBuiltInKeywords = true) =>
        RenderCard(card, chinese: true, includeBuiltInKeywords);

    public string RenderEnglish(SsaCard card, bool includeBuiltInKeywords = true) =>
        RenderCard(card, chinese: false, includeBuiltInKeywords);

    private string RenderCard(SsaCard card, bool chinese, bool includeBuiltInKeywords = true)
    {
        var env = new Dictionary<string, ExprText>(StringComparer.Ordinal)
        {
            ["%self"] = new("此牌", "this card"),
            ["%x_energy"] = new("X", "X"),
            ["%x_star"] = new("X", "X"),
        };

        if (card.Shell.PrePlayCosts is { } prePlayCosts)
        {
            foreach (var p in prePlayCosts)
            {
                var rd = registry.Resources.GetValueOrDefault(p.ResourceId);
                var rZh = rd?.ChineseName ?? p.ResourceId;
                var rEn = rd?.EnglishName ?? p.ResourceId;
                if (!string.IsNullOrEmpty(p.BoundActivatedVar))
                {
                    var txtZh = p.Kind == PrePlayCostKind.SpendAllX
                        ? $"消耗所有{rZh}"
                        : $"触发{p.Id}({p.FixedAmount}{rZh})";
                    var txtEn = p.Kind == PrePlayCostKind.SpendAllX
                        ? $"spend all {rEn}"
                        : $"{p.Id}({p.FixedAmount} {rEn})";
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
                    lines.Add(KeywordText(kw, chinese));
            }
        }
        foreach (var ck in card.Shell.CustomKeywords)
        {
            if (registry.CustomKeywords.TryGetValue(ck, out var ckd))
                lines.Add((chinese ? ckd.ChineseName : ckd.EnglishName) + (chinese ? "。" : "."));
        }

        lines.AddRange(RenderPreludeExtraGuards(card.Prelude, env, chinese));
        if (card.Passives.Operations.Count > 0)
            lines.AddRange(RenderRegion(card.Passives, env, chinese));
        lines.AddRange(RenderRegion(card.Body, env, chinese));

        if (includeBuiltInKeywords)
        {
            if (card.Shell.Keywords.Contains(CardKeyword.Exhaust))
                lines.Add(KeywordText(CardKeyword.Exhaust, chinese));
            if (card.Shell.Keywords.Contains(CardKeyword.Eternal))
                lines.Add(KeywordText(CardKeyword.Eternal, chinese));
        }

        return string.Join("\n", lines);
    }

    private IReadOnlyList<string> RenderPreludeExtraGuards(
        SsaRegion prelude,
        IReadOnlyDictionary<string, ExprText> outerExprs,
        bool chinese)
    {
        var guardIndices = new HashSet<int>();
        for (var i = 0; i < prelude.Operations.Count; i++)
        {
            if (prelude.Operations[i] is RequireGateOp rg
                && rg.Condition.Name is not ("%pre_can_energy" or "%pre_can_star" or "%pre_unplayable"))
            {
                guardIndices.Add(i);
            }
        }
        if (guardIndices.Count == 0) return [];
        // Render only non-standard Prelude preconditions (e.g. Grand Finale draw-pile-empty check);
        // standard Cost A energy / Unplayable gates belong to the card frame orb & keyword line.
        var nonStandard = prelude with
        {
            Operations = prelude.Operations
                .Where(op => op is not IfOp)
                .ToArray()
        };
        return RenderRegion(nonStandard, outerExprs, chinese);
    }

    private IReadOnlyList<string> RenderRegion(
        SsaRegion region,
        IReadOnlyDictionary<string, ExprText> outerExprs,
        bool chinese)
    {
        var exprs = new Dictionary<string, ExprText>(outerExprs, StringComparer.Ordinal);
        foreach (var p in region.Parameters)
        {
            if (!exprs.ContainsKey(p.Name))
                exprs[p.Name] = new ExprText("该牌", "that card");
        }

        var sentences = new List<string>();
        for (var i = 0; i < region.Operations.Count; i++)
        {
            var op = region.Operations[i];
            switch (op)
            {
                case QueryStatOp q:
                    exprs[q.Result.Name] = q.StatId switch
                    {
                        "block" => new("当前格挡", "your current Block"),
                        "base_damage" => new("那张牌的基础伤害", "that card's base damage"),
                        "hand_space" => new("手牌空余数量", "your Hand space"),
                        "orb_count" => new("充能球数量", "your Orb count"),
                        "unique_orb_count" => new("不同种类充能球数量", "unique Orbs you have"),
                        _ => new(q.StatId, q.StatId)
                    };
                    break;

                case QueryResourceOp q:
                {
                    var rd = registry.Resources.GetValueOrDefault(q.ResourceId);
                    exprs[q.Result.Name] = new(rd?.ChineseName ?? q.ResourceId, rd?.EnglishName ?? q.ResourceId);
                    break;
                }

                case QueryPowerOp qp:
                {
                    var pd = registry.Powers.GetValueOrDefault(qp.PowerId);
                    var ownerZh = qp.Target is TargetExpr.PlayerSelf ? "你的" : "目标的";
                    var ownerEn = qp.Target is TargetExpr.PlayerSelf ? "your " : "enemy's ";
                    exprs[qp.Result.Name] = new($"{ownerZh}{pd?.ChineseName ?? qp.PowerId}层数", $"{ownerEn}{pd?.EnglishName ?? qp.PowerId}");
                    break;
                }

                case QueryCounterOp qc:
                {
                    var cd = registry.Counters.GetValueOrDefault(qc.CounterId);
                    exprs[qc.Result.Name] = new(cd?.ChineseName ?? qc.CounterId, cd?.EnglishName ?? qc.CounterId);
                    break;
                }

                case AddIntOp ai:
                {
                    var lZh = FmtInt(ai.Left, exprs, true);
                    var rZh = FmtInt(ai.Right, exprs, true);
                    var lEn = FmtInt(ai.Left, exprs, false);
                    var rEn = FmtInt(ai.Right, exprs, false);
                    exprs[ai.Result.Name] = new($"{lZh}（+{rZh}）", $"{lEn} (+{rEn})");
                    break;
                }

                case RatioScaleOp r:
                {
                    var input = exprs.GetValueOrDefault(r.Input.Name, new(r.Input.Name, r.Input.Name));
                    exprs[r.Result.Name] = new(
                        $"每有{r.Divisor}点{input.Zh}的{r.Multiplier}倍",
                        $"{r.Multiplier} per {r.Divisor} {input.En}");
                    // Attach clean ratio metadata in expr string if simple multiplier
                    if (r.Multiplier == 1)
                        exprs[r.Result.Name] = new($"每有{r.Divisor}点{input.Zh}", $"1 per {r.Divisor} {input.En}");
                    break;
                }

                case HasOrbOp h:
                {
                    var orb = registry.Orbs.GetValueOrDefault(h.OrbId);
                    exprs[h.Result.Name] = new(
                        $"你有{orb?.ChineseName ?? h.OrbId}充能球",
                        $"you have {orb?.EnglishName ?? h.OrbId}");
                    break;
                }

                case CompareIntOp c:
                {
                    if (c.Left is IntExpr.Var lfv
                        && region.Operations.OfType<DealDamageOp>().Any(d => d.FatalCountResult?.Name == lfv.Value.Name)
                        && c.Op == CompareOp.GreaterThan && c.Right is IntExpr.Const { Value: 0 })
                    {
                        exprs[c.Result.Name] = new("致命", "Fatal");
                        break;
                    }
                    if (c.Left is IntExpr.Var limp
                        && FindOpByResult(region, limp.Value.Name) is QueryPowerOp { PowerId: "impaled" }
                        && c.Op == CompareOp.GreaterThan && c.Right is IntExpr.Const { Value: 0 })
                    {
                        exprs[c.Result.Name] = new("目标处于穿刺状态", "the enemy is Impaled");
                        break;
                    }
                    var l = FmtInt(c.Left, exprs, chinese);
                    var r = FmtInt(c.Right, exprs, chinese);
                    var (opZh, opEn) = c.Op switch
                    {
                        CompareOp.GreaterThan => ("大于", "more than"),
                        CompareOp.GreaterOrEqual => ("不小于", "at least"),
                        CompareOp.LessThan => ("小于", "fewer than"),
                        CompareOp.LessOrEqual => ("不大于", "at most"),
                        _ => ("等于", "equal to")
                    };
                    exprs[c.Result.Name] = new($"{l}{opZh}{r}", $"{l} is {opEn} {r}");
                    break;
                }

                case FilterZoneOp f:
                {
                    var zZh = ZoneName(f.Zone, true);
                    var zEn = ZoneName(f.Zone, false);
                    var pred = registry.Predicates.GetValueOrDefault(f.PredicateId);
                    var adjZh = pred?.ChineseAdjective ?? f.PredicateId;
                    var adjEn = pred?.EnglishAdjective ?? f.PredicateId;
                    exprs[f.Result.Name] = new(
                        string.IsNullOrEmpty(adjZh) ? $"{zZh}中的所有牌" : $"{zZh}中所有{adjZh}牌",
                        string.IsNullOrEmpty(adjEn) ? $"all cards in your {zEn}" : $"all {adjEn} cards in your {zEn}",
                        IsPlural: true);
                    break;
                }

                case SelectCardsOp s:
                {
                    var zZh = ZoneName(s.Zone, true);
                    var zEn = ZoneName(s.Zone, false);
                    var pred = registry.Predicates.GetValueOrDefault(s.PredicateId);
                    var adjZh = pred?.ChineseAdjective ?? "";
                    var adjEn = pred?.EnglishAdjective ?? "";
                    var cnt = FmtInt(s.Count, exprs, chinese);
                    if (s.Mode == SelectionMode.All)
                    {
                        exprs[s.Result.Name] = new(
                            string.IsNullOrEmpty(adjZh) ? $"{zZh}中的所有牌" : $"{zZh}中的所有{adjZh}牌",
                            string.IsNullOrEmpty(adjEn) ? $"ALL cards in your {zEn}" : $"ALL {adjEn} cards in your {zEn}",
                            IsPlural: true);
                    }
                    else
                    {
                        var upToZh = s.Mode == SelectionMode.UpTo ? "至多" : "";
                        var upToEn = s.Mode == SelectionMode.UpTo ? "up to " : "";
                        var isPl = s.Count is not IntExpr.Const { Value: 1 };
                        exprs[s.Result.Name] = new(
                            $"{zZh}中的{upToZh}{cnt}张{adjZh}牌",
                            $"{upToEn}{cnt} {(string.IsNullOrEmpty(adjEn) ? "" : adjEn + " ")}{(isPl ? "cards" : "card")} in your {zEn}",
                            IsPlural: isPl);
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
                    var isPl = pz.Count is not IntExpr.Const { Value: 1 };
                    exprs[pz.Result.Name] = new($"{zZh}{edgeZh}的{cnt}张牌", $"the {edgeEn}{cnt} {(isPl ? "cards" : "card")} of your {zEn}", isPl);
                    break;
                }

                case SampleZoneOp sz:
                {
                    var zZh = ZoneName(sz.Zone, true);
                    var zEn = ZoneName(sz.Zone, false);
                    var pred = registry.Predicates.GetValueOrDefault(sz.PredicateId);
                    var adjZh = pred?.ChineseAdjective ?? "";
                    var adjEn = pred?.EnglishAdjective ?? "";
                    var cnt = FmtInt(sz.Count, exprs, chinese);
                    var isPl = sz.Count is not IntExpr.Const { Value: 1 };
                    exprs[sz.Result.Name] = new(
                        $"{zZh}中随机{cnt}张{adjZh}牌",
                        $"{cnt} random {(string.IsNullOrEmpty(adjEn) ? "" : adjEn + " ")}{(isPl ? "cards" : "card")} in your {zEn}",
                        isPl);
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
                    var isPl = sp.Count is not IntExpr.Const { Value: 1 };
                    var pred = registry.Predicates.GetValueOrDefault(sp.PredicateId);
                    var adjZh = string.IsNullOrEmpty(pred?.ChineseAdjective) ? "" : pred.ChineseAdjective;
                    var adjEn = string.IsNullOrEmpty(pred?.EnglishAdjective) ? "" : pred.EnglishAdjective + " ";
                    var pZh = sp.PoolId switch
                    {
                        "colorless_pool" => $"随机无色{adjZh}牌",
                        "current_character_pool" => $"随机{adjZh}牌",
                        _ => $"随机{adjZh}牌"
                    };
                    var pEn = sp.PoolId switch
                    {
                        "colorless_pool" => isPl ? $"random Colorless {adjEn}cards" : $"random Colorless {adjEn}card",
                        _ => isPl ? $"random {adjEn}cards" : $"random {adjEn}card"
                    };
                    exprs[sp.Result.Name] = new($"{cnt}张{pZh}", $"{cnt} {pEn}", IsPlural: isPl);
                    break;
                }

                case CheckCardOp chk:
                {
                    var cTxt = exprs.GetValueOrDefault(chk.Card.Name, new("该牌", "that card"));
                    var pred = registry.Predicates.GetValueOrDefault(chk.PredicateId);
                    var adjZh = pred?.ChineseAdjective ?? chk.PredicateId;
                    var adjEn = pred?.EnglishAdjective ?? chk.PredicateId;
                    exprs[chk.Result.Name] = new(
                        $"{cTxt.Zh}是{adjZh}牌",
                        $"{cTxt.En} is a{(string.IsNullOrEmpty(adjEn) ? "" : " " + adjEn)} card");
                    break;
                }

                case InstantiateTokenOp tk:
                {
                    var cnt = FmtInt(tk.Count, exprs, chinese);
                    var isPl = tk.Count is not IntExpr.Const { Value: 1 };
                    var td = registry.Tokens.GetValueOrDefault(tk.TokenId);
                    var ed = tk.EnchantId is null ? null : registry.Enchants.GetValueOrDefault(tk.EnchantId);
                    var plus = tk.Upgraded ? "+" : "";
                    var zhName = $"{ed?.ChinesePrefix ?? ""}{td?.ChineseName ?? tk.TokenId}{plus}";
                    var enBase = isPl ? (td?.EnglishPlural ?? tk.TokenId) : (td?.EnglishSingular ?? tk.TokenId);
                    var enName = $"{(ed is null ? "" : ed.EnglishPrefix + " ")}{enBase}{plus}";

                    if (tk.Count is IntExpr.Var hv
                        && FindOpByResult(region, hv.Value.Name) is QueryStatOp { StatId: "hand_space" }
                        && i + 1 < region.Operations.Count
                        && region.Operations[i + 1] is MoveCardsOp mvFill
                        && mvFill.Cards.Name == tk.Result.Name
                        && mvFill.Destination == ZoneId.Hand)
                    {
                        sentences.Add(chinese
                            ? $"将{zhName}加入你的手牌，直到手牌已满。"
                            : $"Add {td?.EnglishPlural ?? enName} into your Hand until your Hand is full.");
                        i++;
                        break;
                    }

                    exprs[tk.Result.Name] = new($"{cnt}张{zhName}", $"{cnt} {enName}", IsPlural: isPl);
                    break;
                }

                case CloneCardOp cl:
                {
                    var src = exprs.GetValueOrDefault(cl.SourceCardOrBag.Name, new("该牌", "that card"));
                    var cnt = FmtInt(cl.Copies, exprs, chinese);
                    var isPl = cl.Copies is not IntExpr.Const { Value: 1 };
                    exprs[cl.Result.Name] = new(
                        $"{src.Zh}的{cnt}张复制品",
                        isPl ? $"{cnt} copies of {src.En}" : $"a copy of {src.En}",
                        IsPlural: isPl);
                    break;
                }

                case DealDamageOp d:
                {
                    // Check if Amount came directly from a RatioScaleOp (special readable phrasing)
                    if (d.Amount is IntExpr.Var dv && FindOpByResult(region, dv.Value.Name) is RatioScaleOp rScale)
                    {
                        var inp = exprs.GetValueOrDefault(rScale.Input.Name, new(rScale.Input.Name, rScale.Input.Name));
                        var tZh = d.Target is TargetExpr.AllEnemies ? "对所有敌人" : "";
                        var tEn = d.Target is TargetExpr.AllEnemies ? " to ALL enemies" : "";
                        sentences.Add(chinese
                            ? $"每有{rScale.Divisor}点{inp.Zh}，{tZh}造成{rScale.Multiplier}点伤害。"
                            : $"Deal {rScale.Multiplier} damage{tEn} for every {rScale.Divisor} {inp.En}.");
                        break;
                    }
                    var amtStr = FmtInt(d.Amount, exprs, chinese);
                    var hitsStr = d.Hits is IntExpr.Const { Value: 1 } ? "" : FmtInt(d.Hits, exprs, chinese);
                    var tgtZh = d.Target switch
                    {
                        TargetExpr.AllEnemies => "对所有敌人",
                        TargetExpr.RandomEnemy => "随机对敌人",
                        _ => ""
                    };
                    var tgtEn = d.Target switch
                    {
                        TargetExpr.AllEnemies => " to ALL enemies",
                        TargetExpr.RandomEnemy => " to a random enemy",
                        _ => ""
                    };
                    var isExprAmt = d.Amount is IntExpr.Var v && FindOpByResult(region, v.Value.Name) is QueryStatOp;
                    if (chinese)
                    {
                        var valZh = isExprAmt ? $"等同于{amtStr}的" : $"{amtStr}点";
                        var hitZh = string.IsNullOrEmpty(hitsStr) ? "" : $"{hitsStr}次";
                        sentences.Add($"{tgtZh}造成{valZh}伤害{hitZh}。");
                    }
                    else
                    {
                        var valEn = isExprAmt ? $"damage equal to {amtStr}" : $"{amtStr} damage";
                        var hitEn = string.IsNullOrEmpty(hitsStr) ? "" : $" {hitsStr} times";
                        sentences.Add($"Deal {valEn}{tgtEn}{hitEn}.");
                    }
                    break;
                }

                case GainBlockOp b:
                {
                    if (b.Amount is IntExpr.Var bv && FindOpByResult(region, bv.Value.Name) is RatioScaleOp rScale)
                    {
                        var inp = exprs.GetValueOrDefault(rScale.Input.Name, new(rScale.Input.Name, rScale.Input.Name));
                        sentences.Add(chinese
                            ? $"每有{rScale.Divisor}点{inp.Zh}，获得{rScale.Multiplier}点格挡。"
                            : $"Gain {rScale.Multiplier} Block for every {rScale.Divisor} {inp.En}.");
                        break;
                    }
                    var amt = FmtInt(b.Amount, exprs, chinese);
                    sentences.Add(chinese ? $"获得{amt}点格挡。" : $"Gain {amt} Block.");
                    break;
                }

                case DrawCardsOp dr:
                {
                    if (dr.Count is IntExpr.Var dvc && FindOpByResult(region, dvc.Value.Name) is CountBagOp)
                    {
                        sentences.Add(chinese ? "抽相同数量的牌。" : "Draw that many cards.");
                        break;
                    }
                    var cnt = FmtInt(dr.Count, exprs, chinese);
                    var pl = dr.Count is not IntExpr.Const { Value: 1 };
                    sentences.Add(chinese ? $"抽{cnt}张牌。" : $"Draw {cnt} {(pl ? "cards" : "card")}.");
                    break;
                }

                case DrawUntilOp du:
                {
                    var pred = registry.Predicates.GetValueOrDefault(du.PredicateId);
                    var adjZh = pred?.ChineseAdjective ?? du.PredicateId;
                    var adjEn = pred?.EnglishAdjective ?? du.PredicateId;
                    sentences.Add(chinese ? $"抽牌直到抽到一张{adjZh}牌。" : $"Draw cards until you draw a {adjEn} card.");
                    break;
                }

                case DiscardCardsOp di:
                {
                    var card = exprs.GetValueOrDefault(di.Cards.Name, new("该牌", "that card"));
                    sentences.Add(chinese ? $"丢弃{card.Zh}。" : $"Discard {card.En}.");
                    break;
                }

                case ExhaustCardsOp ex:
                {
                    var card = exprs.GetValueOrDefault(ex.Cards.Name, new("该牌", "that card"));
                    // If next op is ForEach(%exhausted), combine cleanly as "消耗...，每张牌，..."
                    if (ex.ExhaustedResult is not null && i + 1 < region.Operations.Count
                        && region.Operations[i + 1] is ForEachOp fe && fe.Items.Name == ex.ExhaustedResult.Name)
                    {
                        var innerEnv = new Dictionary<string, ExprText>(exprs, StringComparer.Ordinal)
                        {
                            [fe.Body.Parameters[0].Name] = new("该牌", "each")
                        };
                        var inner = JoinClauses(RenderRegion(fe.Body, innerEnv, chinese), chinese);
                        sentences.Add(chinese
                            ? $"消耗{card.Zh}，每消耗一张，{inner}"
                            : $"Exhaust {card.En}; for each card exhausted, {LowerFirst(inner)}");
                        i++;
                        break;
                    }
                    sentences.Add(chinese ? $"消耗{card.Zh}。" : $"Exhaust {card.En}.");
                    break;
                }

                case MoveCardsOp mv:
                {
                    var card = exprs.GetValueOrDefault(mv.Cards.Name, new("该牌", "that card"));
                    var dstZh = ZoneName(mv.Destination, true);
                    var dstEn = ZoneName(mv.Destination, false);
                    var srcZh = mv.ExplicitSource is { } src ? $"从{ZoneName(src, true)}" : "";
                    var verbZh = mv.ExplicitSource is null ? "加入" : "放入";
                    var verbEn = mv.ExplicitSource is null ? "Add" : "Put";
                    var prepEn = mv.Destination == ZoneId.Hand ? "into" : "into";
                    sentences.Add(chinese
                        ? $"将{card.Zh}{srcZh}{verbZh}{dstZh}。"
                        : $"{verbEn} {card.En} {prepEn} your {dstEn}.");
                    break;
                }

                case UpgradeCardsOp up:
                {
                    var card = exprs.GetValueOrDefault(up.Cards.Name, new("该牌", "that card"));
                    sentences.Add(chinese ? $"升级{card.Zh}。" : $"Upgrade {card.En}.");
                    break;
                }

                case TransformCardsOp tc:
                {
                    var card = exprs.GetValueOrDefault(tc.Cards.Name, new("该牌", "that card"));
                    var td = registry.Tokens.GetValueOrDefault(tc.TokenId);
                    var tokZh = td?.ChineseName ?? tc.TokenId;
                    var tokEn = td?.EnglishSingular ?? tc.TokenId;
                    sentences.Add(chinese ? $"将{card.Zh}转化为{tokZh}。" : $"Transform {card.En} into {tokEn}.");
                    break;
                }

                case ModifyCardOp mc:
                {
                    var card = exprs.GetValueOrDefault(mc.CardOrBag.Name, new("此牌", "this card"));
                    var amt = FmtInt(mc.Amount, exprs, chinese);
                    var scopeZh = mc.Lifetime == CardModLifetime.ThisTurn ? "本回合" : "本场战斗";
                    var scopeEn = mc.Lifetime == CardModLifetime.ThisTurn ? "this turn" : "this combat";
                    sentences.Add(mc.Kind switch
                    {
                        CardModKind.SetCost => chinese ? $"{scopeZh}{card.Zh}的耗能变为{amt}。" : $"{card.En} costs {amt} {scopeEn}.",
                        CardModKind.CostDelta when mc.Amount is IntExpr.Const { Value: > 0 } pos =>
                            chinese ? $"{scopeZh}{card.Zh}的耗能+{pos.Value}。" : $"Increase {card.En} cost by {pos.Value} {scopeEn}.",
                        CardModKind.CostDelta when mc.Amount is IntExpr.Const { Value: < 0 } neg =>
                            chinese ? $"{scopeZh}{card.Zh}的耗能-{(-neg.Value)}。" : $"Reduce {card.En} cost by {(-neg.Value)} {scopeEn}.",
                        CardModKind.CostDelta => chinese ? $"{scopeZh}{card.Zh}的耗能变化{amt}。" : $"Modify {card.En} cost by {amt} {scopeEn}.",
                        CardModKind.DamageDelta => chinese ? $"{scopeZh}{card.Zh}伤害+{amt}。" : $"Increase {card.En} damage by {amt} {scopeEn}.",
                        CardModKind.BlockDelta => chinese ? $"{scopeZh}{card.Zh}格挡+{amt}。" : $"Increase {card.En} Block by {amt} {scopeEn}.",
                        CardModKind.AddEthereal => chinese ? $"{scopeZh}使{card.Zh}获得虚无。" : $"{card.En} gains Ethereal {scopeEn}.",
                        _ => $"{mc.Kind} {amt}"
                    });
                    break;
                }

                case ModifyPowerOp pw:
                {
                    var pd = registry.Powers.GetValueOrDefault(pw.PowerId);
                    var amt = FmtInt(pw.Amount, exprs, chinese);
                    var nameZh = pd?.ChineseName ?? pw.PowerId;
                    var nameEn = pd?.EnglishName ?? pw.PowerId;
                    var unitZh = pd?.ChineseUnit ?? "层";
                    if (pw.Target is TargetExpr.PlayerSelf && pw.PowerId is "energy_next_turn" or "draw_next_turn" or "block_next_turn")
                    {
                        var plural = amt != "1";
                        sentences.Add(pw.PowerId switch
                        {
                            "energy_next_turn" => chinese ? $"下回合获得{amt}点能量。" : $"Gain {amt} Energy next turn.",
                            "draw_next_turn" => chinese ? $"下回合多抽{amt}张牌。" : $"Draw {amt} additional {(plural ? "cards" : "card")} next turn.",
                            "block_next_turn" => chinese ? $"下回合获得{amt}点格挡。" : $"Next turn, gain {amt} Block.",
                            _ => chinese ? $"获得{amt}{unitZh}{nameZh}。" : $"Gain {amt} {nameEn}."
                        });
                        break;
                    }
                    if (pw.Target is TargetExpr.PlayerSelf)
                        sentences.Add(chinese ? $"获得{amt}{unitZh}{nameZh}。" : $"Gain {amt} {nameEn}.");
                    else if (pw.Target is TargetExpr.AllEnemies)
                        sentences.Add(chinese ? $"给予所有敌人{amt}{unitZh}{nameZh}。" : $"Apply {amt} {nameEn} to ALL enemies.");
                    else
                        sentences.Add(chinese ? $"给予{amt}{unitZh}{nameZh}。" : $"Apply {amt} {nameEn}.");
                    break;
                }

                case GainResourceOp gr:
                {
                    var rd = registry.Resources.GetValueOrDefault(gr.ResourceId);
                    var amt = FmtInt(gr.Amount, exprs, chinese);
                    if (gr.ResourceId == "osty_summon")
                    {
                        sentences.Add(chinese ? $"召唤{amt}点奥斯提。" : $"Summon {amt} Osty.");
                        break;
                    }
                    if (gr.ResourceId == "orb_slot")
                    {
                        sentences.Add(chinese
                            ? $"获得{amt}个充能球栏位。"
                            : $"Gain {amt} Orb {(amt == "1" ? "Slot" : "Slots")}.");
                        break;
                    }
                    if (gr.ResourceId == "forge")
                    {
                        sentences.Add(chinese ? $"铸造{amt}。" : $"Forge {amt}.");
                        break;
                    }
                    sentences.Add(chinese
                        ? $"获得{amt}点{rd?.ChineseName ?? gr.ResourceId}。"
                        : $"Gain {amt} {rd?.EnglishName ?? gr.ResourceId}.");
                    break;
                }

                case SpendResourceOp sr:
                {
                    var rd = registry.Resources.GetValueOrDefault(sr.ResourceId);
                    var amt = FmtInt(sr.Amount, exprs, chinese);
                    var isHp = sr.ResourceId == "hp" && !sr.OptionalGate;
                    var verbZh = isHp ? "失去" : (sr.OptionalGate ? "支付" : "消耗");
                    var verbEn = isHp ? "Lose" : (sr.OptionalGate ? "Pay" : "Spend");
                    sentences.Add(chinese
                        ? $"{verbZh}{amt}点{rd?.ChineseName ?? sr.ResourceId}。"
                        : $"{verbEn} {amt} {rd?.EnglishName ?? sr.ResourceId}.");
                    break;
                }

                case TrySpendResourceOp tsr:
                {
                    var rd = registry.Resources.GetValueOrDefault(tsr.ResourceId);
                    var amt = FmtInt(tsr.Amount, exprs, chinese);
                    exprs[tsr.ActivatedResult.Name] = new(
                        $"消耗{amt}点{rd?.ChineseName ?? tsr.ResourceId}",
                        $"you spend {amt} {rd?.EnglishName ?? tsr.ResourceId}");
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
                    exprs[bc.Result.Name] = new(bc.Value ? "条件成立" : "条件不成立", bc.Value ? "true" : "false");
                    break;

                case BoolCombineOp bco:
                {
                    var l = exprs.GetValueOrDefault(bco.Left.Name, new(bco.Left.Name, bco.Left.Name));
                    var r = bco.Right is null ? new("", "") : exprs.GetValueOrDefault(bco.Right.Name, new(bco.Right.Name, bco.Right.Name));
                    exprs[bco.Result.Name] = bco.Kind switch
                    {
                        BoolOpKind.And => new($"{l.Zh}且{r.Zh}", $"{l.En} and {r.En}"),
                        BoolOpKind.Or => new($"{l.Zh}或{r.Zh}", $"{l.En} or {r.En}"),
                        BoolOpKind.Not => new($"并非{l.Zh}", $"not {l.En}"),
                        _ => l
                    };
                    break;
                }

                case ChannelOrbOp ch:
                {
                    var od = registry.Orbs.GetValueOrDefault(ch.OrbId);
                    var cnt = FmtInt(ch.Count, exprs, chinese);
                    sentences.Add(chinese
                        ? $"生成{cnt}个{od?.ChineseName ?? ch.OrbId}充能球。"
                        : $"Channel {cnt} {od?.EnglishName ?? ch.OrbId}.");
                    break;
                }

                case AutoPlayOp au:
                {
                    var card = exprs.GetValueOrDefault(au.CardOrBag.Name, new("该牌", "that card"));
                    sentences.Add(chinese ? $"打出{card.Zh}。" : $"Play {card.En}.");
                    break;
                }

                case ReplayCardOp rc:
                {
                    var card = exprs.GetValueOrDefault(rc.CardOrBag.Name, new("该牌", "that card"));
                    var cnt = FmtInt(rc.ExtraTimes, exprs, chinese);
                    sentences.Add(chinese ? $"使{card.Zh}额外打出{cnt}次。" : $"Replay {card.En} {cnt} extra time(s).");
                    break;
                }

                case ApplyRuleOp ar:
                {
                    if (registry.Rules.TryGetValue(ar.RuleId, out var rule))
                    {
                        var amt = ar.Amount is null ? "" : FmtInt(ar.Amount, exprs, chinese);
                        sentences.Add(string.Format(CultureInfo.InvariantCulture,
                            chinese ? rule.ChineseTemplate : rule.EnglishTemplate, amt));
                    }
                    break;
                }

                case ModifyCardCostRuleOp mcRule:
                {
                    var cost = FmtInt(mcRule.NewCost, exprs, chinese);
                    var pred = registry.Predicates.GetValueOrDefault(mcRule.PredicateId);
                    var adjZh = string.IsNullOrEmpty(pred?.ChineseAdjective) ? "" : pred.ChineseAdjective;
                    var adjEn = string.IsNullOrEmpty(pred?.EnglishAdjective) ? "" : pred.EnglishAdjective + " ";
                    var scopeZh = mcRule.Lifetime == EventLifetime.ThisTurn ? "本回合" : "";
                    var scopeEn = mcRule.Lifetime == EventLifetime.ThisTurn ? " this turn" : "";
                    if (mcRule.MaxCount is not null)
                    {
                        var max = FmtInt(mcRule.MaxCount, exprs, chinese);
                        sentences.Add(chinese
                            ? $"{scopeZh}你打出的下{max}张{adjZh}牌耗能变为{cost}。"
                            : $"Your next {max} {adjEn}{(max == "1" ? "card" : "cards")} cost {cost}{scopeEn}.");
                    }
                    else
                    {
                        sentences.Add(chinese
                            ? $"{scopeZh}{adjZh}牌的耗能变为{cost}。"
                            : $"{(string.IsNullOrEmpty(adjEn) ? "All " : adjEn)}cards cost {cost}{scopeEn}.");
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
                    var condZh = dmgRule.ActorConditionId == "any"
                        ? (dmgRule.Side == DamageSide.Incoming ? "敌人" : "所有敌人")
                        : $"拥有{condPow?.ChineseName ?? dmgRule.ActorConditionId}状态的敌人";
                    var condEn = dmgRule.ActorConditionId == "any"
                        ? (dmgRule.Side == DamageSide.Incoming ? "Enemies" : "ALL enemies")
                        : $"{condPow?.EnglishName ?? dmgRule.ActorConditionId} enemies";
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
                    sentences.Add(chinese
                        ? $"{scopeZh}还能再{verbZh}{max}张牌。"
                        : $"You may {verbEn} at most {max} more {(max == "1" ? "card" : "cards")}{scopeEn}.");
                    break;
                }

                case TurnCardMultiplierOp ordRule:
                {
                    var pct = FmtInt(ordRule.PercentDelta, exprs, chinese);
                    var max = FmtInt(ordRule.MaxCardsPerTurn, exprs, chinese);
                    var pred = registry.Predicates.GetValueOrDefault(ordRule.PredicateId);
                    var adjZh = string.IsNullOrEmpty(pred?.ChineseAdjective) ? "" : pred.ChineseAdjective;
                    var adjEn = string.IsNullOrEmpty(pred?.EnglishAdjective) ? "" : pred.EnglishAdjective + " ";
                    var statZh = ordRule.Stat == CombatStatKind.Block ? "格挡" : "伤害";
                    var statEn = ordRule.Stat == CombatStatKind.Block ? "Block" : "damage";
                    var ordZh = max == "1" ? "第1张" : $"前{max}张";
                    var ordEn = max == "1" ? "first" : $"first {max}";
                    sentences.Add(chinese
                        ? $"每回合打出的{ordZh}{adjZh}牌造成的{statZh}增加{pct}%。"
                        : $"The {ordEn} {adjEn}{(max == "1" ? "card" : "cards")} you play each turn gain +{pct}% {statEn}.");
                    break;
                }

                case IfOp ifOp:
                {
                    var cond = exprs.GetValueOrDefault(ifOp.Condition.Name, new(ifOp.Condition.Name, ifOp.Condition.Name));
                    if (ifOp.Result is { } res)
                    {
                        var thenInner = EvaluateYieldExpr(ifOp.Then, exprs, chinese);
                        var elseInner = ifOp.Else is null ? cond : EvaluateYieldExpr(ifOp.Else, exprs, chinese);
                        exprs[res.Name] = new(
                            $"({cond.Zh}时直接满足，否则{elseInner.Zh})",
                            $"({elseInner.En}, or automatically if {cond.En})");
                        break;
                    }
                    var thenStr = JoinClauses(RenderRegion(ifOp.Then, exprs, chinese), chinese);
                    if (ifOp.Else is { Operations.Count: > 0 })
                    {
                        var elseStr = JoinClauses(RenderRegion(ifOp.Else, exprs, chinese), chinese);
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

                case RepeatOp rep:
                {
                    var times = FmtInt(rep.Times, exprs, chinese);
                    // Collapse single ChannelOrb(1) cleanly
                    if (rep.Body.Operations.Count == 1 && rep.Body.Operations[0] is ChannelOrbOp { Count: IntExpr.Const { Value: 1 } } ch)
                    {
                        var od = registry.Orbs.GetValueOrDefault(ch.OrbId);
                        sentences.Add(chinese
                            ? $"生成{times}个{od?.ChineseName ?? ch.OrbId}充能球。"
                            : $"Channel {times} {od?.EnglishName ?? ch.OrbId}.");
                    }
                    else
                    {
                        var inner = JoinClauses(RenderRegion(rep.Body, exprs, chinese), chinese);
                        sentences.Add(chinese
                            ? $"重复{times}次：{inner}"
                            : $"Repeat {times} times: {LowerFirst(inner)}");
                    }
                    break;
                }

                case ForEachOp fe:
                {
                    var items = exprs.GetValueOrDefault(fe.Items.Name, new("每张牌", "each card"));
                    var innerEnv = new Dictionary<string, ExprText>(exprs, StringComparer.Ordinal)
                    {
                        [fe.Body.Parameters[0].Name] = new("该牌", "that card")
                    };
                    var inner = JoinClauses(RenderRegion(fe.Body, innerEnv, chinese), chinese);
                    sentences.Add(chinese
                        ? $"对于{items.Zh}中的每张牌，{inner}"
                        : $"For each card in {items.En}, {LowerFirst(inner)}");
                    break;
                }

                case OnEventOp ev:
                {
                    var ed = registry.Events.GetValueOrDefault(ev.EventId);
                    var head = chinese ? (ed?.ChineseClause ?? ev.EventId) : (ed?.EnglishClause ?? ev.EventId);
                    if (ev.Lifetime == EventLifetime.ThisTurn)
                    {
                        head = chinese ? $"打出此牌后，本回合{head.TrimStart('在')}" : $"This turn, {LowerFirst(head)}";
                    }
                    if (ev.RequiredSelfZone is { } rz)
                    {
                        var zZh = ZoneName(rz, true);
                        var zEn = ZoneName(rz, false);
                        head += chinese ? $"，如果此牌在你的{zZh}中" : $", if this card is in your {zEn}";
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
                    if (ev.Body.Operations is [CheckCardOp chk, IfOp { Else: null } guardIf]
                        && guardIf.Condition.Name == chk.Result.Name
                        && registry.Predicates.TryGetValue(chk.PredicateId, out var cpd))
                    {
                        head = chinese
                            ? head.Replace("一张牌", $"一张{cpd.ChineseAdjective}牌", StringComparison.Ordinal)
                            : head.Replace("a card", $"a {cpd.EnglishAdjective} card", StringComparison.Ordinal);
                        bodyRegion = guardIf.Then;
                    }

                    var body = JoinClauses(RenderRegion(bodyRegion, eventExprs, chinese), chinese);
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
                        var dStr = FmtInt(ai.Right, exprs, chinese);
                        sentences.Add(chinese ? $"使该数值+{dStr}（当前为{cur.Zh}）。" : $"Increase it by {dStr} (starts at {cur.En}).");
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
                        ? snHandler.RenderChinese(cs, registry, e => FmtInt(e, exprs, true), r => JoinClauses(RenderRegion(r, exprs, true), true))
                        : snHandler.RenderEnglish(cs, registry, e => FmtInt(e, exprs, false), r => JoinClauses(RenderRegion(r, exprs, false), false)));
                    break;

                case CustomOp cu when registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var chHandler):
                    sentences.Add(chinese
                        ? chHandler.RenderChinese(cu, e => FmtInt(e, exprs, true), r => JoinClauses(RenderRegion(r, exprs, true), true))
                        : chHandler.RenderEnglish(cu, e => FmtInt(e, exprs, false), r => JoinClauses(RenderRegion(r, exprs, false), false)));
                    break;
            }
        }
        return sentences;
    }

    private ExprText EvaluateYieldExpr(SsaRegion region, IReadOnlyDictionary<string, ExprText> outerExprs, bool chinese)
    {
        var local = new Dictionary<string, ExprText>(outerExprs, StringComparer.Ordinal);
        _ = RenderRegion(region, local, chinese);
        if (region.Operations.LastOrDefault() is YieldOp yo)
        {
            // RenderRegion copies local internally, so re-evaluate pure ops into local or check simple cases
            var sub = new Dictionary<string, ExprText>(outerExprs, StringComparer.Ordinal);
            foreach (var op in region.Operations)
            {
                if (op is TrySpendResourceOp tsr)
                {
                    var rd = registry.Resources.GetValueOrDefault(tsr.ResourceId);
                    var amt = FmtInt(tsr.Amount, sub, chinese);
                    sub[tsr.ActivatedResult.Name] = new(
                        $"消耗{amt}点{rd?.ChineseName ?? tsr.ResourceId}",
                        $"you spend {amt} {rd?.EnglishName ?? tsr.ResourceId}");
                }
                else if (op is BoolConstOp bc)
                {
                    sub[bc.Result.Name] = new(bc.Value ? "直接满足" : "不满足", bc.Value ? "true" : "false");
                }
            }
            return sub.GetValueOrDefault(yo.Value.Name, new(yo.Value.Name, yo.Value.Name));
        }
        return new("", "");
    }

    private static SsaOp? FindOpByResult(SsaRegion region, string name) =>
        region.Operations.FirstOrDefault(op => op.Output?.Name == name);

    private static string FmtInt(IntExpr expr, IReadOnlyDictionary<string, ExprText> exprs, bool chinese) => expr switch
    {
        IntExpr.Const c => c.Value.ToString(CultureInfo.InvariantCulture),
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
        string.IsNullOrEmpty(text) || char.IsLower(text[0]) ? text : char.ToLowerInvariant(text[0]) + text[1..];

    private static string ZoneName(ZoneId zone, bool chinese) => (zone, chinese) switch
    {
        (ZoneId.Hand, true) => "手牌",
        (ZoneId.Hand, false) => "Hand",
        (ZoneId.Draw, true) => "抽牌堆",
        (ZoneId.Draw, false) => "Draw Pile",
        (ZoneId.Discard, true) => "弃牌堆",
        (ZoneId.Discard, false) => "Discard Pile",
        (ZoneId.Exhaust, true) => "消耗牌堆",
        (ZoneId.Exhaust, false) => "Exhaust Pile",
        _ => zone.ToString()
    };

    private static string KeywordText(CardKeyword kw, bool chinese) => (kw, chinese) switch
    {
        (CardKeyword.Innate, true) => "固有。",
        (CardKeyword.Innate, false) => "Innate.",
        (CardKeyword.Retain, true) => "保留。",
        (CardKeyword.Retain, false) => "Retain.",
        (CardKeyword.Ethereal, true) => "虚无。",
        (CardKeyword.Ethereal, false) => "Ethereal.",
        (CardKeyword.Exhaust, true) => "消耗。",
        (CardKeyword.Exhaust, false) => "Exhaust.",
        (CardKeyword.Sly, true) => "奇巧。",
        (CardKeyword.Sly, false) => "Sly.",
        (CardKeyword.Unplayable, true) => "不能被打出。",
        (CardKeyword.Unplayable, false) => "Unplayable.",
        (CardKeyword.Eternal, true) => "永恒。",
        (CardKeyword.Eternal, false) => "Eternal.",
        _ => kw.ToString()
    };
}
