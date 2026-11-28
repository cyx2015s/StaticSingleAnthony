using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Orthogonal trigger cadence guards lowered purely into Region-SSA state slots
/// (<c>uses_left</c>, <c>every_n</c>, <c>countdown</c>, <c>counter</c>) with zero extra opcodes.
/// </summary>
public enum EventCadenceKind
{
    EveryTime,
    FirstNTimesPerTurn,
    EveryNTimes,
    CountdownOneShot,
    NextNTurns,
    EveryNAmount,
    GrowingCounter
}

/// <summary>
/// Composable, data-driven boolean condition producer shared across <see cref="IfOp"/> cards,
/// combat-state guards inside <see cref="OnEventOp"/> listeners, and <see cref="RequireGateOp"/> preludes.
/// Models STS2 v0.114 condition idioms (target debuffs, enemy attack intent, orbs, player stats,
/// turn/combat counters, zone cardinalities, resources, and FreeChaos compound boolean logic).
/// </summary>
public static class SsaConditionComposer
{
    public static SsaValue? TryBuildCondition(
        SsaExtensionRegistry registry,
        SsaFrequencyTracker tracker,
        Random rng,
        Func<string, string> fresh,
        TargetExpr player,
        TargetExpr? enemyTarget,
        List<SsaOp> ops,
        bool allowTargetConditions = true,
        bool allowZoneCounts = true,
        bool allowCompound = false)
    {
        var isFreeChaos = tracker.FreedomMode == SynthesisFreedomMode.FreeChaos;
        var scopeCharId = isFreeChaos ? null : tracker.CharacterId;
        var candidates = new List<Func<SsaValue?>>();

        // 1. Target has debuff (Dismantle / Bubble Bubble / Bow Smack / Nail)
        if (allowTargetConditions && enemyTarget is TargetExpr.SelectedEnemy or TargetExpr.BoundActor)
        {
            var debuffs = registry.GetAllowedPowers(scopeCharId)
                .Where(p => p.IsDebuff && p.Id is "vulnerable" or "weak" or "poison" or "doom" or "impaled"
                    && tracker.PowerSlotWeight(p) > 0.0)
                .ToArray();
            if (debuffs.Length > 0)
            {
                candidates.Add(() =>
                {
                    var deb = PickWeighted(rng, debuffs, p => tracker.PowerSlotWeight(p));
                    var pwr = new SsaValue(fresh("tp"), SsaType.Int);
                    var cond = new SsaValue(fresh("has_p"), SsaType.Bool);
                    ops.Add(new QueryPowerOp(enemyTarget, deb.Id, pwr));
                    ops.Add(new CompareIntOp(new IntExpr.Var(pwr), CompareOp.GreaterThan, new IntExpr.Const(0, Upgradable: false), cond));
                    return cond;
                });
            }

            // 2. Target intends to attack (Go for the Eyes!)
            if (isFreeChaos || string.Equals(scopeCharId, "defect", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(() =>
                {
                    var intentVal = new SsaValue(fresh("int_atk"), SsaType.Int);
                    var cond = new SsaValue(fresh("is_atk"), SsaType.Bool);
                    ops.Add(new QueryStatOp(enemyTarget, "target_intends_attack", intentVal));
                    ops.Add(new CompareIntOp(new IntExpr.Var(intentVal), CompareOp.GreaterThan, new IntExpr.Const(0, Upgradable: false), cond));
                    return cond;
                });
            }
        }

        // 3. Player has specific Orb (Hailstorm)
        var orbs = registry.GetAllowedOrbs(scopeCharId)
            .Where(o => tracker.OrbSlotWeight(o) > 0.0)
            .ToArray();
        if (orbs.Length > 0)
        {
            candidates.Add(() =>
            {
                var orb = PickWeighted(rng, orbs, o => tracker.OrbSlotWeight(o));
                var cond = new SsaValue(fresh("has_orb"), SsaType.Bool);
                ops.Add(new HasOrbOp(player, orb.Id, cond));
                return cond;
            });
        }

        // 4. Player stat threshold (Block / missing HP / Orb count / Osty alive)
        var statOptions = new List<(string StatId, CompareOp Op, int Threshold)>
        {
            ("block", CompareOp.GreaterOrEqual, rng.Next(6, 12))
        };
        if (scopeCharId is null || string.Equals(scopeCharId, "defect", StringComparison.OrdinalIgnoreCase))
            statOptions.Add(("orb_count", CompareOp.GreaterOrEqual, rng.Next(2, 4)));
        if (scopeCharId is null || string.Equals(scopeCharId, "necrobinder", StringComparison.OrdinalIgnoreCase))
            statOptions.Add(("osty_alive", CompareOp.GreaterThan, 0));
        if (scopeCharId is null || string.Equals(scopeCharId, "ironclad", StringComparison.OrdinalIgnoreCase))
            statOptions.Add(("missing_hp", CompareOp.GreaterOrEqual, rng.Next(10, 21)));
        candidates.Add(() =>
        {
            var (statId, cmpOp, thr) = statOptions[rng.Next(statOptions.Count)];
            var st = new SsaValue(fresh("st"), SsaType.Int);
            var cond = new SsaValue(fresh("st_c"), SsaType.Bool);
            ops.Add(new QueryStatOp(player, statId, st));
            ops.Add(new CompareIntOp(new IntExpr.Var(st), cmpOp, new IntExpr.Const(thr, Upgradable: false), cond));
            return cond;
        });

        // 5. Turn / combat counter threshold (FTL < K, Spite hp_loss > 0, Evil Eye exhausted > 0, Pale Blue Dot >= 4)
        var counters = registry.GetAllowedCounters(scopeCharId)
            .Where(c => tracker.CounterSlotWeight(c) > 0.0)
            .ToArray();
        if (counters.Length > 0)
        {
            candidates.Add(() =>
            {
                var ctr = PickWeighted(rng, counters, c => tracker.CounterSlotWeight(c));
                var cv = new SsaValue(fresh("cv"), SsaType.Int);
                var cond = new SsaValue(fresh("cnt_c"), SsaType.Bool);
                CompareOp cmpOp;
                int threshold;
                if (ctr.Id == "cards_played_this_turn" && rng.Next(2) == 0)
                {
                    cmpOp = CompareOp.LessThan;
                    threshold = rng.Next(3, 5);
                }
                else if (ctr.Id is "cards_played_this_turn" or "attacks_played_this_turn" or "skills_played_this_turn")
                {
                    cmpOp = CompareOp.GreaterOrEqual;
                    threshold = rng.Next(2, 4);
                }
                else
                {
                    cmpOp = CompareOp.GreaterThan;
                    threshold = 0;
                }
                ops.Add(new QueryCounterOp(ctr.Id, cv));
                ops.Add(new CompareIntOp(new IntExpr.Var(cv), cmpOp, new IntExpr.Const(threshold, Upgradable: false), cond));
                return cond;
            });
        }

        // 6. Zone cardinality predicate (Impatience: 0 Attacks in Hand, Restlessness: Hand empty, Pact's End: >= 3 Exhaust)
        if (allowZoneCounts && (isFreeChaos || scopeCharId is "ironclad" or "colorless" or "silent"))
        {
            candidates.Add(() =>
            {
                var bag = new SsaValue(fresh("zc_b"), SsaType.CardBag);
                var cnt = new SsaValue(fresh("zc_n"), SsaType.Int);
                var cond = new SsaValue(fresh("zc_c"), SsaType.Bool);
                var mode = rng.Next(3);
                if (mode == 0)
                {
                    ops.Add(new FilterZoneOp(ZoneId.Hand, "attack", bag));
                    ops.Add(new CountBagOp(bag, cnt));
                    ops.Add(new CompareIntOp(new IntExpr.Var(cnt), CompareOp.Equal, new IntExpr.Const(0, Upgradable: false), cond));
                }
                else if (mode == 1)
                {
                    ops.Add(new FilterZoneOp(ZoneId.Exhaust, "any", bag));
                    ops.Add(new CountBagOp(bag, cnt));
                    ops.Add(new CompareIntOp(new IntExpr.Var(cnt), CompareOp.GreaterOrEqual, new IntExpr.Const(rng.Next(2, 5), Upgradable: false), cond));
                }
                else
                {
                    var zone = rng.Next(2) == 0 ? ZoneId.Discard : ZoneId.Hand;
                    ops.Add(new FilterZoneOp(zone, "any", bag));
                    ops.Add(new CountBagOp(bag, cnt));
                    ops.Add(new CompareIntOp(new IntExpr.Var(cnt), CompareOp.GreaterOrEqual, new IntExpr.Const(rng.Next(3, 6), Upgradable: false), cond));
                }
                return cond;
            });
        }

        // 7. Resource threshold (Energy / Star / Gold / Mod custom resources)
        var resources = registry.GetAllowedResources(scopeCharId)
            .Where(r => r.AllowRandomThreshold && tracker.ResourceSlotWeight(r) > 0.0)
            .ToArray();
        if (resources.Length > 0)
        {
            candidates.Add(() =>
            {
                var res = PickWeighted(rng, resources, r => tracker.ResourceSlotWeight(r));
                var threshold = res.Id == "gold" ? 100 : (res.Id == "energy" ? 1 : 2);
                var rv = new SsaValue(fresh("rv"), SsaType.Int);
                var cond = new SsaValue(fresh("res_c"), SsaType.Bool);
                ops.Add(new QueryResourceOp(player, res.Id, rv));
                ops.Add(new CompareIntOp(new IntExpr.Var(rv), CompareOp.GreaterThan, new IntExpr.Const(threshold, Upgradable: false), cond));
                return cond;
            });
        }

        if (candidates.Count == 0) return null;

        var firstIdx = rng.Next(candidates.Count);
        var first = candidates[firstIdx]();
        if (first is null) return null;

        // 8. Compound boolean combination in FreeChaos (And / Or of two orthogonal conditions)
        if (allowCompound && isFreeChaos && candidates.Count >= 2 && rng.Next(5) == 0)
        {
            var secondIdx = (firstIdx + 1 + rng.Next(candidates.Count - 1)) % candidates.Count;
            var second = candidates[secondIdx]();
            if (second is not null)
            {
                var combined = new SsaValue(fresh("cmb_c"), SsaType.Bool);
                var kind = rng.Next(2) == 0 ? BoolOpKind.And : BoolOpKind.Or;
                ops.Add(new BoolCombineOp(kind, first, second, combined));
                return combined;
            }
        }

        return first;
    }

    private static T PickWeighted<T>(Random rng, IReadOnlyList<T> items, Func<T, double> weightFn)
    {
        var total = 0.0;
        for (var i = 0; i < items.Count; i++) total += Math.Max(0.0, weightFn(items[i]));
        if (total <= 0) return items[rng.Next(items.Count)];
        var roll = rng.NextDouble() * total;
        var acc = 0.0;
        for (var i = 0; i < items.Count; i++)
        {
            acc += Math.Max(0.0, weightFn(items[i]));
            if (roll <= acc) return items[i];
        }
        return items[^1];
    }
}

/// <summary>
/// Generalized, STS2 v0.114-grounded negative effect (downside) composer.
/// Supports HP loss, hand discard/exhaust, Status/Curse tokens, draw/play turn caps,
/// self cost bumps, self-debuffs (Weak/Vulnerable/Doom/Dex/Focus/Strength loss),
/// enemy buffs (Fight Me! enemy Strength), losing Orb slots (Bulk Up), and ending turn (Void Form).
/// </summary>
public static class SsaDownsideComposer
{
    public static bool TryAppendDownside(
        SsaExtensionRegistry registry,
        SsaFrequencyTracker tracker,
        Random rng,
        Func<string, string> fresh,
        List<SsaOp> ops,
        SsaValue selfRef,
        TargetExpr player,
        TargetExpr allEnemies,
        TargetExpr enemyTarget,
        CardRarity rarity,
        bool allowStatusDownside,
        bool allowEndTurn,
        ref bool forceExhaust,
        ref bool forbidExhaust)
    {
        var isFreeChaos = tracker.FreedomMode == SynthesisFreedomMode.FreeChaos;
        var characterId = tracker.CharacterId;
        var scopeCharId = isFreeChaos ? null : characterId;

        var statusTokens = registry.GetAllowedTokens(scopeCharId, DerivedCardCategory.Status)
            .Where(t => tracker.TokenSlotWeight(t.Id) > 0.0)
            .ToArray();
        var curseTokens = isFreeChaos
            ? registry.Tokens.Values.Where(t => t.Category == DerivedCardCategory.Curse).ToArray()
            : [];

        // Relaxed downside gates: character-signature downsides keep higher weights in VanillaCurated,
        // while cross-archetype downsides (HP loss, discard/exhaust, no-draw, self-debuff, enemy buff, permanent +cost)
        // are allowed more broadly and naturally bounded by the 3-horizon cost envelope.
        var isIronclad = string.Equals(characterId, "ironclad", StringComparison.OrdinalIgnoreCase);
        var isSilent = string.Equals(characterId, "silent", StringComparison.OrdinalIgnoreCase);
        var isDefect = string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase);
        var isNecro = string.Equals(characterId, "necrobinder", StringComparison.OrdinalIgnoreCase);
        var isRegent = string.Equals(characterId, "regent", StringComparison.OrdinalIgnoreCase);

        var allowHpLoss = isFreeChaos || isIronclad || rarity >= CardRarity.Uncommon;
        var allowExhaustHand = isFreeChaos || isIronclad || isNecro || rarity >= CardRarity.Uncommon;
        var allowDiscardHand = isFreeChaos || isSilent || rarity >= CardRarity.Common;
        var allowNoDraw = isFreeChaos || isIronclad || rarity >= CardRarity.Uncommon;
        var allowStatus = allowStatusDownside && (statusTokens.Length > 0 || curseTokens.Length > 0);
        var allowSelfDebuff = isFreeChaos || isNecro || isDefect || rarity >= CardRarity.Uncommon;
        var allowEnemyBuff = isFreeChaos || rarity >= CardRarity.Uncommon;
        var allowLoseOrbSlot = isDefect && rarity >= CardRarity.Uncommon;
        var canEndTurn = allowEndTurn && rarity >= CardRarity.Rare && (isFreeChaos || isRegent);

        var weighted = new List<(string Kind, double Weight)>
        {
            ("self_cost_up", isFreeChaos ? 1.5 : 1.2)
        };
        if (allowHpLoss) weighted.Add(("hp_loss", isFreeChaos ? 2.0 : (isIronclad ? 3.0 : 0.9)));
        if (allowExhaustHand) weighted.Add(("exhaust_hand", isIronclad ? 1.8 : 0.8));
        if (allowDiscardHand) weighted.Add(("discard_hand", isSilent ? 2.0 : 0.9));
        if (allowNoDraw) weighted.Add(("no_draw", isIronclad ? 1.3 : 0.7));
        if (allowStatus) weighted.Add(("status_or_curse", isFreeChaos ? 1.8 : (isIronclad ? 0.6 : 1.6)));
        if (allowStatus && rarity >= CardRarity.Rare && (isFreeChaos || isRegent) && statusTokens.Length > 0)
            weighted.Add(("fill_hand_status", 0.7));
        if (isFreeChaos && allowStatusDownside && curseTokens.Length > 0) weighted.Add(("curse_token", 1.1));
        if (allowSelfDebuff) weighted.Add(("self_debuff", isFreeChaos ? 1.8 : ((isNecro || isDefect) ? 1.2 : 0.6)));
        if (allowEnemyBuff) weighted.Add(("enemy_strength", isFreeChaos ? 1.3 : (isIronclad ? 0.9 : 0.5)));
        if (allowLoseOrbSlot) weighted.Add(("lose_orb_slot", 0.7));
        if (canEndTurn) weighted.Add(("end_turn", 0.5));

        var totalW = weighted.Sum(w => w.Weight);
        var roll = rng.NextDouble() * totalW;
        var chosen = weighted[^1].Kind;
        var acc = 0.0;
        foreach (var (k, w) in weighted)
        {
            acc += w;
            if (roll <= acc)
            {
                chosen = k;
                break;
            }
        }

        switch (chosen)
        {
            case "hp_loss":
                ops.Add(new SpendResourceOp("hp", new IntExpr.Const(rng.Next(2, 5))));
                if (rarity >= CardRarity.Rare && rng.Next(3) == 0) forceExhaust = true;
                return true;

            case "exhaust_hand":
                if (rng.Next(3) == 0 && rarity >= CardRarity.Rare)
                {
                    var bag = new SsaValue(fresh("ex_all"), SsaType.CardBag);
                    ops.Add(new FilterZoneOp(ZoneId.Hand, "any", bag));
                    ops.Add(new ExhaustCardsOp(bag));
                }
                else
                {
                    var eSel = new SsaValue(fresh("ex_h"), SsaType.CardBag);
                    ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", eSel));
                    ops.Add(new ExhaustCardsOp(eSel));
                }
                return true;

            case "discard_hand":
            {
                var dSel = new SsaValue(fresh("ds_h"), SsaType.CardBag);
                ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", dSel));
                ops.Add(new DiscardCardsOp(dSel));
                return true;
            }

            case "no_draw":
                ops.Add(new TurnActionLimitOp(TurnActionKind.CardDraw, new IntExpr.Const(0, Upgradable: false), EventLifetime.ThisTurn));
                return true;

            case "self_cost_up":
                ops.Add(new ModifyCardOp(selfRef, CardModKind.CostDelta, new IntExpr.Const(1, Upgradable: false), CardModLifetime.Combat));
                forbidExhaust = true;
                return true;

            case "self_debuff":
            {
                // STS2 v0.114 downsides: Hyperbeam (-Focus this turn), Friendship/Shared Fate (-Strength), self Weak/Vulnerable/Doom
                var subRoll = rng.Next(4);
                if (subRoll == 0 && (isFreeChaos || string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase))
                    && registry.Powers.ContainsKey("focus_this_turn"))
                {
                    ops.Add(new ModifyPowerOp(player, "focus_this_turn", new IntExpr.Const(-rng.Next(1, 3), Upgradable: false)));
                    return true;
                }
                if (subRoll == 1 && (isFreeChaos || string.Equals(characterId, "necrobinder", StringComparison.OrdinalIgnoreCase))
                    && registry.Powers.ContainsKey("doom"))
                {
                    ops.Add(new ModifyPowerOp(player, "doom", new IntExpr.Const(rng.Next(4, 8), Upgradable: false)));
                    return true;
                }
                if (subRoll == 2 && isFreeChaos)
                {
                    var statPow = rng.Next(2) == 0 ? "strength" : "dexterity";
                    ops.Add(new ModifyPowerOp(player, statPow, new IntExpr.Const(-1, Upgradable: false)));
                    return true;
                }
                var selfDeb = rng.Next(2) == 0 ? "weak" : "vulnerable";
                ops.Add(new ModifyPowerOp(player, selfDeb, new IntExpr.Const(rng.Next(1, 3), Upgradable: false)));
                return true;
            }

            case "enemy_strength":
            {
                var tgt = enemyTarget is TargetExpr.SelectedEnemy && rng.Next(2) == 0 ? enemyTarget : allEnemies;
                ops.Add(new ModifyPowerOp(tgt, "strength", new IntExpr.Const(1, Upgradable: false)));
                return true;
            }

            case "lose_orb_slot":
                ops.Add(new CustomOp("sts2", "vanilla_op",
                    new Dictionary<string, IntExpr>(StringComparer.Ordinal) { ["amount"] = new IntExpr.Const(1, Upgradable: false) },
                    new Dictionary<string, SsaValue>(StringComparer.Ordinal),
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = "lose_orb_slots" }));
                return true;

            case "end_turn":
                ops.Add(new CustomOp("sts2", "vanilla_op",
                    new Dictionary<string, IntExpr>(StringComparer.Ordinal),
                    new Dictionary<string, SsaValue>(StringComparer.Ordinal),
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = "end_turn" }));
                return true;

            case "fill_hand_status" when statusTokens.Length > 0:
            {
                var tok = statusTokens[rng.Next(statusTokens.Length)];
                var hs = new SsaValue(fresh("fhs"), SsaType.Int);
                var fbag = new SsaValue(fresh("fhbag"), SsaType.CardBag);
                ops.Add(new QueryStatOp(player, "hand_space", hs));
                ops.Add(new InstantiateTokenOp(tok.Id, null, false, new IntExpr.Var(hs), fbag));
                ops.Add(new MoveCardsOp(fbag, ZoneId.Hand));
                return true;
            }

            case "curse_token":
            {
                var curse = curseTokens[rng.Next(curseTokens.Length)];
                var curseBag = new SsaValue(fresh("cs_dn"), SsaType.CardBag);
                var dest = rng.Next(3) switch
                {
                    0 => ZoneId.Hand,
                    1 => ZoneId.Draw,
                    _ => ZoneId.Discard
                };
                ops.Add(new InstantiateTokenOp(curse.Id, null, Upgraded: false, new IntExpr.Const(1, Upgradable: false), curseBag));
                ops.Add(new MoveCardsOp(curseBag, dest));
                return true;
            }

            default:
                if (curseTokens.Length > 0 && (statusTokens.Length == 0 || rng.Next(12) == 0))
                {
                    var curse = curseTokens[rng.Next(curseTokens.Length)];
                    var curseBag = new SsaValue(fresh("cs_dn"), SsaType.CardBag);
                    var dest = rng.Next(3) switch
                    {
                        0 => ZoneId.Hand,
                        1 => ZoneId.Draw,
                        _ => ZoneId.Discard
                    };
                    ops.Add(new InstantiateTokenOp(curse.Id, null, Upgraded: false, new IntExpr.Const(1, Upgradable: false), curseBag));
                    ops.Add(new MoveCardsOp(curseBag, dest));
                    return true;
                }
                if (statusTokens.Length == 0) return false;
                var st = PickWeighted(rng, statusTokens, t => tracker.TokenSlotWeight(t.Id));
                var stBag = new SsaValue(fresh("st_dn"), SsaType.CardBag);
                ops.Add(new InstantiateTokenOp(st.Id, null, Upgraded: false, new IntExpr.Const(1, Upgradable: false), stBag));
                ops.Add(new MoveCardsOp(stBag, st.Id is "sadness" or "debris"
                    ? ZoneId.Hand
                    : (string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase) ? ZoneId.Discard : ZoneId.Draw)));
                return true;
        }
    }

    /// <summary>
    /// Builds a recurring negative turn trigger for Inferno / Biased Cognition / Wraith Form style Powers.
    /// </summary>
    public static OnEventOp BuildNegativePowerTrigger(
        SsaExtensionRegistry registry,
        SsaFrequencyTracker tracker,
        Random rng,
        Func<string, string> fresh,
        TargetExpr player)
    {
        var isFreeChaos = tracker.FreedomMode == SynthesisFreedomMode.FreeChaos;
        var scopeCharId = isFreeChaos ? null : tracker.CharacterId;
        var evId = rng.Next(3) == 0 ? "turn_end" : "turn_start";

        var roll = rng.Next(4);
        if (roll == 0 || (!isFreeChaos && string.Equals(scopeCharId, "ironclad", StringComparison.OrdinalIgnoreCase)))
        {
            // Inferno / Crimson Mantle: At the start of your turn, lose 1 HP.
            return new OnEventOp(evId, EventLifetime.Combat,
                SsaRegion.FromOps(new SpendResourceOp("hp", new IntExpr.Const(1, Upgradable: false))),
                Algebra: PowerAlgebraKind.InstancedStateful);
        }
        if (roll == 1 && (isFreeChaos || string.Equals(scopeCharId, "defect", StringComparison.OrdinalIgnoreCase)))
        {
            // Biased Cognition: At the start of your turn, lose 1 Focus.
            return new OnEventOp("turn_start", EventLifetime.Combat,
                SsaRegion.FromOps(new ModifyPowerOp(player, "focus", new IntExpr.Const(-1, Upgradable: false))),
                Algebra: PowerAlgebraKind.InstancedStateful);
        }
        if (roll == 2 && (isFreeChaos || string.Equals(scopeCharId, "silent", StringComparison.OrdinalIgnoreCase)))
        {
            // Wraith Form: At the start of your turn, lose 1 Dexterity.
            return new OnEventOp("turn_start", EventLifetime.Combat,
                SsaRegion.FromOps(new ModifyPowerOp(player, "dexterity", new IntExpr.Const(-1, Upgradable: false))),
                Algebra: PowerAlgebraKind.InstancedStateful);
        }

        // Status pollution trigger: At the end of your turn, add 1 Dazed/Burn to Discard
        var statuses = registry.GetAllowedTokens(scopeCharId, DerivedCardCategory.Status)
            .Where(t => tracker.TokenSlotWeight(t.Id) > 0.0)
            .ToArray();
        if (statuses.Length > 0)
        {
            var st = statuses[rng.Next(statuses.Length)];
            var bag = new SsaValue(fresh("neg_st"), SsaType.CardBag);
            return new OnEventOp(evId, EventLifetime.Combat,
                SsaRegion.FromOps(
                    new InstantiateTokenOp(st.Id, null, Upgraded: false, new IntExpr.Const(1, Upgradable: false), bag),
                    new MoveCardsOp(bag, ZoneId.Discard)),
                Algebra: PowerAlgebraKind.InstancedStateful);
        }

        return new OnEventOp(evId, EventLifetime.Combat,
            SsaRegion.FromOps(new SpendResourceOp("hp", new IntExpr.Const(1, Upgradable: false))),
            Algebra: PowerAlgebraKind.InstancedStateful);
    }

    private static T PickWeighted<T>(Random rng, IReadOnlyList<T> items, Func<T, double> weightFn)
    {
        var total = 0.0;
        for (var i = 0; i < items.Count; i++) total += Math.Max(0.0, weightFn(items[i]));
        if (total <= 0) return items[rng.Next(items.Count)];
        var roll = rng.NextDouble() * total;
        var acc = 0.0;
        for (var i = 0; i < items.Count; i++)
        {
            acc += Math.Max(0.0, weightFn(items[i]));
            if (roll <= acc) return items[i];
        }
        return items[^1];
    }
}

/// <summary>
/// Decomposes <see cref="OnEventOp"/> synthesis along four orthogonal axes:
/// (1) Base Event × (2) Event-Payload Card Predicate × (3) Cadence Guard (EveryTime / FirstNTimesPerTurn / EveryNTimes)
/// × (4) Combat-State Condition Guard, plus Multi-Trigger Power composition.
/// </summary>
public static class SsaEventTriggerComposer
{
    /// <summary>
    /// Wraps an arbitrary payload inside a decomposed <see cref="OnEventOp"/> with optional
    /// card-predicate guard, cadence guard (<c>uses_left</c> or <c>every_n</c>), and combat-state condition guard.
    /// </summary>
    public static OnEventOp BuildGuardedEventOp(
        EventDescriptor evDesc,
        EventLifetime lifetime,
        IReadOnlyList<SsaOp> payloadOps,
        Func<string, string> fresh,
        string? cardPredicateId = null,
        EventCadenceKind cadence = EventCadenceKind.EveryTime,
        int cadenceCount = 1,
        IReadOnlyList<SsaOp>? combatConditionPrefixOps = null,
        SsaValue? combatConditionVar = null,
        ZoneId? requiredSelfZone = null)
    {
        var innerOps = payloadOps.ToList();

        // Layer 3 (innermost): optional combat-state condition guard (e.g. "if you have Frost", "if Block >= 8")
        if (combatConditionPrefixOps is { Count: > 0 } && combatConditionVar is not null)
        {
            var condWrapped = new List<SsaOp>(combatConditionPrefixOps)
            {
                new IfOp(combatConditionVar, SsaRegion.FromOps(innerOps.ToArray()))
            };
            innerOps = condWrapped;
        }

        List<PowerStateSlot>? stateSlots = null;

        // Layer 2: optional cadence guard lowered purely into PowerStateSlot + SSA ops
        if (cadence == EventCadenceKind.FirstNTimesPerTurn)
        {
            var maxUses = Math.Max(1, cadenceCount);
            var cur = new SsaValue(fresh("ul_cur"), SsaType.Int);
            var can = new SsaValue(fresh("ul_can"), SsaType.Bool);
            var nxt = new SsaValue(fresh("ul_nxt"), SsaType.Int);
            var thenOps = new List<SsaOp>
            {
                new AddIntOp(new IntExpr.Var(cur), new IntExpr.Const(-1, Upgradable: false), nxt),
                new WriteStateOp("uses_left", new IntExpr.Var(nxt))
            };
            thenOps.AddRange(innerOps);

            innerOps =
            [
                new ReadStateOp("uses_left", cur),
                new CompareIntOp(new IntExpr.Var(cur), CompareOp.GreaterThan, new IntExpr.Const(0, Upgradable: false), can),
                new IfOp(can, SsaRegion.FromOps(thenOps.ToArray()))
            ];
            stateSlots = [new PowerStateSlot("uses_left", SsaType.Int, new IntExpr.Const(maxUses, Upgradable: maxUses == 1), ExposedAsAmount: true)];
        }
        else if (cadence == EventCadenceKind.EveryNTimes)
        {
            var threshold = Math.Max(2, cadenceCount);
            var rem = new SsaValue(fresh("en_rem"), SsaType.Int);
            var nxt = new SsaValue(fresh("en_nxt"), SsaType.Int);
            var fire = new SsaValue(fresh("en_fire"), SsaType.Bool);
            var thenOps = new List<SsaOp>
            {
                new WriteStateOp("every_n", new IntExpr.Const(threshold, Upgradable: false))
            };
            thenOps.AddRange(innerOps);

            innerOps =
            [
                new ReadStateOp("every_n", rem),
                new AddIntOp(new IntExpr.Var(rem), new IntExpr.Const(-1, Upgradable: false), nxt),
                new CompareIntOp(new IntExpr.Var(nxt), CompareOp.LessOrEqual, new IntExpr.Const(0, Upgradable: false), fire),
                new IfOp(
                    fire,
                    Then: SsaRegion.FromOps(thenOps.ToArray()),
                    Else: SsaRegion.FromOps(new WriteStateOp("every_n", new IntExpr.Var(nxt))))
            ];
            stateSlots = [new PowerStateSlot("every_n", SsaType.Int, new IntExpr.Const(threshold, Upgradable: false), ExposedAsAmount: true)];
        }
        else if (cadence == EventCadenceKind.NextNTurns)
        {
            var turns = Math.Max(1, cadenceCount);
            var rem = new SsaValue(fresh("nt_rem"), SsaType.Int);
            var nxt = new SsaValue(fresh("nt_nxt"), SsaType.Int);
            var done = new SsaValue(fresh("nt_done"), SsaType.Bool);
            var seq = new List<SsaOp>
            {
                new ReadStateOp("turns_left", rem),
                new AddIntOp(new IntExpr.Var(rem), new IntExpr.Const(-1, Upgradable: false), nxt),
                new WriteStateOp("turns_left", new IntExpr.Var(nxt))
            };
            seq.AddRange(innerOps);
            seq.Add(new CompareIntOp(new IntExpr.Var(nxt), CompareOp.LessOrEqual, new IntExpr.Const(0, Upgradable: false), done));
            seq.Add(new IfOp(done, SsaRegion.FromOps(new RemoveSelfPowerOp())));
            innerOps = seq;
            stateSlots = [new PowerStateSlot("turns_left", SsaType.Int, new IntExpr.Const(turns, Upgradable: turns is >= 2 and <= 3), ExposedAsAmount: true)];
        }
        else if (cadence == EventCadenceKind.EveryNAmount)
        {
            var step = Math.Max(2, cadenceCount);
            var player = new TargetExpr.PlayerSelf();
            var cur = new SsaValue(fresh("sp"), SsaType.Int);
            var evAmt = new SsaValue(fresh("eva"), SsaType.Int);
            var sum = new SsaValue(fresh("sum"), SsaType.Int);
            var trig = new SsaValue(fresh("tr"), SsaType.Int);
            var used = new SsaValue(fresh("usd"), SsaType.Int);
            var rem = new SsaValue(fresh("rem"), SsaType.Int);
            innerOps =
            [
                new ReadStateOp("spent", cur),
                new QueryStatOp(player, "event_amount", evAmt),
                new AddIntOp(new IntExpr.Var(cur), new IntExpr.Var(evAmt), sum),
                new RatioScaleOp(sum, 1, step, trig, UpgradableMultiplier: false, UpgradableDivisor: false),
                new RatioScaleOp(trig, step, 1, used, UpgradableMultiplier: false, UpgradableDivisor: false),
                new SubIntOp(new IntExpr.Var(sum), new IntExpr.Var(used), rem),
                new WriteStateOp("spent", new IntExpr.Var(rem)),
                new RepeatOp(new IntExpr.Var(trig), SsaRegion.FromOps(innerOps.ToArray()))
            ];
            stateSlots = [new PowerStateSlot("spent", SsaType.Int, new IntExpr.Const(0, Upgradable: false), ExposedAsAmount: true)];
        }

        // Layer 1 (outermost): optional event-payload card predicate guard (works on ANY event carrying a CardRef!)
        if (!string.IsNullOrEmpty(cardPredicateId)
            && evDesc.PayloadParameters.FirstOrDefault(p => p.Type == SsaType.CardRef) is { } cardParam)
        {
            var chk = new SsaValue(fresh("ev_chk"), SsaType.Bool);
            innerOps =
            [
                new CheckCardOp(cardParam, cardPredicateId, chk),
                new IfOp(chk, SsaRegion.FromOps(innerOps.ToArray()))
            ];
        }

        return new OnEventOp(
            evDesc.Id,
            lifetime,
            new SsaRegion(evDesc.PayloadParameters, innerOps),
            RequiredSelfZone: requiredSelfZone,
            Algebra: PowerAlgebraKind.InstancedStateful,
            StateSlots: stateSlots);
    }

    /// <summary>
    /// Detects whether an <see cref="OnEventOp"/> body uses the canonical <c>every_n</c> countdown-reset cadence guard,
    /// returning the period N and the inner payload region (unwrapping any outer <see cref="CheckCardOp"/> first if present).
    /// </summary>
    public static bool TryMatchEveryNGuard(
        OnEventOp ev,
        SsaRegion bodyRegion,
        out int periodN,
        out SsaRegion innerPayload)
    {
        periodN = 0;
        innerPayload = bodyRegion;
        if (ev.StateSlots is not [{ Name: "every_n", InitialInt: IntExpr.Const { Value: >= 2 } initConst }])
            return false;
        if (bodyRegion.Operations is
            [
                ReadStateOp { SlotName: "every_n" },
                AddIntOp { Right: IntExpr.Const { Value: -1 } },
                CompareIntOp { Op: CompareOp.LessOrEqual, Right: IntExpr.Const { Value: 0 } },
                IfOp { Else: not null } fireIf
            ]
            && fireIf.Then.Operations is [WriteStateOp { SlotName: "every_n" }, ..])
        {
            periodN = initConst.Value;
            innerPayload = fireIf.Then with { Operations = [.. fireIf.Then.Operations.Skip(1)] };
            return true;
        }
        return false;
    }

    /// <summary>
    /// Detects whether an <see cref="OnEventOp"/> body uses the canonical <c>uses_left</c> per-turn cap guard.
    /// </summary>
    public static bool TryMatchUsesLeftGuard(
        OnEventOp ev,
        SsaRegion bodyRegion,
        out int maxUsesPerTurn,
        out SsaRegion innerPayload)
    {
        maxUsesPerTurn = 0;
        innerPayload = bodyRegion;
        if (ev.StateSlots is not [{ Name: "uses_left" } ulSlot])
            return false;
        if (bodyRegion.Operations is
            [
                ReadStateOp { SlotName: "uses_left" },
                CompareIntOp { Op: CompareOp.GreaterThan, Right: IntExpr.Const { Value: 0 } },
                IfOp { Else: null } ulIf
            ]
            && ulIf.Then.Operations is [AddIntOp { Right: IntExpr.Const { Value: -1 } }, WriteStateOp { SlotName: "uses_left" }, ..])
        {
            maxUsesPerTurn = ulSlot.InitialInt is IntExpr.Const c ? Math.Max(1, c.Value) : 1;
            innerPayload = ulIf.Then with { Operations = [.. ulIf.Then.Operations.Skip(2)] };
            return true;
        }
        return false;
    }

    /// <summary>
    /// Detects whether an <see cref="OnEventOp"/> body uses the canonical <c>turns_left</c> "for the next N turns" guard.
    /// </summary>
    public static bool TryMatchNextNTurnsGuard(
        OnEventOp ev,
        SsaRegion bodyRegion,
        out int turns,
        out SsaRegion innerPayload)
    {
        turns = 0;
        innerPayload = bodyRegion;
        if (ev.StateSlots is not [{ Name: "turns_left", InitialInt: IntExpr.Const { Value: >= 1 } initConst }])
            return false;
        var ops = bodyRegion.Operations;
        if (ops.Count >= 6
            && ops[0] is ReadStateOp { SlotName: "turns_left" }
            && ops[1] is AddIntOp { Right: IntExpr.Const { Value: -1 } }
            && ops[2] is WriteStateOp { SlotName: "turns_left" }
            && ops[^2] is CompareIntOp { Op: CompareOp.LessOrEqual, Right: IntExpr.Const { Value: 0 } }
            && ops[^1] is IfOp { Else: null, Then.Operations: [RemoveSelfPowerOp] })
        {
            turns = initConst.Value;
            innerPayload = bodyRegion with { Operations = [.. ops.Skip(3).Take(ops.Count - 5)] };
            return true;
        }
        return false;
    }
}
