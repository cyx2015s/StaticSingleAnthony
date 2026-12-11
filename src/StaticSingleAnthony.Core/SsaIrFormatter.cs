using System.Globalization;
using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Formats an <see cref="SsaCard"/> into a compact, human-readable SSA IR inspection block
/// suitable for in-game HoverTips (alongside keyword tooltips) and debugging logs.
/// </summary>
public static class SsaIrFormatter
{
    /// <summary>
    /// Formats a concise multi-line representation containing internal IDs, shell metadata,
    /// and indented Region-SSA statements for <paramref name="card"/>.
    /// Escapes square brackets when <paramref name="escapeBbCode"/> is true so Godot RichTextLabel
    /// never misinterprets IR brackets as BBCode tags.
    /// </summary>
    public static string FormatCompact(
        SsaCard card,
        string? slotInfo = null,
        int maxLines = 16,
        bool escapeBbCode = false)
    {
        var lines = new List<string>();
        var sh = card.Shell;
        lines.Add($"id: {sh.Id}");
        if (!string.IsNullOrEmpty(slotInfo))
            lines.Add($"slot: {slotInfo}");

        var costStr = sh.HasEnergyCostX ? "X" : sh.Cost.ToString(CultureInfo.InvariantCulture);
        if (sh.HasStarCostX) costStr += "+X*";
        else if (sh.StarCost > 0) costStr += $"+{sh.StarCost}*";
        var kwList = new List<string>();
        foreach (var kw in sh.Keywords) kwList.Add(kw.ToString());
        foreach (var ckw in sh.CustomKeywords) kwList.Add(ckw);
        var kwSuffix = kwList.Count > 0 ? $" | kw: {string.Join(",", kwList)}" : "";
        lines.Add($"{sh.Type}/{sh.Rarity} cost={costStr} tgt={sh.Target}{kwSuffix}");

        if (card.Passives.Operations.Count > 0)
        {
            lines.Add("passives:");
            AppendRegionLines(card.Passives, indent: "  ", lines);
        }

        if (card.Body.Operations.Count > 0)
        {
            lines.Add("body:");
            AppendRegionLines(card.Body, indent: "  ", lines);
        }

        if (lines.Count > maxLines)
        {
            var omitted = lines.Count - (maxLines - 1);
            lines = [.. lines.Take(maxLines - 1), $"... (+{omitted} more lines)"];
        }

        var result = string.Join('\n', lines);
        if (escapeBbCode)
            result = result.Replace("[", "[lb]", StringComparison.Ordinal);
        return result;
    }

    private static void AppendRegionLines(SsaRegion region, string indent, List<string> lines)
    {
        foreach (var op in region.Operations)
        {
            switch (op)
            {
                case IfOp ifOp:
                    var resPrefix = ifOp.Result is not null ? $"{ifOp.Result.Name} = " : "";
                    lines.Add($"{indent}{resPrefix}If({ifOp.Condition.Name}) {{");
                    AppendRegionLines(ifOp.Then, indent + "  ", lines);
                    if (ifOp.Else is { Operations.Count: > 0 })
                    {
                        lines.Add($"{indent}}} Else {{");
                        AppendRegionLines(ifOp.Else, indent + "  ", lines);
                    }
                    lines.Add($"{indent}}}");
                    break;

                case RepeatOp rep:
                    lines.Add($"{indent}Repeat({FmtInt(rep.Times)}) {{");
                    AppendRegionLines(rep.Body, indent + "  ", lines);
                    lines.Add($"{indent}}}");
                    break;

                case ForEachOp fe:
                    var itemParam = fe.Body.Parameters.FirstOrDefault()?.Name ?? "%it";
                    lines.Add($"{indent}ForEach({itemParam} in {fe.Items.Name}) {{");
                    AppendRegionLines(fe.Body, indent + "  ", lines);
                    lines.Add($"{indent}}}");
                    break;

                case OnEventOp ev:
                {
                    var extras = new List<string> { ev.Lifetime.ToString() };
                    if (ev.RequiredSelfZone is { } rz) extras.Add($"zone={rz}");
                    if (ev.ExcludedSelfZone is { } ez) extras.Add($"excluded_zone={ez}");
                    if (ev.StateSlots is { Count: > 0 } slots)
                    {
                        var slotStr = string.Join(",", slots.Select(s => $"{s.Name}={FmtInt(s.InitialInt)}"));
                        extras.Add($"state({slotStr})");
                    }
                    lines.Add($"{indent}OnEvent({ev.EventId}, {string.Join(", ", extras)}) {{");
                    AppendRegionLines(ev.Body, indent + "  ", lines);
                    lines.Add($"{indent}}}");
                    break;
                }

                default:
                    lines.Add($"{indent}{FormatSingleOp(op)}");
                    foreach (var (name, child) in op.ChildRegions())
                    {
                        lines.Add($"{indent}  {name}:");
                        AppendRegionLines(child, indent + "    ", lines);
                    }
                    break;
            }
        }
    }

    private static string FormatSingleOp(SsaOp op)
    {
        var outputs = string.Join(", ", op.DefinedValues().Select(v => v.Name));
        var prefix = outputs.Length == 0 ? "" : $"{outputs} = ";
        return op switch
        {
            QueryStatOp qs => $"{prefix}QueryStat({FmtTarget(qs.Target)}, {qs.StatId})",
            QueryResourceOp qr => $"{prefix}QueryRes({qr.ResourceId})",
            QueryPowerOp qp => $"{prefix}QueryPower({FmtTarget(qp.Target)}, {qp.PowerId})",
            QueryCounterOp qc => $"{prefix}QueryCounter({qc.CounterId})",
            HasOrbOp ho => $"{prefix}HasOrb({ho.OrbId})",
            RatioScaleOp rs => $"{prefix}RatioScale({rs.Input.Name}, {rs.Multiplier}/{rs.Divisor})",
            AddIntOp ai => $"{prefix}Add({FmtInt(ai.Left)}, {FmtInt(ai.Right)})",
            SubIntOp si => $"{prefix}Sub({FmtInt(si.Left)}, {FmtInt(si.Right)})",
            CompareIntOp ci => $"{prefix}Cmp({FmtInt(ci.Left)} {FmtCmp(ci.Op)} {FmtInt(ci.Right)})",
            FilterZoneOp fz => $"{prefix}FilterZone({fz.Zone}, {fz.PredicateId})",
            SelectCardsOp sc => $"{prefix}Select({sc.Zone}, {sc.Mode} {FmtInt(sc.Count)}, {sc.PredicateId})",
            SampleZoneOp sz => $"{prefix}SampleZone({sz.Zone}, {FmtInt(sz.Count)}, {sz.PredicateId})",
            PeekZoneOp pz => $"{prefix}Peek({pz.Zone}.{pz.Edge}, {FmtInt(pz.Count)})",
            SamplePoolOp sp => $"{prefix}SamplePool({sp.PoolId}, {FmtInt(sp.Count)}, {sp.PredicateId}{(sp.Upgraded ? ", upgraded" : "")})",
            SelectFromBagOp sfb => $"{prefix}SelectFrom({sfb.SourceBag.Name}, {(sfb.CanSkip ? "up to " : "")}{FmtInt(sfb.Count)})",
            InstantiateTokenOp tk => $"{prefix}Token({tk.TokenId}{(tk.Upgraded ? "+" : "")}{(tk.EnchantId is not null ? $"@{tk.EnchantId}" : "")}, {FmtInt(tk.Count)})",
            CloneCardOp cl => $"{prefix}Clone({cl.SourceCardOrBag.Name}, {FmtInt(cl.Copies)})",
            CheckCardOp chk => $"{prefix}CheckCard({chk.Card.Name}, {chk.PredicateId})",
            CountBagOp cb => $"{prefix}Count({cb.Bag.Name})",
            DealDamageOp dd => $"{prefix}DealDamage({FmtTarget(dd.Target)}, {FmtInt(dd.Amount)}x{FmtInt(dd.Hits)}{(dd.Props != DamageProps.Powered ? $", {dd.Props}" : "")})",
            GainBlockOp gb => $"{prefix}GainBlock({FmtTarget(gb.Target)}, {FmtInt(gb.Amount)})",
            DrawCardsOp dr => $"{prefix}Draw({FmtInt(dr.Count)})",
            DrawUntilOp du => $"{prefix}DrawUntil({du.PredicateId})",
            DiscardCardsOp di => $"{prefix}Discard({di.Cards.Name})",
            ExhaustCardsOp ex => $"{prefix}Exhaust({ex.Cards.Name})",
            MoveCardsOp mv => $"Move({mv.Cards.Name} -> {mv.Destination}{(mv.DestinationPosition is not null ? $".{mv.DestinationPosition}" : "")})",
            UpgradeCardsOp up => $"Upgrade({up.Cards.Name})",
            TransformCardsOp tr => $"{prefix}Transform({tr.Cards.Name} -> {tr.TargetCardOrBag?.Name ?? tr.TokenId})",
            ModifyCardOp mc => $"ModCard({mc.CardOrBag.Name}, {mc.Kind}={FmtInt(mc.Amount)}, {mc.Lifetime})",
            ConditionalCostModOp ccm => $"CondCostMod({ccm.Condition.Name}, {(ccm.SetAbsolute ? "set" : "delta")}={FmtInt(ccm.Amount)})",
            ModifyPowerOp mp => $"ModPower({FmtTarget(mp.Target)}, {mp.PowerId}, {FmtInt(mp.Amount)})",
            GainResourceOp gr => $"GainRes({gr.ResourceId}, {FmtInt(gr.Amount)})",
            SpendResourceOp sr => $"{prefix}SpendRes({sr.ResourceId}, {FmtInt(sr.Amount)})",
            SpendAllResourceOp all => $"{prefix}SpendAll({all.ResourceId})",
            RequireResourceOp req => $"{prefix}CanSpend({req.ResourceId}, {FmtInt(req.Amount)})",
            TrySpendResourceOp tsr => $"{prefix}TrySpend({tsr.ResourceId}, {FmtInt(tsr.Amount)})",
            ChannelOrbOp ch => $"Channel({ch.OrbId}, {FmtInt(ch.Count)})",
            EvokeOrbOp ev => $"Evoke({ev.ScopeId}, {FmtInt(ev.Times)})",
            TriggerOrbPassiveOp trp => $"OrbPassive({trp.ScopeId}, {FmtInt(trp.Times)}{TargetArgument(trp.Target)})",
            AutoPlayFromDrawOp draw => $"AutoPlayFromDraw({FmtInt(draw.Count)}{(draw.ForceExhaust ? ", Exhaust" : "")})",
            AutoPlayOp au => $"AutoPlay({au.CardOrBag.Name}{TargetArgument(au.Target)})",
            ReplayCardOp rp => $"Replay({rp.CardOrBag.Name}, +{FmtInt(rp.ExtraTimes)})",
            ApplyRuleOp ar => $"Rule({ar.RuleId}{(ar.Amount is not null ? $", {FmtInt(ar.Amount)}" : "")})",
            ModifyCardCostRuleOp mcr => $"CostRule({mcr.PredicateId}={FmtInt(mcr.NewCost)}, {mcr.Lifetime}{(mcr.MaxCount is not null ? $", n={FmtInt(mcr.MaxCount)}" : "")})",
            DamageMultiplierRuleOp dmr => $"DmgMult({dmr.Side}, {dmr.ActorConditionId}, {FmtInt(dmr.PercentDelta)}%, {dmr.Lifetime})",
            TurnActionLimitOp tal => $"TurnLimit({tal.Action}<={FmtInt(tal.MaxRemaining)}, {tal.Lifetime})",
            TurnCardMultiplierOp tcm => $"TurnMult({tcm.Stat}, {tcm.PredicateId}, +{FmtInt(tcm.PercentDelta)}%, first={FmtInt(tcm.MaxCardsPerTurn)})",
            ReadStateOp rs => $"{prefix}ReadState({rs.SlotName})",
            WriteStateOp ws => $"WriteState({ws.SlotName}, {FmtInt(ws.Value)})",
            RemoveSelfPowerOp => "RemoveSelfPower()",
            RequireGateOp rg => $"Require({rg.Condition.Name})",
            QueryPlayFlagOp flag => $"{prefix}PlayFlag({flag.Flag})",
            BoolConstOp constant => $"{prefix}{(constant.Value ? "true" : "false")}",
            YieldOp yield => $"Yield({yield.Value.Name})",
            BoolCombineOp bc => $"{prefix}Bool({bc.Kind}, {bc.Left.Name}{(bc.Right is not null ? $", {bc.Right.Name}" : "")})",
            CallSnippetOp cs => $"{prefix}{cs.Namespace}:{cs.Opcode}({Arguments(cs.SymbolArgs, cs.IntArgs, cs.ValueArgs)})",
            CustomOp cu => $"{prefix}{cu.Namespace}:{cu.Opcode}({Arguments(cu.SymbolArgs, cu.IntArgs, cu.ValueArgs, cu.TargetArgs)})",
            _ => $"{prefix}{op.GetType().Name}"
        };
    }

    private static string Arguments(
        IReadOnlyDictionary<string, string> symbols,
        IReadOnlyDictionary<string, IntExpr> ints,
        IReadOnlyDictionary<string, SsaValue> values,
        IReadOnlyDictionary<string, TargetExpr>? targets = null)
    {
        var parts = symbols.Select(p => $"{p.Key}={p.Value}")
            .Concat(ints.Select(p => $"{p.Key}={FmtInt(p.Value)}"))
            .Concat(values.Select(p => $"{p.Key}={p.Value.Name}"));
        if (targets is not null) parts = parts.Concat(targets.Select(p => $"{p.Key}={FmtTarget(p.Value)}"));
        return string.Join(", ", parts);
    }

    private static string TargetArgument(TargetExpr? target) => target is null ? "" : $", target={FmtTarget(target)}";

    private static string FmtInt(IntExpr? expr) => expr switch
    {
        null => "0",
        IntExpr.Const c => c.Value.ToString(CultureInfo.InvariantCulture),
        IntExpr.XParam x => $"X({x.ResourceId})",
        IntExpr.Var v => v.Value.Name,
        _ => "?"
    };

    private static string FmtTarget(TargetExpr tgt) => tgt switch
    {
        TargetExpr.PlayerSelf => "Self",
        TargetExpr.SelectedEnemy enemy => enemy.EnemyVar.Name,
        TargetExpr.RandomEnemy => "RandomEnemy",
        TargetExpr.LowestHpEnemy => "LowestHp",
        TargetExpr.AllEnemies => "AllEnemies",
        TargetExpr.AllOtherEnemies => "OtherEnemies",
        TargetExpr.BoundActor ba => ba.ActorVar.Name,
        TargetExpr.BoundCard bc => bc.CardVar.Name,
        _ => tgt.GetType().Name
    };

    private static string FmtCmp(CompareOp op) => op switch
    {
        CompareOp.GreaterThan => ">",
        CompareOp.GreaterOrEqual => ">=",
        CompareOp.Equal => "==",
        CompareOp.LessOrEqual => "<=",
        CompareOp.LessThan => "<",
        _ => "?"
    };
}
