using System.Globalization;
using System.Text;

namespace StaticSingleAnthony.IR;

/// <summary>
/// Produces a normalized structural signature (alpha-renaming SSA registers to canonical indices %v0, %v1, ...)
/// for effect deduplication and corpus auditing.
/// </summary>
public static class SsaCanonicalizer
{
    public static string StructuralSignature(SsaCard card)
    {
        var sb = new StringBuilder();
        sb.Append(card.Shell.Type).Append('|').Append(card.Shell.Target).Append('|');
        sb.Append("kw=").Append(string.Join(',', card.Shell.Keywords.OrderBy(k => k))).Append(';');
        sb.Append("ckw=").Append(string.Join(',', card.Shell.CustomKeywords.OrderBy(k => k, StringComparer.Ordinal))).Append(';');
        if (card.Shell.Tags is { Count: > 0 } tags)
            sb.Append("tags=").Append(string.Join(',', tags.Order(StringComparer.Ordinal))).Append(';');
        var rename = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in card.EnvParameters) rename[p.Name] = p.Name;
        var nextId = 0;
        sb.Append("pre=");
        var postPreludeRename = WriteRegion(card.Prelude, rename, ref nextId, sb);
        if (card.Passives.Operations.Count > 0)
        {
            sb.Append(";pass=");
            _ = WriteRegion(card.Passives, rename, ref nextId, sb);
        }
        sb.Append(";body=");
        _ = WriteRegion(card.Body, postPreludeRename, ref nextId, sb);
        return sb.ToString();
    }

    public static string RegionSignature(SsaRegion region)
    {
        var sb = new StringBuilder();
        var nextId = 0;
        _ = WriteRegion(region, new Dictionary<string, string>(StringComparer.Ordinal), ref nextId, sb);
        return sb.ToString();
    }

    private static Dictionary<string, string> WriteRegion(
        SsaRegion region,
        Dictionary<string, string> rename,
        ref int nextId,
        StringBuilder sb)
    {
        var local = new Dictionary<string, string>(rename, StringComparer.Ordinal);
        sb.Append('{');
        if (region.Parameters.Count > 0)
        {
            sb.Append('|');
            foreach (var p in region.Parameters)
            {
                var canon = $"%v{nextId++}";
                local[p.Name] = canon;
                sb.Append(canon).Append(':').Append(p.Type).Append(',');
            }
            sb.Append('|');
        }
        foreach (var op in region.Operations)
        {
            WriteOp(op, local, ref nextId, sb);
            sb.Append(';');
        }
        sb.Append('}');
        return local;
    }

    private static void WriteOp(SsaOp op, Dictionary<string, string> local, ref int nextId, StringBuilder sb)
    {
        string Val(SsaValue v) => local.TryGetValue(v.Name, out var c) ? c : v.Name;
        string Int(IntExpr e) => e switch
        {
            IntExpr.Const c => c.Value.ToString(CultureInfo.InvariantCulture),
            IntExpr.XParam x => $"X({x.ResourceId})",
            IntExpr.Var v => Val(v.Value),
            _ => "?"
        };
        string Tgt(TargetExpr t) => t switch
        {
            TargetExpr.PlayerSelf => "player",
            TargetExpr.SelectedEnemy se => Val(se.EnemyVar),
            TargetExpr.RandomEnemy => "random_enemy",
            TargetExpr.LowestHpEnemy => "lowest_hp_enemy",
            TargetExpr.AllEnemies ae => Val(ae.GroupVar),
            TargetExpr.AllOtherEnemies aoe => $"other({Val(aoe.ExcludedEnemyVar)})",
            TargetExpr.BoundActor ba => Val(ba.ActorVar),
            TargetExpr.BoundCard bc => Val(bc.CardVar),
            _ => "?"
        };

        if (op.Output is { } o)
        {
            var canonOut = $"%v{nextId++}";
            local[o.Name] = canonOut;
            sb.Append(canonOut).Append(':').Append(o.Type).Append('=');
        }

        sb.Append(op.GetType().Name).Append('(');
        switch (op)
        {
            case QueryStatOp q: sb.Append(Tgt(q.Target)).Append(',').Append(q.StatId); break;
            case QueryResourceOp q: sb.Append(Tgt(q.Player)).Append(',').Append(q.ResourceId); break;
            case QueryPowerOp qp: sb.Append(Tgt(qp.Target)).Append(',').Append(qp.PowerId); break;
            case QueryCounterOp qc: sb.Append(qc.CounterId); break;
            case AddIntOp ai: sb.Append(Int(ai.Left)).Append('+').Append(Int(ai.Right)); break;
            case SubIntOp si: sb.Append(Int(si.Left)).Append('-').Append(Int(si.Right)); break;
            case RequireResourceOp rr: sb.Append(rr.ResourceId).Append(',').Append(Int(rr.Amount)); break;
            case RequireGateOp rg: sb.Append(Val(rg.Condition)); break;
            case SpendAllResourceOp sa: sb.Append(sa.ResourceId); break;
            case RatioScaleOp r: sb.Append(Val(r.Input)).Append('*').Append(r.Multiplier).Append('/').Append(r.Divisor); break;
            case HasOrbOp h: sb.Append(Tgt(h.Player)).Append(',').Append(h.OrbId); break;
            case CompareIntOp c: sb.Append(Int(c.Left)).Append(',').Append(c.Op).Append(',').Append(Int(c.Right)); break;
            case FilterZoneOp f: sb.Append(f.Zone).Append(',').Append(f.PredicateId); break;
            case CheckCardOp chk: sb.Append(Val(chk.Card)).Append(',').Append(chk.PredicateId); break;
            case SelectCardsOp s: sb.Append(s.Zone).Append(',').Append(s.Mode).Append(',').Append(Int(s.Count)).Append(',').Append(s.PredicateId); break;
            case SampleZoneOp sz: sb.Append(sz.Zone).Append(',').Append(Int(sz.Count)).Append(',').Append(sz.PredicateId); break;
            case PeekZoneOp pz: sb.Append(pz.Zone).Append(',').Append(pz.Edge).Append(',').Append(Int(pz.Count)); break;
            case SamplePoolOp sp:
                sb.Append(sp.PoolId).Append(',').Append(Int(sp.Count)).Append(',').Append(sp.PredicateId);
                if (sp.Upgraded) sb.Append(",upgraded");
                break;
            case SelectFromBagOp sfb:
                sb.Append(Val(sfb.SourceBag)).Append(',').Append(Int(sfb.Count));
                if (sfb.CanSkip) sb.Append(",skip");
                break;
            case InstantiateTokenOp tk: sb.Append(tk.TokenId).Append(',').Append(tk.EnchantId ?? "-").Append(',').Append(tk.Upgraded).Append(',').Append(Int(tk.Count)); break;
            case CloneCardOp cl: sb.Append(Val(cl.SourceCardOrBag)).Append(',').Append(Int(cl.Copies)); break;
            case CountBagOp cb: sb.Append(Val(cb.Bag)); break;
            case DealDamageOp d: sb.Append(Tgt(d.Target)).Append(',').Append(Int(d.Amount)).Append('x').Append(Int(d.Hits)).Append(',').Append(d.Props); break;
            case GainBlockOp b: sb.Append(Tgt(b.Target)).Append(',').Append(Int(b.Amount)).Append(',').Append(b.Props); break;
            case DrawCardsOp dr: sb.Append(Int(dr.Count)); break;
            case DrawUntilOp du: sb.Append(du.PredicateId).Append(',').Append(du.MaxSafetyLimit?.ToString() ?? "hand_limit"); break;
            case DiscardCardsOp di: sb.Append(Val(di.Cards)); break;
            case ExhaustCardsOp ex: sb.Append(Val(ex.Cards)); break;
            case MoveCardsOp mv: sb.Append(Val(mv.Cards)).Append("->").Append(mv.Destination); if (mv.DestinationPosition is { } pos) sb.Append('@').Append(pos); break;
            case UpgradeCardsOp up: sb.Append(Val(up.Cards)); break;
            case TransformCardsOp tc:
                sb.Append(Val(tc.Cards)).Append("->").Append(tc.TargetCardOrBag is null ? tc.TokenId : Val(tc.TargetCardOrBag));
                break;
            case ModifyCardOp mc: sb.Append(Val(mc.CardOrBag)).Append(',').Append(mc.Kind).Append(',').Append(Int(mc.Amount)).Append(',').Append(mc.Lifetime); break;
            case ModifyPowerOp pw: sb.Append(Tgt(pw.Target)).Append(',').Append(pw.PowerId).Append(',').Append(Int(pw.Amount)); break;
            case GainResourceOp gr: sb.Append(gr.ResourceId).Append(',').Append(Int(gr.Amount)); break;
            case SpendResourceOp sr: sb.Append(sr.ResourceId).Append(',').Append(Int(sr.Amount)).Append(',').Append(sr.OptionalGate); break;
            case TrySpendResourceOp tsr: sb.Append(tsr.ResourceId).Append(',').Append(Int(tsr.Amount)); break;
            case QueryPlayFlagOp qpf: sb.Append(qpf.Flag); break;
            case BoolConstOp bc: sb.Append(bc.Value); break;
            case BoolCombineOp bco: sb.Append(bco.Kind).Append(',').Append(Val(bco.Left)).Append(',').Append(bco.Right is null ? "-" : Val(bco.Right)); break;
            case YieldOp yo: sb.Append(Val(yo.Value)); break;
            case ChannelOrbOp ch: sb.Append(ch.OrbId).Append(',').Append(Int(ch.Count)); break;
            case EvokeOrbOp evOrb: sb.Append(evOrb.ScopeId).Append(',').Append(Int(evOrb.Times)); break;
            case TriggerOrbPassiveOp trOrb:
                sb.Append(trOrb.ScopeId).Append(',').Append(Int(trOrb.Times));
                if (trOrb.Target is not null) sb.Append(',').Append(Tgt(trOrb.Target));
                break;
            case AutoPlayFromDrawOp fromDraw:
                sb.Append(Int(fromDraw.Count)).Append(',').Append(fromDraw.ForceExhaust);
                break;
            case AutoPlayOp au:
                sb.Append(Val(au.CardOrBag));
                if (au.Target is not null) sb.Append("->").Append(Tgt(au.Target));
                break;
            case ReplayCardOp rc: sb.Append(Val(rc.CardOrBag)).Append(',').Append(Int(rc.ExtraTimes)); break;
            case ApplyRuleOp ar: sb.Append(ar.RuleId).Append(',').Append(ar.Amount is null ? "-" : Int(ar.Amount)); break;
            case ConditionalCostModOp ccm:
                sb.Append(Val(ccm.Condition)).Append(',').Append(Int(ccm.Amount)).Append(',').Append(ccm.SetAbsolute);
                break;
            case ModifyCardCostRuleOp mcRule:
                sb.Append(mcRule.PredicateId).Append(',').Append(Int(mcRule.NewCost)).Append(',').Append(mcRule.Lifetime)
                  .Append(',').Append(mcRule.MaxCount is null ? "-" : Int(mcRule.MaxCount));
                if (mcRule.HandOrPlayOnly) sb.Append(",hand_or_play");
                break;
            case DamageMultiplierRuleOp dmgRule:
                sb.Append(dmgRule.Side).Append(',').Append(dmgRule.ActorConditionId).Append(',').Append(Int(dmgRule.PercentDelta))
                  .Append(',').Append(dmgRule.Lifetime);
                break;
            case TurnActionLimitOp limRule:
                sb.Append(limRule.Action).Append(',').Append(Int(limRule.MaxRemaining)).Append(',').Append(limRule.Lifetime);
                break;
            case TurnCardMultiplierOp ordRule:
                sb.Append(ordRule.Stat).Append(',').Append(ordRule.PredicateId).Append(',').Append(Int(ordRule.PercentDelta))
                  .Append(',').Append(Int(ordRule.MaxCardsPerTurn)).Append(',').Append(ordRule.Lifetime);
                break;
            case IfOp ifOp: sb.Append(Val(ifOp.Condition)); break;
            case RepeatOp rep: sb.Append(Int(rep.Times)); break;
            case ForEachOp fe: sb.Append(Val(fe.Items)); break;
            case ReadStateOp rs: sb.Append(rs.SlotName); break;
            case WriteStateOp ws: sb.Append(ws.SlotName).Append(',').Append(Int(ws.Value)); break;
            case RemoveSelfPowerOp: break;
            case OnEventOp ev:
                sb.Append(ev.EventId).Append(',').Append(ev.Lifetime).Append(',').Append(ev.Algebra).Append(',')
                  .Append(ev.RequiredSelfZone);
                if (ev.ExcludedSelfZone is { } excludedZone)
                    sb.Append(",exclude_zone=").Append(excludedZone);
                if (ev.StateSlots is { Count: > 0 } slots)
                {
                    sb.Append(",states=[");
                    foreach (var s in slots)
                    {
                        sb.Append(s.Name).Append(':').Append(s.Type).Append('=').Append(s.InitialInt is null ? "-" : Int(s.InitialInt));
                        if (s.ResetAtTurnEnd)
                            sb.Append("@turn_end");
                        sb.Append(',');
                    }
                    sb.Append(']');
                }
                break;
            case CallSnippetOp cs:
                sb.Append(cs.Namespace).Append(':').Append(cs.Opcode);
                foreach (var kv in cs.IntArgs.OrderBy(k => k.Key, StringComparer.Ordinal))
                    sb.Append(',').Append(kv.Key).Append('=').Append(Int(kv.Value));
                foreach (var kv in cs.SymbolArgs.OrderBy(k => k.Key, StringComparer.Ordinal))
                    sb.Append(',').Append(kv.Key).Append('=').Append(kv.Value);
                break;
            case CustomOp cu:
                sb.Append(cu.Namespace).Append(':').Append(cu.Opcode);
                foreach (var kv in cu.IntArgs.OrderBy(k => k.Key, StringComparer.Ordinal))
                    sb.Append(',').Append(kv.Key).Append('=').Append(Int(kv.Value));
                foreach (var kv in cu.SymbolArgs.OrderBy(k => k.Key, StringComparer.Ordinal))
                    sb.Append(',').Append(kv.Key).Append('=').Append(kv.Value);
                if (cu.TargetArgs is not null)
                {
                    foreach (var kv in cu.TargetArgs.OrderBy(k => k.Key, StringComparer.Ordinal))
                        sb.Append(',').Append(kv.Key).Append('=').Append(Tgt(kv.Value));
                }
                break;
        }
        sb.Append(')');
        foreach (var (rName, rBody) in op.ChildRegions())
        {
            sb.Append('[').Append(rName).Append(':');
            WriteRegion(rBody, local, ref nextId, sb);
            sb.Append(']');
        }
    }
}
