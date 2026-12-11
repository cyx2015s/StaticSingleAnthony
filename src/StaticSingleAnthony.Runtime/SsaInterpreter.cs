using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Runtime;

public sealed record CustomOpRuntimeContext(
    MockCombatState State,
    MockCardInstance? HostCard,
    SsaRuntimeFrame Frame,
    Func<SsaRegion, object?> ExecuteRegion,
    Func<IntExpr, int> EvalInt,
    Func<TargetExpr, IReadOnlyList<MockActor>> ResolveActors);

/// <summary>
/// Pure-C# tree-SSA interpreter with lexical closure continuations, pre-play secondary cost lifecycle,
/// Replay/AutoPlay semantics, and recursion guard.
/// </summary>
public sealed class SsaInterpreter(SsaExtensionRegistry registry)
{
    private const int MaximumTriggerDepth = 64;
    private const int MaximumPlayDepth = 24;
    private int _triggerDepth;
    private int _playDepth;
    private readonly HashSet<MockCardInstance> _inFlightAutoPlay = new(ReferenceEqualityComparer.Instance);
    private int _dynVarCounter;
    private readonly Dictionary<string, Func<CustomOp, CustomOpRuntimeContext, object?>> _customOpExecutors = new(StringComparer.Ordinal);

    public void RegisterCustomOpExecutor(string ns, string opcode, Func<CustomOp, CustomOpRuntimeContext, object?> executor) =>
        _customOpExecutors[$"{ns}:{opcode}"] = executor;

    public void RegisterCard(MockCombatState state, MockCardInstance card)
    {
        if (!state.ArmedPassiveInstanceIds.Add(card.InstanceId)) return;
        foreach (var op in card.CurrentCardDefinition.Passives.Operations)
        {
            if (op is OnEventOp ev)
            {
                var captured = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["%player"] = state.Player.Actor,
                    ["%all_enemies"] = state.Enemies.Where(e => e.IsAlive).ToList(),
                    ["%self"] = card
                };
                ArmListener(state, ev, captured, card, armedByPlayId: -1, frame: null);
            }
        }
        if (card.CurrentCardDefinition.Passives.Operations.OfType<OnEventOp>().Any(op => op.EventId == "self_entered_combat"))
            DispatchEvent(state, "self_entered_combat", card, null, sourcePlayId: -1);
    }

    public void AddCardToZone(MockCombatState state, MockCardInstance card, ZoneId zone)
    {
        RegisterCard(state, card);
        card.CurrentZone = zone;
        if (zone != ZoneId.Play)
            state.Player.GetZone(zone).Add(card);
    }

    /// <summary>
    /// Evaluates card playability strictly by dry-running Prelude guard checks (RequireResourceOp / RequireGateOp),
    /// with zero state mutation. Supports full pure SSA queries in Prelude (e.g. Grand Finale empty draw pile).
    /// </summary>
    public bool CanPlay(MockCombatState state, MockCardInstance card, PlayMode mode = PlayMode.Normal)
    {
        if (mode == PlayMode.Normal && (state.PlayerTurnEnded || state.TurnPlayLimitRemaining is <= 0))
            return false;
        RegisterCard(state, card);
        var def = card.CurrentCardDefinition;
        var frame = new SsaRuntimeFrame(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["%player"] = state.Player.Actor,
            ["%all_enemies"] = state.Enemies.Where(e => e.IsAlive).ToList(),
            ["%self"] = card
        }, mode, -1);
        return CheckPreludeGuards(state, def, GetPlayPrelude(state, card, mode), frame);
    }

    private Func<MockCardInstance, bool> ResolvePredicate(
        MockCombatState state,
        string predicateId,
        bool defaultIfUnknown,
        bool useLocalCost = false)
    {
        if (predicateId == "upgradable")
            return card => !card.Upgraded;
        if (predicateId == "fixed_energy_cost")
            return card => !SsaPrelude.HasEnergyCostX(card.CurrentCardDefinition.Prelude);
        if (predicateId is "zero_cost" or "zero_cost_standard_card" or "zero_cost_attack" or "non_zero_cost" or "cost_at_least_2")
            return card =>
            {
                var isX = SsaPrelude.HasEnergyCostX(card.CurrentCardDefinition.Prelude);
                var cost = useLocalCost ? GetLocalEnergyCost(state, card) : GetDynamicEnergyCost(state, card);
                return predicateId switch
                {
                    "zero_cost" => !isX && cost == 0,
                    "zero_cost_standard_card" => !isX && cost == 0 && !state.PredicateEvaluators["status"](card) && !state.PredicateEvaluators["curse"](card),
                    "zero_cost_attack" => !isX && cost == 0 && card.CurrentCardDefinition.Shell.Type == CardType.Attack,
                    "non_zero_cost" => isX || cost != 0,
                    _ => cost >= 2
                };
            };
        if (state.PredicateEvaluators.TryGetValue(predicateId, out var fn))
            return fn;
        if (registry.Predicates.TryGetValue(predicateId, out var desc) && desc.CardMatcher is not null)
            return c => desc.CardMatcher(c.CurrentCardDefinition);
        return _ => defaultIfUnknown;
    }

    private bool MatchesCostRule(MockCombatState state, MockCardInstance card, ActiveCardCostRule rule, bool playing = false) =>
        rule.RemainingCount is null or > 0
        && (!rule.HandOrPlayOnly || playing || card.CurrentZone is ZoneId.Hand or ZoneId.Play)
        && ResolvePredicate(state, rule.PredicateId, defaultIfUnknown: false, useLocalCost: true)(card);

    private static bool IsFreeFromVoidForm(MockCombatState state, MockCardInstance card) =>
        state.VoidFormPlaysRemaining > 0 && card.CurrentZone is ZoneId.Hand or ZoneId.Play;

    private static bool IsCorruptedSkill(MockCombatState state, MockCardInstance card) =>
        state.ActiveRules.Contains("ironclad_corruption") && card.CurrentCardDefinition.Shell.Type == CardType.Skill;

    private static int GetLocalEnergyCost(MockCombatState state, MockCardInstance card)
    {
        var def = card.CurrentCardDefinition;
        if (SsaPrelude.HasEnergyCostX(def.Prelude))
            return Math.Max(0, state.Player.GetResource("energy"));

        var cost = SsaPrelude.GetDisplayEnergyCost(def);
        if (cost < 0)
            return 0;
        foreach (var modifier in card.EnergyCostModifiers)
            cost = modifier.Absolute ? modifier.Amount : cost + modifier.Amount;
        return cost;
    }

    public int GetDynamicEnergyCost(MockCombatState state, MockCardInstance card)
    {
        var cost = GetLocalEnergyCost(state, card);
        if (SsaPrelude.HasEnergyCostX(card.CurrentCardDefinition.Prelude))
            return cost;
        if (TryEvaluateConditionalCost(state, card, cost, out var conditionalCost))
            cost = conditionalCost;
        var pinpointPerSkill = GetApplyRuleConstAmount(card.CurrentCardDefinition, "silent_pinpoint_cost_per_skill");
        if (pinpointPerSkill > 0 && state.SkillsPlayedThisTurn > 0)
            cost = Math.Max(0, cost - pinpointPerSkill * state.SkillsPlayedThisTurn);
        var costUpTurn = state.Player.Actor.Powers.GetValueOrDefault("increase_all_costs_turn");
        if (costUpTurn > 0)
            cost += costUpTurn;
        foreach (var rule in state.CardCostRules)
        {
            if (MatchesCostRule(state, card, rule))
                cost = rule.NewCost;
        }
        return IsFreeFromVoidForm(state, card) || IsCorruptedSkill(state, card) ? 0 : Math.Max(0, cost);
    }

    public int GetDynamicStarCost(MockCombatState state, MockCardInstance card)
    {
        var def = card.CurrentCardDefinition;
        if (SsaPrelude.HasStarCostX(def.Prelude))
            return Math.Max(0, state.Player.GetResource("star"));
        return card.FreeStarsThisTurn || card.FreeStarsThisCombat || IsFreeFromVoidForm(state, card)
            ? 0 : Math.Max(0, def.Shell.StarCost);
    }

    private SsaRegion GetPlayPrelude(MockCombatState state, MockCardInstance card, PlayMode mode)
    {
        var definition = card.CurrentCardDefinition;
        if (mode != PlayMode.Normal)
            return definition.Prelude;

        var energy = GetDynamicEnergyCost(state, card);
        var star = GetDynamicStarCost(state, card);
        var prelude = definition.Prelude;
        SsaOp RewritePayment(SsaOp op)
        {
            if (op is not IfOp branch)
                return op;
            var payment = branch.Then.Operations.OfType<RequireResourceOp>().FirstOrDefault(r =>
                r.Result.Name is "%pre_can_star" or "%pre_can_energy");
            if (payment is not { Amount: IntExpr.Const original })
                return op;

            var cost = payment.ResourceId == "energy" ? energy : star;
            if (cost == original.Value)
                return op;
            return branch with
            {
                Then = branch.Then with
                {
                    Operations = branch.Then.Operations.Select(op => op switch
                    {
                        RequireResourceOp require when require == payment => require with { Amount = original with { Value = cost } },
                        SpendResourceOp spend when spend.ResourceId == payment.ResourceId && spend.Amount is IntExpr.Const amount =>
                            spend with { Amount = amount with { Value = cost } },
                        _ => op
                    }).ToArray()
                }
            };
        }

        return prelude with { Operations = prelude.Operations.Select(RewritePayment).ToArray() };
    }

    private sealed class MockReadOnlyBackend(SsaInterpreter interp, MockCombatState state) : ISsaReadOnlyBackend<MockCardInstance>
    {
        public bool TryQueryStat(TargetExpr target, string statId, Dictionary<string, object?> values, out int value)
        {
            if (state.StatQueries.TryGetValue(statId, out var query))
            {
                var card = target is TargetExpr.BoundCard bound
                    ? values.GetValueOrDefault(bound.CardVar.Name) as MockCardInstance
                    : null;
                if (target is TargetExpr.BoundCard && card is null)
                {
                    value = 0;
                    return false;
                }
                value = query(state, target, card);
                return true;
            }
            if (state.ActorStatQueries.TryGetValue(statId, out var actorQuery))
            {
                var actor = ResolveActors(target, state, values).FirstOrDefault();
                value = actor is null ? 0 : actorQuery(actor);
                return actor is not null;
            }
            if (statId == "top_of_draw")
            {
                value = state.Player.Draw.Count > 0 && values.GetValueOrDefault("%self") is MockCardInstance si && ReferenceEquals(state.Player.Draw[0], si) ? 1 : 0;
                return true;
            }
            if (statId == "has_wah_or_ki") { value = (state.HeldMelodies.Contains("wah") || state.HeldMelodies.Contains("ki")) ? 1 : 0; return true; }
            if (statId == "has_cho_or_ki") { value = (state.HeldMelodies.Contains("cho") || state.HeldMelodies.Contains("ki")) ? 1 : 0; return true; }
            if (statId == "has_wah_or_cho") { value = (state.HeldMelodies.Contains("wah") || state.HeldMelodies.Contains("cho")) ? 1 : 0; return true; }
            if (statId == "hand_space") { value = Math.Max(0, 10 - state.Player.Hand.Count); return true; }
            if (statId == "orb_count") { value = state.Player.Orbs.Count; return true; }
            if (statId == "unique_orb_count") { value = state.Player.Orbs.Distinct(StringComparer.Ordinal).Count(); return true; }
            if (statId == "enemies_count") { value = state.Enemies.Count(e => e.IsAlive); return true; }
            if (target is TargetExpr.PlayerSelf || (target is TargetExpr.BoundActor ba && ba.ActorVar.Name == "%player"))
            {
                value = statId switch
                {
                    "block" => state.Player.Actor.Block,
                    "hp" => state.Player.Actor.Hp,
                    "max_hp" => state.Player.Actor.MaxHp,
                    _ => 0
                };
                return true;
            }
            value = 0;
            return false;
        }
        public int QueryResource(string resourceId) => state.Player.GetResource(resourceId);
        public int QueryCounter(string counterId) => state.GetCounter(counterId);
        public bool TryQueryPower(TargetExpr target, string powerId, Dictionary<string, object?> values, out int value)
        {
            if (target is TargetExpr.PlayerSelf || (target is TargetExpr.BoundActor ba && ba.ActorVar.Name == "%player"))
            {
                value = state.Player.Actor.Powers.GetValueOrDefault(powerId);
                return true;
            }
            value = 0;
            return false;
        }
        public bool HasOrb(string orbId) => state.Player.Orbs.Any(o => string.Equals(o, orbId, StringComparison.OrdinalIgnoreCase));
        public IReadOnlyList<MockCardInstance> GetZoneCards(ZoneId zone) => state.Player.GetZone(zone);
        public bool MatchesPredicate(MockCardInstance c, string predicateId) => interp.ResolvePredicate(state, predicateId, defaultIfUnknown: false, useLocalCost: true)(c);
        public IReadOnlyList<MockCardInstance> AsCardList(object? val) => val switch
        {
            List<MockCardInstance> list => list,
            IReadOnlyList<MockCardInstance> ro => ro,
            MockCardInstance single => [single],
            _ => []
        };
    }

    private bool TryEvaluateConditionalCost(MockCombatState state, MockCardInstance card, int currentCost, out int modifiedCost)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["%player"] = state.Player.Actor,
            ["%self"] = card
        };
        var backend = new MockReadOnlyBackend(this, state);
        if (SsaPureEvalEngine.TryEvalConditionalCostMod(card.CurrentCardDefinition, currentCost, values, backend, out var modDec))
        {
            modifiedCost = Math.Max(0, (int)modDec);
            return true;
        }
        modifiedCost = currentCost;
        return false;
    }

    private bool CheckPreludeGuards(MockCombatState state, SsaCard def, SsaRegion region, SsaRuntimeFrame frame)
    {
        foreach (var op in region.Operations)
        {
            switch (op)
            {
                case QueryStatOp stat:
                    var backend = new MockReadOnlyBackend(this, state);
                    frame.Values[stat.Result.Name] = backend.TryQueryStat(stat.Target, stat.StatId, frame.Values, out var value) ? value : 0;
                    break;
                case QueryPlayFlagOp qpf:
                    frame.Values[qpf.Result.Name] = qpf.Flag switch
                    {
                        PlayFlag.IsAutoPlay => frame.Mode == PlayMode.AutoPlay,
                        PlayFlag.IsReplay => frame.Mode == PlayMode.Replay,
                        PlayFlag.IsTriggered => frame.PlayId < 0 && frame.Mode == PlayMode.Normal,
                        _ => false
                    };
                    break;
                case BoolConstOp bc:
                    frame.Values[bc.Result.Name] = bc.Value;
                    break;
                case BoolCombineOp bco:
                {
                    var l = (bool)frame.Values[bco.Left.Name]!;
                    var r = bco.Right is not null && (bool)frame.Values[bco.Right.Name]!;
                    frame.Values[bco.Result.Name] = bco.Kind switch
                    {
                        BoolOpKind.And => l && r,
                        BoolOpKind.Or => l || r,
                        BoolOpKind.Not => !l,
                        _ => false
                    };
                    break;
                }
                case FilterZoneOp fz:
                {
                    var pred = ResolvePredicate(state, fz.PredicateId, defaultIfUnknown: true);
                    frame.Values[fz.Result.Name] = state.Player.GetZone(fz.Zone).Where(pred).ToList();
                    break;
                }
                case CheckCardOp chk:
                {
                    var pred = ResolvePredicate(state, chk.PredicateId, defaultIfUnknown: true);
                    var cardInst = frame.Values.GetValueOrDefault(chk.Card.Name) as MockCardInstance;
                    frame.Values[chk.Result.Name] = cardInst is not null && pred(cardInst);
                    break;
                }
                case CountBagOp cb:
                    frame.Values[cb.Result.Name] = AsCardList(frame.Values[cb.Bag.Name]).Count;
                    break;
                case QueryResourceOp qr:
                    frame.Values[qr.Result.Name] = state.Player.GetResource(qr.ResourceId);
                    break;
                case QueryCounterOp qc:
                    frame.Values[qc.Result.Name] = qc.CounterId == "prior_attack_hits_target"
                        ? (frame.Values.TryGetValue("%__prior_attack_hits_target", out var pah) && pah is int pi ? pi : 0)
                        : state.GetCounter(qc.CounterId);
                    break;
                case QueryPowerOp qp:
                {
                    var actor = ResolveActors(qp.Target, state, frame).FirstOrDefault();
                    frame.Values[qp.Result.Name] = actor is null ? 0 : actor.Powers.GetValueOrDefault(qp.PowerId);
                    break;
                }
                case HasOrbOp ho:
                    frame.Values[ho.Result.Name] = state.Player.Orbs.Contains(ho.OrbId, StringComparer.Ordinal);
                    break;
                case AddIntOp ai:
                    frame.Values[ai.Result.Name] = EvalInt(ai.Left, frame) + EvalInt(ai.Right, frame);
                    break;
                case SubIntOp si:
                    frame.Values[si.Result.Name] = EvalInt(si.Left, frame) - EvalInt(si.Right, frame);
                    break;
                case CompareIntOp ci:
                {
                    var l = EvalInt(ci.Left, frame);
                    var r = EvalInt(ci.Right, frame);
                    frame.Values[ci.Result.Name] = ci.Op switch
                    {
                        CompareOp.GreaterThan => l > r,
                        CompareOp.GreaterOrEqual => l >= r,
                        CompareOp.Equal => l == r,
                        CompareOp.LessOrEqual => l <= r,
                        CompareOp.LessThan => l < r,
                        _ => false
                    };
                    break;
                }
                case RequireResourceOp rr:
                {
                    var req = EvalInt(rr.Amount, frame);
                    frame.Values[rr.Result.Name] = state.Player.GetResource(rr.ResourceId) >= req;
                    break;
                }
                case RequireGateOp rg:
                    if (!(bool)frame.Values[rg.Condition.Name]!)
                        return false;
                    break;
                case IfOp ifOp:
                    var cond = (bool)frame.Values[ifOp.Condition.Name]!;
                    var sub = cond ? ifOp.Then : ifOp.Else;
                    if (sub is not null && !CheckPreludeGuards(state, def, sub,
                        new SsaRuntimeFrame(new Dictionary<string, object?>(frame.Values, StringComparer.Ordinal), frame.Mode, frame.PlayId)))
                        return false;
                    break;
            }
        }
        return true;
    }

    public PrePlayCommitSnapshot PlayCard(
        MockCombatState state,
        MockCardInstance card,
        MockActor? selectedEnemy = null,
        PlayMode mode = PlayMode.Normal,
        PrePlayCommitSnapshot? inheritedPrePlay = null,
        int spentEnergyX = 0,
        int spentStarX = 0,
        bool forceExhaust = false)
    {
        if (_playDepth >= MaximumPlayDepth)
        {
            return new PrePlayCommitSnapshot(
                new Dictionary<string, bool>(StringComparer.Ordinal),
                new Dictionary<string, int>(StringComparer.Ordinal));
        }
        _playDepth++;
        var playingCount = state.PlayingCards.Count;
        var previousActivePlayCost = card.EnergySpentOnActivePlay;
        try
        {
        RegisterCard(state, card);
        var def = card.CurrentCardDefinition;
        if (!CanPlay(state, card, mode))
            throw new InvalidOperationException($"Card '{def.Shell.ChineseTitle}' failed Prelude CanPlay precondition in mode {mode}.");

        var playId = state.NextPlayId++;
        state.EventLog.Add($"Play[{playId}]({mode}): {def.Shell.ChineseTitle}");

        var playPrelude = GetPlayPrelude(state, card, mode);
        if (mode != PlayMode.Replay && card.CurrentZone != ZoneId.Play)
            MoveOutForPlay(state, card);
        state.PlayingCards.Add(card);
        var exhaustForCorruption = IsCorruptedSkill(state, card);

        // 1. Resolve general PrePlayCosts (e.g. Ninjutsu X SpendAllX) BEFORE Prelude/Body
        var commit = ResolvePrePlayCosts(state, card, mode, inheritedPrePlay);

        // 2. Build initial SSA frame
        var frame = new SsaRuntimeFrame(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["%player"] = state.Player.Actor,
            ["%all_enemies"] = state.Enemies.Where(e => e.IsAlive).ToList(),
            ["%self"] = card,
            ["%target"] = selectedEnemy,
            ["%__play_start_stretch"] = state.Player.Actor.Powers.GetValueOrDefault("stretch"),
            ["%__prior_attack_hits_target"] = selectedEnemy?.AttackHitsReceivedThisTurn ?? 0
        }, mode, playId);

        foreach (var kv in commit.BoolBindings) frame.Values[kv.Key] = kv.Value;
        foreach (var kv in commit.IntBindings) frame.Values[kv.Key] = kv.Value;

        // Capture the costs before consuming one-use rules or executing the card body.
        var playLimitAtStart = state.TurnPlayLimitRemaining;
        var energyBeforePrelude = state.EnergySpentThisTurn;
        _ = ExecuteRegion(state, card, playPrelude, frame);
        card.EnergySpentOnActivePlay = state.EnergySpentThisTurn - energyBeforePrelude;
        if (mode != PlayMode.Replay)
        {
            foreach (var rule in state.CardCostRules)
            {
                if (rule.RemainingCount is > 0 && MatchesCostRule(state, card, rule, playing: true))
                    rule.RemainingCount--;
            }
            state.CardCostRules.RemoveAll(rule => rule.RemainingCount is <= 0);
        }

        if (spentEnergyX > 0 && SsaPrelude.HasEnergyCostX(def.Prelude))
            frame.Values[SsaPrelude.EnergyXValue.Name] = spentEnergyX;
        if (spentStarX > 0 && SsaPrelude.HasStarCostX(def.Prelude))
            frame.Values[SsaPrelude.StarXValue.Name] = spentStarX;

        foreach (var (id, stacks) in state.Player.Actor.Powers.ToArray())
            if (stacks > 0 && registry.Powers.GetValueOrDefault(id)?.BeforeCardPlayResourceGain is { } resource)
                GainResource(state, resource, stacks, playId);

        var replayAttack = mode != PlayMode.Replay && def.Shell.Type == CardType.Attack
            && state.RuleAmounts.GetValueOrDefault("ironclad_replay_next_attacks") > 0;
        if (replayAttack)
            state.RuleAmounts["ironclad_replay_next_attacks"]--;

        // Record tags at play start. A nested play or a reset during the body can change the held set.
        var gainedMelodies = new List<string>(3);
        if (state.PredicateEvaluators["wah"](card))
        {
            state.MelodyWahPlayedThisTurn++;
            if (state.HeldMelodies.Add("wah")) gainedMelodies.Add("wah");
        }
        if (state.PredicateEvaluators["cho"](card))
        {
            state.MelodyChoPlayedThisTurn++;
            if (state.HeldMelodies.Add("cho")) gainedMelodies.Add("cho");
        }
        if (state.PredicateEvaluators["ki"](card))
        {
            state.MelodyKiPlayedThisTurn++;
            if (state.HeldMelodies.Add("ki")) gainedMelodies.Add("ki");
        }
        var completedMelodies = gainedMelodies.Count > 0 && state.HeldMelodies.Count == 3;

        // 4. Execute SSA Body
        _ = ExecuteRegion(state, card, def.Body, frame);

        if (playLimitAtStart is > 0 && mode == PlayMode.Normal && state.TurnPlayLimitRemaining is > 0)
            state.TurnPlayLimitRemaining = Math.Max(0, state.TurnPlayLimitRemaining.Value - 1);

        // 5. Destination after play (Exhaust / Power / Discard)
        if (def.Shell.Type == CardType.Power)
        {
            card.CurrentZone = ZoneId.Play;
        }
        else if (forceExhaust || exhaustForCorruption || def.Shell.Keywords.Contains(CardKeyword.Exhaust))
        {
            state.MoveCard(card, ZoneId.Exhaust);
            state.RecordCardExhausted();
            DispatchEvent(state, "self_exhausted", card, null, playId);
            DispatchEvent(state, "card_exhausted", card, null, playId);
        }
        else if (card.CurrentZone == ZoneId.Play)
        {
            state.MoveCard(card, ZoneId.Discard);
        }

        state.CompletedPlaysThisTurn++;
        // 6. Track turn play counters & Fool Melody tags + Post-play lifecycle hooks
        if (mode != PlayMode.Replay)
        {
            state.PlayedCardsThisTurn.Add(card);
            state.CardsPlayedThisTurn++;
            state.CardsPlayedCombat++;
            if (def.Shell.Type == CardType.Attack) state.AttacksPlayedThisTurn++;
            if (def.Shell.Type == CardType.Skill) state.SkillsPlayedThisTurn++;
            if (def.Shell.Keywords.Contains(CardKeyword.Ethereal)) state.EtherealCardsPlayedCombat++;
        }
        foreach (var melody in gainedMelodies)
        {
            DispatchEvent(state, $"melody_{melody}_gained", card, null, playId);
            DispatchEvent(state, "melody_gained", card, null, playId);
        }
        if (completedMelodies)
            DispatchEvent(state, "all_melodies_collected", card, null, playId);

        foreach (var hook in state.PostPlayHooks)
            hook.OnAfterCardPlayed(state, card, mode);

        // 7. Fire play-related OnEvent listeners (Replays do not re-arm Replay/Nth counters)
        if (mode != PlayMode.Replay)
        {
            DispatchPlayEvents(state, playId, new ReplaySource(card, selectedEnemy, commit,
                Convert.ToInt32(frame.Values.GetValueOrDefault(SsaPrelude.EnergyXValue.Name)),
                Convert.ToInt32(frame.Values.GetValueOrDefault(SsaPrelude.StarXValue.Name))));
            if (state.PredicateEvaluators["soul"](card))
                DispatchEvent(state, "soul_played", card, null, playId);
            if (def.Shell.Keywords.Contains(CardKeyword.Ethereal))
                DispatchEvent(state, "ethereal_played", card, null, playId);
        }

        var replayTgt = frame.Values.GetValueOrDefault("%target") as MockActor ?? state.Enemies.FirstOrDefault(e => e.IsAlive);
        if (replayAttack)
            PlayCard(state, card, replayTgt, PlayMode.Replay, inheritedPrePlay: commit,
                spentEnergyX: Convert.ToInt32(frame.Values.GetValueOrDefault(SsaPrelude.EnergyXValue.Name)),
                spentStarX: Convert.ToInt32(frame.Values.GetValueOrDefault(SsaPrelude.StarXValue.Name)));
        if (mode == PlayMode.Normal)
        {
            if (def.Shell.Type == CardType.Skill
                && state.RuleAmounts.TryGetValue("silent_replay_next_skills", out var skillRep)
                && skillRep > 0)
            {
                state.RuleAmounts["silent_replay_next_skills"] = skillRep - 1;
                PlayCard(state, card, replayTgt, PlayMode.Replay);
            }
            else if (def.Shell.Type == CardType.Power
                && state.RuleAmounts.TryGetValue("defect_signal_boost", out var pwrRep)
                && pwrRep > 0)
            {
                state.RuleAmounts["defect_signal_boost"] = pwrRep - 1;
                PlayCard(state, card, replayTgt, PlayMode.Replay);
            }
            for (var rep = 0; rep < card.BaseReplayCount; rep++)
                PlayCard(state, card, replayTgt, PlayMode.Replay);
        }

        if (mode != PlayMode.Replay)
            card.EnergyCostModifiers.RemoveAll(modifier => modifier.ExpiresOnPlay);
        if (mode == PlayMode.Normal && state.VoidFormPlaysRemaining > 0)
            state.VoidFormPlaysRemaining--;
        if (_playDepth == 1 && state.EndTurnRequested)
        {
            state.EndTurnRequested = false;
            FireTurnEnd(state);
            state.PlayerTurnEnded = true;
        }

        return commit;
        }
        finally
        {
            card.EnergySpentOnActivePlay = previousActivePlayCost;
            if (state.PlayingCards.Count > playingCount)
                state.PlayingCards.RemoveAt(playingCount);
            _playDepth--;
        }
    }

    public void FireTurnEnd(MockCombatState state)
    {
        state.EventLog.Add($"TurnEnd(T{state.TurnNumber})");
        DispatchEvent(state, "turn_end", eventCard: null, eventActor: null, sourcePlayId: -1);
        foreach (var enemy in state.Enemies.Where(e => e.IsAlive).ToArray())
        {
            var doom = enemy.Powers.GetValueOrDefault("doom");
            if (doom > 0 && doom >= enemy.Hp)
            {
                if (!enemy.IsInvincible)
                {
                    enemy.Hp = 0;
                    DispatchEvent(state, "fatal", eventCard: null, eventActor: enemy, sourcePlayId: -1);
                }
                else
                {
                    enemy.ApplyHpDamage(doom);
                }
            }
        }
        state.Listeners.RemoveAll(l => l.Lifetime == EventLifetime.ThisTurn);
        foreach (var listener in state.Listeners)
        {
            foreach (var slotName in listener.TurnEndResetSlots)
                listener.InstanceState[slotName] = listener.InitialState[slotName];
        }
        state.CardCostRules.RemoveAll(r => r.Lifetime == EventLifetime.ThisTurn);
        state.DamageMultiplierRules.RemoveAll(r => r.Lifetime == EventLifetime.ThisTurn);
        state.TurnCardMultiplierRules.RemoveAll(r => r.Lifetime == EventLifetime.ThisTurn);
        state.TurnDrawLimitRemaining = null;
        state.TurnPlayLimitRemaining = null;
        state.Player.Actor.Powers["dexterity_this_turn"] = 0;
        state.Player.Actor.Powers["focus_this_turn"] = 0;
        state.Player.Actor.Powers["increase_all_costs_turn"] = 0;
        state.Player.Actor.Powers["quietus"] = 0;
        if (state.Player.Actor.Powers.GetValueOrDefault("no_block") > 0)
            state.Player.Actor.Powers["no_block"]--;
        foreach (var enemy in state.Enemies)
        {
            if (enemy.Powers.GetValueOrDefault("debilitate") > 0)
                enemy.Powers["debilitate"]--;
        }
        state.ActiveRules.Remove("silent_double_block_this_turn");
        state.RuleAmounts.Remove("silent_replay_next_skills");
        state.RuleAmounts.Remove("ironclad_replay_next_attacks");
        state.ActiveRules.Remove("ironclad_replay_next_attacks");
        if (state.ActiveRules.Contains("silent_double_attack_next_turn")
            && state.TurnNumber > state.DoubleDamageNextTurnArmingTurn)
        {
            state.ActiveRules.Remove("silent_double_attack_next_turn");
        }
        foreach (var c in state.AllDeckZones().Concat(state.Player.Exhaust).Concat(state.PlayingCards).Distinct())
        {
            c.TurnOverrideDefinition = null;
            c.FreeStarsThisTurn = false;
            c.EnergyCostModifiers.RemoveAll(modifier => modifier.Lifetime == CardModLifetime.ThisTurn);
        }
        state.VoidFormPlaysRemaining = 0;
    }

    public void FireEnemyTurnEnd(MockCombatState state)
    {
        state.Listeners.RemoveAll(l => l.Lifetime == EventLifetime.UntilEnemyTurnEnd);
        state.DamageMultiplierRules.RemoveAll(r => r.Lifetime == EventLifetime.UntilEnemyTurnEnd);
        state.CardCostRules.RemoveAll(r => r.Lifetime == EventLifetime.UntilEnemyTurnEnd);
    }

    public void FireTurnStart(MockCombatState state)
    {
        state.AdvanceTurnCounter();
        state.PlayerTurnEnded = false;
        state.VoidFormPlaysRemaining = state.RuleAmounts.GetValueOrDefault("regent_void_form");
        state.CardsExhaustedThisTurn = 0;
        state.CardsPlayedThisTurn = 0;
        state.CompletedPlaysThisTurn = 0;
        state.AttacksPlayedThisTurn = 0;
        state.SkillsPlayedThisTurn = 0;
        state.EnergySpentThisTurn = 0;
        state.StarsGainedThisTurn = 0;
        state.OstyAttacksThisTurn = 0;
        state.CardsDiscardedThisTurn = 0;
        state.CardsDrawnThisTurn = 0;
        state.ExtraCardsDrawnThisTurn = 0;
        state.DoomAppliedThisTurn = false;
        state.StatusDrawnThisTurn = false;
        state.HpLossEventsThisTurn = 0;
        state.MelodyWahPlayedThisTurn = 0;
        state.MelodyChoPlayedThisTurn = 0;
        state.MelodyKiPlayedThisTurn = 0;
        state.HeldMelodies.Clear();
        state.FirstArrowDislodgedThisTurn = false;
        state.PlayedCardsThisTurn.Clear();
        state.BlockGrantingPlaysThisTurn.Clear();
        foreach (var enemy in state.Enemies)
        {
            enemy.AttackHitsReceivedThisTurn = 0;
            enemy.AttackHitsFromOtherPlayersThisTurn = 0;
        }
        state.TurnDrawLimitRemaining = state.CombatDrawLimitPerTurn;
        state.TurnPlayLimitRemaining = state.CombatPlayLimitPerTurn;
        state.Listeners.RemoveAll(l => l.Lifetime == EventLifetime.UntilEnemyTurnEnd);
        state.DamageMultiplierRules.RemoveAll(r => r.Lifetime == EventLifetime.UntilEnemyTurnEnd);
        var keepBlock = state.ActiveRules.Contains("retain_block_between_turns");
        if (state.RuleAmounts.TryGetValue("keep_block_next_turn", out var blurTurns) && blurTurns > 0)
        {
            keepBlock = true;
            state.RuleAmounts["keep_block_next_turn"] = blurTurns - 1;
            if (blurTurns - 1 <= 0)
                state.ActiveRules.Remove("keep_block_next_turn");
        }
        if (!keepBlock)
            state.Player.Actor.Block = 0;
        foreach (var listener in state.Listeners)
        {
            if (listener.InstanceState.ContainsKey("uses_left"))
                listener.InstanceState["uses_left"] = Math.Max(1, listener.InitialState.GetValueOrDefault("uses_left", 1));
        }
        state.EventLog.Add($"TurnStart(T{state.TurnNumber})");
        DispatchEvent(state, "before_turn_start", eventCard: null, eventActor: null, sourcePlayId: -1);
        var player = state.Player.Actor;
        foreach (var (id, stacks) in player.Powers.ToArray())
            if (stacks > 0 && registry.Powers.GetValueOrDefault(id)?.OwnerTurnStartPowerLoss is { } power)
                TryModifyPower(player, power, -stacks);
        DispatchEvent(state, "turn_start", eventCard: null, eventActor: null, sourcePlayId: -1);
    }

    private bool TryModifyPower(MockActor actor, string powerId, int amount)
    {
        var power = registry.Powers.GetValueOrDefault(powerId);
        var isDebuff = amount > 0 && power?.IsDebuff == true || amount < 0 && power?.NegativeApplicationIsDebuff == true;
        if (isDebuff && actor.Powers.GetValueOrDefault("artifact") > 0)
        {
            actor.Powers["artifact"]--;
            return false;
        }
        actor.Powers[powerId] = actor.Powers.GetValueOrDefault(powerId) + amount;
        return true;
    }

    private void GainResource(MockCombatState state, string id, int amount, int playId)
    {
        state.Player.AddResource(id, amount);
        if (id == "star" && amount > 0)
        {
            state.StarsGainedThisTurn += amount;
            DispatchEvent(state, "star_gained", null, state.Player.Actor, playId, amount);
        }
    }

    private PrePlayCommitSnapshot ResolvePrePlayCosts(
        MockCombatState state,
        MockCardInstance card,
        PlayMode mode,
        PrePlayCommitSnapshot? inherited)
    {
        var bools = new Dictionary<string, bool>(StringComparer.Ordinal);
        var ints = new Dictionary<string, int>(StringComparer.Ordinal);
        if (card.CurrentCardDefinition.Shell.PrePlayCosts is not { Count: > 0 } specs)
            return new PrePlayCommitSnapshot(bools, ints);

        if (mode == PlayMode.Replay && inherited is not null)
        {
            foreach (var spec in specs)
            {
                if (spec.InheritBoundValuesOnReplay)
                {
                    if (!string.IsNullOrEmpty(spec.BoundActivatedVar)
                        && inherited.BoolBindings.TryGetValue(spec.BoundActivatedVar, out var bVal))
                        bools[spec.BoundActivatedVar] = bVal;
                    if (!string.IsNullOrEmpty(spec.BoundAmountVar)
                        && inherited.IntBindings.TryGetValue(spec.BoundAmountVar, out var iVal))
                        ints[spec.BoundAmountVar] = iVal;
                    continue;
                }
                if (spec.BypassOnReplay && !string.IsNullOrEmpty(spec.BoundActivatedVar))
                    bools[spec.BoundActivatedVar] = true;
            }
            return new PrePlayCommitSnapshot(bools, ints);
        }

        foreach (var spec in specs)
        {
            if (mode == PlayMode.AutoPlay && spec.BypassOnAutoPlay)
            {
                if (!string.IsNullOrEmpty(spec.BoundActivatedVar))
                    bools[spec.BoundActivatedVar] = true;
                if (spec.Kind == PrePlayCostKind.SpendAllX && !string.IsNullOrEmpty(spec.BoundAmountVar))
                {
                    var xVal = ApplyXModifiers(state, spec.ResourceId, state.Player.GetResource(spec.ResourceId), card);
                    ints[spec.BoundAmountVar] = xVal;
                }
                continue;
            }

            if (mode == PlayMode.Replay && spec.BypassOnReplay)
            {
                if (!string.IsNullOrEmpty(spec.BoundActivatedVar))
                    bools[spec.BoundActivatedVar] = true;
                continue;
            }

            if (spec.Kind == PrePlayCostKind.FixedGate)
            {
                var avail = state.Player.GetResource(spec.ResourceId);
                var ok = spec.FixedAmount <= 0 || avail >= spec.FixedAmount;
                if (ok && spec.FixedAmount > 0)
                    state.Player.AddResource(spec.ResourceId, -spec.FixedAmount);
                if (!string.IsNullOrEmpty(spec.BoundActivatedVar))
                    bools[spec.BoundActivatedVar] = ok;
                if (!string.IsNullOrEmpty(spec.BoundAmountVar))
                    ints[spec.BoundAmountVar] = ok ? spec.FixedAmount : 0;
            }
            else if (spec.Kind == PrePlayCostKind.SpendAllX)
            {
                var avail = state.Player.GetResource(spec.ResourceId);
                state.Player.Resources[spec.ResourceId] = 0;
                var finalX = ApplyXModifiers(state, spec.ResourceId, avail, card);
                if (!string.IsNullOrEmpty(spec.BoundActivatedVar))
                    bools[spec.BoundActivatedVar] = true;
                if (!string.IsNullOrEmpty(spec.BoundAmountVar))
                    ints[spec.BoundAmountVar] = finalX;
            }
        }

        return new PrePlayCommitSnapshot(bools, ints);
    }

    private static int ApplyXModifiers(MockCombatState state, string resourceId, int baseVal, MockCardInstance card)
    {
        var value = baseVal;
        foreach (var mod in state.ResourceXModifiers)
            value = mod.ModifyX(resourceId, value, state.Player, card);
        return Math.Max(0, value);
    }

    private object? ExecuteRegion(
        MockCombatState state,
        MockCardInstance hostCard,
        SsaRegion region,
        SsaRuntimeFrame frame,
        ArmedEventListener? activeListener = null)
    {
        object? yielded = null;
        foreach (var op in region.Operations)
        {
            switch (op)
            {
                case QueryStatOp q:
                {
                    var cardInst = q.Target is TargetExpr.BoundCard cardTarget
                        ? frame.Values.GetValueOrDefault(cardTarget.CardVar.Name) as MockCardInstance
                        : null;
                    if (state.StatQueries.TryGetValue(q.StatId, out var customStat))
                    {
                        frame.Values[q.Result.Name] = customStat(state, q.Target, cardInst);
                        break;
                    }
                    if (state.ActorStatQueries.TryGetValue(q.StatId, out var actorStat))
                    {
                        var actor = ResolveActors(q.Target, state, frame).FirstOrDefault();
                        frame.Values[q.Result.Name] = actor is null ? 0 : actorStat(actor);
                        break;
                    }
                    frame.Values[q.Result.Name] = cardInst is not null && q.StatId == "base_damage"
                        ? ExtractBaseDamage(cardInst.CurrentCardDefinition.Body)
                        : q.StatId switch
                        {
                            "block" => ResolveActors(q.Target, state, frame).FirstOrDefault()?.Block ?? state.Player.Actor.Block,
                            "hp" => ResolveActors(q.Target, state, frame).FirstOrDefault()?.Hp ?? state.Player.Actor.Hp,
                            "max_hp" => ResolveActors(q.Target, state, frame).FirstOrDefault()?.MaxHp ?? state.Player.Actor.MaxHp,
                            "missing_hp" => ResolveActors(q.Target, state, frame).FirstOrDefault() is { } mhAct
                                ? Math.Max(0, mhAct.MaxHp - mhAct.Hp)
                                : Math.Max(0, state.Player.Actor.MaxHp - state.Player.Actor.Hp),
                            "target_intends_attack" => ResolveActors(q.Target, state, frame).FirstOrDefault()?.IntendsToAttack == true ? 1 : 0,
                            "first_play_this_turn" => !state.PlayedCardsThisTurn.Contains(hostCard) ? 1 : 0,
                            "osty_attacked_this_turn" => state.OstyAttacksThisTurn > 0 ? 1 : 0,
                            "hand_space" => Math.Max(0, 10 - state.Player.Hand.Count),
                            "other_cards_in_hand" => Math.Max(0, state.Player.Hand.Count - (state.Player.Hand.Contains(hostCard) ? 1 : 0)),
                            "orb_count" => state.Player.Orbs.Count,
                            "unique_orb_count" => state.Player.Orbs.Distinct(StringComparer.Ordinal).Count(),
                            "all_poison_sum" => state.Enemies.Where(e => e.IsAlive).Sum(e => e.Powers.GetValueOrDefault("poison")),
                            "doom_applied_this_turn" => state.DoomAppliedThisTurn ? 1 : 0,
                            "enemies_count" => state.Enemies.Count(e => e.IsAlive),
                            "has_any_arrow" => state.Player.GetResource("arrow") > 0 ? 1 : 0,
                            "has_wah_or_ki" => (state.HeldMelodies.Contains("wah") || state.HeldMelodies.Contains("ki")) ? 1 : 0,
                            "top_of_draw" => (state.Player.Draw.Count > 0 && frame.Values.GetValueOrDefault("%self") is MockCardInstance selfInst && ReferenceEquals(state.Player.Draw[0], selfInst)) ? 1 : 0,
                            "has_cho_or_ki" => (state.HeldMelodies.Contains("cho") || state.HeldMelodies.Contains("ki")) ? 1 : 0,
                            "has_wah_or_cho" => (state.HeldMelodies.Contains("wah") || state.HeldMelodies.Contains("cho")) ? 1 : 0,
                            "event_amount" => frame.Values.TryGetValue("%ev_amount", out var eva) ? Convert.ToInt32(eva) : 0,
                            "target_unique_debuffs" => ResolveActors(q.Target, state, frame).FirstOrDefault() is { } tgtAct
                                ? tgtAct.Powers.Count(kv => kv.Key is "weak" or "vulnerable" or "poison" or "doom" or "debilitate" && kv.Value > 0)
                                : 0,
                            _ => 0
                        };
                    break;
                }

                case QueryResourceOp q:
                    frame.Values[q.Result.Name] = state.Player.GetResource(q.ResourceId);
                    break;

                case QueryPowerOp qp:
                {
                    var actor = ResolveActors(qp.Target, state, frame).FirstOrDefault();
                    frame.Values[qp.Result.Name] = actor is null ? 0 : actor.Powers.GetValueOrDefault(qp.PowerId);
                    break;
                }

                case QueryCounterOp qc:
                    frame.Values[qc.Result.Name] = qc.CounterId == "prior_attack_hits_target"
                        ? (frame.Values.TryGetValue("%__prior_attack_hits_target", out var pah) && pah is int pi ? pi : 0)
                        : state.GetCounter(qc.CounterId);
                    break;

                case AddIntOp ai:
                    frame.Values[ai.Result.Name] = EvalInt(ai.Left, frame) + EvalInt(ai.Right, frame);
                    break;
                case SubIntOp si:
                    frame.Values[si.Result.Name] = EvalInt(si.Left, frame) - EvalInt(si.Right, frame);
                    break;

                case RequireResourceOp rr:
                {
                    var req = EvalInt(rr.Amount, frame);
                    frame.Values[rr.Result.Name] = state.Player.GetResource(rr.ResourceId) >= req;
                    break;
                }

                case RequireGateOp rg:
                    if (!(bool)frame.Values[rg.Condition.Name]!)
                        throw new InvalidOperationException($"Prelude gate '{rg.Condition.Name}' failed at runtime.");
                    break;

                case SpendAllResourceOp sa:
                {
                    var avail = state.Player.GetResource(sa.ResourceId);
                    state.Player.Resources[sa.ResourceId] = 0;
                    if (sa.ResourceId == "energy" && avail > 0)
                    {
                        state.EnergySpentThisTurn += avail;
                        DispatchEvent(state, "energy_spent", null, state.Player.Actor, frame.PlayId, avail);
                    }
                    if (sa.ResourceId == "star" && avail > 0)
                        DispatchEvent(state, "star_spent", null, state.Player.Actor, frame.PlayId, avail);
                    frame.Values[sa.Result.Name] = ApplyXModifiers(state, sa.ResourceId, avail, hostCard);
                    break;
                }

                case RatioScaleOp r:
                {
                    var input = Convert.ToInt32(frame.Values[r.Input.Name]);
                    frame.Values[r.Result.Name] = (input * r.Multiplier) / r.Divisor;
                    break;
                }

                case HasOrbOp h:
                    frame.Values[h.Result.Name] = state.Player.Orbs.Contains(h.OrbId, StringComparer.Ordinal);
                    break;

                case CompareIntOp c:
                {
                    var l = EvalInt(c.Left, frame);
                    var r = EvalInt(c.Right, frame);
                    frame.Values[c.Result.Name] = c.Op switch
                    {
                        CompareOp.GreaterThan => l > r,
                        CompareOp.GreaterOrEqual => l >= r,
                        CompareOp.Equal => l == r,
                        CompareOp.LessOrEqual => l <= r,
                        CompareOp.LessThan => l < r,
                        _ => false
                    };
                    break;
                }

                case QueryPlayFlagOp qpf:
                    frame.Values[qpf.Result.Name] = qpf.Flag switch
                    {
                        PlayFlag.IsAutoPlay => frame.Mode == PlayMode.AutoPlay,
                        PlayFlag.IsReplay => frame.Mode == PlayMode.Replay,
                        PlayFlag.IsTriggered => frame.PlayId < 0,
                        _ => false
                    };
                    break;

                case BoolConstOp bc:
                    frame.Values[bc.Result.Name] = bc.Value;
                    break;

                case BoolCombineOp bco:
                {
                    var l = (bool)frame.Values[bco.Left.Name]!;
                    var r = bco.Right is not null && (bool)frame.Values[bco.Right.Name]!;
                    frame.Values[bco.Result.Name] = bco.Kind switch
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
                    var amt = EvalInt(tsr.Amount, frame);
                    if (amt <= 0)
                    {
                        frame.Values[tsr.ActivatedResult.Name] = true;
                    }
                    else if (state.Player.GetResource(tsr.ResourceId) >= amt)
                    {
                        state.Player.AddResource(tsr.ResourceId, -amt);
                        frame.Values[tsr.ActivatedResult.Name] = true;
                    }
                    else
                    {
                        frame.Values[tsr.ActivatedResult.Name] = false;
                    }
                    break;
                }

                case FilterZoneOp f:
                {
                    var pred = ResolvePredicate(state, f.PredicateId, defaultIfUnknown: true);
                    frame.Values[f.Result.Name] = state.Player.GetZone(f.Zone).Where(pred).ToList();
                    break;
                }

                case CheckCardOp chk:
                {
                    var pred = ResolvePredicate(state, chk.PredicateId, defaultIfUnknown: true);
                    var cardInst = frame.Values.GetValueOrDefault(chk.Card.Name) as MockCardInstance;
                    frame.Values[chk.Result.Name] = cardInst is not null && pred(cardInst);
                    break;
                }

                case SelectCardsOp s:
                {
                    var pred = ResolvePredicate(state, s.PredicateId, defaultIfUnknown: true);
                    var pool = state.Player.GetZone(s.Zone).Where(pred).ToList();
                    if (s.Mode == SelectionMode.All)
                    {
                        frame.Values[s.Result.Name] = pool;
                    }
                    else
                    {
                        var cnt = Math.Min(pool.Count, EvalInt(s.Count, frame));
                        frame.Values[s.Result.Name] = state.SelectionPolicy is not null
                            ? state.SelectionPolicy(pool, cnt).ToList()
                            : pool.Take(cnt).ToList();
                    }
                    break;
                }

                case SampleZoneOp sz:
                {
                    var pred = ResolvePredicate(state, sz.PredicateId, defaultIfUnknown: true);
                    var pool = state.Player.GetZone(sz.Zone).Where(pred).ToList();
                    var cnt = Math.Min(pool.Count, Math.Max(0, EvalInt(sz.Count, frame)));
                    var picked = new List<MockCardInstance>(cnt);
                    for (var k = 0; k < cnt && pool.Count > 0; k++)
                    {
                        var idx = state.CombatRng.Next(pool.Count);
                        picked.Add(pool[idx]);
                        pool.RemoveAt(idx);
                    }
                    frame.Values[sz.Result.Name] = picked;
                    break;
                }

                case PeekZoneOp pz:
                {
                    var zoneList = state.Player.GetZone(pz.Zone);
                    var cnt = Math.Min(zoneList.Count, Math.Max(0, EvalInt(pz.Count, frame)));
                    var peeked = pz.Edge == ZoneEdge.Bottom
                        ? zoneList.TakeLast(cnt).ToList()
                        : zoneList.Take(cnt).ToList();
                    frame.Values[pz.Result.Name] = peeked;
                    break;
                }

                case SamplePoolOp sp:
                {
                    var cnt = EvalInt(sp.Count, frame);
                    if (state.PoolSamplers.TryGetValue(sp.PoolId, out var customSampler))
                    {
                        var cards = customSampler(state, sp.PredicateId, cnt).ToList();
                        if (sp.Upgraded)
                            foreach (var card in cards)
                                UpgradeMockCard(card);
                        frame.Values[sp.Result.Name] = cards;
                        break;
                    }
                    var created = new List<MockCardInstance>(cnt);
                    var isColorless = sp.PoolId == "colorless_pool";
                    for (var k = 0; k < cnt; k++)
                    {
                        var dummy = new SsaCard(new CardShell(
                                $"pool_{k}",
                                isColorless ? "无色随机牌" : "角色随机牌",
                                isColorless ? "Random Colorless" : "Random Card",
                                0,
                                sp.PredicateId == "attack" ? CardType.Attack : CardType.Skill,
                                TargetMode.Other,
                                CardRarity.Uncommon,
                                [],
                                []),
                            SsaCard.DefaultEnvironment(TargetMode.Other), SsaRegion.FromOps());
                        created.Add(new MockCardInstance(dummy, ZoneId.Play));
                    }
                    if (sp.Upgraded)
                        foreach (var card in created)
                            UpgradeMockCard(card);
                    frame.Values[sp.Result.Name] = created;
                    state.CardsGeneratedCombat += created.Count;
                    break;
                }

                case SelectFromBagOp sfb:
                {
                    var pool = AsCardList(frame.Values[sfb.SourceBag.Name]);
                    var cnt = Math.Min(pool.Count, Math.Max(0, EvalInt(sfb.Count, frame)));
                    frame.Values[sfb.Result.Name] = cnt == 0 || pool.Count == 0
                        ? new List<MockCardInstance>()
                        : (state.SelectionPolicy is not null
                            ? state.SelectionPolicy(pool, cnt).ToList()
                            : pool.Take(cnt).ToList());
                    break;
                }

                case InstantiateTokenOp tk:
                {
                    var cnt = EvalInt(tk.Count, frame);
                    var td = registry.Tokens.GetValueOrDefault(tk.TokenId);
                    var created = new List<MockCardInstance>(cnt);
                    for (var k = 0; k < cnt; k++)
                    {
                        var dummy = BuildMockToken(tk.TokenId, td);
                        var inst = new MockCardInstance(dummy, ZoneId.Play) { Upgraded = tk.Upgraded };
                        created.Add(inst);
                        DispatchEvent(state, "card_generated", inst, null, frame.PlayId);
                        if (td?.Category == DerivedCardCategory.Status)
                            DispatchEvent(state, "status_generated", inst, null, frame.PlayId);
                        if (string.Equals(tk.TokenId, "sadness", StringComparison.Ordinal))
                        {
                            state.SadnessGeneratedCombat++;
                            DispatchEvent(state, "sadness_generated", inst, null, frame.PlayId);
                        }
                    }
                    state.CardsGeneratedCombat += created.Count;
                    frame.Values[tk.Result.Name] = created;
                    break;
                }

                case CloneCardOp cl:
                {
                    var copies = EvalInt(cl.Copies, frame);
                    var sources = AsCardList(frame.Values[cl.SourceCardOrBag.Name]);
                    var clones = new List<MockCardInstance>();
                    foreach (var src in sources)
                    {
                        for (var k = 0; k < copies; k++)
                        {
                            var clone = new MockCardInstance(src.Definition, ZoneId.Play)
                            {
                                Upgraded = src.Upgraded,
                                FreeStarsThisCombat = src.FreeStarsThisCombat,
                                FreeStarsThisTurn = src.FreeStarsThisTurn
                            };
                            clone.EnergyCostModifiers.AddRange(src.EnergyCostModifiers);
                            clones.Add(clone);
                        }
                    }
                    frame.Values[cl.Result.Name] = clones;
                    break;
                }

                case CountBagOp cb:
                    frame.Values[cb.Result.Name] = AsCardList(frame.Values[cb.Bag.Name]).Count;
                    break;

                case DealDamageOp d:
                {
                    var amt = Math.Max(0, EvalInt(d.Amount, frame));
                    var hits = EvalInt(d.Hits, frame);
                    ExecuteDealDamageHits(state, frame, d.Target, amt, hits, d.Props, d.DealtResult, d.FatalCountResult);
                    frame.Values["%__last_deal_damage_op"] = d;
                    break;
                }

                case GainBlockOp b:
                {
                    var amt = EvalInt(b.Amount, frame);
                    var sourceCardInst = frame.Values.GetValueOrDefault("%self") as MockCardInstance;
                    if (b.Props == DamageProps.Powered && state.Player.Actor.Powers.GetValueOrDefault("no_block") > 0)
                    {
                        if (b.GainedResult is not null)
                            frame.Values[b.GainedResult.Name] = 0;
                        break;
                    }
                    var fastenBonus = sourceCardInst is not null && sourceCardInst.CurrentCardDefinition.Shell.Tags?.Contains("Defend", StringComparer.OrdinalIgnoreCase) == true
                        ? state.Player.Actor.Powers.GetValueOrDefault("fasten") : 0;
                    double rawBlock = b.Props == DamageProps.Powered
                        ? Math.Max(0, amt + fastenBonus + state.Player.Actor.Powers.GetValueOrDefault("dexterity") + state.Player.Actor.Powers.GetValueOrDefault("dexterity_this_turn"))
                        : Math.Max(0, amt);
                    if (rawBlock > 0 && b.Props != DamageProps.Unpowered && state.ActiveRules.Contains("silent_double_block_this_turn"))
                        rawBlock *= 2.0;
                    if (rawBlock > 0 && b.Props != DamageProps.Unpowered && sourceCardInst is not null)
                    {
                        double mult = 1.0;
                        foreach (var r in state.TurnCardMultiplierRules)
                        {
                            if (r.Stat != CombatStatKind.Block) continue;
                            var pred = ResolvePredicate(state, r.PredicateId, defaultIfUnknown: false);
                            if (!pred(sourceCardInst)) continue;
                            var priorCount = state.PlayedCardsThisTurn.Count(pred);
                            if (priorCount < r.MaxCardsPerTurn)
                                mult += r.PercentDelta / 100.0;
                        }
                        rawBlock *= Math.Max(0.0, mult);
                    }
                    if (rawBlock > 0 && b.Props == DamageProps.Powered && sourceCardInst != null)
                    {
                        var previous = state.BlockGrantingPlaysThisTurn.Count;
                        if (state.BlockGrantingPlaysThisTurn.Contains(frame.PlayId)) previous--;
                        if (previous < state.Player.Actor.Powers.GetValueOrDefault("unmovable"))
                            rawBlock *= 2;
                        state.BlockGrantingPlaysThisTurn.Add(frame.PlayId);
                    }
                    var gained = Math.Max(0, (int)Math.Floor(rawBlock));
                    state.Player.Actor.Block += gained;
                    if (b.GainedResult is not null)
                        frame.Values[b.GainedResult.Name] = gained;
                    if (gained > 0)
                        DispatchEvent(state, "block_gained", null, state.Player.Actor, frame.PlayId, gained);
                    break;
                }

                case DrawCardsOp dr:
                {
                    var count = EvalInt(dr.Count, frame);
                    var drawn = DrawCardsInternal(state, count, frame.PlayId);
                    if (dr.DrawnResult is not null)
                        frame.Values[dr.DrawnResult.Name] = drawn;
                    break;
                }

                case DrawUntilOp du:
                {
                    var pred = ResolvePredicate(state, du.PredicateId, defaultIfUnknown: true);
                    var drawn = new List<MockCardInstance>();
                    while (du.MaxSafetyLimit is not { } limit || drawn.Count < limit)
                    {
                        var next = DrawCardsInternal(state, 1, frame.PlayId);
                        if (next.Count == 0) break;
                        drawn.Add(next[0]);
                        if (pred(next[0]) || (du.MaxSafetyLimit is null && state.Player.Hand.Count >= 10))
                            break;
                    }
                    if (du.DrawnResult is not null)
                        frame.Values[du.DrawnResult.Name] = drawn;
                    break;
                }

                case DiscardCardsOp di:
                {
                    var cards = AsCardList(frame.Values[di.Cards.Name]);
                    foreach (var c in cards)
                    {
                        state.MoveCard(c, ZoneId.Discard);
                        state.CardsDiscardedThisTurn++;
                        DispatchEvent(state, "self_discarded", c, null, frame.PlayId);
                        DispatchEvent(state, "card_discarded", c, null, frame.PlayId);
                        if (c.CurrentCardDefinition.Shell.Keywords.Contains(CardKeyword.Sly))
                            PlayCard(state, c, state.Enemies.FirstOrDefault(e => e.IsAlive), PlayMode.AutoPlay);
                    }
                    if (di.DiscardedResult is not null) frame.Values[di.DiscardedResult.Name] = cards.ToList();
                    break;
                }

                case ExhaustCardsOp ex:
                {
                    var cards = AsCardList(frame.Values[ex.Cards.Name]);
                    foreach (var c in cards)
                    {
                        state.MoveCard(c, ZoneId.Exhaust);
                        state.RecordCardExhausted();
                        DispatchEvent(state, "self_exhausted", c, null, frame.PlayId);
                        DispatchEvent(state, "card_exhausted", c, null, frame.PlayId);
                    }
                    if (ex.ExhaustedResult is not null) frame.Values[ex.ExhaustedResult.Name] = cards.ToList();
                    break;
                }

                case MoveCardsOp mv:
                {
                    var cards = AsCardList(frame.Values[mv.Cards.Name]);
                    foreach (var c in cards)
                    {
                        state.MoveCard(c, mv.Destination, mv.DestinationPosition);
                        RegisterCard(state, c);
                    }
                    break;
                }

                case UpgradeCardsOp up:
                {
                    var cards = AsCardList(frame.Values[up.Cards.Name]);
                    foreach (var c in cards) UpgradeMockCard(c);
                    break;
                }

                case TransformCardsOp tc:
                {
                    var cards = AsCardList(frame.Values[tc.Cards.Name]);
                    var td = string.IsNullOrEmpty(tc.TokenId) ? null : registry.Tokens.GetValueOrDefault(tc.TokenId);
                    var targetRefs = tc.TargetCardOrBag is null
                        ? null
                        : (tc.TargetCardOrBag.Name == "%self"
                            ? [hostCard]
                            : AsCardList(frame.Values.GetValueOrDefault(tc.TargetCardOrBag.Name)));
                    var resultCards = new List<MockCardInstance>(cards.Count);
                    for (var ci = 0; ci < cards.Count; ci++)
                    {
                        var c = cards[ci];
                        if (targetRefs is { Count: > 0 })
                        {
                            var tmpl = targetRefs[ci % targetRefs.Count];
                            c.Definition = tmpl.Definition;
                            c.Upgraded = tmpl.Upgraded;
                            c.TurnOverrideDefinition = null;
                        }
                        else
                        {
                            c.Definition = BuildMockToken(tc.TokenId, td);
                            c.TurnOverrideDefinition = null;
                        }
                        resultCards.Add(c);
                    }
                    if (tc.TransformedResult is not null)
                        frame.Values[tc.TransformedResult.Name] = resultCards;
                    break;
                }

                case ModifyCardOp mc:
                {
                    var cards = AsCardList(frame.Values[mc.CardOrBag.Name]);
                    var amt = EvalInt(mc.Amount, frame);
                    foreach (var c in cards)
                        ApplyCardModification(c, mc.Kind, amt, mc.Lifetime);
                    break;
                }

                case ModifyPowerOp pw:
                {
                    var amt = EvalInt(pw.Amount, frame);
                    if (pw is { PowerId: "aim", Target: TargetExpr.PlayerSelf, Amount: IntExpr.Const })
                        amt += hostCard.RunBonusAim;
                    var modified = new List<MockActor>();
                    foreach (var actor in ResolveActors(pw.Target, state, frame))
                    {
                        if (pw.PowerId == "impaled")
                        {
                            if (amt > 0)
                            {
                                actor.EmbeddedArrows++;
                                if (actor.Powers.GetValueOrDefault("impaled") == 0)
                                    actor.Powers["impaled"] = 3;
                            }
                            continue;
                        }
                        if (TryModifyPower(actor, pw.PowerId, amt))
                            modified.Add(actor);
                    }
                    if (pw.PowerId == "vulnerable" && amt > 0 && modified.Count > 0)
                        DispatchEvent(state, "vulnerable_applied", null, null, frame.PlayId);
                    if (pw.PowerId == "doom" && amt > 0 && modified.Count > 0)
                    {
                        state.DoomAppliedThisTurn = true;
                        foreach (var actor in modified)
                            DispatchEvent(state, "doom_applied", null, actor, frame.PlayId);
                    }
                    if (pw.PowerId is "weak" or "vulnerable" or "poison" or "doom" && amt > 0)
                    {
                        foreach (var actor in modified)
                        {
                            if (actor != state.Player.Actor)
                                DispatchEvent(state, "debuff_applied", null, actor, frame.PlayId);
                        }
                    }
                    break;
                }

                case GainResourceOp gr:
                    GainResource(state, gr.ResourceId, EvalInt(gr.Amount, frame), frame.PlayId);
                    break;

                case SpendResourceOp sr:
                {
                    var amt = EvalInt(sr.Amount, frame);
                    var avail = state.Player.GetResource(sr.ResourceId);
                    var paid = Math.Min(avail, amt);
                    state.Player.AddResource(sr.ResourceId, -paid);
                    if (sr.ResourceId == "energy" && paid > 0)
                    {
                        state.EnergySpentThisTurn += paid;
                        DispatchEvent(state, "energy_spent", null, state.Player.Actor, frame.PlayId, paid);
                    }
                    if (sr.ResourceId == "star" && paid > 0)
                        DispatchEvent(state, "star_spent", null, state.Player.Actor, frame.PlayId, paid);
                    if (sr.ResourceId == "hp" && paid > 0)
                    {
                        state.HpLossEventsThisTurn++;
                        state.HpLossEventsCombat++;
                        DispatchEvent(state, "owner_hp_lost_during_turn", null, state.Player.Actor, frame.PlayId);
                    }
                    if (sr.PaidResult is not null) frame.Values[sr.PaidResult.Name] = paid;
                    break;
                }

                case ApplyRuleOp ar:
                {
                    state.ActiveRules.Add(ar.RuleId);
                    var amt = ar.Amount is null ? 1 : EvalInt(ar.Amount, frame);
                    state.RuleAmounts[ar.RuleId] = state.RuleAmounts.GetValueOrDefault(ar.RuleId) + amt;
                    if (ar.RuleId == "regent_void_form")
                        state.VoidFormPlaysRemaining = 0;
                    if (ar.RuleId == "silent_double_attack_next_turn")
                        state.DoubleDamageNextTurnArmingTurn = state.TurnNumber;
                    break;
                }

                case ModifyCardCostRuleOp mcRule:
                {
                    var newCost = Math.Max(0, EvalInt(mcRule.NewCost, frame));
                    int? maxCnt = mcRule.MaxCount is null ? null : Math.Max(0, EvalInt(mcRule.MaxCount, frame));
                    if (maxCnt is <= 0)
                        break;
                    var nativeStacks = mcRule.HandOrPlayOnly && mcRule.Lifetime == EventLifetime.Combat && newCost == 0
                        && mcRule.PredicateId is "attack" or "skill" or "power" or "ethereal";
                    var existing = nativeStacks && maxCnt.HasValue
                        ? state.CardCostRules.FirstOrDefault(rule => rule.HandOrPlayOnly && rule.PredicateId == mcRule.PredicateId
                            && rule.Lifetime == mcRule.Lifetime && rule.NewCost == newCost && rule.RemainingCount.HasValue)
                        : null;
                    if (existing is not null)
                        existing.RemainingCount += maxCnt;
                    else
                        state.CardCostRules.Add(new ActiveCardCostRule(mcRule.PredicateId, newCost, mcRule.Lifetime, maxCnt, mcRule.HandOrPlayOnly));
                    break;
                }

                case DamageMultiplierRuleOp dmgRule:
                {
                    var pct = EvalInt(dmgRule.PercentDelta, frame);
                    state.DamageMultiplierRules.Add(new ActiveDamageMultiplierRule(
                        dmgRule.Side, dmgRule.ActorConditionId, pct, dmgRule.Lifetime));
                    break;
                }

                case TurnActionLimitOp limRule:
                {
                    var max = Math.Max(0, EvalInt(limRule.MaxRemaining, frame));
                    if (limRule.Action == TurnActionKind.CardDraw)
                    {
                        state.TurnDrawLimitRemaining = state.TurnDrawLimitRemaining is { } curD ? Math.Min(curD, max) : max;
                        if (limRule.Lifetime == EventLifetime.Combat)
                            state.CombatDrawLimitPerTurn = state.CombatDrawLimitPerTurn is { } curCD ? Math.Min(curCD, max) : max;
                    }
                    else if (limRule.Action == TurnActionKind.CardPlay)
                    {
                        state.TurnPlayLimitRemaining = state.TurnPlayLimitRemaining is { } curP ? Math.Min(curP, max) : max;
                        if (limRule.Lifetime == EventLifetime.Combat)
                            state.CombatPlayLimitPerTurn = state.CombatPlayLimitPerTurn is { } curCP ? Math.Min(curCP, max) : max;
                    }
                    break;
                }

                case TurnCardMultiplierOp ordRule:
                {
                    var pct = EvalInt(ordRule.PercentDelta, frame);
                    var maxCards = Math.Max(1, EvalInt(ordRule.MaxCardsPerTurn, frame));
                    state.TurnCardMultiplierRules.Add(new ActiveTurnCardMultiplierRule(
                        ordRule.Stat, ordRule.PredicateId, pct, maxCards, ordRule.Lifetime));
                    break;
                }

                case ChannelOrbOp ch:
                {
                    var cnt = EvalInt(ch.Count, frame);
                    var randomOrbs = ch.OrbId == "random"
                        ? registry.Orbs.Values.Where(orb => orb.InRandomOrbPool).ToArray()
                        : null;
                    if (randomOrbs is { Length: 0 }) break;
                    for (var k = 0; k < cnt; k++)
                    {
                        var orbId = randomOrbs is not null
                            ? randomOrbs[state.CombatRng.Next(randomOrbs.Length)].Id
                            : ch.OrbId;
                        state.Player.Orbs.Add(orbId);
                        state.OrbsChanneledCombat[orbId] = state.OrbsChanneledCombat.GetValueOrDefault(orbId) + 1;
                        if (orbId == "lightning")
                            state.LightningChanneledCombat++;
                    }
                    break;
                }

                case EvokeOrbOp evOrb:
                {
                    var orbs = state.Player.Orbs;
                    foreach (var (fromQueueTail, dequeue) in evOrb.GetEvocations(orbs.Count, EvalInt(evOrb.Times, frame)))
                    {
                        if (orbs.Count == 0) break;
                        var index = fromQueueTail ? orbs.Count - 1 : 0;
                        var orb = orbs[index];
                        if (dequeue) orbs.RemoveAt(index);
                        if (orb == "lightning")
                            DispatchEvent(state, "lightning_evoked", null, state.Enemies.FirstOrDefault(e => e.IsAlive), frame.PlayId);
                    }
                    break;
                }

                case TriggerOrbPassiveOp trOrb:
                {
                    var times = Math.Max(0, EvalInt(trOrb.Times, frame));
                    if (times <= 0 || state.Player.Orbs.Count == 0) break;
                    if (trOrb.Target is not null && trOrb.ScopeId is "frost" or "dark" or "plasma")
                        throw new InvalidOperationException($"{trOrb.ScopeId} orbs cannot target creatures.");
                    IEnumerable<string> orbs = trOrb.ScopeId switch
                    {
                        "rightmost" => [state.Player.Orbs[0]],
                        "all" => state.Player.Orbs,
                        _ => state.Player.Orbs.Where(o => string.Equals(o, trOrb.ScopeId, StringComparison.Ordinal))
                    };
                    var lightningTgt = trOrb.Target is not null
                        ? ResolveActors(trOrb.Target, state, frame).FirstOrDefault(e => e.IsAlive)
                        : state.Enemies.FirstOrDefault(e => e.IsAlive);
                    foreach (var orb in orbs)
                    {
                        switch (orb)
                        {
                            case "lightning" when lightningTgt is not null:
                                lightningTgt.ApplyHpDamage(Math.Max(0, 3 * times - lightningTgt.Block));
                                break;
                            case "frost":
                                state.Player.Actor.Block += 2 * times;
                                break;
                            case "plasma":
                                state.Player.AddResource("energy", times);
                                break;
                            case "glass":
                                foreach (var e in state.Enemies.Where(e => e.IsAlive))
                                    e.ApplyHpDamage(Math.Max(0, 4 * times - e.Block));
                                break;
                        }
                    }
                    break;
                }

                case AutoPlayFromDrawOp fromDraw:
                {
                    var count = EvalInt(fromDraw.Count, frame);
                    var reserved = new List<MockCardInstance>();
                    for (var i = 0; i < count; i++)
                    {
                        RefillDrawPileIfEmpty(state, frame.PlayId);
                        if (state.Player.Draw.Count == 0) break;
                        var next = state.Player.Draw[0];
                        state.MoveCard(next, ZoneId.Play);
                        reserved.Add(next);
                    }
                    foreach (var next in reserved)
                    {
                        if (!state.Player.Actor.IsAlive) break;
                        if (!CanPlay(state, next, PlayMode.AutoPlay))
                        {
                            state.MoveCard(next, fromDraw.ForceExhaust ? ZoneId.Exhaust : ZoneId.Discard);
                            if (fromDraw.ForceExhaust)
                            {
                                state.RecordCardExhausted();
                                DispatchEvent(state, "self_exhausted", next, null, frame.PlayId);
                                DispatchEvent(state, "card_exhausted", next, null, frame.PlayId);
                            }
                            continue;
                        }
                        var enemies = state.Enemies.Where(enemy => enemy.IsAlive).ToArray();
                        var target = enemies.Length == 0 ? null : enemies[state.CombatRng.Next(enemies.Length)];
                        PlayCard(state, next, target, PlayMode.AutoPlay, forceExhaust: fromDraw.ForceExhaust);
                    }
                    break;
                }

                case AutoPlayOp au:
                {
                    var cards = AsCardList(frame.Values[au.CardOrBag.Name]);
                    foreach (var c in cards)
                    {
                        MockActor? tgt = null;
                        var definition = c.CurrentCardDefinition;
                        var needsEnemy = definition.Shell.Target == TargetMode.SingleEnemy
                            || definition.Shell.Target == TargetMode.Other && definition.Body.Operations.Any(SsaOpInspector.UsesSelectedEnemyTarget);
                        if (needsEnemy)
                        {
                            if (au.Target is TargetExpr.RandomEnemy)
                            {
                                var candidates = state.Enemies.Where(enemy => enemy.IsAlive).ToArray();
                                if (candidates.Length > 0) tgt = candidates[state.CombatRng.Next(candidates.Length)];
                            }
                            else
                            {
                                tgt = au.Target is null ? state.Enemies.FirstOrDefault(enemy => enemy.IsAlive)
                                    : ResolveActors(au.Target, state, frame).FirstOrDefault(enemy => enemy.IsAlive);
                            }
                            if (tgt is null) continue;
                        }
                        if (_inFlightAutoPlay.Add(c))
                        {
                            try
                            {
                                if (CanPlay(state, c, PlayMode.AutoPlay))
                                    PlayCard(state, c, tgt, PlayMode.AutoPlay);
                            }
                            finally
                            {
                                _inFlightAutoPlay.Remove(c);
                            }
                        }
                    }
                    break;
                }

                case ReplayCardOp rc:
                {
                    var cards = AsCardList(frame.Values[rc.CardOrBag.Name]);
                    var times = Math.Max(0, EvalInt(rc.ExtraTimes, frame));
                    foreach (var c in cards)
                    {
                        for (var k = 0; k < times; k++)
                        {
                            var source = frame.Values.GetValueOrDefault("%__replay_source") as ReplaySource;
                            if (!ReferenceEquals(c, source?.Card)) source = null;
                            var tgt = source?.Target is { IsAlive: true } original
                                ? original : state.Enemies.FirstOrDefault(e => e.IsAlive);
                            if (CanPlay(state, c, PlayMode.Replay))
                                PlayCard(state, c, tgt, PlayMode.Replay, source?.Payment, source?.EnergyX ?? 0, source?.StarX ?? 0);
                        }
                    }
                    break;
                }

                case CallSnippetOp cs when registry.Snippets.TryGetValue($"{cs.Namespace}:{cs.Opcode}", out var snHandler) && snHandler.CanLower:
                {
                    var loweredOps = snHandler.LowerToSsa(cs, (p, t) => new SsaValue($"%__rt_{_dynVarCounter++}_{p}", t), registry);
                    yielded = ExecuteRegion(state, hostCard, new SsaRegion([], loweredOps), frame, activeListener);
                    break;
                }

                case CustomOp cu when _customOpExecutors.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var customExec):
                {
                    var ctx = new CustomOpRuntimeContext(
                        state, hostCard, frame,
                        r => ExecuteRegion(state, hostCard, r,
                            new SsaRuntimeFrame(new Dictionary<string, object?>(frame.Values, StringComparer.Ordinal), frame.Mode, frame.PlayId),
                            activeListener),
                        e => EvalInt(e, frame),
                        t => ResolveActors(t, state, frame));
                    yielded = customExec(cu, ctx);
                    break;
                }

                case CustomOp { Namespace: "sts2", Opcode: "vanilla_op" or "vanilla_dmg_op" } vop:
                    ExecuteVanillaAtomicOp(state, hostCard, frame, vop, activeListener);
                    break;

                case CustomOp { Namespace: "sts2", Opcode: "shoot_arrow" } sa:
                {
                    var arrows = sa.IntArgs.TryGetValue("arrows", out var aExpr) ? Math.Max(1, EvalInt(aExpr, frame)) : 1;
                    var tgtExpr = sa.TargetArgs is not null && sa.TargetArgs.TryGetValue("target", out var te)
                        ? te
                        : new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor));
                    var dmg = sa.IntArgs.TryGetValue("damage", out var dExpr) ? EvalInt(dExpr, frame) : 0;
                    var hits = sa.IntArgs.TryGetValue("hits", out var hExpr) ? Math.Max(1, EvalInt(hExpr, frame)) : 1;
                    var totalDealt = 0;
                    var shotSucceeded = false;
                    for (var shot = 0; shot < arrows && state.Player.GetResource("arrow") > 0; shot++)
                    {
                        var target = ResolveActors(tgtExpr, state, frame).FirstOrDefault(a => a.IsAlive);
                        if (target is null) break;
                        shotSucceeded = true;
                        state.Player.AddResource("arrow", -1);
                        DispatchEvent(state, "arrow_shot", hostCard, target, frame.PlayId);
                        if (!target.IsAlive)
                        {
                            state.Player.AddResource("arrow", 1);
                            continue;
                        }

                        var aimMult = GetVanillaOpConstAmount(hostCard.CurrentCardDefinition.Body, "fool_aim_multiplier");
                        var aimBonus = state.Player.Actor.Powers.GetValueOrDefault("aim") * Math.Max(1, aimMult);
                        var shotMult = state.Player.Actor.Powers.GetValueOrDefault("honing") > 0 ? 2.0 : 1.0;
                        if (state.Player.Actor.Powers.GetValueOrDefault("quietus") is > 1 and var qMult)
                        {
                            shotMult *= qMult;
                            state.Player.Actor.Powers["quietus"] = 0;
                        }
                        if (target.Powers.GetValueOrDefault("dislike_you") is > 0 and var dyPct)
                        {
                            shotMult *= 1.0 + dyPct / 100.0;
                            target.Powers.Remove("dislike_you");
                        }
                        var effectiveDmg = Math.Max(0, (int)Math.Floor((dmg + aimBonus) * shotMult));
                        var aimBonuses = state.NextShotKillAimBonuses.ToArray();
                        state.NextShotKillAimBonuses.Clear();
                        var killed = ExecuteDealDamageHits(state, frame, tgtExpr, effectiveDmg, hits, DamageProps.Powered, sa.Result, null);
                        if (sa.Result is not null)
                            totalDealt += (int)frame.Values[sa.Result.Name]!;
                        if (killed)
                            foreach (var (source, bonus) in aimBonuses)
                                source.RunBonusAim += bonus;

                        target.EmbeddedArrows++;
                        if (target.Powers.GetValueOrDefault("impaled") == 0)
                            target.Powers["impaled"] = 3;
                        DispatchEvent(state, "enemy_impaled", hostCard, target, frame.PlayId);
                        if (!target.IsAlive)
                            DislodgeAllArrows(state, hostCard, target, frame.PlayId);
                    }
                    if (sa.Result is not null)
                        frame.Values[sa.Result.Name] = totalDealt;
                    if (shotSucceeded && sa.Regions is not null && sa.Regions.TryGetValue("follow_up", out var fu))
                    {
                        var subFrame = new SsaRuntimeFrame(new Dictionary<string, object?>(frame.Values, StringComparer.Ordinal), frame.Mode, frame.PlayId);
                        ExecuteRegion(state, hostCard, fu, subFrame, activeListener);
                    }
                    break;
                }

                case CustomOp { Namespace: "sts2", Opcode: "dislodge_arrows" } da:
                {
                    var tgtExpr = da.TargetArgs is not null && da.TargetArgs.TryGetValue("target", out var te)
                        ? te
                        : new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor));
                    var impaledActors = ResolveActors(tgtExpr, state, frame).Where(a => a.IsAlive && a.EmbeddedArrows > 0).ToList();
                    if (impaledActors.Count > 0)
                    {
                        foreach (var tgt in impaledActors)
                            DislodgeAllArrows(state, hostCard, tgt, frame.PlayId);
                        if (da.Regions is not null && da.Regions.TryGetValue("follow_up", out var fu))
                        {
                            var subFrame = new SsaRuntimeFrame(new Dictionary<string, object?>(frame.Values, StringComparer.Ordinal), frame.Mode, frame.PlayId);
                            ExecuteRegion(state, hostCard, fu, subFrame, activeListener);
                        }
                    }
                    break;
                }

                case IfOp ifOp:
                {
                    var cond = (bool)frame.Values[ifOp.Condition.Name]!;
                    var subRegion = cond ? ifOp.Then : ifOp.Else;
                    if (subRegion is not null)
                    {
                        var subFrame = new SsaRuntimeFrame(new Dictionary<string, object?>(frame.Values, StringComparer.Ordinal),
                            frame.Mode, frame.PlayId);
                        var res = ExecuteRegion(state, hostCard, subRegion, subFrame, activeListener);
                        if (ifOp.Result is not null) frame.Values[ifOp.Result.Name] = res;
                    }
                    break;
                }

                case RepeatOp rep:
                {
                    var times = Math.Max(0, EvalInt(rep.Times, frame));
                    for (var k = 0; k < times; k++)
                    {
                        var subFrame = new SsaRuntimeFrame(new Dictionary<string, object?>(frame.Values, StringComparer.Ordinal),
                            frame.Mode, frame.PlayId);
                        ExecuteRegion(state, hostCard, rep.Body, subFrame, activeListener: activeListener);
                    }
                    break;
                }

                case ForEachOp fe:
                {
                    var items = AsCardList(frame.Values[fe.Items.Name]);
                    var paramName = fe.Body.Parameters[0].Name;
                    foreach (var item in items)
                    {
                        var subFrame = new SsaRuntimeFrame(new Dictionary<string, object?>(frame.Values, StringComparer.Ordinal),
                            frame.Mode, frame.PlayId);
                        subFrame.Values[paramName] = item;
                        ExecuteRegion(state, hostCard, fe.Body, subFrame, activeListener: activeListener);
                    }
                    break;
                }

                case ReadStateOp rs:
                    frame.Values[rs.Result.Name] = activeListener?.InstanceState.GetValueOrDefault(rs.SlotName, 0) ?? 0;
                    break;

                case WriteStateOp ws:
                    if (activeListener is not null)
                        activeListener.InstanceState[ws.SlotName] = EvalInt(ws.Value, frame);
                    break;

                case RemoveSelfPowerOp:
                    if (activeListener is not null)
                        state.Listeners.Remove(activeListener);
                    break;

                case OnEventOp ev:
                {
                    var captured = new Dictionary<string, object?>(frame.Values, StringComparer.Ordinal);
                    ArmListener(state, ev, captured, hostCard, frame.PlayId, frame);
                    break;
                }

                case YieldOp yo:
                    yielded = frame.Values[yo.Value.Name];
                    break;
            }
        }
        return yielded;
    }

    private sealed record ReplaySource(MockCardInstance Card, MockActor? Target, PrePlayCommitSnapshot Payment, int EnergyX, int StarX);

    private void DispatchPlayEvents(MockCombatState state, int playId, ReplaySource source)
    {
        foreach (var kv in state.EventDetectors)
        {
            if (kv.Value(source.Card))
                DispatchEvent(state, kv.Key, source.Card, null, playId, 0, source);
        }
    }

    public void DispatchEvent(MockCombatState state, string eventId, MockCardInstance? eventCard, MockActor? eventActor, int sourcePlayId, int eventAmount = 0) =>
        DispatchEvent(state, eventId, eventCard, eventActor, sourcePlayId, eventAmount, null);

    private void DispatchEvent(MockCombatState state, string eventId, MockCardInstance? eventCard, MockActor? eventActor,
        int sourcePlayId, int eventAmount, ReplaySource? replaySource)
    {
        if (_triggerDepth >= MaximumTriggerDepth)
            throw new InvalidOperationException("Maximum SSA trigger recursion depth exceeded.");

        _triggerDepth++;
        try
        {
            foreach (var listener in state.Listeners.Where(l => l.EventId == eventId).ToArray())
            {
                if (eventId.StartsWith("self_", StringComparison.Ordinal) && listener.SourceCard != eventCard)
                    continue;
                if (listener.ExcludeArmingPlay && ((sourcePlayId >= 0 && listener.ArmedByPlayId == sourcePlayId) || (listener.ArmedByPlayId < 0 && eventId == "card_played" && eventCard == listener.SourceCard)))
                    continue;
                if (listener.RequiredSelfZone is { } reqZone && listener.SourceCard.CurrentZone != reqZone)
                    continue;
                if (listener.ExcludedSelfZone is { } excluded && listener.SourceCard.CurrentZone == excluded)
                    continue;

                var frame = new SsaRuntimeFrame(new Dictionary<string, object?>(listener.CapturedValues, StringComparer.Ordinal),
                    PlayMode.Normal, -1);
                frame.Values["%all_enemies"] = state.Enemies.Where(e => e.IsAlive).ToList();
                frame.Values["%ev_amount"] = eventAmount;
                frame.Values["%__replay_source"] = replaySource;
                if (eventCard is not null && listener.Body.Parameters.FirstOrDefault(p => p.Type == SsaType.CardRef) is { } cp)
                    frame.Values[cp.Name] = eventCard;
                if (eventActor is not null && listener.Body.Parameters.FirstOrDefault(p => p.Type == SsaType.Actor) is { } ap)
                    frame.Values[ap.Name] = eventActor;

                ExecuteRegion(state, listener.SourceCard, listener.Body, frame, activeListener: listener);
            }
        }
        finally
        {
            _triggerDepth--;
        }
        if (eventId is "star_gained" or "star_spent")
            DispatchEvent(state, "star_gained_or_spent", eventCard, eventActor, sourcePlayId, eventAmount);
    }

    private static void ArmListener(
        MockCombatState state,
        OnEventOp ev,
        Dictionary<string, object?> captured,
        MockCardInstance hostCard,
        int armedByPlayId,
        SsaRuntimeFrame? frame)
    {
        var groupKey = $"{hostCard.CurrentCardDefinition.Shell.Id}:{ev.EventId}";

        var initState = new Dictionary<string, int>(StringComparer.Ordinal);
        if (ev.StateSlots is { Count: > 0 })
        {
            foreach (var slot in ev.StateSlots)
            {
                var initVal = slot.InitialInt is null
                    ? 0
                    : (frame is not null
                        ? EvalInt(slot.InitialInt, frame)
                        : (slot.InitialInt is IntExpr.Const c ? c.Value : 0));
                initState[slot.Name] = initVal;
            }
        }

        if (ev.Algebra == PowerAlgebraKind.AdditiveGroup && initState.Count > 0)
        {
            var existing = state.Listeners.FirstOrDefault(l =>
                string.Equals(l.GroupKey, groupKey, StringComparison.Ordinal)
                && SsaOpInspector.CanMergeEventState(l.Definition, l.CapturedValues, ev, captured, armedByPlayId >= 0));
            if (existing is not null)
            {
                foreach (var kv in initState)
                    existing.InstanceState[kv.Key] = existing.InstanceState.GetValueOrDefault(kv.Key) + kv.Value;
                return;
            }
        }

        var listener = new ArmedEventListener(
            ev.EventId,
            ev.Lifetime,
            ev.Body,
            captured,
            hostCard,
            armedByPlayId,
            ev.ExcludeArmingPlay,
            ev.RequiredSelfZone,
            ev.Algebra,
            groupKey)
        {
            Definition = ev,
            ExcludedSelfZone = ev.ExcludedSelfZone,
            TurnEndResetSlots = ev.StateSlots?.Where(slot => slot.ResetAtTurnEnd).Select(slot => slot.Name).ToArray() ?? []
        };
        foreach (var kv in initState)
        {
            listener.InstanceState[kv.Key] = kv.Value;
            listener.InitialState[kv.Key] = kv.Value;
        }
        state.Listeners.Add(listener);
    }

    public IReadOnlyList<MockCardInstance> DrawStartingHand(MockCombatState state, int count) =>
        DrawCardsInternal(state, count, 0, fromHandDraw: true);

    private void RefillDrawPileIfEmpty(MockCombatState state, int playId)
    {
        if (state.Player.Draw.Count != 0 || state.Player.Discard.Count == 0) return;
        var reshuffle = state.Player.Discard.ToArray();
        state.CombatRng.Shuffle(reshuffle);
        foreach (var card in reshuffle) state.MoveCard(card, ZoneId.Draw);
        DispatchEvent(state, "draw_pile_shuffled", null, null, playId);
    }

    private List<MockCardInstance> DrawCardsInternal(MockCombatState state, int count, int playId, bool fromHandDraw = false)
    {
        if (state.TurnDrawLimitRemaining is <= 0)
            return [];

        var drawn = new List<MockCardInstance>();
        for (var k = 0; k < count; k++)
        {
            if (state.TurnDrawLimitRemaining is <= 0)
                break;
            RefillDrawPileIfEmpty(state, playId);
            if (state.Player.Draw.Count == 0) break;
            var top = state.Player.Draw[0];
            RegisterCard(state, top);
            state.MoveCard(top, ZoneId.Hand);
            drawn.Add(top);
            state.CardsDrawnThisCombat++;
            state.CardsDrawnThisTurn++;
            if (!fromHandDraw) state.ExtraCardsDrawnThisTurn++;
            if (state.TurnDrawLimitRemaining is > 0)
                state.TurnDrawLimitRemaining--;
            DispatchEvent(state, "self_drawn", top, null, playId);
            DispatchEvent(state, "card_drawn", top, null, playId);
            DispatchEvent(state, "card_drawn_during_turn", top, null, playId);
            if (top.CurrentCardDefinition.Shell.Keywords.Contains(CardKeyword.Ethereal))
                DispatchEvent(state, "ethereal_drawn", top, null, playId);
            if (!state.StatusDrawnThisTurn && state.PredicateEvaluators["status"](top))
            {
                state.StatusDrawnThisTurn = true;
                DispatchEvent(state, "status_drawn_first", top, null, playId);
            }
        }
        return drawn;
    }

    private static int ExtractBaseDamage(SsaRegion region)
    {
        foreach (var op in region.Operations)
        {
            if (op is DealDamageOp { Amount: IntExpr.Const c })
                return c.Value;
        }
        return 0;
    }

    private static void UpgradeMockCard(MockCardInstance card)
    {
        if (!card.Upgraded && VanillaCatalogRegistry.TryGetReviewedUpgrade(card.Definition, out var upgraded))
            card.Definition = upgraded;
        card.Upgraded = true;
    }

    private static SsaCard BuildMockToken(string id, TokenDescriptor? token)
    {
        var type = token?.Category switch
        {
            DerivedCardCategory.Status => CardType.Status,
            DerivedCardCategory.Curse => CardType.Curse,
            _ => token?.IsAttack == true ? CardType.Attack : CardType.Skill
        };
        var rarity = type switch
        {
            CardType.Status => CardRarity.Status,
            CardType.Curse => CardRarity.Curse,
            _ => CardRarity.Common
        };
        string[] tags = type switch { CardType.Status => ["status"], CardType.Curse => ["curse"], _ => [] };
        var shell = new CardShell($"tok_{id}", token?.ChineseName ?? id, token?.EnglishSingular ?? id, 0,
            type, TargetMode.Other, rarity, [], tags);
        return new SsaCard(shell, SsaCard.DefaultEnvironment(shell.Target), SsaRegion.FromOps());
    }

    private static void ApplyCardModification(
        MockCardInstance card,
        CardModKind kind,
        int amount,
        CardModLifetime lifetime)
    {
        var targetDef = lifetime == CardModLifetime.ThisTurn
            ? (card.TurnOverrideDefinition ?? card.Definition)
            : card.Definition;

        SsaCard updated = targetDef;
        switch (kind)
        {
            case CardModKind.CostDelta:
                if (lifetime != CardModLifetime.UntilPlayed || !SsaPrelude.HasEnergyCostX(card.CurrentCardDefinition.Prelude))
                    card.EnergyCostModifiers.Add(new(amount, Absolute: false, lifetime, ExpiresOnPlay: lifetime == CardModLifetime.UntilPlayed));
                return;
            case CardModKind.SetCost:
                card.EnergyCostModifiers.Add(new(Math.Max(0, amount), Absolute: true, lifetime, ExpiresOnPlay: lifetime == CardModLifetime.UntilPlayed));
                return;
            case CardModKind.MakeFree:
                card.EnergyCostModifiers.Add(new(0, Absolute: true, lifetime, ExpiresOnPlay: lifetime == CardModLifetime.ThisTurn));
                if (lifetime == CardModLifetime.ThisTurn)
                    card.FreeStarsThisTurn = true;
                else
                    card.FreeStarsThisCombat = true;
                return;
            case CardModKind.DamageDelta:
                updated = targetDef with { Body = RewriteDamageDelta(targetDef.Body, amount) };
                break;
            case CardModKind.BlockDelta:
                updated = targetDef with { Body = RewriteBlockDelta(targetDef.Body, amount) };
                break;
            case CardModKind.AddEthereal:
                if (!targetDef.Shell.Keywords.Contains(CardKeyword.Retain) && !targetDef.Shell.Keywords.Contains(CardKeyword.Ethereal))
                {
                    updated = targetDef with
                    {
                        Shell = targetDef.Shell with { Keywords = [.. targetDef.Shell.Keywords, CardKeyword.Ethereal] }
                    };
                }
                break;
            case CardModKind.AddRetain:
                if (!targetDef.Shell.Keywords.Contains(CardKeyword.Retain))
                {
                    updated = targetDef with
                    {
                        Shell = targetDef.Shell with
                        {
                            Keywords = [.. targetDef.Shell.Keywords.Where(k => k != CardKeyword.Ethereal), CardKeyword.Retain]
                        }
                    };
                }
                break;
            case CardModKind.AddSly:
                if (!targetDef.Shell.Keywords.Contains(CardKeyword.Sly))
                {
                    updated = targetDef with
                    {
                        Shell = targetDef.Shell with { Keywords = [.. targetDef.Shell.Keywords, CardKeyword.Sly] }
                    };
                }
                break;
            case CardModKind.AddReplay:
                card.BaseReplayCount += amount;
                return;
        }

        if (lifetime == CardModLifetime.ThisTurn)
            card.TurnOverrideDefinition = updated;
        else
            card.Definition = updated;
    }

    private bool ExecuteDealDamageHits(
        MockCombatState state,
        SsaRuntimeFrame frame,
        TargetExpr targetExpr,
        int amt,
        int hits,
        DamageProps props,
        SsaValue? dealtResult,
        SsaValue? fatalResult,
        MockActor? osty = null)
    {
        var sourceCardInst = frame.Values.GetValueOrDefault("%self") as MockCardInstance;
        var totalDealt = 0;
        var fatalCount = 0;
        var killedEligibleEnemy = false;
        for (var h = 0; h < hits; h++)
        {
            var targets = ResolveActors(targetExpr, state, frame);
            foreach (var enemy in targets)
            {
                if (!enemy.IsAlive) continue;
                var dmg = ComputeDamage(state, osty ?? state.Player.Actor, enemy, amt, props, sourceCardInst);
                var (actual, blocked) = ApplyDamage(state, enemy, dmg, props, frame.PlayId);
                if (!enemy.IsAlive && enemy != state.Player.Actor && enemy.Powers.GetValueOrDefault("illusion") == 0)
                    killedEligibleEnemy = true;
                totalDealt += actual;
                if (props == DamageProps.Powered)
                    enemy.AttackHitsReceivedThisTurn++;
                if (props == DamageProps.Powered && enemy.Powers.GetValueOrDefault("impaled") > 0)
                {
                    var nextImp = enemy.Powers["impaled"] - 1;
                    if (nextImp <= 0)
                    {
                        enemy.Powers["impaled"] = 3;
                        if (enemy.EmbeddedArrows > 0)
                            DislodgeArrow(state, sourceCardInst, enemy, frame.PlayId);
                        if (enemy.EmbeddedArrows == 0)
                            enemy.Powers.Remove("impaled");
                    }
                    else
                    {
                        enemy.Powers["impaled"] = nextImp;
                    }
                }
                if (!enemy.IsAlive)
                {
                    DislodgeAllArrows(state, sourceCardInst, enemy, frame.PlayId);
                    fatalCount++;
                    DispatchEvent(state, "fatal", null, enemy, frame.PlayId);
                    DispatchEvent(state, "creature_dies", null, enemy, frame.PlayId);
                }
                if (props == DamageProps.Powered && actual + blocked > 0)
                {
                    DispatchEvent(state, "owner_or_pet_attack_damage", sourceCardInst, enemy, frame.PlayId, actual + blocked);
                    DispatchEvent(state, osty is null ? "attack_damages_enemy" : "osty_hits_enemy",
                        sourceCardInst, enemy, frame.PlayId, actual + blocked);
                }
                if (osty is null && props == DamageProps.Powered && actual > 0)
                    DispatchEvent(state, "attack_unblocked_damage", sourceCardInst, enemy, frame.PlayId, actual);
            }
        }
        if (dealtResult is not null)
            frame.Values[dealtResult.Name] = totalDealt;
        if (fatalResult is not null)
            frame.Values[fatalResult.Name] = fatalCount;
        frame.Values["%__last_deal_damage_fatal"] = fatalCount;
        return killedEligibleEnemy;
    }

    private void DislodgeAllArrows(MockCombatState state, MockCardInstance? sourceCard, MockActor target, int playId)
    {
        while (target.EmbeddedArrows > 0)
            DislodgeArrow(state, sourceCard, target, playId);
        target.Powers.Remove("impaled");
    }

    private void DislodgeArrow(MockCombatState state, MockCardInstance? sourceCard, MockActor target, int playId)
    {
        target.EmbeddedArrows--;
        if (sourceCard is not null)
        {
            var bonusEnergy = GetVanillaOpConstAmount(sourceCard.CurrentCardDefinition.Body, "fool_if_dislodged_energy");
            if (bonusEnergy > 0)
                state.Player.AddResource("energy", bonusEnergy);
        }
        DispatchEvent(state, "arrow_dislodged", sourceCard, target, playId);
        if (!state.FirstArrowDislodgedThisTurn)
        {
            state.FirstArrowDislodgedThisTurn = true;
            DispatchEvent(state, "first_arrow_dislodged", sourceCard, target, playId);
        }
        state.Player.AddResource("arrow", 1);
    }

    private static bool ContainsVanillaOp(SsaRegion region, string vanillaOpId) =>
        region.Operations.Any(op =>
            (op is CustomOp { Namespace: "sts2", Opcode: "vanilla_op" or "vanilla_dmg_op" } vop
                && string.Equals(vop.SymbolArgs.GetValueOrDefault("id"), vanillaOpId, StringComparison.Ordinal))
            || op.ChildRegions().Any(r => ContainsVanillaOp(r.Region, vanillaOpId)));

    private static int GetVanillaOpConstAmount(SsaRegion region, string vanillaOpId)
    {
        foreach (var op in region.Operations)
        {
            if (op is CustomOp { Namespace: "sts2", Opcode: "vanilla_op" or "vanilla_dmg_op" } vop
                && string.Equals(vop.SymbolArgs.GetValueOrDefault("id"), vanillaOpId, StringComparison.Ordinal)
                && vop.IntArgs.TryGetValue("amount", out var aExpr)
                && aExpr is IntExpr.Const c)
            {
                return c.Value;
            }
            foreach (var child in op.ChildRegions())
            {
                var sub = GetVanillaOpConstAmount(child.Region, vanillaOpId);
                if (sub != 0) return sub;
            }
        }
        return 0;
    }

    private static int GetApplyRuleConstAmount(SsaCard card, string ruleId)
    {
        static int Find(SsaRegion region, string rid)
        {
            foreach (var op in region.Operations)
            {
                if (op is ApplyRuleOp ar && string.Equals(ar.RuleId, rid, StringComparison.Ordinal))
                    return ar.Amount is IntExpr.Const c ? c.Value : 1;
                foreach (var child in op.ChildRegions())
                {
                    var sub = Find(child.Region, rid);
                    if (sub != 0) return sub;
                }
            }
            return 0;
        }
        var fromBody = Find(card.Body, ruleId);
        return fromBody != 0 ? fromBody : Find(card.Passives, ruleId);
    }

    private static SsaRegion RewriteDamageDelta(SsaRegion region, int delta) =>
        region with
        {
            Operations = region.Operations.Select(op => op switch
            {
                DealDamageOp { Amount: IntExpr.Const c } d when !d.TargetsOwner() => d with { Amount = c with { Value = Math.Max(0, c.Value + delta) } },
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

    private static void MoveOutForPlay(MockCombatState state, MockCardInstance card)
    {
        state.Player.GetZone(card.CurrentZone).Remove(card);
        card.CurrentZone = ZoneId.Play;
    }

    private static int EvalInt(IntExpr expr, SsaRuntimeFrame frame) => expr switch
    {
        IntExpr.Const c => c.Value,
        IntExpr.XParam x => Convert.ToInt32(frame.Values.GetValueOrDefault($"%x_{x.ResourceId}", 0)),
        IntExpr.Var v => Convert.ToInt32(frame.Values[v.Value.Name]),
        _ => 0
    };

    private static List<MockCardInstance> AsCardList(object? val) => val switch
    {
        MockCardInstance single => [single],
        List<MockCardInstance> list => list,
        IEnumerable<MockCardInstance> seq => seq.ToList(),
        _ => []
    };


    private static IReadOnlyList<MockActor> ResolveActors(TargetExpr target, MockCombatState state, SsaRuntimeFrame frame) =>
        ResolveActors(target, state, frame.Values);

    private static IReadOnlyList<MockActor> ResolveActors(TargetExpr target, MockCombatState state, IReadOnlyDictionary<string, object?> values) => target switch
    {
        TargetExpr.PlayerSelf => [state.Player.Actor],
        TargetExpr.SelectedEnemy se => values.GetValueOrDefault(se.EnemyVar.Name) is MockActor a ? [a] : [],
        TargetExpr.AllEnemies => state.Enemies.Where(e => e.IsAlive).ToList(),
        TargetExpr.AllOtherEnemies aoe => state.Enemies
            .Where(e => e.IsAlive && !ReferenceEquals(e, values.GetValueOrDefault(aoe.ExcludedEnemyVar.Name) as MockActor))
            .ToList(),
        TargetExpr.RandomEnemy => state.Enemies.FirstOrDefault(e => e.IsAlive) is { } r ? [r] : [],
        TargetExpr.LowestHpEnemy => state.Enemies.Where(e => e.IsAlive).OrderBy(e => e.Hp).FirstOrDefault() is { } low ? [low] : [],
        TargetExpr.BoundActor ba => values.GetValueOrDefault(ba.ActorVar.Name) is MockActor b ? [b] : [],
        _ => []
    };

    private static bool MatchesActorCondition(MockActor actor, string conditionId) =>
        conditionId == "any" || actor.Powers.GetValueOrDefault(conditionId) > 0;

    public int SimulateEnemyAttackOnPlayer(MockCombatState state, MockActor attacker, int baseDamage)
    {
        var dmg = SimulateEnemyAttackDamage(state, attacker, baseDamage);
        var (unblocked, _) = ApplyDamage(state, state.Player.Actor, dmg, DamageProps.Powered, -1);
        DispatchEvent(state, "attack_received", eventCard: null, eventActor: attacker, sourcePlayId: -1, eventAmount: dmg);
        if (unblocked > 0)
        {
            state.HpLossEventsThisTurn++;
            state.HpLossEventsCombat++;
            DispatchEvent(state, "owner_hp_lost_during_turn", eventCard: null, eventActor: state.Player.Actor, sourcePlayId: -1, eventAmount: unblocked);
        }
        return unblocked;
    }

    private (int HpLoss, int Blocked) ApplyDamage(MockCombatState state, MockActor target, int damage, DamageProps props, int playId)
    {
        var blocked = props == DamageProps.Unblockable ? 0 : Math.Min(target.Block, damage);
        target.Block -= blocked;
        var remaining = damage - blocked;
        if (remaining > 0 && props == DamageProps.Powered && target == state.Player.Actor && state.Player.Osty is { } osty)
        {
            remaining -= osty.ApplyHpDamage(remaining);
            state.Player.SetOstyHp(osty.Hp, osty.MaxHp);
            if (!osty.IsAlive)
            {
                var overflow = target.ApplyHpDamage(remaining);
                DispatchEvent(state, "creature_dies", null, osty, playId);
                return (overflow, blocked);
            }
        }
        return (target.ApplyHpDamage(remaining), blocked);
    }

    public int SimulateEnemyAttackDamage(MockCombatState state, MockActor attacker, int baseDamage)
    {
        double d = Math.Max(0, baseDamage);
        if (attacker.Powers.GetValueOrDefault("weak") > 0)
            d *= attacker.Powers.GetValueOrDefault("debilitate") > 0 ? 0.5 : 0.75;
        if (state.Player.Actor.Powers.GetValueOrDefault("vulnerable") > 0) d *= 1.5;
        double incomingMult = 1.0;
        foreach (var r in state.DamageMultiplierRules)
        {
            if (r.Side == DamageSide.Incoming && MatchesActorCondition(attacker, r.ActorConditionId))
                incomingMult += r.PercentDelta / 100.0;
        }
        d *= Math.Max(0.0, incomingMult);
        return Math.Max(0, (int)Math.Floor(d));
    }

    private int ComputeDamage(
        MockCombatState state,
        MockActor source,
        MockActor target,
        int baseDamage,
        DamageProps props,
        MockCardInstance? sourceCard = null)
    {
        if (props != DamageProps.Powered) return Math.Max(0, baseDamage);
        double d = baseDamage + source.Powers.GetValueOrDefault("strength") + source.Powers.GetValueOrDefault("strength_this_turn");
        if (sourceCard is not null
            && state.SameCardDamageBoostByCardId.TryGetValue(sourceCard.CurrentCardDefinition.Shell.Id, out var sameBoost))
        {
            d += sameBoost;
        }

        if (sourceCard is not null
            && state.ActiveRules.Contains("silent_first_shiv_bonus")
            && state.PredicateEvaluators["shiv"](sourceCard)
            && !state.PlayedCardsThisTurn.Any(state.PredicateEvaluators["shiv"]))
        {
            d += state.RuleAmounts.GetValueOrDefault("silent_first_shiv_bonus");
        }

        if (sourceCard is not null)
        {
            double cardMult = 1.0;
            foreach (var r in state.TurnCardMultiplierRules)
            {
                if (r.Stat != CombatStatKind.Damage) continue;
                var pred = ResolvePredicate(state, r.PredicateId, defaultIfUnknown: false);
                if (!pred(sourceCard)) continue;
                if (state.PlayedCardsThisTurn.Count(pred) < r.MaxCardsPerTurn)
                    cardMult += r.PercentDelta / 100.0;
            }
            d *= Math.Max(0.0, cardMult);
        }

        double outMult = target.Powers.GetValueOrDefault("vulnerable") > 0
            ? (target.Powers.GetValueOrDefault("debilitate") > 0 ? 2.0 : 1.5) + source.Powers.GetValueOrDefault("cruelty") / 100.0
            : 1.0;
        if (sourceCard is not null
            && target.Powers.GetValueOrDefault("impaled") > 0
            && ContainsVanillaOp(sourceCard.CurrentCardDefinition.Body, "fool_double_if_impaled"))
        {
            outMult *= 2.0;
        }
        if (sourceCard is not null
            && target.SameCardDoubleDamage.TryGetValue(sourceCard.CurrentCardDefinition.Shell.Id, out var doubleStacks)
            && doubleStacks > 0)
        {
            outMult *= 1 << Math.Min(10, doubleStacks);
        }
        if (source == state.Player.Actor
            && state.ActiveRules.Contains("silent_double_attack_next_turn")
            && state.TurnNumber > state.DoubleDamageNextTurnArmingTurn)
        {
            outMult *= 2.0;
        }
        foreach (var r in state.DamageMultiplierRules)
        {
            if (r.Side == DamageSide.Outgoing && MatchesActorCondition(target, r.ActorConditionId))
                outMult += r.PercentDelta / 100.0;
        }
        if (sourceCard is not null && target.Powers.GetValueOrDefault("weak") > 0)
            outMult *= 1.0 + source.Powers.GetValueOrDefault("tracking") / 100.0;
        d *= Math.Max(0.0, outMult);

        if (source.Powers.GetValueOrDefault("weak") > 0) d *= 0.75;
        return Math.Max(0, (int)Math.Floor(d));
    }

    private void ExecuteVanillaAtomicOp(MockCombatState state, MockCardInstance hostCard, SsaRuntimeFrame frame, CustomOp op, ArmedEventListener? activeListener = null)
    {
        var id = op.SymbolArgs.GetValueOrDefault("id", "");
        var amt = op.IntArgs.TryGetValue("amount", out var aExpr) ? EvalInt(aExpr, frame) : 1;
        MockActor? tgt = null;
        if (op.TargetArgs is not null && op.TargetArgs.TryGetValue("target", out var te))
            tgt = ResolveActors(te, state, frame).FirstOrDefault(e => e.IsAlive);
        var aliveEnemies = state.Enemies.Where(e => e.IsAlive).ToList();

        switch (id)
        {
            case "remove_block_and_artifact":
                if (tgt is not null)
                {
                    tgt.Block = 0;
                    tgt.Powers["artifact"] = 0;
                }
                break;
            case "trigger_poison_now":
                foreach (var e in aliveEnemies)
                {
                    var p = e.Powers.GetValueOrDefault("poison");
                    if (p > 0) e.ApplyHpDamage(p);
                }
                break;
            case "lose_all_melodies":
                state.HeldMelodies.Clear();
                break;
            case "end_turn":
                state.EndTurnRequested = true;
                break;
            case "increase_same_card_damage":
            {
                var cardId = hostCard.CurrentCardDefinition.Shell.Id;
                state.SameCardDamageBoostByCardId[cardId] =
                    state.SameCardDamageBoostByCardId.GetValueOrDefault(cardId) + Math.Max(1, amt);
                break;
            }
            case "double_same_card_damage":
            case "double_sovereign_blade_target":
                if (tgt is not null)
                {
                    var cardId = id == "double_sovereign_blade_target" ? "tok_sovereign_blade" : hostCard.CurrentCardDefinition.Shell.Id;
                    tgt.SameCardDoubleDamage[cardId] = tgt.SameCardDoubleDamage.GetValueOrDefault(cardId) + 1;
                }
                break;
            case "osty_damage":
            case "osty_all_damage":
            {
                var targets = id == "osty_all_damage" ? new TargetExpr.AllEnemies(new("%all_enemies", SsaType.EnemyGroup))
                    : op.TargetArgs?.GetValueOrDefault("target");
                if (state.Player.Osty is { } osty && amt > 0 && targets is not null && ResolveActors(targets, state, frame).Any(actor => actor.IsAlive))
                {
                    state.OstyAttacksThisTurn++;
                    ExecuteDealDamageHits(state, frame, targets, amt + state.RuleAmounts.GetValueOrDefault("necro_calcify"),
                        1, DamageProps.Powered, null, null, osty);
                    DispatchEvent(state, "osty_attacked", hostCard, null, frame.PlayId);
                }
                break;
            }
            case "double_vuln_weak":
                if (tgt is not null && amt > 0)
                    tgt.Powers["debilitate"] = tgt.Powers.GetValueOrDefault("debilitate") + amt;
                break;
            case "kill_enemies_at_doom_threshold":
                foreach (var e in aliveEnemies.Where(e => e.Powers.GetValueOrDefault("doom") >= e.Hp && e.Powers.GetValueOrDefault("doom") > 0))
                {
                    if (!e.IsInvincible)
                    {
                        e.Hp = 0;
                        DispatchEvent(state, "creature_dies", null, e, frame.PlayId);
                    }
                }
                break;
            case "shuffle_unexhausted_into_draw":
                foreach (var hc in state.Player.Hand.ToArray()) state.MoveCard(hc, ZoneId.Draw);
                foreach (var dc in state.Player.Discard.ToArray()) state.MoveCard(dc, ZoneId.Draw);
                DispatchEvent(state, "draw_pile_shuffled", null, null, frame.PlayId);
                break;
            case "oblivion_doom_per_play":
                if (tgt is not null && amt > 0)
                {
                    var oblTgtKey = "%__obl_tgt";
                    var oblTgt = new TargetExpr.BoundActor(new SsaValue(oblTgtKey, SsaType.Actor));
                    var oblBody = SsaRegion.FromOps(new ModifyPowerOp(oblTgt, "doom", new IntExpr.Const(amt)));
                    ArmListener(state, new OnEventOp("card_played", EventLifetime.ThisTurn, oblBody),
                        new Dictionary<string, object?>(StringComparer.Ordinal) { [oblTgtKey] = tgt },
                        hostCard, frame.PlayId, frame);
                }
                break;
            case "strangle_lose_hp_per_play":
                if (tgt is not null && amt > 0)
                {
                    var strTgtKey = "%__str_tgt";
                    var strTgt = new TargetExpr.BoundActor(new SsaValue(strTgtKey, SsaType.Actor));
                    var strBody = SsaRegion.FromOps(new DealDamageOp(strTgt, new IntExpr.Const(amt), new IntExpr.Const(1), DamageProps.Unblockable));
                    ArmListener(state, new OnEventOp("card_played", EventLifetime.ThisTurn, strBody),
                        new Dictionary<string, object?>(StringComparer.Ordinal) { [strTgtKey] = tgt },
                        hostCard, frame.PlayId, frame);
                }
                break;
            case "sic_em_osty_summon":
                if (tgt is not null && amt > 0)
                {
                    var sicBody = SsaRegion.FromOps(new GainResourceOp("osty_summon", new IntExpr.Const(amt)));
                    ArmListener(state, new OnEventOp("osty_hits_enemy", EventLifetime.ThisTurn, sicBody),
                        new Dictionary<string, object?>(StringComparer.Ordinal),
                        hostCard, frame.PlayId, frame);
                }
                break;
            case "increase_all_costs_turn":
                if (amt > 0)
                    state.Player.Actor.Powers["increase_all_costs_turn"] = state.Player.Actor.Powers.GetValueOrDefault("increase_all_costs_turn") + amt;
                break;
            case "no_block_from_cards":
                if (amt > 0)
                    state.Player.Actor.Powers["no_block"] = state.Player.Actor.Powers.GetValueOrDefault("no_block") + amt;
                break;
            case "next_turn_block_equal_current":
                if (state.Player.Actor.Block > 0)
                    state.Player.Actor.Powers["block_next_turn"] = state.Player.Actor.Powers.GetValueOrDefault("block_next_turn") + state.Player.Actor.Block;
                break;
            case "kill_osty":
                if (state.Player.Osty is { } killed)
                {
                    killed.Hp = 0;
                    state.Player.SetOstyHp(0, 0);
                    DispatchEvent(state, "creature_dies", null, killed, frame.PlayId);
                }
                break;
            case "heal_osty":
                if (state.Player.Osty is { } injured && amt > 0)
                    state.Player.SetOstyHp(Math.Min(injured.MaxHp, injured.Hp + amt), injured.MaxHp);
                break;
            case "apply_doom_self":
                if (amt > 0)
                    state.Player.Actor.Powers["doom"] = state.Player.Actor.Powers.GetValueOrDefault("doom") + amt;
                break;
            case "double_x_at_threshold":
                if (frame.Values.TryGetValue(SsaPrelude.EnergyXValue.Name, out var exObj) && exObj is int exVal && exVal >= amt)
                    frame.Values[SsaPrelude.EnergyXValue.Name] = exVal * 2;
                if (frame.Values.TryGetValue(SsaPrelude.StarXValue.Name, out var sxObj) && sxObj is int sxVal && sxVal >= amt)
                    frame.Values[SsaPrelude.StarXValue.Name] = sxVal * 2;
                break;
            case "repeat_area_on_kill":
                if (frame.Values.TryGetValue("%__last_deal_damage_op", out var ddObj) && ddObj is DealDamageOp lastDd
                    && frame.Values.TryGetValue("%__last_deal_damage_fatal", out var fkObj) && fkObj is int initKills && initKills > 0)
                {
                    var pending = initKills;
                    var safety = 0;
                    while (pending > 0 && safety++ < 20 && state.Enemies.Any(e => e.IsAlive))
                    {
                        pending--;
                        var dmgAmt = Math.Max(0, EvalInt(lastDd.Amount, frame));
                        var hits = EvalInt(lastDd.Hits, frame);
                        ExecuteDealDamageHits(state, frame, lastDd.Target, dmgAmt, hits, lastDd.Props, lastDd.DealtResult, lastDd.FatalCountResult);
                        if (frame.Values.TryGetValue("%__last_deal_damage_fatal", out var moreObj) && moreObj is int moreKills && moreKills > 0)
                            pending += moreKills;
                    }
                }
                break;
            case "increase_this_card_block_run":
                if (amt > 0)
                    hostCard.Definition = hostCard.Definition with { Body = RewriteBlockDelta(hostCard.Definition.Body, amt) };
                break;
            case "increase_this_card_damage_run":
                if (amt > 0)
                    hostCard.Definition = hostCard.Definition with { Body = RewriteDamageDelta(hostCard.Definition.Body, amt) };
                break;
            case "fool_enemy_shoot_dmg_up":
                if (tgt is not null && amt > 0)
                    tgt.Powers["dislike_you"] = tgt.Powers.GetValueOrDefault("dislike_you") + amt;
                break;
            case "fool_arrows_double_damage":
                state.Player.Actor.Powers["honing"] = 1;
                break;
            case "fool_next_shot_bonus_mult":
                state.Player.Actor.Powers["quietus"] = Math.Max(2, amt);
                break;
            case "fool_impaled_bonus_pct":
                if (amt > 0)
                    state.DamageMultiplierRules.Add(new ActiveDamageMultiplierRule(DamageSide.Outgoing, "impaled", amt, EventLifetime.Combat));
                break;
            case "fool_autoplay_lowest_hand":
                for (var i = 0; i < Math.Max(1, amt); i++)
                {
                    var lowest = state.Player.Hand
                        .Where(c => !c.CurrentCardDefinition.Shell.Keywords.Contains(CardKeyword.Unplayable))
                        .OrderBy(c => c.CurrentCardDefinition.Shell.HasEnergyCostX ? 999999999 : GetDynamicEnergyCost(state, c))
                        .FirstOrDefault();
                    if (lowest is null) break;
                    if (_inFlightAutoPlay.Add(lowest))
                    {
                        try { PlayCard(state, lowest, state.Enemies.FirstOrDefault(e => e.IsAlive), PlayMode.AutoPlay); }
                        finally { _inFlightAutoPlay.Remove(lowest); }
                    }
                }
                break;
            case "fool_scry_choose_discard":
                if (amt > 0)
                {
                    if (state.Player.Draw.Count == 0 && state.Player.Discard.Count > 0)
                    {
                        foreach (var dc in state.Player.Discard.ToArray()) state.MoveCard(dc, ZoneId.Draw);
                        DispatchEvent(state, "draw_pile_shuffled", null, null, frame.PlayId);
                    }
                    var top = state.Player.Draw.Take(amt).ToList();
                    if (top.Count > 0)
                    {
                        var picked = top[0];
                        state.MoveCard(picked, ZoneId.Hand);
                        foreach (var rest in top.Skip(1))
                        {
                            state.MoveCard(rest, ZoneId.Discard);
                            state.CardsDiscardedThisTurn++;
                            DispatchEvent(state, "card_discarded", rest, null, frame.PlayId);
                        }
                    }
                }
                break;
            case "fool_reclaim_spent_stretch":
                if (frame.Values.TryGetValue("%__play_start_stretch", out var startObj) && startObj is int startStretch)
                {
                    var spent = Math.Max(0, startStretch - state.Player.Actor.Powers.GetValueOrDefault("stretch"));
                    if (spent > 0)
                        state.Player.Actor.Powers["stretch"] = state.Player.Actor.Powers.GetValueOrDefault("stretch") + spent;
                }
                break;
            case "fool_double_if_impaled":
            case "fool_aim_multiplier":
            case "fool_if_dislodged_energy":
            case "fool_show_off_scaling":
            case "lose_orb_slots":
                break;
            case "next_shot_kill_grants_run_aim":
                if (amt > 0)
                    state.NextShotKillAimBonuses[hostCard] = state.NextShotKillAimBonuses.GetValueOrDefault(hostCard) + amt;
                break;
        }
    }
}
