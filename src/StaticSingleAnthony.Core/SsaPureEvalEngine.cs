using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Shared read-only combat backend contract implemented by both the unit-test simulator
/// (<c>SsaInterpreter</c>) and the live STS2 Mod executor (<c>SsaSts2Executor</c>) so pure SSA
/// expressions, comparisons, zone filters, and <see cref="ConditionalCostModOp"/> chains execute
/// with identical semantics across both runtimes.
/// </summary>
public interface ISsaReadOnlyBackend<TCard> where TCard : class
{
    bool TryQueryStat(TargetExpr target, string statId, Dictionary<string, object?> values, out int value);
    int QueryResource(string resourceId);
    int QueryCounter(string counterId);
    bool TryQueryPower(TargetExpr target, string powerId, Dictionary<string, object?> values, out int value);
    bool HasOrb(string orbId);
    IReadOnlyList<TCard> GetZoneCards(ZoneId zone);
    bool MatchesPredicate(TCard card, string predicateId);
    IReadOnlyList<TCard> AsCardList(object? value);
}

/// <summary>
/// Single-source-of-truth evaluator for pure read-only SSA operations and conditional cost modifiers.
/// Eliminates semantic drift between <c>StaticSingleAnthony.Runtime</c> and <c>StaticSingleAnthony.Mod</c>.
/// </summary>
public static class SsaPureEvalEngine
{
    public static bool EvaluateComparison(int left, CompareOp op, int right) => op switch
    {
        CompareOp.GreaterThan => left > right,
        CompareOp.GreaterOrEqual => left >= right,
        CompareOp.Equal => left == right,
        CompareOp.LessOrEqual => left <= right,
        CompareOp.LessThan => left < right,
        _ => false
    };

    public static int EvalInt(IntExpr expr, IReadOnlyDictionary<string, object?> values) => expr switch
    {
        IntExpr.Const c => c.Value,
        IntExpr.Var v => values.TryGetValue(v.Value.Name, out var obj) && obj is int iv ? iv : 0,
        IntExpr.XParam xp => values.TryGetValue(
            string.Equals(xp.ResourceId, "star", StringComparison.Ordinal)
                ? SsaPrelude.StarXValue.Name
                : SsaPrelude.EnergyXValue.Name, out var xo) && xo is int xi ? xi : 0,
        _ => 0
    };

    public static bool TryStepPureOp<TCard>(
        SsaOp op,
        Dictionary<string, object?> values,
        ISsaReadOnlyBackend<TCard> backend) where TCard : class
    {
        switch (op)
        {
            case QueryStatOp qs:
                if (backend.TryQueryStat(qs.Target, qs.StatId, values, out var statVal))
                    values[qs.Result.Name] = statVal;
                return true;

            case QueryResourceOp qr:
                values[qr.Result.Name] = backend.QueryResource(qr.ResourceId);
                return true;

            case QueryCounterOp qc:
                values[qc.Result.Name] = backend.QueryCounter(qc.CounterId);
                return true;

            case QueryPowerOp qp:
                if (backend.TryQueryPower(qp.Target, qp.PowerId, values, out var pwrVal))
                    values[qp.Result.Name] = pwrVal;
                return true;

            case HasOrbOp ho:
                values[ho.Result.Name] = backend.HasOrb(ho.OrbId);
                return true;

            case FilterZoneOp fz:
                values[fz.Result.Name] = backend.GetZoneCards(fz.Zone)
                    .Where(c => backend.MatchesPredicate(c, fz.PredicateId))
                    .ToList();
                return true;

            case CheckCardOp chk:
                values[chk.Result.Name] = values.GetValueOrDefault(chk.Card.Name) is TCard cm
                    && backend.MatchesPredicate(cm, chk.PredicateId);
                return true;

            case CountBagOp cb:
                values[cb.Result.Name] = backend.AsCardList(values.GetValueOrDefault(cb.Bag.Name)).Count;
                return true;

            case AddIntOp ai:
                values[ai.Result.Name] = EvalInt(ai.Left, values) + EvalInt(ai.Right, values);
                return true;

            case SubIntOp si:
                values[si.Result.Name] = EvalInt(si.Left, values) - EvalInt(si.Right, values);
                return true;

            case RatioScaleOp rs:
            {
                var input = values.TryGetValue(rs.Input.Name, out var io) && io is int iv ? iv : 0;
                values[rs.Result.Name] = rs.Divisor == 0 ? 0 : (input * rs.Multiplier) / rs.Divisor;
                return true;
            }

            case CompareIntOp ci:
                values[ci.Result.Name] = EvaluateComparison(EvalInt(ci.Left, values), ci.Op, EvalInt(ci.Right, values));
                return true;

            case BoolConstOp bc:
                values[bc.Result.Name] = bc.Value;
                return true;

            case BoolCombineOp bco:
            {
                var lv = values.TryGetValue(bco.Left.Name, out var lo) && lo is bool lb && lb;
                var rv = bco.Right is not null && values.TryGetValue(bco.Right.Name, out var ro) && ro is bool rb && rb;
                values[bco.Result.Name] = bco.Kind switch
                {
                    BoolOpKind.And => lv && rv,
                    BoolOpKind.Or => lv || rv,
                    BoolOpKind.Not => !lv,
                    _ => false
                };
                return true;
            }

            default:
                return false;
        }
    }

    public static bool TryEvalConditionalCostMod<TCard>(
        SsaCard ssaCard,
        decimal originalCost,
        Dictionary<string, object?> values,
        ISsaReadOnlyBackend<TCard> backend,
        out decimal modifiedCost) where TCard : class
    {
        modifiedCost = originalCost;
        if (!ssaCard.Passives.Operations.OfType<ConditionalCostModOp>().Any())
            return false;

        var changed = false;
        foreach (var op in ssaCard.Passives.Operations)
        {
            if (TryStepPureOp(op, values, backend))
                continue;

            if (op is ConditionalCostModOp ccm
                && values.TryGetValue(ccm.Condition.Name, out var co)
                && co is bool cbv
                && cbv)
            {
                var amt = EvalInt(ccm.Amount, values);
                modifiedCost = ccm.SetAbsolute
                    ? Math.Max(0m, amt)
                    : Math.Max(0m, modifiedCost + amt);
                changed = true;
            }
        }

        return changed;
    }
}
