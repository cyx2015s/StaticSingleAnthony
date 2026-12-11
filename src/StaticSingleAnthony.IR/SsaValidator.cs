namespace StaticSingleAnthony.IR;

public sealed record ValidationResult(bool IsValid, IReadOnlyList<string> Errors)
{
    public static ValidationResult Valid { get; } = new(true, []);
}

/// <summary>
/// Static semantic verifier for SSA cards:
/// 1. Enforces strict Single Static Assignment (no shadowing/redefinition).
/// 2. Enforces Def-Use dominance and SsaType consistency.
/// 3. Prevents immediate selected-enemy target leakage into deferred/cross-turn OnEvent regions.
/// 4. Enforces positive divisors on RatioScaleOp and card-shell target consistency.
/// </summary>
public static class SsaValidator
{
    public static ValidationResult Validate(SsaCard card)
    {
        var errors = new List<string>();
        var env = new Dictionary<string, SsaType>(StringComparer.Ordinal);
        foreach (var param in card.EnvParameters)
        {
            if (!env.TryAdd(param.Name, param.Type))
                errors.Add($"Duplicate environment parameter '{param.Name}'.");
        }

        if (card.Shell.Target == TargetMode.SingleEnemy && !env.ContainsKey("%target"))
            errors.Add("SingleEnemy shell must bind '%target' in environment parameters.");

        var emptyStates = new Dictionary<string, PowerStateSlot>(StringComparer.Ordinal);
        var usedImmediateTarget = false;
        var postPreludeEnv = ValidateRegion(card.Prelude, env, emptyStates, insideDeferredEvent: false, ref usedImmediateTarget, errors);
        foreach (var passiveOp in card.Passives.Operations)
        {
            if (passiveOp is not (OnEventOp or ConditionalCostModOp
                or QueryStatOp or QueryResourceOp or QueryPowerOp or QueryCounterOp or QueryPlayFlagOp
                or HasOrbOp or FilterZoneOp or CountBagOp or CheckCardOp
                or AddIntOp or SubIntOp or RatioScaleOp or CompareIntOp or BoolConstOp or BoolCombineOp))
            {
                errors.Add($"SsaCard.Passives may only contain OnEventOp listeners or pure ConditionalCostModOp chains, found {passiveOp.GetType().Name}.");
            }
        }
        _ = ValidateRegion(card.Passives, env, emptyStates, insideDeferredEvent: true, ref usedImmediateTarget, errors);
        _ = ValidateRegion(card.Body, postPreludeEnv, emptyStates, insideDeferredEvent: false, ref usedImmediateTarget, errors);

        if (card.Shell.Target == TargetMode.SingleEnemy && !usedImmediateTarget)
            errors.Add("SingleEnemy shell never consumes '%target' in an immediate operation.");

        if (card.Shell.Type == CardType.Power && card.Shell.Target == TargetMode.SingleEnemy)
            errors.Add("Power card cannot use SingleEnemy target mode.");

        return errors.Count == 0 ? ValidationResult.Valid : new ValidationResult(false, errors);
    }

    private static Dictionary<string, SsaType> ValidateRegion(
        SsaRegion region,
        IReadOnlyDictionary<string, SsaType> outerEnv,
        IReadOnlyDictionary<string, PowerStateSlot> outerStateSlots,
        bool insideDeferredEvent,
        ref bool usedImmediateTarget,
        List<string> errors)
    {
        var env = new Dictionary<string, SsaType>(outerEnv, StringComparer.Ordinal);
        foreach (var param in region.Parameters)
        {
            if (!env.TryAdd(param.Name, param.Type))
                errors.Add($"SSA shadowing/redefinition of region parameter '{param.Name}'.");
        }

        foreach (var op in region.Operations)
        {
            foreach (var refVal in op.ReferencedValues())
            {
                if (!env.TryGetValue(refVal.Name, out var definedType))
                {
                    errors.Add($"Use of undefined SSA value '{refVal.Name}' in {op.GetType().Name}.");
                    continue;
                }
                if (definedType != refVal.Type)
                {
                    errors.Add($"Type mismatch for '{refVal.Name}': referenced as {refVal.Type}, defined as {definedType}.");
                }
                if (refVal.Name == "%target")
                {
                    if (insideDeferredEvent)
                        errors.Add("Immediate selected enemy '%target' cannot be captured across a deferred OnEvent boundary.");
                    else
                        usedImmediateTarget = true;
                }
            }

            ValidateOpSpecifics(op, env, outerStateSlots, errors);

            var childStates = outerStateSlots;
            if (op is OnEventOp { StateSlots: { Count: > 0 } slots })
            {
                var nextStates = new Dictionary<string, PowerStateSlot>(outerStateSlots, StringComparer.Ordinal);
                foreach (var slot in slots)
                {
                    if (!nextStates.TryAdd(slot.Name, slot))
                        errors.Add($"Duplicate Power state slot '{slot.Name}' on OnEventOp.");
                }
                childStates = nextStates;
            }

            var childDeferred = insideDeferredEvent
                || (op is OnEventOp ev && ev.Lifetime != EventLifetime.Immediate);
            var childEnv = env;
            if (op is CustomOp && op.Output is { } cuOut)
            {
                var nextChildEnv = new Dictionary<string, SsaType>(env, StringComparer.Ordinal);
                nextChildEnv[cuOut.Name] = cuOut.Type;
                childEnv = nextChildEnv;
            }
            foreach (var (_, child) in op.ChildRegions())
                _ = ValidateRegion(child, childEnv, childStates, childDeferred, ref usedImmediateTarget, errors);

            foreach (var output in op.DefinedValues())
            {
                if (!env.TryAdd(output.Name, output.Type))
                    errors.Add($"SSA single-assignment violated: '{output.Name}' is defined more than once in scope.");
            }
        }
        return env;
    }

    private static void ValidateOpSpecifics(
        SsaOp op,
        IReadOnlyDictionary<string, SsaType> env,
        IReadOnlyDictionary<string, PowerStateSlot> stateSlots,
        List<string> errors)
    {
        switch (op)
        {
            case RatioScaleOp ratio:
                if (ratio.Input.Type != SsaType.Int)
                    errors.Add($"RatioScaleOp requires Int input, got {ratio.Input.Type}.");
                if (ratio.Divisor <= 0)
                    errors.Add($"RatioScaleOp divisor must be positive, got {ratio.Divisor}.");
                if (ratio.Multiplier <= 0)
                    errors.Add($"RatioScaleOp multiplier must be positive, got {ratio.Multiplier}.");
                if (ratio.Result.Type != SsaType.Int)
                    errors.Add($"RatioScaleOp result must be Int, got {ratio.Result.Type}.");
                break;
            case CompareIntOp cmp when cmp.Result.Type != SsaType.Bool:
                errors.Add($"CompareIntOp result must be Bool, got {cmp.Result.Type}.");
                break;
            case CheckCardOp chk:
                if (chk.Card.Type != SsaType.CardRef)
                    errors.Add($"CheckCardOp card must be CardRef, got {chk.Card.Type}.");
                if (chk.Result.Type != SsaType.Bool)
                    errors.Add($"CheckCardOp result must be Bool, got {chk.Result.Type}.");
                break;
            case HasOrbOp orb when orb.Result.Type != SsaType.Bool:
                errors.Add($"HasOrbOp result must be Bool, got {orb.Result.Type}.");
                break;
            case IfOp ifOp:
                if (ifOp.Condition.Type != SsaType.Bool)
                    errors.Add($"IfOp condition '{ifOp.Condition.Name}' must be Bool, got {ifOp.Condition.Type}.");
                if (ifOp.Result is { } ifRes)
                {
                    if (ifOp.Else is null)
                        errors.Add("Value-yielding IfOp must provide an Else region.");
                    ValidateYield(ifOp.Then, "Then", ifRes.Type, errors);
                    if (ifOp.Else is not null)
                        ValidateYield(ifOp.Else, "Else", ifRes.Type, errors);
                }
                break;
            case QueryPlayFlagOp qpf when qpf.Result.Type != SsaType.Bool:
                errors.Add($"QueryPlayFlagOp result must be Bool, got {qpf.Result.Type}.");
                break;
            case BoolConstOp bc when bc.Result.Type != SsaType.Bool:
                errors.Add($"BoolConstOp result must be Bool, got {bc.Result.Type}.");
                break;
            case BoolCombineOp bco:
                if (bco.Left.Type != SsaType.Bool || (bco.Right is not null && bco.Right.Type != SsaType.Bool))
                    errors.Add("BoolCombineOp inputs must be Bool.");
                if (bco.Kind != BoolOpKind.Not && bco.Right is null)
                    errors.Add($"BoolCombineOp '{bco.Kind}' requires a second operand.");
                if (bco.Result.Type != SsaType.Bool)
                    errors.Add($"BoolCombineOp result must be Bool, got {bco.Result.Type}.");
                break;
            case TrySpendResourceOp tsr when tsr.ActivatedResult.Type != SsaType.Bool:
                errors.Add($"TrySpendResourceOp result must be Bool, got {tsr.ActivatedResult.Type}.");
                break;
            case ForEachOp fe:
                if (fe.Items.Type != SsaType.CardBag)
                    errors.Add($"ForEachOp items '{fe.Items.Name}' must be CardBag, got {fe.Items.Type}.");
                if (fe.Body.Parameters.Count != 1 || fe.Body.Parameters[0].Type != SsaType.CardRef)
                    errors.Add("ForEachOp body region must accept exactly one CardRef loop parameter.");
                break;
            case CloneCardOp clone when clone.SourceCardOrBag.Type is not (SsaType.CardRef or SsaType.CardBag):
                errors.Add($"CloneCardOp source must be CardRef or CardBag, got {clone.SourceCardOrBag.Type}.");
                break;
            case MoveCardsOp move when move.Cards.Type is not (SsaType.CardRef or SsaType.CardBag):
                errors.Add($"MoveCardsOp cards must be CardRef or CardBag, got {move.Cards.Type}.");
                break;
            case MoveCardsOp move when move.Destination is ZoneId.AllCombatPiles or ZoneId.OutsideHand or ZoneId.OutsideExhaust:
                errors.Add($"MoveCardsOp.Destination cannot be ZoneId.{move.Destination} (read-only union zone).");
                break;
            case UpgradeCardsOp upg when upg.Cards.Type is not (SsaType.CardRef or SsaType.CardBag):
                errors.Add($"UpgradeCardsOp cards must be CardRef or CardBag, got {upg.Cards.Type}.");
                break;
            case ExhaustCardsOp exh when exh.Cards.Type is not (SsaType.CardRef or SsaType.CardBag):
                errors.Add($"ExhaustCardsOp cards must be CardRef or CardBag, got {exh.Cards.Type}.");
                break;
            case DiscardCardsOp disc when disc.Cards.Type is not (SsaType.CardRef or SsaType.CardBag):
                errors.Add($"DiscardCardsOp cards must be CardRef or CardBag, got {disc.Cards.Type}.");
                break;
            case AutoPlayFromDrawOp { Count: IntExpr.Const { Value: < 0 } }:
                errors.Add("AutoPlayFromDrawOp count cannot be negative.");
                break;
            case AutoPlayOp auto when auto.CardOrBag.Type is not (SsaType.CardRef or SsaType.CardBag):
                errors.Add($"AutoPlayOp target must be CardRef or CardBag, got {auto.CardOrBag.Type}.");
                break;
            case SelectCardsOp sel when sel.Mode != SelectionMode.All && sel.Count is IntExpr.Const { Value: <= 0 }:
                errors.Add("SelectCardsOp with Exact/UpTo mode must request a positive count.");
                break;
            case QueryPowerOp qp when qp.Result.Type != SsaType.Int:
                errors.Add($"QueryPowerOp result must be Int, got {qp.Result.Type}.");
                break;
            case QueryCounterOp qc when qc.Result.Type != SsaType.Int:
                errors.Add($"QueryCounterOp result must be Int, got {qc.Result.Type}.");
                break;
            case AddIntOp add when add.Result.Type != SsaType.Int:
                errors.Add($"AddIntOp result must be Int, got {add.Result.Type}.");
                break;
            case SubIntOp sub when sub.Result.Type != SsaType.Int:
                errors.Add($"SubIntOp result must be Int, got {sub.Result.Type}.");
                break;
            case SelectFromBagOp sfb:
                if (sfb.SourceBag.Type != SsaType.CardBag)
                    errors.Add($"SelectFromBagOp SourceBag must be CardBag, got {sfb.SourceBag.Type}.");
                if (sfb.Count is IntExpr.Const { Value: <= 0 })
                    errors.Add("SelectFromBagOp must request a positive count.");
                if (sfb.Result.Type != SsaType.CardBag)
                    errors.Add($"SelectFromBagOp result must be CardBag, got {sfb.Result.Type}.");
                break;
            case RequireResourceOp rr when rr.Result.Type != SsaType.Bool:
                errors.Add($"RequireResourceOp result must be Bool, got {rr.Result.Type}.");
                break;
            case RequireGateOp rg when rg.Condition.Type != SsaType.Bool:
                errors.Add($"RequireGateOp condition must be Bool, got {rg.Condition.Type}.");
                break;
            case SpendAllResourceOp sa when sa.Result.Type != SsaType.Int:
                errors.Add($"SpendAllResourceOp result must be Int, got {sa.Result.Type}.");
                break;
            case SampleZoneOp sz:
                if (sz.Result.Type != SsaType.CardBag)
                    errors.Add($"SampleZoneOp result must be CardBag, got {sz.Result.Type}.");
                if (sz.Count is IntExpr.Const { Value: <= 0 })
                    errors.Add("SampleZoneOp must request a positive count.");
                break;
            case PeekZoneOp pz:
                if (pz.Result.Type != SsaType.CardBag)
                    errors.Add($"PeekZoneOp result must be CardBag, got {pz.Result.Type}.");
                if (pz.Count is IntExpr.Const { Value: < 0 })
                    errors.Add("PeekZoneOp count cannot be negative.");
                break;
            case ModifyCardOp mc when mc.CardOrBag.Type is not (SsaType.CardRef or SsaType.CardBag):
                errors.Add($"ModifyCardOp target must be CardRef or CardBag, got {mc.CardOrBag.Type}.");
                break;
            case ModifyCardOp { Lifetime: CardModLifetime.UntilPlayed, Kind: not (CardModKind.SetCost or CardModKind.CostDelta) }:
                errors.Add("UntilPlayed requires a SetCost or CostDelta modifier.");
                break;
            case ConditionalCostModOp ccm when ccm.Condition.Type != SsaType.Bool:
                errors.Add($"ConditionalCostModOp condition must be Bool, got {ccm.Condition.Type}.");
                break;
            case ReplayCardOp rc when rc.CardOrBag.Type is not (SsaType.CardRef or SsaType.CardBag):
                errors.Add($"ReplayCardOp target must be CardRef or CardBag, got {rc.CardOrBag.Type}.");
                break;
            case DrawUntilOp du:
                if (du.DrawnResult is { Type: not SsaType.CardBag })
                    errors.Add($"DrawUntilOp DrawnResult must be CardBag, got {du.DrawnResult.Type}.");
                if (du.MaxSafetyLimit is < 0)
                    errors.Add("DrawUntilOp MaxSafetyLimit must be nonnegative.");
                break;

            case OnEventOp ev when ev.ExcludedSelfZone is { } excluded && (excluded == ev.RequiredSelfZone || excluded is ZoneId.AllCombatPiles or ZoneId.OutsideHand or ZoneId.OutsideExhaust):
                errors.Add("OnEventOp ExcludedSelfZone must name a single pile other than RequiredSelfZone.");
                break;
            case CustomOp cu when cu.Regions is { Count: > 0 }:
                foreach (var (rKey, reg) in cu.Regions)
                {
                    foreach (var rp in reg.Parameters)
                    {
                        if (rp.Type == SsaType.Int
                            && !rp.Name.StartsWith("%_", StringComparison.Ordinal)
                            && !SsaOpInspector.ReferencesValue(reg, rp.Name))
                        {
                            errors.Add($"CustomOp '{cu.Namespace}:{cu.Opcode}' region '{rKey}' declares Int parameter '{rp.Name}' which is never used.");
                        }
                    }
                }
                break;
            case TransformCardsOp tc:
                if (tc.Cards.Type is not (SsaType.CardRef or SsaType.CardBag))
                    errors.Add($"TransformCardsOp target must be CardRef or CardBag, got {tc.Cards.Type}.");
                if (tc.TransformedResult is not null && tc.TransformedResult.Type != SsaType.CardBag)
                    errors.Add($"TransformCardsOp result must be CardBag, got {tc.TransformedResult.Type}.");
                if (tc.TargetCardOrBag is not null && tc.TargetCardOrBag.Type is not (SsaType.CardRef or SsaType.CardBag))
                    errors.Add($"TransformCardsOp TargetCardOrBag must be CardRef or CardBag, got {tc.TargetCardOrBag.Type}.");
                break;
            case EvokeOrbOp eo when eo.Times is IntExpr.Const { Value: < 0 }:
                errors.Add("EvokeOrbOp times cannot be negative.");
                break;
            case TriggerOrbPassiveOp to when to.Times is IntExpr.Const { Value: < 0 }:
                errors.Add("TriggerOrbPassiveOp times cannot be negative.");
                break;
            case ReadStateOp rs:
                if (!stateSlots.TryGetValue(rs.SlotName, out var rsSlot))
                    errors.Add($"ReadStateOp references undeclared Power state slot '{rs.SlotName}'.");
                else if (rsSlot.Type != rs.Result.Type)
                    errors.Add($"ReadStateOp slot '{rs.SlotName}' type mismatch: slot is {rsSlot.Type}, result is {rs.Result.Type}.");
                break;
            case WriteStateOp ws:
                if (!stateSlots.TryGetValue(ws.SlotName, out var wsSlot))
                    errors.Add($"WriteStateOp references undeclared Power state slot '{ws.SlotName}'.");
                else if (wsSlot.Type != SsaType.Int)
                    errors.Add($"WriteStateOp currently expects Int slot, '{ws.SlotName}' is {wsSlot.Type}.");
                break;
        }
    }

    private static void ValidateYield(SsaRegion region, string branchName, SsaType expectedType, List<string> errors)
    {
        if (region.Operations.LastOrDefault() is not YieldOp yieldOp)
        {
            errors.Add($"Value-yielding IfOp {branchName} branch must end with YieldOp.");
            return;
        }
        if (yieldOp.Value.Type != expectedType)
            errors.Add($"IfOp {branchName} yields {yieldOp.Value.Type}, expected {expectedType}.");
    }


}
