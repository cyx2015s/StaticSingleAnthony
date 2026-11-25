using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.ValueProps;
using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using SsaDamageProps = StaticSingleAnthony.IR.DamageProps;
using StsCardKeyword = MegaCrit.Sts2.Core.Entities.Cards.CardKeyword;
using StsCardType = MegaCrit.Sts2.Core.Entities.Cards.CardType;

namespace StaticSingleAnthony.Mod;

public sealed record CustomOpSts2Context(
    Player Owner,
    ICombatState CombatState,
    SsaCardModel SourceCard,
    SsaCard SourceSsaCard,
    Dictionary<string, object?> Values,
    PlayerChoiceContext ChoiceContext,
    CardPlay? CardPlay,
    Func<SsaRegion, Task<object?>> ExecuteRegion);

/// <summary>
/// Live runtime bridge translating StaticSingleAnthony Region-SSA IR trees into
/// real Slay the Spire 2 async commands (DamageCmd, CreatureCmd, CardPileCmd, PowerCmd, CardSelectCmd).
/// </summary>
internal static class SsaSts2Executor
{
    private const int MaximumTriggerDepth = 64;
    private static int _triggerDepth;
    private static int _dynVarCounter;
    private static readonly Dictionary<string, Func<CustomOp, CustomOpSts2Context, Task>> CustomOpExecutors = new(StringComparer.Ordinal);

    public static void RegisterCustomOpExecutor(string ns, string opcode, Func<CustomOp, CustomOpSts2Context, Task> executor) =>
        CustomOpExecutors[$"{ns}:{opcode}"] = executor;

    public static bool ContainsOp<TOp>(SsaRegion region) where TOp : SsaOp =>
        EnumerateAllOps(region).OfType<TOp>().Any();

    public static IEnumerable<SsaOp> EnumerateAllOps(SsaRegion region)
    {
        foreach (var op in region.Operations)
        {
            yield return op;
            foreach (var (_, child) in op.ChildRegions())
            {
                foreach (var inner in EnumerateAllOps(child))
                    yield return inner;
            }
        }
    }

    public static int EvalStaticInt(IntExpr expr, Dictionary<string, object?> values) => expr switch
    {
        IntExpr.Const c => c.Value,
        IntExpr.XParam x => Convert.ToInt32(values.GetValueOrDefault($"%x_{x.ResourceId}", 0)),
        IntExpr.Var v when values.TryGetValue(v.Value.Name, out var raw) && raw is not null => Convert.ToInt32(raw),
        _ => 0
    };

    private static bool HasCustomTag(CardModel card, CardTag tag, string keyword) =>
        card.Tags.Contains(tag)
        || (card is SsaCardModel sc && sc.CurrentSsaCard.Shell.CustomKeywords.Any(k => string.Equals(k, keyword, StringComparison.OrdinalIgnoreCase)));

    public static bool MatchesPredicate(CardModel card, string predicateId) => predicateId switch
    {
        "any" or "" => true,
        "attack" => card.Type == StsCardType.Attack,
        "skill" => card.Type == StsCardType.Skill,
        "power" => card.Type == StsCardType.Power,
        "non_attack" => card.Type != StsCardType.Attack,
        "gains_block" => card.GainsBlock,
        "strike" => card.Tags.Contains(CardTag.Strike)
            || card.Title.Contains("Strike", StringComparison.OrdinalIgnoreCase)
            || card.Title.Contains("打击", StringComparison.Ordinal),
        "shiv" => HasCustomTag(card, CardTag.Shiv, "shiv"),
        "minion" => HasCustomTag(card, CardTag.Minion, "minion"),
        "wah" => HasCustomTag(card, CardTag.Wah, "wah"),
        "cho" => HasCustomTag(card, CardTag.Cho, "cho"),
        "ki" => HasCustomTag(card, CardTag.Ki, "ki"),
        "shoot" => HasCustomTag(card, CardTag.Shoot, "shoot") || card is TheShot,
        "status" => card.Type == StsCardType.Status || card is Sadness,
        "ethereal" => card.Keywords.Contains(StsCardKeyword.Ethereal),
        _ => true
    };

    /// <summary>
    /// Evaluates custom Prelude preconditions (such as empty draw pile / non-energy resource gates)
    /// without mutating combat state. Standard energy-cost checking is delegated to CardModel.BaseIsPlayable.
    /// </summary>
    public static bool EvaluatePreludeCanPlay(Player? owner, SsaCardModel cardModel, SsaCard ssaCard)
    {
        if (owner?.PlayerCombatState is null || owner.Creature.CombatState is null)
            return true;

        var values = CreateBaseFrameValues(owner, cardModel, selectedTarget: null);
        values["%pre_auto"] = false;
        values["%pre_replay"] = false;
        values["%pre_bypass"] = false;
        values["%pre_manual"] = true;
        return EvaluatePreludeRegion(owner, owner.Creature.CombatState, cardModel, ssaCard.Prelude, values, isAutoPlay: false, isReplay: false);
    }

    public static async Task ExecuteCardPlayAsync(
        SsaCardModel cardModel,
        SsaCard ssaCard,
        PlayerChoiceContext choiceContext,
        CardPlay cardPlay)
    {
        var owner = cardModel.Owner;
        var combatState = cardModel.CombatState ?? owner.Creature.CombatState;
        if (combatState is null) return;

        var values = CreateBaseFrameValues(owner, cardModel, cardPlay.Target);
        if (SsaPrelude.HasEnergyCostX(ssaCard.Prelude))
        {
            var xVal = cardPlay.IsAutoPlay
                ? Math.Max(0, owner.PlayerCombatState?.Energy ?? 0)
                : cardModel.ResolveEnergyXValue();
            values[SsaPrelude.EnergyXValue.Name] = xVal;
        }
        if (SsaPrelude.HasStarCostX(ssaCard.Prelude))
        {
            var sxVal = cardPlay.IsAutoPlay
                ? Math.Max(0, owner.PlayerCombatState?.Stars ?? 0)
                : cardModel.ResolveStarXValue();
            values[SsaPrelude.StarXValue.Name] = sxVal;
        }

        // Resolve optional / mod-declared pre-play costs (star gates / spend-all-X etc.)
        await ResolvePrePlayCostsAsync(owner, ssaCard, values, cardPlay.IsAutoPlay);

        // Execute Prelude (non-energy setup queries/gates; standard energy spend is already performed by STS2 Play)
        await ExecuteRegionAsync(
            owner, combatState, cardModel, ssaCard, ssaCard.Prelude,
            values, choiceContext, cardPlay,
            suppressPreludeEnergySpend: true,
            isAutoPlay: cardPlay.IsAutoPlay,
            isReplay: false);

        // Execute Body
        await ExecuteRegionAsync(
            owner, combatState, cardModel, ssaCard, ssaCard.Body,
            values, choiceContext, cardPlay,
            suppressPreludeEnergySpend: false,
            isAutoPlay: cardPlay.IsAutoPlay,
            isReplay: false);
    }

    public static async Task ExecutePassivesForEventAsync(
        SsaCardModel cardModel,
        SsaCard ssaCard,
        string eventId,
        PlayerChoiceContext choiceContext,
        CardModel? eventCard = null,
        Creature? eventActor = null)
    {
        if (ssaCard.Passives.Operations.Count == 0) return;
        var owner = cardModel.Owner;
        var combatState = cardModel.CombatState ?? owner?.Creature.CombatState;
        if (owner is null || combatState is null) return;

        foreach (var op in ssaCard.Passives.Operations.OfType<OnEventOp>())
        {
            if (!string.Equals(op.EventId, eventId, StringComparison.Ordinal)) continue;
            if (op.ExcludeArmingPlay && eventId == "card_played" && eventCard == cardModel) continue;
            if (op.RequiredSelfZone is { } reqZone && cardModel.Pile?.Type != ToStsPileType(reqZone))
                continue;

            var captured = CreateBaseFrameValues(owner, cardModel, eventActor);
            await ExecuteTriggeredBodyAsync(cardModel, ssaCard, op.Body, captured, choiceContext, eventCard, eventActor);
        }
    }

    public static async Task ExecuteTriggeredBodyAsync(
        SsaCardModel sourceCardModel,
        SsaCard sourceCard,
        SsaRegion body,
        Dictionary<string, object?> capturedValues,
        PlayerChoiceContext choiceContext,
        CardModel? eventCard = null,
        Creature? eventActor = null,
        SsaEventPower? selfPower = null)
    {
        if (_triggerDepth >= MaximumTriggerDepth) return;

        var owner = sourceCardModel.Owner;
        var combatState = sourceCardModel.CombatState ?? owner?.Creature.CombatState;
        if (owner is null || combatState is null) return;

        _triggerDepth++;
        try
        {
            var values = new Dictionary<string, object?>(capturedValues, StringComparer.Ordinal)
            {
                ["%player"] = owner.Creature,
                ["%all_enemies"] = combatState.HittableEnemies.Where(e => e.IsAlive).ToList(),
                ["%self"] = sourceCardModel
            };

            if (eventCard is not null && body.Parameters.FirstOrDefault(p => p.Type == SsaType.CardRef) is { } cp)
                values[cp.Name] = eventCard;
            if (eventActor is not null && body.Parameters.FirstOrDefault(p => p.Type == SsaType.Actor) is { } ap)
                values[ap.Name] = eventActor;

            await ExecuteRegionAsync(
                owner, combatState, sourceCardModel, sourceCard, body,
                values, choiceContext, cardPlay: null,
                suppressPreludeEnergySpend: false,
                isAutoPlay: false,
                isReplay: false,
                selfPower: selfPower);
        }
        finally
        {
            _triggerDepth--;
        }
    }

    private static Dictionary<string, object?> CreateBaseFrameValues(Player owner, SsaCardModel cardModel, Creature? selectedTarget) =>
        new(StringComparer.Ordinal)
        {
            ["%player"] = owner.Creature,
            ["%all_enemies"] = owner.Creature.CombatState?.HittableEnemies.Where(e => e.IsAlive).ToList() ?? [],
            ["%self"] = cardModel,
            ["%target"] = selectedTarget
        };

    private static bool EvaluatePreludeRegion(
        Player owner,
        ICombatState combatState,
        SsaCardModel sourceCard,
        SsaRegion region,
        Dictionary<string, object?> values,
        bool isAutoPlay,
        bool isReplay)
    {
        foreach (var op in region.Operations)
        {
            switch (op)
            {
                case QueryPlayFlagOp qpf:
                    values[qpf.Result.Name] = qpf.Flag switch
                    {
                        PlayFlag.IsAutoPlay => isAutoPlay,
                        PlayFlag.IsReplay => isReplay,
                        PlayFlag.IsTriggered => false,
                        _ => false
                    };
                    break;
                case BoolConstOp bc:
                    values[bc.Result.Name] = bc.Value;
                    break;
                case BoolCombineOp bco:
                {
                    var l = (bool)values.GetValueOrDefault(bco.Left.Name, false)!;
                    var r = bco.Right is not null && (bool)values.GetValueOrDefault(bco.Right.Name, false)!;
                    values[bco.Result.Name] = bco.Kind switch
                    {
                        BoolOpKind.And => l && r,
                        BoolOpKind.Or => l || r,
                        BoolOpKind.Not => !l,
                        _ => false
                    };
                    break;
                }
                case FilterZoneOp fz:
                    values[fz.Result.Name] = GetPileCards(owner, fz.Zone)
                        .Where(c => MatchesPredicate(c, fz.PredicateId))
                        .ToList();
                    break;

                case CheckCardOp chk:
                    values[chk.Result.Name] = values.GetValueOrDefault(chk.Card.Name) is CardModel cm
                        && MatchesPredicate(cm, chk.PredicateId);
                    break;
                case CountBagOp cb:
                    values[cb.Result.Name] = AsCardList(values.GetValueOrDefault(cb.Bag.Name)).Count;
                    break;
                case QueryResourceOp qr:
                    values[qr.Result.Name] = QueryResource(owner, qr.ResourceId);
                    break;
                case QueryCounterOp qc:
                    values[qc.Result.Name] = QueryCounter(owner, combatState, qc.CounterId);
                    break;
                case QueryPowerOp qp:
                {
                    var actor = ResolveActors(qp.Target, owner, combatState, values).FirstOrDefault();
                    values[qp.Result.Name] = actor is null ? 0 : QueryPowerAmount(actor, qp.PowerId);
                    break;
                }
                case HasOrbOp ho:
                    values[ho.Result.Name] = HasOrb(owner, ho.OrbId);
                    break;
                case AddIntOp ai:
                    values[ai.Result.Name] = EvalStaticInt(ai.Left, values) + EvalStaticInt(ai.Right, values);
                    break;
                case CompareIntOp ci:
                {
                    var l = EvalStaticInt(ci.Left, values);
                    var r = EvalStaticInt(ci.Right, values);
                    values[ci.Result.Name] = EvaluateComparison(l, ci.Op, r);
                    break;
                }
                case RequireResourceOp rr:
                    // Standard Energy/Star costs are checked directly by STS2 EnergyCost/CanonicalStarCost pipeline.
                    values[rr.Result.Name] = rr.ResourceId is "energy" or "star"
                        || QueryResource(owner, rr.ResourceId) >= EvalStaticInt(rr.Amount, values);
                    break;
                case RequireGateOp rg:
                    if (rg.Condition.Name is not ("%pre_can_energy" or "%pre_can_star" or "%pre_unplayable")
                        && !(bool)values.GetValueOrDefault(rg.Condition.Name, false)!)
                    {
                        return false;
                    }
                    break;
                case IfOp ifOp:
                {
                    var cond = (bool)values.GetValueOrDefault(ifOp.Condition.Name, false)!;
                    var sub = cond ? ifOp.Then : ifOp.Else;
                    if (sub is not null && !EvaluatePreludeRegion(owner, combatState, sourceCard, sub,
                        new Dictionary<string, object?>(values, StringComparer.Ordinal), isAutoPlay, isReplay))
                    {
                        return false;
                    }
                    break;
                }
            }
        }
        return true;
    }

    private static async Task ResolvePrePlayCostsAsync(
        Player owner,
        SsaCard ssaCard,
        Dictionary<string, object?> values,
        bool isAutoPlay)
    {
        if (ssaCard.Shell.PrePlayCosts is not { Count: > 0 } specs) return;

        foreach (var spec in specs)
        {
            if (isAutoPlay && spec.BypassOnAutoPlay)
            {
                if (!string.IsNullOrEmpty(spec.BoundActivatedVar))
                    values[spec.BoundActivatedVar] = true;
                if (spec.Kind == PrePlayCostKind.SpendAllX && !string.IsNullOrEmpty(spec.BoundAmountVar))
                    values[spec.BoundAmountVar] = QueryResource(owner, spec.ResourceId);
                continue;
            }

            if (spec.Kind == PrePlayCostKind.FixedGate)
            {
                var avail = QueryResource(owner, spec.ResourceId);
                var ok = spec.FixedAmount <= 0 || avail >= spec.FixedAmount;
                if (ok && spec.FixedAmount > 0 && spec.ResourceId != "energy")
                    await SpendResourceDirectAsync(new ThrowingPlayerChoiceContext(), owner, spec.ResourceId, spec.FixedAmount, null, null);
                if (!string.IsNullOrEmpty(spec.BoundActivatedVar))
                    values[spec.BoundActivatedVar] = ok;
                if (!string.IsNullOrEmpty(spec.BoundAmountVar))
                    values[spec.BoundAmountVar] = ok ? spec.FixedAmount : 0;
            }
            else if (spec.Kind == PrePlayCostKind.SpendAllX)
            {
                var avail = QueryResource(owner, spec.ResourceId);
                if (spec.ResourceId == "star" && avail > 0)
                    await PlayerCmd.SetStars(0m, owner);
                else if (spec.ResourceId == "energy" && avail > 0)
                    await PlayerCmd.SetEnergy(0m, owner);
                if (!string.IsNullOrEmpty(spec.BoundActivatedVar))
                    values[spec.BoundActivatedVar] = true;
                if (!string.IsNullOrEmpty(spec.BoundAmountVar))
                    values[spec.BoundAmountVar] = avail;
            }
        }
    }

    private static async Task<object?> ExecuteRegionAsync(
        Player owner,
        ICombatState combatState,
        SsaCardModel sourceCard,
        SsaCard sourceSsaCard,
        SsaRegion region,
        Dictionary<string, object?> values,
        PlayerChoiceContext choiceContext,
        CardPlay? cardPlay,
        bool suppressPreludeEnergySpend,
        bool isAutoPlay,
        bool isReplay,
        SsaEventPower? selfPower = null)
    {
        object? yielded = null;

        foreach (var op in region.Operations)
        {
            switch (op)
            {
                case QueryStatOp q:
                    values[q.Result.Name] = EvaluateQueryStat(owner, combatState, q, values);
                    break;

                case QueryResourceOp qr:
                    values[qr.Result.Name] = QueryResource(owner, qr.ResourceId);
                    break;

                case QueryPowerOp qp:
                {
                    var actor = ResolveActors(qp.Target, owner, combatState, values).FirstOrDefault();
                    values[qp.Result.Name] = actor is null ? 0 : QueryPowerAmount(actor, qp.PowerId);
                    break;
                }

                case QueryCounterOp qc:
                    values[qc.Result.Name] = QueryCounter(owner, combatState, qc.CounterId);
                    break;

                case AddIntOp ai:
                    values[ai.Result.Name] = EvalStaticInt(ai.Left, values) + EvalStaticInt(ai.Right, values);
                    break;

                case RequireResourceOp rr:
                    values[rr.Result.Name] = (suppressPreludeEnergySpend && rr.ResourceId is "energy" or "star")
                        || QueryResource(owner, rr.ResourceId) >= EvalStaticInt(rr.Amount, values);
                    break;

                case RequireGateOp:
                    // Playability gates have already been verified before OnPlay in live combat.
                    break;

                case SpendAllResourceOp sa:
                    if (suppressPreludeEnergySpend && sa.ResourceId == "energy")
                    {
                        values[sa.Result.Name] = values.GetValueOrDefault(SsaPrelude.EnergyXValue.Name, 0);
                    }
                    else if (suppressPreludeEnergySpend && sa.ResourceId == "star")
                    {
                        values[sa.Result.Name] = values.GetValueOrDefault(SsaPrelude.StarXValue.Name, 0);
                    }
                    else if (sa.ResourceId == "star")
                    {
                        var stars = owner.PlayerCombatState?.Stars ?? 0;
                        await PlayerCmd.SetStars(0m, owner);
                        values[sa.Result.Name] = stars;
                    }
                    else
                    {
                        var energy = owner.PlayerCombatState?.Energy ?? 0;
                        await PlayerCmd.SetEnergy(0m, owner);
                        values[sa.Result.Name] = energy;
                    }
                    break;

                case RatioScaleOp rs:
                {
                    var input = Convert.ToInt32(values.GetValueOrDefault(rs.Input.Name, 0));
                    values[rs.Result.Name] = rs.Divisor == 0 ? 0 : (input * rs.Multiplier) / rs.Divisor;
                    break;
                }

                case HasOrbOp ho:
                    values[ho.Result.Name] = HasOrb(owner, ho.OrbId);
                    break;

                case CompareIntOp ci:
                    values[ci.Result.Name] = EvaluateComparison(
                        EvalStaticInt(ci.Left, values), ci.Op, EvalStaticInt(ci.Right, values));
                    break;

                case QueryPlayFlagOp qpf:
                    values[qpf.Result.Name] = qpf.Flag switch
                    {
                        PlayFlag.IsAutoPlay => isAutoPlay,
                        PlayFlag.IsReplay => isReplay,
                        PlayFlag.IsTriggered => cardPlay is null,
                        _ => false
                    };
                    break;

                case BoolConstOp bc:
                    values[bc.Result.Name] = bc.Value;
                    break;

                case BoolCombineOp bco:
                {
                    var l = (bool)values.GetValueOrDefault(bco.Left.Name, false)!;
                    var r = bco.Right is not null && (bool)values.GetValueOrDefault(bco.Right.Name, false)!;
                    values[bco.Result.Name] = bco.Kind switch
                    {
                        BoolOpKind.And => l && r,
                        BoolOpKind.Or => l || r,
                        BoolOpKind.Not => !l,
                        _ => false
                    };
                    break;
                }

                case TrySpendResourceOp tsr:
                {
                    var amt = EvalStaticInt(tsr.Amount, values);
                    if (amt <= 0)
                    {
                        values[tsr.ActivatedResult.Name] = true;
                    }
                    else if (QueryResource(owner, tsr.ResourceId) >= amt)
                    {
                        await SpendResourceDirectAsync(choiceContext, owner, tsr.ResourceId, amt, sourceCard, cardPlay);
                        values[tsr.ActivatedResult.Name] = true;
                    }
                    else
                    {
                        values[tsr.ActivatedResult.Name] = false;
                    }
                    break;
                }

                case FilterZoneOp fz:
                    values[fz.Result.Name] = GetPileCards(owner, fz.Zone)
                        .Where(c => MatchesPredicate(c, fz.PredicateId))
                        .ToList();
                    break;

                case CheckCardOp chk:
                    values[chk.Result.Name] = values.GetValueOrDefault(chk.Card.Name) is CardModel cm
                        && MatchesPredicate(cm, chk.PredicateId);
                    break;

                case SelectCardsOp sc:
                    values[sc.Result.Name] = await SelectCardsAsync(owner, sourceCard, sc, values, choiceContext);
                    break;

                case SampleZoneOp sz:
                {
                    var pool = GetPileCards(owner, sz.Zone).Where(c => MatchesPredicate(c, sz.PredicateId)).ToList();
                    var cnt = Math.Min(pool.Count, Math.Max(0, EvalStaticInt(sz.Count, values)));
                    var picked = new List<CardModel>(cnt);
                    var rng = owner.RunState.Rng.CombatCardSelection;
                    for (var k = 0; k < cnt && pool.Count > 0; k++)
                    {
                        var chosen = rng.NextItem(pool);
                        if (chosen is null) break;
                        picked.Add(chosen);
                        pool.Remove(chosen);
                    }
                    values[sz.Result.Name] = picked;
                    break;
                }

                case PeekZoneOp pz:
                {
                    var zoneCards = GetPileCards(owner, pz.Zone);
                    var cnt = Math.Min(zoneCards.Count, Math.Max(0, EvalStaticInt(pz.Count, values)));
                    values[pz.Result.Name] = pz.Edge == ZoneEdge.Bottom
                        ? zoneCards.TakeLast(cnt).ToList()
                        : zoneCards.Take(cnt).ToList();
                    break;
                }

                case SamplePoolOp sp:
                {
                    var cnt = Math.Max(0, EvalStaticInt(sp.Count, values));
                    var poolCards = ResolvePoolCandidates(owner, sp.PoolId)
                        .Where(c => MatchesPredicate(c, sp.PredicateId))
                        .ToList();
                    var generated = cnt == 0 || poolCards.Count == 0
                        ? []
                        : CardFactory.GetForCombat(owner, poolCards, cnt, owner.RunState.Rng.CombatCardGeneration).ToList();
                    values[sp.Result.Name] = generated;
                    break;
                }

                case InstantiateTokenOp tk:
                    values[tk.Result.Name] = InstantiateTokens(owner, combatState, tk, values);
                    break;

                case CloneCardOp cl:
                {
                    var copies = Math.Max(0, EvalStaticInt(cl.Copies, values));
                    var sources = AsCardList(values.GetValueOrDefault(cl.SourceCardOrBag.Name));
                    var clones = new List<CardModel>();
                    foreach (var src in sources)
                    {
                        for (var k = 0; k < copies; k++)
                            clones.Add(src.Pile is { IsCombatPile: true } ? src.CreateClone() : combatState.CreateCard(src.CanonicalInstance, owner));
                    }
                    values[cl.Result.Name] = clones;
                    break;
                }

                case CountBagOp cb:
                    values[cb.Result.Name] = AsCardList(values.GetValueOrDefault(cb.Bag.Name)).Count;
                    break;

                case DealDamageOp dd:
                    await ExecuteDealDamageAsync(owner, combatState, sourceCard, dd, values, choiceContext, cardPlay);
                    break;

                case GainBlockOp gb:
                    await ExecuteGainBlockAsync(owner, combatState, gb, values, cardPlay);
                    break;

                case DrawCardsOp dr:
                {
                    var cnt = Math.Max(0, EvalStaticInt(dr.Count, values));
                    var drawn = cnt == 0
                        ? []
                        : (await CardPileCmd.Draw(choiceContext, cnt, owner)).ToList();
                    if (dr.DrawnResult is not null)
                        values[dr.DrawnResult.Name] = drawn;
                    break;
                }

                case DrawUntilOp du:
                {
                    var drawn = new List<CardModel>();
                    for (var k = 0; k < du.MaxSafetyLimit; k++)
                    {
                        var next = await CardPileCmd.Draw(choiceContext, owner);
                        if (next is null) break;
                        drawn.Add(next);
                        if (MatchesPredicate(next, du.PredicateId)) break;
                    }
                    if (du.DrawnResult is not null)
                        values[du.DrawnResult.Name] = drawn;
                    break;
                }

                case DiscardCardsOp di:
                {
                    var cards = AsCardList(values.GetValueOrDefault(di.Cards.Name));
                    if (cards.Count > 0)
                        await CardCmd.Discard(choiceContext, cards);
                    if (di.DiscardedResult is not null)
                        values[di.DiscardedResult.Name] = cards;
                    break;
                }

                case ExhaustCardsOp ex:
                {
                    var cards = AsCardList(values.GetValueOrDefault(ex.Cards.Name));
                    foreach (var c in cards)
                        await CardCmd.Exhaust(choiceContext, c);
                    if (ex.ExhaustedResult is not null)
                        values[ex.ExhaustedResult.Name] = cards;
                    break;
                }

                case MoveCardsOp mv:
                {
                    var destPile = ToStsPileType(mv.Destination);
                    foreach (var c in AsCardList(values.GetValueOrDefault(mv.Cards.Name)))
                    {
                        if (c.Pile is null)
                            await CardPileCmd.AddGeneratedCardToCombat(c, destPile, owner);
                        else if (c.Pile.Type != destPile)
                            await CardPileCmd.Add(c, destPile);
                    }
                    break;
                }

                case UpgradeCardsOp up:
                {
                    var upgradable = AsCardList(values.GetValueOrDefault(up.Cards.Name))
                        .Where(c => c.IsUpgradable)
                        .ToList();
                    if (upgradable.Count > 0)
                        CardCmd.Upgrade(upgradable, CardPreviewStyle.HorizontalLayout);
                    break;
                }

                case TransformCardsOp tc:
                {
                    var cards = AsCardList(values.GetValueOrDefault(tc.Cards.Name));
                    var transformed = new List<CardModel>(cards.Count);
                    var canonical = ResolveTokenCanonicalCard(tc.TokenId);
                    foreach (var c in cards)
                    {
                        var replacement = combatState.CreateCard(canonical, owner);
                        await CardCmd.Transform(c, replacement);
                        transformed.Add(replacement);
                    }
                    if (tc.TransformedResult is not null)
                        values[tc.TransformedResult.Name] = transformed;
                    break;
                }

                case ModifyCardOp mc:
                {
                    var amt = EvalStaticInt(mc.Amount, values);
                    foreach (var c in AsCardList(values.GetValueOrDefault(mc.CardOrBag.Name)))
                        ApplyCombatCardModification(c, mc.Kind, amt, mc.Lifetime);
                    break;
                }

                case ModifyPowerOp mp:
                    await ExecuteModifyPowerAsync(owner, combatState, sourceCard, mp, values, choiceContext);
                    break;

                case GainResourceOp gr:
                    await GainResourceDirectAsync(choiceContext, owner, gr.ResourceId, EvalStaticInt(gr.Amount, values), sourceCard);
                    break;

                case SpendResourceOp sr:
                    if (suppressPreludeEnergySpend && sr.ResourceId is "energy" or "star")
                    {
                        if (sr.PaidResult is not null)
                            values[sr.PaidResult.Name] = EvalStaticInt(sr.Amount, values);
                    }
                    else
                    {
                        var amt = Math.Max(0, EvalStaticInt(sr.Amount, values));
                        var paid = await SpendResourceDirectAsync(choiceContext, owner, sr.ResourceId, amt, sourceCard, cardPlay);
                        if (sr.PaidResult is not null)
                            values[sr.PaidResult.Name] = paid;
                    }
                    break;

                case ApplyRuleOp ar:
                {
                    var rulePower = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    var amt = ar.Amount is null ? 1 : EvalStaticInt(ar.Amount, values);
                    var lifetime = ar.RuleId == "keep_block_next_turn" ? EventLifetime.ThisTurn : EventLifetime.Combat;
                    rulePower.ConfigureRule(sourceCard, sourceSsaCard, ar.RuleId, amt, lifetime);
                    await PowerCmd.Apply(choiceContext, rulePower, owner.Creature, 1m, owner.Creature, sourceCard);
                    break;
                }

                case ModifyCardCostRuleOp mcRule:
                {
                    var pwr = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    var newCost = EvalStaticInt(mcRule.NewCost, values);
                    int? maxCnt = mcRule.MaxCount is null ? null : Math.Max(0, EvalStaticInt(mcRule.MaxCount, values));
                    var displayAmt = pwr.ConfigureCostRule(sourceCard, sourceSsaCard, mcRule.PredicateId, newCost, mcRule.Lifetime, maxCnt);
                    await PowerCmd.Apply(choiceContext, pwr, owner.Creature, displayAmt, owner.Creature, sourceCard);
                    break;
                }

                case DamageMultiplierRuleOp dmgRule:
                {
                    var pwr = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    var pct = EvalStaticInt(dmgRule.PercentDelta, values);
                    var displayAmt = pwr.ConfigureDamageRule(sourceCard, sourceSsaCard, dmgRule.Side, dmgRule.ActorConditionId, pct, dmgRule.Lifetime);
                    await PowerCmd.Apply(choiceContext, pwr, owner.Creature, displayAmt, owner.Creature, sourceCard);
                    break;
                }

                case TurnActionLimitOp limRule:
                {
                    var pwr = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    var max = Math.Max(0, EvalStaticInt(limRule.MaxRemaining, values));
                    var displayAmt = pwr.ConfigureTurnActionLimit(sourceCard, sourceSsaCard, limRule.Action, max, limRule.Lifetime);
                    await PowerCmd.Apply(choiceContext, pwr, owner.Creature, displayAmt, owner.Creature, sourceCard);
                    break;
                }

                case TurnCardMultiplierOp ordRule:
                {
                    var pwr = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    var pct = EvalStaticInt(ordRule.PercentDelta, values);
                    var maxCards = Math.Max(1, EvalStaticInt(ordRule.MaxCardsPerTurn, values));
                    var displayAmt = pwr.ConfigureTurnCardMultiplier(sourceCard, sourceSsaCard, ordRule.Stat, ordRule.PredicateId, pct, maxCards, ordRule.Lifetime);
                    await PowerCmd.Apply(choiceContext, pwr, owner.Creature, displayAmt, owner.Creature, sourceCard);
                    break;
                }

                case ChannelOrbOp ch:
                    await ChannelOrbsAsync(choiceContext, owner, ch.OrbId, Math.Max(0, EvalStaticInt(ch.Count, values)));
                    break;

                case AutoPlayOp au:
                    foreach (var c in AsCardList(values.GetValueOrDefault(au.CardOrBag.Name)))
                    {
                        if (c == sourceCard) continue;
                        var randomEnemy = combatState.HittableEnemies.FirstOrDefault(e => e.IsAlive);
                        await CardCmd.AutoPlay(choiceContext, c, randomEnemy);
                    }
                    break;

                case ReplayCardOp rc:
                {
                    var times = Math.Max(0, EvalStaticInt(rc.ExtraTimes, values));
                    foreach (var c in AsCardList(values.GetValueOrDefault(rc.CardOrBag.Name)))
                    {
                        if (c == sourceCard) continue;
                        for (var k = 0; k < times; k++)
                        {
                            var randomEnemy = combatState.HittableEnemies.FirstOrDefault(e => e.IsAlive);
                            await CardCmd.AutoPlay(choiceContext, c, randomEnemy);
                        }
                    }
                    break;
                }

                case CallSnippetOp cs when SsaRunManager.Registry.Snippets.TryGetValue($"{cs.Namespace}:{cs.Opcode}", out var sn) && sn.CanLower:
                {
                    var lowered = sn.LowerToSsa(cs, (p, t) => new SsaValue($"%__rt_{_dynVarCounter++}_{p}", t), SsaRunManager.Registry);
                    yielded = await ExecuteRegionAsync(
                        owner, combatState, sourceCard, sourceSsaCard, new SsaRegion([], lowered),
                        values, choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower);
                    break;
                }

                case CustomOp cu when CustomOpExecutors.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var customExec):
                {
                    var ctx = new CustomOpSts2Context(
                        owner, combatState, sourceCard, sourceSsaCard, values, choiceContext, cardPlay,
                        r => ExecuteRegionAsync(
                            owner, combatState, sourceCard, sourceSsaCard, r,
                            new Dictionary<string, object?>(values, StringComparer.Ordinal),
                            choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower));
                    await customExec(cu, ctx);
                    break;
                }

                case CustomOp { Namespace: "sts2", Opcode: "shoot_arrow" } sa:
                {
                    var dmg = Math.Max(0, EvalStaticInt(sa.IntArgs.GetValueOrDefault("damage", new IntExpr.Const(0)), values));
                    var hits = Math.Max(1, EvalStaticInt(sa.IntArgs.GetValueOrDefault("hits", new IntExpr.Const(1)), values));
                    var tgtExpr = sa.TargetArgs is not null && sa.TargetArgs.TryGetValue("target", out var te)
                        ? te
                        : new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor));
                    var isAoe = tgtExpr is TargetExpr.AllEnemies;
                    var impaleTarget = isAoe
                        ? combatState.HittableEnemies.FirstOrDefault(e => e.IsAlive)
                        : (ResolveActors(tgtExpr, owner, combatState, values).FirstOrDefault(e => e.IsAlive)
                           ?? combatState.HittableEnemies.FirstOrDefault(e => e.IsAlive));
                    if (impaleTarget is null) break;

                    var cmd = DamageCmd.Attack(dmg)
                        .FromCard(sourceCard, cardPlay)
                        .FromArrow()
                        .WithHitCount(hits)
                        .WithHitFx("vfx/vfx_attack_slash");
                    cmd = isAoe
                        ? cmd.TargetingAllOpponents(combatState)
                        : tgtExpr is TargetExpr.RandomEnemy
                            ? cmd.TargetingRandomOpponents(combatState)
                            : cmd.Targeting(impaleTarget);

                    var shotSucceeded = await ArrowCmd.ShootArrowAtTarget(
                        impaleTarget, owner, choiceContext, sourceCard,
                        async () => await cmd.Execute(choiceContext));

                    if (shotSucceeded && sa.Regions is not null && sa.Regions.TryGetValue("follow_up", out var fu))
                    {
                        var subValues = new Dictionary<string, object?>(values, StringComparer.Ordinal);
                        await ExecuteRegionAsync(
                            owner, combatState, sourceCard, sourceSsaCard, fu,
                            subValues, choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower);
                    }
                    break;
                }

                case CustomOp { Namespace: "sts2", Opcode: "dislodge_arrows" } da:
                {
                    var tgtExpr = da.TargetArgs is not null && da.TargetArgs.TryGetValue("target", out var te)
                        ? te
                        : new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor));
                    var impaledTargets = ResolveActors(tgtExpr, owner, combatState, values)
                        .Where(e => e.IsAlive && ArrowCmd.CreatureIsImpaledByPlayersArrow(e, owner))
                        .ToList();
                    if (impaledTargets.Count > 0)
                    {
                        foreach (var target in impaledTargets)
                        {
                            while (ArrowCmd.CreatureIsImpaledByPlayersArrow(target, owner))
                                await ArrowCmd.DislodgeArrow(target, owner, choiceContext, sourceCard);
                        }
                        if (da.Regions is not null && da.Regions.TryGetValue("follow_up", out var fu))
                        {
                            var subValues = new Dictionary<string, object?>(values, StringComparer.Ordinal);
                            await ExecuteRegionAsync(
                                owner, combatState, sourceCard, sourceSsaCard, fu,
                                subValues, choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower);
                        }
                    }
                    break;
                }

                case IfOp ifOp:
                {
                    var cond = (bool)values.GetValueOrDefault(ifOp.Condition.Name, false)!;
                    var branch = cond ? ifOp.Then : ifOp.Else;
                    if (branch is not null)
                    {
                        var subValues = new Dictionary<string, object?>(values, StringComparer.Ordinal);
                        var res = await ExecuteRegionAsync(
                            owner, combatState, sourceCard, sourceSsaCard, branch,
                            subValues, choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower);
                        if (ifOp.Result is not null)
                            values[ifOp.Result.Name] = res;
                    }
                    break;
                }

                case RepeatOp rep:
                {
                    var times = Math.Max(0, EvalStaticInt(rep.Times, values));
                    for (var k = 0; k < times; k++)
                    {
                        var subValues = new Dictionary<string, object?>(values, StringComparer.Ordinal);
                        await ExecuteRegionAsync(
                            owner, combatState, sourceCard, sourceSsaCard, rep.Body,
                            subValues, choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower);
                    }
                    break;
                }

                case ForEachOp fe:
                {
                    var items = AsCardList(values.GetValueOrDefault(fe.Items.Name));
                    var paramName = fe.Body.Parameters[0].Name;
                    foreach (var item in items)
                    {
                        var subValues = new Dictionary<string, object?>(values, StringComparer.Ordinal)
                        {
                            [paramName] = item
                        };
                        await ExecuteRegionAsync(
                            owner, combatState, sourceCard, sourceSsaCard, fe.Body,
                            subValues, choiceContext, cardPlay, suppressPreludeEnergySpend, isAutoPlay, isReplay, selfPower);
                    }
                    break;
                }

                case ReadStateOp rs:
                    values[rs.Result.Name] = selfPower is not null && selfPower.InstanceState.TryGetValue(rs.SlotName, out var slotVal)
                        ? slotVal
                        : 0;
                    break;

                case WriteStateOp ws:
                    if (selfPower is not null)
                    {
                        selfPower.InstanceState[ws.SlotName] = EvalStaticInt(ws.Value, values);
                        selfPower.SyncExposedAmount();
                    }
                    break;

                case RemoveSelfPowerOp:
                    if (selfPower is not null)
                        await PowerCmd.Remove(selfPower);
                    break;

                case OnEventOp ev:
                {
                    if (ev.Algebra == PowerAlgebraKind.AdditiveGroup)
                    {
                        var existing = owner.Creature.Powers.OfType<SsaEventPower>().FirstOrDefault(p =>
                            p.SourceCard?.Shell.Id == sourceSsaCard.Shell.Id
                            && p.ListenerOp?.EventId == ev.EventId
                            && p.RemoveAtTurnEnd == (ev.Lifetime == EventLifetime.ThisTurn));
                        if (existing is not null)
                        {
                            existing.MergeAdditiveState(ev, values);
                            break;
                        }
                    }

                    var evPower = (SsaEventPower)ModelDb.Power<SsaEventPower>().ToMutable();
                    var playHash = cardPlay is null ? -1 : sourceCard.GetHashCode();
                    var initialAmount = evPower.ConfigureEvent(sourceCard, sourceSsaCard, ev, values, playHash);
                    await PowerCmd.Apply(choiceContext, evPower, owner.Creature, initialAmount, owner.Creature, sourceCard);
                    break;
                }

                case YieldOp yo:
                    yielded = values.GetValueOrDefault(yo.Value.Name);
                    break;
            }
        }

        return yielded;
    }

    private static async Task ExecuteDealDamageAsync(
        Player owner,
        ICombatState combatState,
        SsaCardModel sourceCard,
        DealDamageOp dd,
        Dictionary<string, object?> values,
        PlayerChoiceContext choiceContext,
        CardPlay? cardPlay)
    {
        var amt = Math.Max(0, EvalStaticInt(dd.Amount, values));
        var hits = Math.Max(1, EvalStaticInt(dd.Hits, values));

        if (dd.Props == SsaDamageProps.Unblockable)
        {
            var targets = ResolveActors(dd.Target, owner, combatState, values).Where(c => c.IsAlive).ToList();
            var total = 0;
            var killed = 0;
            for (var h = 0; h < hits; h++)
            {
                var results = await CreatureCmd.Damage(
                    choiceContext, targets, amt, ValueProp.Unblockable | ValueProp.Unpowered,
                    owner.Creature, sourceCard, cardPlay);
                foreach (var r in results)
                {
                    total += r.UnblockedDamage;
                    if (r.WasTargetKilled) killed++;
                }
            }
            if (dd.DealtResult is not null) values[dd.DealtResult.Name] = total;
            if (dd.FatalCountResult is not null) values[dd.FatalCountResult.Name] = killed;
            return;
        }

        var cmd = DamageCmd.Attack(amt)
            .FromCard(sourceCard, cardPlay)
            .WithHitCount(hits)
            .WithHitFx("vfx/vfx_attack_slash");

        if (dd.Props == SsaDamageProps.Unpowered)
            cmd = cmd.Unpowered();

        switch (dd.Target)
        {
            case TargetExpr.AllEnemies:
                cmd = cmd.TargetingAllOpponents(combatState);
                break;
            case TargetExpr.RandomEnemy:
                cmd = cmd.TargetingRandomOpponents(combatState);
                break;
            default:
                var single = ResolveActors(dd.Target, owner, combatState, values).FirstOrDefault(e => e.IsAlive)
                    ?? combatState.HittableEnemies.FirstOrDefault(e => e.IsAlive);
                if (single is null)
                {
                    if (dd.DealtResult is not null) values[dd.DealtResult.Name] = 0;
                    if (dd.FatalCountResult is not null) values[dd.FatalCountResult.Name] = 0;
                    return;
                }
                cmd = cmd.Targeting(single);
                break;
        }

        await cmd.Execute(choiceContext);

        var totalDealt = 0;
        var fatalCount = 0;
        foreach (var hitResults in cmd.Results)
        {
            foreach (var r in hitResults)
            {
                totalDealt += r.UnblockedDamage;
                if (r.WasTargetKilled) fatalCount++;
            }
        }
        if (dd.DealtResult is not null) values[dd.DealtResult.Name] = totalDealt;
        if (dd.FatalCountResult is not null) values[dd.FatalCountResult.Name] = fatalCount;
    }

    private static async Task ExecuteGainBlockAsync(
        Player owner,
        ICombatState combatState,
        GainBlockOp gb,
        Dictionary<string, object?> values,
        CardPlay? cardPlay)
    {
        var amt = Math.Max(0, EvalStaticInt(gb.Amount, values));
        var props = gb.Props == SsaDamageProps.Powered ? ValueProp.Move : ValueProp.Unpowered;
        var targets = ResolveActors(gb.Target, owner, combatState, values);
        var gained = 0;
        foreach (var actor in targets)
        {
            var before = actor.Block;
            await CreatureCmd.GainBlock(actor, amt, props, cardPlay);
            gained += Math.Max(0, actor.Block - before);
        }
        if (gb.GainedResult is not null)
            values[gb.GainedResult.Name] = gained;
    }

    private static async Task<List<CardModel>> SelectCardsAsync(
        Player owner,
        SsaCardModel sourceCard,
        SelectCardsOp sc,
        Dictionary<string, object?> values,
        PlayerChoiceContext choiceContext)
    {
        var pool = GetPileCards(owner, sc.Zone).Where(c => MatchesPredicate(c, sc.PredicateId)).ToList();
        if (pool.Count == 0 || sc.Mode == SelectionMode.All)
            return pool;

        var maxCount = Math.Max(0, EvalStaticInt(sc.Count, values));
        if (maxCount == 0) return [];
        if (sc.Mode == SelectionMode.Exact && pool.Count <= maxCount)
            return pool;

        var minCount = sc.Mode == SelectionMode.UpTo ? 0 : Math.Min(pool.Count, maxCount);
        var prefs = new CardSelectorPrefs(CardSelectorPrefs.ExhaustSelectionPrompt, minCount, maxCount);

        if (sc.Zone == ZoneId.Hand)
        {
            return (await CardSelectCmd.FromHand(
                choiceContext, owner, prefs, c => MatchesPredicate(c, sc.PredicateId), sourceCard)).ToList();
        }

        var pile = CardPile.Get(ToStsPileType(sc.Zone), owner);
        if (pile is null) return [];
        return (await CardSelectCmd.FromCombatPile(
            choiceContext, pile, owner, prefs, c => MatchesPredicate(c, sc.PredicateId))).ToList();
    }

    private static List<CardModel> InstantiateTokens(
        Player owner,
        ICombatState combatState,
        InstantiateTokenOp tk,
        Dictionary<string, object?> values)
    {
        var cnt = Math.Max(0, EvalStaticInt(tk.Count, values));
        var canonical = ResolveTokenCanonicalCard(tk.TokenId);
        var list = new List<CardModel>(cnt);
        for (var k = 0; k < cnt; k++)
        {
            var card = combatState.CreateCard(canonical, owner);
            if (tk.Upgraded && card.IsUpgradable)
                CardCmd.Upgrade(card);
            switch (tk.EnchantId)
            {
                case "sharp": CardCmd.Enchant<Sharp>(card, 1m); break;
                case "glam": CardCmd.Enchant<Glam>(card, 1m); break;
                case "sown": CardCmd.Enchant<Sown>(card, 1m); break;
            }
            list.Add(card);
        }
        return list;
    }

    private static CardModel ResolveTokenCanonicalCard(string tokenId) => tokenId switch
    {
        "shiv" => ModelDb.Card<Shiv>(),
        "soul" => ModelDb.Card<Soul>(),
        "sweeping_gaze" => ModelDb.Card<SweepingGaze>(),
        "giant_rock" => ModelDb.Card<GiantRock>(),
        "fuel" => ModelDb.Card<Fuel>(),
        "luminesce" => ModelDb.Card<Luminesce>(),
        "sovereign_blade" => ModelDb.Card<SovereignBlade>(),
        "minion_strike" => ModelDb.Card<MinionStrike>(),
        "minion_dive_bomb" => ModelDb.Card<MinionDiveBomb>(),
        "minion_sacrifice" => ModelDb.Card<MinionSacrifice>(),
        "joy" => ModelDb.Card<Joy>(),
        "the_shot" => ModelDb.Card<TheShot>(),
        "sadness" => ModelDb.Card<Sadness>(),
        "wound" => ModelDb.Card<Wound>(),
        "burn" => ModelDb.Card<Burn>(),
        "dazed" => ModelDb.Card<Dazed>(),
        "void" => ModelDb.Card<MegaCrit.Sts2.Core.Models.Cards.Void>(),
        "slimed" => ModelDb.Card<Slimed>(),
        "debris" => ModelDb.Card<Debris>(),
        "curse_clumsy" => ModelDb.Card<Clumsy>(),
        "curse_decay" => ModelDb.Card<Decay>(),
        "curse_doubt" => ModelDb.Card<Doubt>(),
        "curse_injury" => ModelDb.Card<Injury>(),
        "curse_regret" => ModelDb.Card<Regret>(),
        "curse_shame" => ModelDb.Card<Shame>(),
        "curse_writhe" => ModelDb.Card<Writhe>(),
        "curse_bad_luck" => ModelDb.Card<BadLuck>(),
        "curse_debt" => ModelDb.Card<Debt>(),
        "curse_normality" => ModelDb.Card<Normality>(),
        _ => ModelDb.Card<GiantRock>()
    };

    private static async Task ExecuteModifyPowerAsync(
        Player owner,
        ICombatState combatState,
        SsaCardModel sourceCard,
        ModifyPowerOp mp,
        Dictionary<string, object?> values,
        PlayerChoiceContext choiceContext)
    {
        var amt = EvalStaticInt(mp.Amount, values);
        if (amt == 0) return;
        var targets = ResolveActors(mp.Target, owner, combatState, values).Where(a => a.IsAlive).ToList();
        foreach (var target in targets)
        {
            switch (mp.PowerId)
            {
                case "strength" or "strength_gain":
                    await PowerCmd.Apply<StrengthPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "strength_this_turn":
                    await PowerCmd.Apply<SetupStrikePower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "strength_loss_this_turn":
                    await PowerCmd.Apply<ManglePower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "vigor":
                    await PowerCmd.Apply<VigorPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "dexterity":
                    await PowerCmd.Apply<DexterityPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "thorns":
                    await PowerCmd.Apply<ThornsPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "plating":
                    await PowerCmd.Apply<PlatingPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "intangible":
                    await PowerCmd.Apply<IntangiblePower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "energy_next_turn":
                    await PowerCmd.Apply<EnergyNextTurnPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "draw_next_turn":
                    await PowerCmd.Apply<DrawCardsNextTurnPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "block_next_turn":
                    await PowerCmd.Apply<BlockNextTurnPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "star_next_turn":
                    await PowerCmd.Apply<StarNextTurnPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "focus_this_turn":
                    await PowerCmd.Apply<SynchronizePower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "stretch":
                    await PowerCmd.Apply<StretchPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "aim":
                    await PowerCmd.Apply<AimPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "focus":
                    await PowerCmd.Apply<FocusPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "doom":
                    await PowerCmd.Apply<DoomPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "impaled":
                    if (amt > 0)
                        await ArrowCmd.ShootArrowAtTarget(target, owner, choiceContext, sourceCard, () => Task.CompletedTask);
                    break;
                case "poison":
                    await PowerCmd.Apply<PoisonPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "vulnerable":
                    await PowerCmd.Apply<VulnerablePower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
                case "weak":
                    await PowerCmd.Apply<WeakPower>(choiceContext, target, amt, owner.Creature, sourceCard);
                    break;
            }
        }
    }

    private static async Task GainResourceDirectAsync(
        PlayerChoiceContext choiceContext,
        Player owner,
        string resourceId,
        int amount,
        CardModel? sourceCard = null)
    {
        if (amount <= 0) return;
        switch (resourceId)
        {
            case "energy": await PlayerCmd.GainEnergy(amount, owner); break;
            case "star": await PlayerCmd.GainStars(amount, owner); break;
            case "gold": await PlayerCmd.GainGold(amount, owner); break;
            case "forge": await ForgeCmd.Forge(amount, owner, sourceCard); break;
            case "orb_slot": await OrbCmd.AddSlots(owner, amount); break;
            case "osty_summon":
                await CreatureCmd.TriggerAnim(
                    owner.Creature,
                    MegaCrit.Sts2.Core.Models.Characters.Necrobinder.GetSummonAnimIfApplicable(owner.Character),
                    MegaCrit.Sts2.Core.Models.Characters.Necrobinder.GetSummonDelayIfApplicable(owner.Character));
                await OstyCmd.Summon(choiceContext, owner, amount, sourceCard);
                break;
            case "arrow_slot":
                for (var k = 0; k < amount; k++)
                    ArrowCmd.GainArrowSlot(owner);
                break;
            case "max_hp": await CreatureCmd.GainMaxHp(owner.Creature, amount); break;
            case "hp": await CreatureCmd.Heal(owner.Creature, amount); break;
        }
    }

    private static async Task<int> SpendResourceDirectAsync(
        PlayerChoiceContext choiceContext,
        Player owner,
        string resourceId,
        int amount,
        CardModel? cardSource,
        CardPlay? cardPlay)
    {
        if (amount <= 0) return 0;
        switch (resourceId)
        {
            case "energy":
            {
                var paid = Math.Min(owner.PlayerCombatState?.Energy ?? 0, amount);
                if (paid > 0) await PlayerCmd.LoseEnergy(paid, owner);
                return paid;
            }
            case "star":
            {
                var paid = Math.Min(owner.PlayerCombatState?.Stars ?? 0, amount);
                if (paid > 0) await PlayerCmd.LoseStars(paid, owner);
                return paid;
            }
            case "gold":
            {
                var paid = Math.Min(owner.Gold, amount);
                if (paid > 0) await PlayerCmd.LoseGold(paid, owner);
                return paid;
            }
            case "max_hp":
            {
                await CreatureCmd.LoseMaxHp(choiceContext, owner.Creature, amount, cardSource);
                return amount;
            }
            case "hp":
            {
                var results = await CreatureCmd.Damage(
                    choiceContext, owner.Creature, amount, ValueProp.Unblockable | ValueProp.Unpowered,
                    owner.Creature, cardSource, cardPlay);
                return results.Sum(r => r.UnblockedDamage);
            }
            default:
                return 0;
        }
    }

    private static async Task ChannelOrbsAsync(PlayerChoiceContext choiceContext, Player owner, string orbId, int count)
    {
        for (var k = 0; k < count; k++)
        {
            switch (orbId)
            {
                case "lightning": await OrbCmd.Channel<LightningOrb>(choiceContext, owner); break;
                case "frost": await OrbCmd.Channel<FrostOrb>(choiceContext, owner); break;
                case "dark": await OrbCmd.Channel<DarkOrb>(choiceContext, owner); break;
                case "plasma": await OrbCmd.Channel<PlasmaOrb>(choiceContext, owner); break;
                case "glass": await OrbCmd.Channel<GlassOrb>(choiceContext, owner); break;
            }
        }
    }

    private static void ApplyCombatCardModification(CardModel card, CardModKind kind, int amount, CardModLifetime lifetime)
    {
        if (card is SsaCardModel sc)
        {
            var cur = sc.CurrentSsaCard;
            var updated = cur;
            switch (kind)
            {
                case CardModKind.CostDelta:
                    _ = SsaPrelude.TryRewriteFixedEnergyCost(cur, c => c + amount, out updated);
                    break;
                case CardModKind.SetCost:
                    _ = SsaPrelude.TryRewriteFixedEnergyCost(cur, _ => amount, out updated);
                    break;
                case CardModKind.DamageDelta:
                    updated = cur with { Body = RewriteDamageDelta(cur.Body, amount) };
                    break;
                case CardModKind.BlockDelta:
                    updated = cur with { Body = RewriteBlockDelta(cur.Body, amount) };
                    break;
                case CardModKind.AddEthereal:
                    if (!cur.Shell.Keywords.Contains(StaticSingleAnthony.IR.CardKeyword.Retain)
                        && !cur.Shell.Keywords.Contains(StaticSingleAnthony.IR.CardKeyword.Ethereal))
                    {
                        updated = cur with
                        {
                            Shell = cur.Shell with { Keywords = [.. cur.Shell.Keywords, StaticSingleAnthony.IR.CardKeyword.Ethereal] }
                        };
                    }
                    if (!card.Keywords.Contains(StsCardKeyword.Retain))
                        CardCmd.ApplyKeyword(card, StsCardKeyword.Ethereal);
                    break;
            }
            sc.ApplyCombatModification(updated);
            return;
        }

        if (kind == CardModKind.SetCost)
        {
            if (lifetime == CardModLifetime.ThisTurn) card.EnergyCost.SetThisTurn(Math.Max(0, amount));
            else card.EnergyCost.SetThisCombat(Math.Max(0, amount));
        }
        else if (kind == CardModKind.CostDelta)
        {
            if (lifetime == CardModLifetime.ThisTurn) card.EnergyCost.AddThisTurn(amount);
            else card.EnergyCost.AddThisCombat(amount);
        }
        else if (kind == CardModKind.AddEthereal && !card.Keywords.Contains(StsCardKeyword.Retain))
        {
            CardCmd.ApplyKeyword(card, StsCardKeyword.Ethereal);
        }
    }

    private static SsaRegion RewriteDamageDelta(SsaRegion region, int delta) =>
        region with
        {
            Operations = region.Operations.Select(op => op switch
            {
                DealDamageOp { Amount: IntExpr.Const c } d => d with { Amount = c with { Value = Math.Max(0, c.Value + delta) } },
                _ => op
            }).ToArray()
        };

    private static SsaRegion RewriteBlockDelta(SsaRegion region, int delta) =>
        region with
        {
            Operations = region.Operations.Select(op => op switch
            {
                GainBlockOp { Amount: IntExpr.Const c } b => b with { Amount = c with { Value = Math.Max(0, c.Value + delta) } },
                _ => op
            }).ToArray()
        };

    private static int EvaluateQueryStat(Player owner, ICombatState combatState, QueryStatOp q, Dictionary<string, object?> values)
    {
        if (q.Target is TargetExpr.BoundCard bc
            && values.GetValueOrDefault(bc.CardVar.Name) is CardModel card
            && q.StatId == "base_damage")
        {
            if (card is SsaCardModel sc)
            {
                return EnumerateAllOps(sc.CurrentSsaCard.Body)
                    .OfType<DealDamageOp>()
                    .Select(d => d.Amount is IntExpr.Const c ? c.Value : 0)
                    .FirstOrDefault();
            }
            return card.DynamicVars.TryGetValue("Damage", out var dmgVar) ? (int)dmgVar.BaseValue : 0;
        }

        if (q.StatId == "hand_space")
            return Math.Max(0, 10 - (owner.PlayerCombatState?.Hand.Cards.Count ?? 0));
        if (q.StatId == "orb_count")
            return owner.PlayerCombatState?.OrbQueue.Orbs.Count ?? 0;
        if (q.StatId == "unique_orb_count")
            return owner.PlayerCombatState?.OrbQueue.Orbs.Select(o => o.Id).Distinct().Count() ?? 0;

        var actor = ResolveActors(q.Target, owner, combatState, values).FirstOrDefault();
        if (actor is null) return 0;
        return q.StatId switch
        {
            "block" => actor.Block,
            "hp" => actor.CurrentHp,
            "max_hp" => actor.MaxHp,
            _ => 0
        };
    }

    private static int QueryResource(Player owner, string resourceId) => resourceId switch
    {
        "energy" => owner.PlayerCombatState?.Energy ?? 0,
        "star" => owner.PlayerCombatState?.Stars ?? 0,
        "gold" => owner.Gold,
        "arrow_slot" or "arrow" => owner.PlayerCombatState?.AvailableArrowCount ?? 0,
        "hp" => owner.Creature.CurrentHp,
        "max_hp" => owner.Creature.MaxHp,
        _ => 0
    };

    private static int QueryPowerAmount(Creature actor, string powerId) => powerId switch
    {
        "strength" or "strength_gain" => actor.GetPowerAmount<StrengthPower>(),
        "strength_this_turn" => actor.Powers.OfType<TemporaryStrengthPower>().Sum(p => p.Amount),
        "vigor" => actor.GetPowerAmount<VigorPower>(),
        "dexterity" => actor.GetPowerAmount<DexterityPower>(),
        "thorns" => actor.GetPowerAmount<ThornsPower>(),
        "plating" => actor.GetPowerAmount<PlatingPower>(),
        "intangible" => actor.GetPowerAmount<IntangiblePower>(),
        "energy_next_turn" => actor.GetPowerAmount<EnergyNextTurnPower>(),
        "draw_next_turn" => actor.GetPowerAmount<DrawCardsNextTurnPower>(),
        "block_next_turn" => actor.GetPowerAmount<BlockNextTurnPower>(),
        "star_next_turn" => actor.GetPowerAmount<StarNextTurnPower>(),
        "focus_this_turn" => actor.GetPowerAmount<TemporaryFocusPower>(),
        "stretch" => actor.GetPowerAmount<StretchPower>(),
        "aim" => actor.GetPowerAmount<AimPower>(),
        "focus" => actor.GetPowerAmount<FocusPower>(),
        "doom" => actor.GetPowerAmount<DoomPower>(),
        "impaled" => ArrowCmd.CreatureIsImpaledByArrow(actor) ? Math.Max(1, actor.GetPowerAmount<ImpaledPower>()) : 0,
        "poison" => actor.GetPowerAmount<PoisonPower>(),
        "vulnerable" => actor.GetPowerAmount<VulnerablePower>(),
        "weak" => actor.GetPowerAmount<WeakPower>(),
        _ => 0
    };

    private static int QueryCounter(Player owner, ICombatState combatState, string counterId)
    {
        var history = CombatManager.Instance.History;
        return counterId switch
        {
            "cards_exhausted_this_turn" => history.Entries.OfType<CardExhaustedEntry>()
                .Count(e => e.HappenedThisTurn(combatState) && e.Card.Owner == owner),
            "ethereal_cards_played_combat" => history.CardPlaysStarted
                .Count(e => e.CardPlay.Card.Owner == owner && e.CardPlay.Card.Keywords.Contains(StsCardKeyword.Ethereal)),
            "cards_played_this_turn" => history.CardPlaysStarted
                .Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Card.Owner == owner),
            "attacks_played_this_turn" => history.CardPlaysStarted
                .Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Card.Owner == owner && e.CardPlay.Card.Type == StsCardType.Attack),
            "skills_played_this_turn" => history.CardPlaysStarted
                .Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Card.Owner == owner && e.CardPlay.Card.Type == StsCardType.Skill),
            "cards_discarded_this_turn" => history.Entries.OfType<CardDiscardedEntry>()
                .Count(e => e.HappenedThisTurn(combatState) && e.Card.Owner == owner),
            "energy_spent_this_turn" => history.Entries.OfType<EnergySpentEntry>()
                .Where(e => e.HappenedThisTurn(combatState) && e.Actor == owner.Creature)
                .Sum(e => e.Amount),
            "stars_gained_this_turn" => history.Entries.OfType<StarsModifiedEntry>()
                .Where(e => e.HappenedThisTurn(combatState) && e.Amount > 0 && e.Actor == owner.Creature)
                .Sum(e => e.Amount),
            "hp_loss_events_this_turn" => history.Entries.OfType<DamageReceivedEntry>()
                .Count(e => e.HappenedThisTurn(combatState) && e.Receiver == owner.Creature && e.Result.UnblockedDamage > 0),
            "hp_loss_events_combat" => history.Entries.OfType<DamageReceivedEntry>()
                .Count(e => e.Receiver == owner.Creature && e.Result.UnblockedDamage > 0),
            "melodies_played_this_turn" => MelodyCmd.MelodiesThisTurn(owner),
            "melody_wah_played_this_turn" => history.CardPlaysFinished
                .Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Card.Owner == owner && e.CardPlay.Card.Tags.Contains(CardTag.Wah)),
            "melody_cho_played_this_turn" => history.CardPlaysFinished
                .Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Card.Owner == owner && e.CardPlay.Card.Tags.Contains(CardTag.Cho)),
            "melody_ki_played_this_turn" => history.CardPlaysFinished
                .Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Card.Owner == owner && e.CardPlay.Card.Tags.Contains(CardTag.Ki)),
            "cards_with_strike_tag_or_name" => CardPile.GetCards(owner, PileType.Hand, PileType.Draw, PileType.Discard, PileType.Play)
                .Count(c => MatchesPredicate(c, "strike")),
            _ => 0
        };
    }

    private static bool HasOrb(Player owner, string orbId)
    {
        var orbs = owner.PlayerCombatState?.OrbQueue.Orbs;
        if (orbs is null) return false;
        return orbId switch
        {
            "lightning" => orbs.Any(o => o is LightningOrb),
            "frost" => orbs.Any(o => o is FrostOrb),
            "dark" => orbs.Any(o => o is DarkOrb),
            "plasma" => orbs.Any(o => o is PlasmaOrb),
            "glass" => orbs.Any(o => o is GlassOrb),
            _ => false
        };
    }

    private static IReadOnlyList<CardModel> ResolvePoolCandidates(Player owner, string poolId) => poolId switch
    {
        "colorless_pool" => SsaRunManager.IsAnyRunActive
            ? ModelDb.CardPool<SsaColorlessCardPool>().AllCards.ToList()
            : ModelDb.CardPool<ColorlessCardPool>().AllCards.ToList(),
        _ => owner.Character.CardPool.GetUnlockedCards(owner.UnlockState, owner.RunState.CardMultiplayerConstraint).ToList()
    };

    private static IReadOnlyList<CardModel> GetPileCards(Player owner, ZoneId zone) =>
        CardPile.Get(ToStsPileType(zone), owner)?.Cards ?? Array.Empty<CardModel>();

    private static PileType ToStsPileType(ZoneId zone) => zone switch
    {
        ZoneId.Hand => PileType.Hand,
        ZoneId.Draw => PileType.Draw,
        ZoneId.Discard => PileType.Discard,
        ZoneId.Exhaust => PileType.Exhaust,
        ZoneId.Play => PileType.Play,
        _ => PileType.Hand
    };

    private static bool EvaluateComparison(int left, CompareOp op, int right) => op switch
    {
        CompareOp.GreaterThan => left > right,
        CompareOp.GreaterOrEqual => left >= right,
        CompareOp.Equal => left == right,
        CompareOp.LessOrEqual => left <= right,
        CompareOp.LessThan => left < right,
        _ => false
    };

    private static List<CardModel> AsCardList(object? val) => val switch
    {
        CardModel single => [single],
        List<CardModel> list => list,
        IEnumerable<CardModel> seq => seq.ToList(),
        _ => []
    };

    private static IReadOnlyList<Creature> ResolveActors(
        TargetExpr target,
        Player owner,
        ICombatState combatState,
        Dictionary<string, object?> values) => target switch
    {
        TargetExpr.PlayerSelf => [owner.Creature],
        TargetExpr.SelectedEnemy se => values.GetValueOrDefault(se.EnemyVar.Name) is Creature c ? [c] : [],
        TargetExpr.AllEnemies => combatState.HittableEnemies.Where(e => e.IsAlive).ToList(),
        TargetExpr.RandomEnemy => combatState.HittableEnemies.Where(e => e.IsAlive).ToList() is { Count: > 0 } alive
            ? [owner.RunState.Rng.CombatTargets.NextItem(alive)!]
            : [],
        TargetExpr.BoundActor ba => values.GetValueOrDefault(ba.ActorVar.Name) is Creature b ? [b] : [],
        _ => []
    };
}
