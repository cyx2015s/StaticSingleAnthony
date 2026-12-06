using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed partial class SsaCorpusClauseBank
{
    /// <summary>
    /// Temperature-driven sub-clause slot mutation: drills down inside closed Def-Use clauses to
    /// resample equivalent symbolic slots (TokenId, OrbId + orb combat counters, PowerId, MoveCardsOp destination)
    /// while strictly respecting character allowlists, M1 PoolCoherenceState synergy, and STS2 semantic invariants.
    /// At low temperature (T <= 0.55) mutation rate is 0; at FreeChaos (T = 1.45) mutation rate is ~38%.
    /// </summary>
    public static SsaOp[] MutateClauseSlots(
        SsaOp[] ops,
        CardType cardType,
        double temperature,
        Random rng,
        SsaExtensionRegistry? registry,
        PoolCoherenceState? coherence = null,
        SsaFrequencyTracker? tracker = null,
        string? scopeCharacterId = null,
        SsaCorpusClauseBank? crossBreedBank = null,
        Func<string, string>? fresh = null,
        SsaCorpusClauseBank? sampleBank = null)
    {
        if (registry is null || ops.Length == 0) return ops;
        var mutRate = Math.Clamp(0.42 * (temperature - 0.55), 0.0, 0.72);
        if (mutRate <= 0.0) return ops;

        // Detect coordinated (orb_channeled_combat counter -> ChannelOrbOp) pairs inside the clause
        string? pairedOrbReplacement = null;
        var hasOrbCounter = ops.Any(o => o is QueryCounterOp qc && qc.CounterId.EndsWith("_channeled_combat", StringComparison.Ordinal));
        var hasChannelOrb = ops.Any(o => o is ChannelOrbOp);
        if (hasOrbCounter && hasChannelOrb && rng.NextDouble() < mutRate)
        {
            var counterOrbs = registry.GetAllowedOrbs(scopeCharacterId)
                .Where(o => (tracker is null || tracker.OrbSlotWeight(o) > 0.0)
                    && registry.Counters.ContainsKey($"{o.Id}_channeled_combat"))
                .ToArray();
            if (counterOrbs.Length > 1 && (temperature < 1.0 || rng.NextDouble() < 0.30))
            {
                pairedOrbReplacement = PickCoherenceWeighted(counterOrbs, o => $"orb:{o.Id}", rng, coherence).Id;
            }
        }

        var effSampleBank = sampleBank ?? crossBreedBank;
        var result = new SsaOp[ops.Length];
        for (var i = 0; i < ops.Length; i++)
        {
            result[i] = MutateOpSlot(ops[i], cardType, temperature, mutRate, pairedOrbReplacement, rng, registry, coherence, tracker, scopeCharacterId, crossBreedBank, fresh, effSampleBank);
        }
        return result;
    }

    private static SsaOp MutateOpSlot(
        SsaOp op,
        CardType cardType,
        double temperature,
        double mutRate,
        string? pairedOrbReplacement,
        Random rng,
        SsaExtensionRegistry registry,
        PoolCoherenceState? coherence,
        SsaFrequencyTracker? tracker,
        string? scopeCharacterId,
        SsaCorpusClauseBank? crossBreedBank,
        Func<string, string>? fresh,
        SsaCorpusClauseBank? sampleBank = null)
    {
        switch (op)
        {
            case QueryCounterOp qc:
            {
                if (pairedOrbReplacement is not null && qc.CounterId.EndsWith("_channeled_combat", StringComparison.Ordinal))
                    return qc with { CounterId = $"{pairedOrbReplacement}_channeled_combat" };
                if (rng.NextDouble() < mutRate)
                {
                    var origExp = registry.Counters.TryGetValue(qc.CounterId, out var origDesc)
                        ? Math.Max(0.5, origDesc.ExpectedValue)
                        : 3.0;
                    var ratioBand = Math.Clamp(1.6 + 0.9 * temperature, 1.8, 3.5);

                    // At high temperature, also allow cross-mutating a Counter into an approximately value-equivalent PlayerSelf Stat (both yield SsaType.Int!)
                    if (temperature >= 1.0 && rng.NextDouble() < 0.22)
                    {
                        var stats = registry.Stats.Values
                            .Where(st => st.AllowInSynthesis
                                && !st.Id.StartsWith("target_", StringComparison.Ordinal)
                                && st.Id is not ("osty_alive" or "hand_space" or "hp" or "max_hp" or "missing_hp" or "base_damage")
                                && SsaExtensionRegistry.IsAllowedForCharacter(st.AllowedCharacters, scopeCharacterId)
                                && IsWithinExpectedValueBand(st.ExpectedValue, origExp, ratioBand))
                            .ToArray();
                        if (stats.Length > 0)
                        {
                            var pickedStat = PickExpectedValueWeighted(stats, st => st.ExpectedValue, origExp, temperature, st => StatCoherenceTag(st.Id), rng, coherence);
                            return new QueryStatOp(new TargetExpr.PlayerSelf(), pickedStat.Id, qc.Result);
                        }
                    }

                    var counters = registry.GetAllowedCounters(scopeCharacterId)
                        .Where(c => c.AllowInSynthesis
                            && (tracker is null || tracker.CounterSlotWeight(c) > 0.0)
                            && IsWithinExpectedValueBand(c.ExpectedValue, origExp, ratioBand))
                        .ToArray();
                    if (counters.Length > 1)
                    {
                        var picked = PickExpectedValueWeighted(counters, c => c.ExpectedValue, origExp, temperature, c => CounterCoherenceTag(c.Id), rng, coherence);
                        return qc with { CounterId = picked.Id };
                    }
                }
                return qc;
            }

            case QueryStatOp qs when qs.Target is TargetExpr.PlayerSelf
                && qs.StatId is not ("osty_alive" or "hand_space" or "hp" or "max_hp" or "missing_hp" or "base_damage")
                && registry.Stats.TryGetValue(qs.StatId, out var origStat)
                && origStat.AllowInSynthesis:
            {
                if (rng.NextDouble() < mutRate)
                {
                    var origExp = Math.Max(0.5, origStat.ExpectedValue);
                    var ratioBand = Math.Clamp(1.6 + 0.9 * temperature, 1.8, 3.5);

                    // At high temperature, allow cross-mutating PlayerSelf Stat <-> approximately value-equivalent Counter
                    if (temperature >= 1.0 && rng.NextDouble() < 0.45)
                    {
                        var counters = registry.GetAllowedCounters(scopeCharacterId)
                            .Where(c => c.AllowInSynthesis
                                && (tracker is null || tracker.CounterSlotWeight(c) > 0.0)
                                && IsWithinExpectedValueBand(c.ExpectedValue, origExp, ratioBand))
                            .ToArray();
                        if (counters.Length > 0)
                        {
                            var pickedCnt = PickExpectedValueWeighted(counters, c => c.ExpectedValue, origExp, temperature, c => CounterCoherenceTag(c.Id), rng, coherence);
                            return new QueryCounterOp(pickedCnt.Id, qs.Result);
                        }
                    }

                    var stats = registry.Stats.Values
                        .Where(st => st.AllowInSynthesis
                            && !st.Id.StartsWith("target_", StringComparison.Ordinal)
                            && st.Id is not ("osty_alive" or "hand_space" or "hp" or "max_hp" or "missing_hp" or "base_damage")
                            && SsaExtensionRegistry.IsAllowedForCharacter(st.AllowedCharacters, scopeCharacterId)
                            && IsWithinExpectedValueBand(st.ExpectedValue, origExp, ratioBand))
                        .ToArray();
                    if (stats.Length > 1)
                    {
                        var pickedStat = PickExpectedValueWeighted(stats, st => st.ExpectedValue, origExp, temperature, st => StatCoherenceTag(st.Id), rng, coherence);
                        return qs with { StatId = pickedStat.Id };
                    }
                }
                return qs;
            }

            case ChannelOrbOp ch:
            {
                if (pairedOrbReplacement is not null)
                    return ch with { OrbId = pairedOrbReplacement };
                if (rng.NextDouble() < mutRate)
                {
                    var orbs = registry.GetAllowedOrbs(scopeCharacterId)
                        .Where(o => tracker is null || tracker.OrbSlotWeight(o) > 0.0)
                        .ToArray();
                    if (orbs.Length > 1)
                    {
                        var picked = PickCoherenceWeighted(orbs, o => $"orb:{o.Id}", rng, coherence);
                        return ch with { OrbId = picked.Id };
                    }
                }
                return ch;
            }

            case HasOrbOp ho when !string.Equals(ho.OrbId, "any", StringComparison.OrdinalIgnoreCase):
            {
                if (pairedOrbReplacement is not null)
                    return ho with { OrbId = pairedOrbReplacement };
                if (rng.NextDouble() < mutRate)
                {
                    var orbs = registry.GetAllowedOrbs(scopeCharacterId)
                        .Where(o => tracker is null || tracker.OrbSlotWeight(o) > 0.0)
                        .ToArray();
                    if (orbs.Length > 1)
                    {
                        var picked = PickCoherenceWeighted(orbs, o => $"orb:{o.Id}", rng, coherence);
                        return ho with { OrbId = picked.Id };
                    }
                }
                return ho;
            }

            case InstantiateTokenOp tk when registry.Tokens.TryGetValue(tk.TokenId, out var origTok)
                && origTok.Category != DerivedCardCategory.Curse:
            {
                if (rng.NextDouble() < mutRate)
                {
                    var allowCrossPolarity = temperature >= 1.0 && scopeCharacterId is null && (origTok.Category != DerivedCardCategory.Status || rng.NextDouble() < 0.45);
                    var origPositive = origTok.BaseValue > 0;
                    var tokens = registry.GetAllowedTokens(scopeCharacterId)
                        .Where(t => t.Category != DerivedCardCategory.Curse
                            && t.Id != "miracle"
                            && (tracker is null || tracker.TokenSlotWeight(t.Id) > 0.0)
                            && (allowCrossPolarity || (t.BaseValue > 0) == origPositive))
                        .ToArray();
                    if (tokens.Length > 1)
                    {
                        var picked = PickCoherenceWeighted(tokens, t => $"token:{t.Id}", rng, coherence);
                        return tk with { TokenId = picked.Id };
                    }
                }
                return tk;
            }

            case ModifyPowerOp { Amount: IntExpr.Const { Upgradable: true } powerAmount } mp
                when sampleBank is not null && registry.Powers.TryGetValue(mp.PowerId, out var origPd)
                && origPd.AllowInSynthesis
                && origPd.Algebra == PowerAlgebraKind.AdditiveGroup
                && origPd.Id is not ("impaled" or "strength_loss_this_turn"):
            {
                if (rng.NextDouble() < mutRate)
                {
                    var isSelf = mp.Target is TargetExpr.PlayerSelf;
                    var mustBeOngoing = cardType == CardType.Power || VanillaExtensionDefinitions.IsOngoingPowerBuff(origPd);
                    var powers = registry.GetAllowedPowers(scopeCharacterId)
                        .Where(pd => pd.Algebra == PowerAlgebraKind.AdditiveGroup
                            && pd.Id is not ("impaled" or "strength_loss_this_turn" or "strength_this_turn" or "strength_gain")
                            && (tracker is null || tracker.PowerSlotWeight(pd) > 0.0)
                            && sampleBank._powerAmountSamples.ContainsKey((pd.Id, mp.Target.GetType(), Math.Sign(powerAmount.Value)))
                            && (isSelf
                                ? (!pd.IsDebuff && (!mustBeOngoing || (!pd.DiminishingDuration && VanillaExtensionDefinitions.IsOngoingPowerBuff(pd))))
                                : pd.IsDebuff))
                        .ToArray();
                    if (powers.Length > 1)
                    {
                        var picked = PickCoherenceWeighted(powers, p => $"power:{p.Id}", rng, coherence);
                        if (picked.Id == mp.PowerId) return mp;
                        var observed = sampleBank._powerAmountSamples[(picked.Id, mp.Target.GetType(), Math.Sign(powerAmount.Value))];
                        var amount = observed[rng.Next(observed.Count)];
                        if (picked.MaxGeneratedStacks is int cap && amount > cap) amount = cap;
                        return mp with { PowerId = picked.Id, Amount = powerAmount with { Value = amount } };
                    }
                }
                return mp;
            }

            case MoveCardsOp mv when temperature >= 1.0
                && mv.Cards.Name != "%self"
                && mv.Destination is ZoneId.Hand or ZoneId.Draw or ZoneId.Discard
                && rng.NextDouble() < mutRate * 0.40:
            {
                var roll = rng.Next(3);
                return roll switch
                {
                    0 => mv with { Destination = ZoneId.Hand, DestinationPosition = null },
                    1 => mv with { Destination = ZoneId.Draw, DestinationPosition = rng.Next(2) == 0 ? ZoneEdge.Top : (ZoneEdge?)null },
                    _ => mv with { Destination = ZoneId.Discard, DestinationPosition = null }
                };
            }

            case IfOp ifOp:
            {
                var thenOps = ifOp.Then.Operations.ToArray();
                if (crossBreedBank is not null && fresh is not null
                    && ifOp.Result is null && ifOp.Then.Parameters.Count == 0
                    && temperature >= 1.0 && rng.NextDouble() < Math.Clamp(0.35 * (temperature - 0.6), 0.0, 0.55))
                {
                    var swapped = TrySampleCrossBreedPayoff(crossBreedBank, cardType, temperature, rng, fresh, registry, coherence, tracker, scopeCharacterId);
                    if (swapped is { Length: > 0 }) thenOps = swapped;
                }
                else
                {
                    thenOps = MutateClauseSlots(thenOps, cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: sampleBank);
                }
                return ifOp with
                {
                    Then = ifOp.Then with { Operations = thenOps },
                    Else = ifOp.Else is null ? null : ifOp.Else with { Operations = MutateClauseSlots(ifOp.Else.Operations.ToArray(), cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: sampleBank) }
                };
            }

            case RepeatOp rep:
            {
                var bodyOps = rep.Body.Operations.ToArray();
                if (crossBreedBank is not null && fresh is not null
                    && rep.Body.Parameters.Count == 0
                    && temperature >= 1.0 && rng.NextDouble() < Math.Clamp(0.38 * (temperature - 0.6), 0.0, 0.58))
                {
                    var swapped = TrySampleCrossBreedPayoff(crossBreedBank, cardType, temperature, rng, fresh, registry, coherence, tracker, scopeCharacterId);
                    if (swapped is { Length: > 0 }) bodyOps = swapped;
                }
                else
                {
                    bodyOps = MutateClauseSlots(bodyOps, cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: sampleBank);
                }
                return rep with
                {
                    Body = rep.Body with { Operations = bodyOps }
                };
            }

            case CustomOp cu when cu.Regions is { Count: > 0 }:
            {
                var cuHandler = registry.CustomOps.GetValueOrDefault($"{cu.Namespace}:{cu.Opcode}");
                if (cuHandler is { PreserveWhole: true })
                    return cu;
                var rSpecs = cuHandler?.GetRegionSpecs(cu);
                var nextRegions = new Dictionary<string, SsaRegion>(cu.Regions.Count, StringComparer.Ordinal);
                foreach (var (rk, reg) in cu.Regions)
                {
                    var rSpec = rSpecs?.FirstOrDefault(rs => string.Equals(rs.RegionKey, rk, StringComparison.Ordinal));
                    var canReplace = rSpec?.Replaceable ?? true;
                    var canMutateSlots = rSpec?.AllowSlotMutation ?? true;
                    var regOps = reg.Operations.ToArray();
                    var regIntParam = reg.Parameters.Count == 1 && reg.Parameters[0].Type == SsaType.Int ? reg.Parameters[0] : null;
                    if (canReplace && crossBreedBank is not null && fresh is not null
                        && (reg.Parameters.Count == 0 || regIntParam is not null)
                        && temperature >= 0.85 && rng.NextDouble() < Math.Clamp(0.45 * temperature, 0.25, 0.72))
                    {
                        var swapped = TrySampleCrossBreedPayoff(crossBreedBank, cardType, temperature, rng, fresh, registry, coherence, tracker, scopeCharacterId);
                        if (swapped is { Length: > 0 } && !ContainsLifeLoss(swapped))
                            regOps = regIntParam is not null ? InjectIntParam(swapped, regIntParam, rng) : swapped;
                        else if (canMutateSlots)
                            regOps = MutateClauseSlots(regOps, cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: sampleBank);
                    }
                    else if (canMutateSlots)
                    {
                        regOps = MutateClauseSlots(regOps, cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: sampleBank);
                    }
                    nextRegions[rk] = reg with { Operations = regOps };
                }
                return MutateCustomOpIntArgs(cu with { Regions = nextRegions }, temperature, mutRate, rng, registry, sampleBank ?? crossBreedBank);
            }

            case CustomOp leafCu when leafCu.IntArgs.Count > 0:
            {
                var cuHandler = registry.CustomOps.GetValueOrDefault($"{leafCu.Namespace}:{leafCu.Opcode}");
                if (cuHandler is { PreserveWhole: true })
                    return leafCu;
                return MutateCustomOpIntArgs(leafCu, temperature, mutRate, rng, registry, sampleBank ?? crossBreedBank);
            }

            case ForEachOp fe:
                return fe with
                {
                    Body = fe.Body with { Operations = MutateClauseSlots(fe.Body.Operations.ToArray(), cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: sampleBank) }
                };

            default:
                return op;
        }
    }

    private void CollectNumericSamples(SsaRegion region)
    {
        foreach (var op in region.Operations)
        {
            if (op is ModifyPowerOp { Amount: IntExpr.Const { Upgradable: true } amount } power)
                AddSample(_powerAmountSamples, (power.PowerId, power.Target.GetType(), Math.Sign(amount.Value)), amount.Value);
            if (op is CustomOp custom)
            {
                foreach (var (name, expression) in custom.IntArgs)
                {
                    if (expression is IntExpr.Const { Upgradable: true } literal)
                        AddSample(CustomIntArgSamples, CustomSampleKey(custom, name), literal.Value);
                }
            }
            foreach (var child in op.ChildRegions()) CollectNumericSamples(child.Region);
        }

        static void AddSample<TKey>(Dictionary<TKey, List<int>> samples, TKey key, int value) where TKey : notnull
        {
            if (!samples.TryGetValue(key, out var observed)) samples[key] = observed = [];
            observed.Add(value);
        }
    }

    private static string CustomSampleKey(CustomOp op, string name) =>
        $"{op.Namespace}:{op.Opcode}:{name}:" + System.Text.Json.JsonSerializer.Serialize(
            op.SymbolArgs.OrderBy(arg => arg.Key, StringComparer.Ordinal));

    // Interpolate a single varying field; preserve correlated multi-field tuples.
    private bool CanInferCustomArgument(CustomOp op, string argName) =>
        op.Namespace is not ("vanilla" or "sts2")
        && op.IntArgs.All(arg => arg.Key == argName
            || arg.Value is not IntExpr.Const { Upgradable: true } other
            || (CustomIntArgSamples.TryGetValue(CustomSampleKey(op, arg.Key), out var samples)
                && samples.All(value => value == other.Value)));

    private static CustomIntArgSpec? FindCustomIntArgSpec(CustomOp cu, string argName, SsaExtensionRegistry? registry)
    {
        if (registry is null || !registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var handler))
            return null;
        var specs = handler.GetIntArgSpecs(cu) ?? handler.IntArgSpecs;
        return specs.FirstOrDefault(sp =>
            string.Equals(sp.ArgName, argName, StringComparison.Ordinal)
            && (sp.AppliesTo is null || sp.AppliesTo(cu)));
    }

    /// <summary>
    /// Samples a numeric value for a CustomOp IntArg either from the mod's optional <see cref="CustomIntArgSpec"/>
    /// (preferred discrete weights + step/domain-aware temperature interpolation around ExpectedTypical) or
    /// automatically from the corpus's empirical observations with temperature-scaled discrete interpolation.
    /// </summary>
    public static int SampleCustomIntArg(
        CustomOp cu,
        string argName,
        int origVal,
        double temperature,
        Random rng,
        SsaExtensionRegistry? registry,
        SsaCorpusClauseBank? bank)
    {
        var spec = FindCustomIntArgSpec(cu, argName, registry);
        if (spec is { Mutable: false })
            return origVal;
        if (spec is not null)
        {
            var interpProb = Math.Clamp(spec.InterpolationRate * temperature, 0.0, 0.85);
            if (spec.PreferredValues is { Count: > 0 } prefs && (temperature < 0.85 || rng.NextDouble() >= interpProb))
            {
                var invT = 1.0 / Math.Clamp(temperature, 0.25, 3.0);
                var total = 0.0;
                var ws = new double[prefs.Count];
                for (var i = 0; i < prefs.Count; i++)
                {
                    ws[i] = Math.Pow(Math.Max(0.01, prefs[i].Weight), invT);
                    total += ws[i];
                }
                var roll = rng.NextDouble() * total;
                var acc = 0.0;
                for (var i = 0; i < prefs.Count; i++)
                {
                    acc += ws[i];
                    if (roll <= acc)
                        return spec.SnapValue(prefs[i].Value);
                }
                return spec.SnapValue(prefs[^1].Value);
            }

            var domain = spec.ResolveDomain();
            if (domain.Length <= 1)
                return domain.Length == 1 ? domain[0] : origVal;

            var denom = Math.Max(0.35, temperature);
            var anchor = Math.Max(0.0, spec.ExpectedTypical) + 1.0;
            var weights = new double[domain.Length];
            var domTotal = 0.0;
            for (var i = 0; i < domain.Length; i++)
            {
                var logDist = Math.Abs(Math.Log((Math.Max(0, domain[i]) + 1.0) / anchor));
                weights[i] = Math.Max(0.02, Math.Exp(-logDist / denom));
                domTotal += weights[i];
            }

            var domRoll = rng.NextDouble() * domTotal;
            var domAcc = 0.0;
            for (var i = 0; i < domain.Length; i++)
            {
                domAcc += weights[i];
                if (domRoll <= domAcc)
                    return domain[i];
            }
            return domain[^1];
        }

        var key = CustomSampleKey(cu, argName);
        if (bank is null || !bank.CanInferCustomArgument(cu, argName) || !bank.CustomIntArgSamples.TryGetValue(key, out var observed) || observed.Count == 0)
            return origVal;

        var distinct = observed.Distinct().OrderBy(v => v).ToArray();
        if (distinct.Length <= 1)
            return origVal;

        var autoInterpProb = Math.Clamp(0.45 * (temperature - 0.65), 0.0, 0.65);
        if (temperature > 0.75 && rng.NextDouble() < autoInterpProb)
        {
            var i1 = rng.Next(distinct.Length);
            var i2 = rng.Next(distinct.Length - 1);
            if (i2 >= i1) i2++;
            var lo = Math.Min(distinct[i1], distinct[i2]);
            var hi = Math.Max(distinct[i1], distinct[i2]);
            return (int)rng.NextInt64(lo, (long)hi + 1);
        }

        return observed[rng.Next(observed.Count)];
    }

    private static CustomOp MutateCustomOpIntArgs(
        CustomOp cu,
        double temperature,
        double mutRate,
        Random rng,
        SsaExtensionRegistry? registry,
        SsaCorpusClauseBank? bank)
    {
        if (cu.IntArgs.Count == 0 || mutRate <= 0.0)
            return cu;

        Dictionary<string, IntExpr>? nextArgs = null;
        foreach (var (argName, curExpr) in cu.IntArgs)
        {
            if (curExpr is not IntExpr.Const { Upgradable: true } curConst)
                continue;
            var spec = FindCustomIntArgSpec(cu, argName, registry);
            if (spec is null)
            {
                // Built-in vanilla CustomOps manage numeric scaling via TryScaleForBudget; auto-learning targets unannotated 3rd-party ops.
                // Avoid consuming RNG or mutating a constant, unseen, or correlated argument.
                var key = CustomSampleKey(cu, argName);
                if (bank is null || !bank.CanInferCustomArgument(cu, argName)
                    || !bank.CustomIntArgSamples.TryGetValue(key, out var obs) || obs.Distinct().Take(2).Count() <= 1)
                    continue;
            }
            if (rng.NextDouble() >= mutRate)
                continue;

            var picked = SampleCustomIntArg(cu, argName, curConst.Value, temperature, rng, registry, bank);
            if (picked == curConst.Value)
                continue;

            nextArgs ??= new Dictionary<string, IntExpr>(cu.IntArgs, StringComparer.Ordinal);
            nextArgs[argName] = curConst with { Value = picked };
        }

        return nextArgs is null ? cu : cu with { IntArgs = nextArgs };
    }

    /// <summary>
    /// Binds an SsaType.Int parameter (such as an X-cost value) into a parameterless clause either by
    /// directly substituting it into an existing quantity/hits/stacks slot (e.g. Channel X Frost, Summon X Osty,
    /// Deal 6 damage X times) or by wrapping the clause in RepeatOp(xParam, ...).
    /// Guarantees the resulting ops always reference <paramref name="xParam"/>.
    /// </summary>
    private static bool ContainsLifeLoss(IEnumerable<SsaOp> ops) => ops.Any(op =>
        op is SpendResourceOp { ResourceId: "hp" } or TrySpendResourceOp { ResourceId: "hp" }
        || op is DealDamageOp damage && damage.TargetsOwner()
        || op.ChildRegions().Any(child => ContainsLifeLoss(child.Region.Operations)));

    public static SsaOp[] InjectIntParam(SsaOp[] ops, SsaValue xParam, Random rng)
    {
        if (ops.Length == 0) return ops;
        if (ops.Any(o => o.ReferencedValues().Any(v => v.Name == xParam.Name)
            || o.ChildRegions().Any(c => c.Region.Operations.Any(inner => inner.ReferencedValues().Any(v => v.Name == xParam.Name)))))
            return ops;

        var xExpr = new IntExpr.Var(xParam);
        if (rng.NextDouble() < 0.65)
        {
            var copy = (SsaOp[])ops.Clone();
            for (var i = 0; i < copy.Length; i++)
            {
                SsaOp? injected = copy[i] switch
                {
                    ChannelOrbOp ch => ch with { Count = xExpr },
                    GainResourceOp gr => gr with { Amount = xExpr },
                    ModifyPowerOp mp => mp with { Amount = xExpr },
                    DrawCardsOp dr => dr with { Count = xExpr },
                    InstantiateTokenOp tk => tk with { Count = xExpr },
                    DealDamageOp dd when dd.Hits is IntExpr.Const { Value: 1 } => dd with { Hits = xExpr },
                    _ => null
                };
                if (injected is not null)
                {
                    copy[i] = injected;
                    return copy;
                }
            }
        }
        return [new RepeatOp(xExpr, SsaRegion.FromOps(ops))];
    }

    private static SsaOp[]? TrySampleCrossBreedPayoff(
        SsaCorpusClauseBank bank,
        CardType cardType,
        double temperature,
        Random rng,
        Func<string, string> fresh,
        SsaExtensionRegistry registry,
        PoolCoherenceState? coherence,
        SsaFrequencyTracker? tracker,
        string? scopeCharacterId)
    {
        var pool = bank.BodyClauses
            .Where(c => !c.UsesSelfCard && !c.UsesEnergyX && !c.UsesStarX
                && !c.HasCombatEvent
                && !c.Ops.Any(o => o is OnEventOp || (o is CustomOp cu && cu.Regions is { Count: > 0 }))
                && (cardType != CardType.Power || !c.UsesSelectedTarget)
                && (cardType != CardType.Skill || !c.HasImmediateDamage)
                && c.Ops.Count <= 3)
            .ToList();
        if (pool.Count == 0) return null;
        var picked = bank.PickClauseWeighted(pool, prevKey: null, cardType, rng, temperature, coherence, tracker, registry);
        var mutated = MutateClauseSlots(AlphaRename(picked.Ops, fresh), cardType, temperature, rng, registry, coherence, tracker, scopeCharacterId, sampleBank: bank);
        return mutated.Length > 0 && !HasEmptyRequiredChildRegion(mutated) ? mutated : null;
    }

    private static bool IsWithinExpectedValueBand(double candidateExp, double origExp, double ratioBand)
    {
        var c = Math.Max(0.25, candidateExp);
        var o = Math.Max(0.25, origExp);
        var ratio = c >= o ? c / o : o / c;
        return ratio <= ratioBand;
    }

    private static string? CounterCoherenceTag(string counterId) => counterId switch
    {
        "lightning_channeled_combat" => "orb:lightning",
        "frost_channeled_combat" => "orb:frost",
        "dark_channeled_combat" => "orb:dark",
        "plasma_channeled_combat" => "orb:plasma",
        "glass_channeled_combat" => "orb:glass",
        "cards_exhausted_this_turn" => "mechanic:exhaust",
        "cards_discarded_this_turn" => "mechanic:discard",
        "stars_gained_this_turn" or "star_cost_cards_owned" => "resource:star",
        "osty_attacks_this_turn" or "osty_attack_cards_owned" or "other_osty_attack_cards_owned" => "mechanic:osty",
        _ when counterId.StartsWith("melod", StringComparison.Ordinal) || counterId.Contains("_cho_") => "mechanic:melody",
        _ => null
    };

    private static string? StatCoherenceTag(string statId) => statId switch
    {
        "orb_count" or "unique_orb_count" => "orb:any",
        "all_poison_sum" => "power:poison",
        "osty_alive" or "osty_hp" or "osty_max_hp" => "mechanic:osty",
        "doom_applied_this_turn" => "power:doom",
        _ => null
    };

    private static T PickExpectedValueWeighted<T>(
        IReadOnlyList<T> candidates,
        Func<T, double> expectedValueSelector,
        double origExp,
        double temperature,
        Func<T, string?> tagSelector,
        Random rng,
        PoolCoherenceState? coherence)
    {
        if (candidates.Count <= 1) return candidates[0];
        var denom = Math.Max(0.4, temperature);
        var weights = new double[candidates.Count];
        var total = 0.0;
        for (var i = 0; i < candidates.Count; i++)
        {
            var cExp = Math.Max(0.25, expectedValueSelector(candidates[i]));
            var logDist = Math.Abs(Math.Log(cExp / Math.Max(0.25, origExp)));
            var w = Math.Exp(-logDist / denom);
            var tag = tagSelector(candidates[i]);
            if (coherence is not null && tag is not null)
                w *= coherence.SupplyBoostForTag(tag) * coherence.PayoffSynergyBoostForTag(tag);
            weights[i] = Math.Max(0.05, w);
            total += weights[i];
        }
        var roll = rng.NextDouble() * total;
        var acc = 0.0;
        for (var i = 0; i < candidates.Count; i++)
        {
            acc += weights[i];
            if (roll <= acc) return candidates[i];
        }
        return candidates[^1];
    }

    private static T PickCoherenceWeighted<T>(
        IReadOnlyList<T> candidates,
        Func<T, string> tagSelector,
        Random rng,
        PoolCoherenceState? coherence)
    {
        if (coherence is null || candidates.Count <= 1)
            return candidates[rng.Next(candidates.Count)];

        var weights = new double[candidates.Count];
        var total = 0.0;
        for (var i = 0; i < candidates.Count; i++)
        {
            var tag = tagSelector(candidates[i]);
            var w = coherence.SupplyBoostForTag(tag) * coherence.PayoffSynergyBoostForTag(tag);
            weights[i] = Math.Max(0.1, w);
            total += weights[i];
        }
        var roll = rng.NextDouble() * total;
        var acc = 0.0;
        for (var i = 0; i < candidates.Count; i++)
        {
            acc += weights[i];
            if (roll <= acc) return candidates[i];
        }
        return candidates[^1];
    }

}
