using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record SynthesisBlueprint(
    List<SsaOp> Body,
    List<SsaOp> Passives,
    bool ForceUnplayable = false,
    bool ForceExhaust = false,
    bool ForbidExhaust = false,
    bool ForbidRetain = false,
    bool ForceRetain = false,
    string? CuratedId = null);

public sealed class PoolVarietyState
{
    public int BareDamageCount;
    public int BareBlockCount;
    public int StatefulGrowingPowerCount;
    public int InfiniteCostRuleCount;
    public int RetainBlockRuleCount;
    public int TurnCardMultCount;
    public int DamageMultRuleCount;
    public int ArrowSlotCount;
    public Dictionary<string, int> SingleEventPowerCounts { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> CuratedIdCounts { get; } = new(StringComparer.Ordinal);
    public int CurseCount;
    public int OstyAttackCount;
}

public sealed class SsaSynthesisContext(
    SsaExtensionRegistry registry,
    SsaFrequencyTracker tracker,
    Random rng,
    string? characterId,
    CardRarity rarity,
    CardType cardType,
    int baseCost,
    TargetExpr player,
    TargetExpr allEnemies,
    TargetExpr enemyTarget,
    IReadOnlyList<SsaValue> env,
    Func<string, string> fresh,
    int starCost = -1,
    bool hasEnergyCostX = false,
    bool hasStarCostX = false)
{
    public SsaExtensionRegistry Registry => registry;
    public SsaFrequencyTracker Tracker => tracker;
    public Random Rng => rng;
    public string? CharacterId => characterId;
    public string? QueryCharId => tracker.FreedomMode == SynthesisFreedomMode.FreeChaos ? null : characterId;
    public CardRarity Rarity => rarity;
    public CardType CardType => cardType;
    public int BaseCost => baseCost;
    public int StarCost => starCost;
    public bool HasEnergyCostX => hasEnergyCostX;
    public bool HasStarCostX => hasStarCostX;
    public TargetExpr Player => player;
    public TargetExpr AllEnemies => allEnemies;
    public TargetExpr EnemyTarget => enemyTarget;
    public SsaValue SelfRef => env.First(v => v.Name == "%self");
    public string Fresh(string prefix) => fresh(prefix);

    public bool IsChar(string id) => string.Equals(characterId, id, StringComparison.OrdinalIgnoreCase);

    public bool IsCharOrChaos(params string[] ids) =>
        tracker.FreedomMode == SynthesisFreedomMode.FreeChaos || ids.Any(IsChar);

    public bool HasPower(string powerId) =>
        registry.GetAllowedPowers(QueryCharId).Any(p => p.Id == powerId && tracker.PowerSlotWeight(p) > 0.0);

    public bool HasToken(string tokenId) =>
        registry.GetAllowedTokens(QueryCharId).Any(t => t.Id == tokenId && tracker.TokenSlotWeight(t.Id) > 0.0);

    public bool HasResource(string resourceId) =>
        registry.GetAllowedResources(QueryCharId).Any(r => r.Id == resourceId && tracker.ResourceSlotWeight(r) > 0.0);

    public bool HasCounter(string counterId) =>
        registry.GetAllowedCounters(QueryCharId).Any(c => c.Id == counterId && tracker.CounterSlotWeight(c) > 0.0);

    public bool HasOrb() => registry.GetAllowedOrbs(QueryCharId).Any(o => tracker.OrbSlotWeight(o) > 0.0);

    public T PickWeighted<T>(IReadOnlyList<T> items, Func<T, double> weightFn)
    {
        var weights = items.Select(i => Math.Max(0.0, weightFn(i))).ToArray();
        var total = weights.Sum();
        if (total <= 0) return items[rng.Next(items.Count)];
        var roll = rng.NextDouble() * total;
        var acc = 0.0;
        for (var i = 0; i < items.Count; i++)
        {
            acc += weights[i];
            if (roll <= acc) return items[i];
        }
        return items[^1];
    }

    public string PickDebuffId(params string[] preferred)
    {
        var allowed = registry.GetAllowedPowers(QueryCharId)
            .Where(p => p.IsDebuff && p.Algebra == PowerAlgebraKind.AdditiveGroup && p.Id != "strength_loss_this_turn" && tracker.PowerSlotWeight(p) > 0.0)
            .ToArray();
        var match = allowed.Where(p => preferred.Length == 0 || preferred.Contains(p.Id)).ToArray();
        if (match.Length > 0) return PickWeighted(match, p => tracker.PowerSlotWeight(p)).Id;
        return allowed.Length > 0 ? PickWeighted(allowed, p => tracker.PowerSlotWeight(p)).Id : "vulnerable";
    }

    public string PickBuffId(params string[] preferred)
    {
        var allowed = registry.GetAllowedPowers(QueryCharId)
            .Where(p => !p.IsDebuff && p.Id is not ("strength_this_turn" or "strength_gain") && tracker.PowerSlotWeight(p) > 0.0)
            .ToArray();
        var match = allowed.Where(p => preferred.Length == 0 || preferred.Contains(p.Id)).ToArray();
        if (match.Length > 0) return PickWeighted(match, p => tracker.PowerSlotWeight(p)).Id;
        return allowed.Length > 0 ? PickWeighted(allowed, p => tracker.PowerSlotWeight(p)).Id : "strength";
    }

    /// <summary>
    /// Selects only persistent combat-long buffs suitable for Power cards (never transient Vigor / next-turn Energy/Draw/Block / this-turn stats).
    /// </summary>
    public bool HasOngoingPowerBuff() =>
        registry.GetAllowedPowers(QueryCharId)
            .Any(p => VanillaExtensionDefinitions.IsOngoingPowerBuff(p) && tracker.PowerSlotWeight(p) > 0.0);

    public string PickOngoingPowerBuffId(params string[] preferred)
    {
        var allowed = registry.GetAllowedPowers(QueryCharId)
            .Where(p => VanillaExtensionDefinitions.IsOngoingPowerBuff(p) && tracker.PowerSlotWeight(p) > 0.0)
            .ToArray();
        var match = allowed.Where(p => preferred.Length == 0 || preferred.Contains(p.Id)).ToArray();
        if (match.Length > 0) return PickWeighted(match, p => tracker.PowerSlotWeight(p)).Id;
        if (allowed.Length > 0) return PickWeighted(allowed, p => tracker.PowerSlotWeight(p)).Id;
        return "strength";
    }

    public string PickOrbId()
    {
        var orbs = registry.GetAllowedOrbs(QueryCharId).Where(o => tracker.OrbSlotWeight(o) > 0.0).ToArray();
        return orbs.Length > 0 ? PickWeighted(orbs, o => tracker.OrbSlotWeight(o)).Id : "lightning";
    }

    public string PickPositiveTokenId()
    {
        var toks = registry.GetAllowedTokens(QueryCharId, randomSlotOnly: true)
            .Where(t => t.BaseValue > 0 && t.Category != DerivedCardCategory.Status && tracker.TokenSlotWeight(t.Id) > 0.0)
            .ToArray();
        return toks.Length > 0 ? PickWeighted(toks, t => tracker.TokenSlotWeight(t.Id)).Id : "shiv";
    }

    public TokenDescriptor? PickStatusToken()
    {
        var statuses = registry.GetAllowedTokens(QueryCharId, DerivedCardCategory.Status)
            .Where(t => tracker.TokenSlotWeight(t.Id) > 0.0)
            .ToArray();
        return statuses.Length > 0 ? PickWeighted(statuses, t => tracker.TokenSlotWeight(t.Id)) : null;
    }

    public string PickPredicateId(bool allowAny = false)
    {
        var preds = registry.GetAllowedPredicates(QueryCharId)
            .Where(p => (allowAny || p.Id is not ("any" or "non_attack" or "status" or "no_replay")) && tracker.PredicateSlotWeight(p) > 0.0)
            .ToArray();
        return preds.Length > 0 ? PickWeighted(preds, p => tracker.PredicateSlotWeight(p)).Id : "attack";
    }
}

/// <summary>
/// Curated, pre-assembled compound card archetypes anchored to vanilla STS2 card idioms.
/// Used in VanillaCurated mode (default) so cards assemble from reviewed cohesive semantic units
/// that lower directly into SSA IR instead of arbitrary FreeChaos recombination.
/// </summary>
public sealed record CuratedRecipe(
    string Id,
    CardType Type,
    CardRarity MinRarity,
    int MinCost,
    int MaxCost,
    double BaseWeight,
    int MaxPerPool,
    Func<SsaSynthesisContext, bool> Eligible,
    Func<SsaSynthesisContext, SynthesisBlueprint?> Lower);

public static class CuratedAssemblyCatalog
{
    private static readonly IReadOnlyList<CuratedRecipe> Recipes = BuildRecipes();

    private static (TokenDescriptor Token, ZoneId Destination) PickDownsideTokenAndZone(
        SsaSynthesisContext c,
        ZoneId defaultStatusZone)
    {
        if (c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos && c.Rng.Next(18) == 0)
        {
            var curses = c.Registry.Tokens.Values
                .Where(t => t.Category == DerivedCardCategory.Curse)
                .ToArray();
            if (curses.Length > 0)
            {
                var curse = curses[c.Rng.Next(curses.Length)];
                var dest = c.Rng.Next(3) switch
                {
                    0 => ZoneId.Hand,
                    1 => ZoneId.Draw,
                    _ => ZoneId.Discard
                };
                return (curse, dest);
            }
        }
        var st = c.PickStatusToken() ?? c.Registry.Tokens["debris"];
        var zone = st.Id is "sadness" or "debris" ? ZoneId.Hand : PickGeneratedCardDestination(c.Rng, isDownside: true, fallback: defaultStatusZone);
        return (st, zone);
    }

    internal static ZoneId PickGeneratedCardDestination(Random rng, bool isDownside, ZoneId fallback = ZoneId.Hand)
    {
        var roll = rng.Next(20);
        if (isDownside)
            return roll < 11 ? ZoneId.Draw : (roll < 16 ? ZoneId.Discard : ZoneId.Hand);
        // Positive generated tokens/cards mostly enter Hand (~65%), occasionally Draw (~20%) or Discard (~15%).
        return roll < 13 ? fallback : (roll < 17 ? ZoneId.Draw : ZoneId.Discard);
    }

    /// <summary>
    /// Appends one of the 5 vanilla-attested existing-card movement transitions, weighted by vanilla frequency:
    /// Discard -> Hand (5), Hand -> Discard (5, gated by discard weight), Hand -> DrawTop (3), Draw -> Hand (2), Discard -> DrawTop (2).
    /// </summary>
    internal static void AppendVanillaExistingCardMove(
        Random rng,
        Func<string, string> fresh,
        SsaExtensionRegistry registry,
        string? characterId,
        SsaFrequencyTracker tracker,
        List<SsaOp> ops,
        bool includeDiscardDrawTop = true)
    {
        var allowDiscard = tracker.ActionWeight("discard") > 0.0 || tracker.FreedomMode == SynthesisFreedomMode.FreeChaos;
        var totalWeight = 5 + (allowDiscard ? 5 : 0) + 3 + 2 + (includeDiscardDrawTop ? 2 : 0);
        var roll = rng.Next(totalWeight);
        if (roll < 5)
        {
            // Discard -> Hand (Hologram / Graveblast / Dredge / Neow's Fury / All For One)
            var sel = new SsaValue(fresh("ret_dh"), SsaType.CardBag);
            ops.Add(new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, new IntExpr.Const(1, Upgradable: false), "any", sel));
            ops.Add(new MoveCardsOp(sel, ZoneId.Hand, ExplicitSource: ZoneId.Discard));
            return;
        }
        roll -= 5;
        if (allowDiscard)
        {
            if (roll < 5)
            {
                // Hand -> Discard
                var dis = new SsaValue(fresh("mv_hd"), SsaType.CardBag);
                ops.Add(new DrawCardsOp(new IntExpr.Const(1)));
                ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", dis));
                ops.Add(new DiscardCardsOp(dis));
                return;
            }
            roll -= 5;
        }
        if (roll < 3)
        {
            // Hand -> DrawTop (Thinking Ahead / Glimmer / Photon Cut)
            var sel = new SsaValue(fresh("mv_hdt"), SsaType.CardBag);
            ops.Add(new DrawCardsOp(new IntExpr.Const(rng.Next(1, 3))));
            ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1, Upgradable: false), "any", sel));
            ops.Add(new MoveCardsOp(sel, ZoneId.Draw, ExplicitSource: ZoneId.Hand, DestinationPosition: ZoneEdge.Top));
        }
        else if (roll < 5)
        {
            // Draw -> Hand (Nostalgia / Foregone Conclusion / Secret Weapon / Secret Technique)
            var preds = registry.GetAllowedPredicates(characterId)
                .Where(p => p.Id is "attack" or "skill" or "power" or "any" && tracker.PredicateSlotWeight(p) > 0.0)
                .ToArray();
            var pred = preds.Length > 0 ? preds[rng.Next(preds.Length)].Id : "any";
            var sel = new SsaValue(fresh("mv_drh"), SsaType.CardBag);
            ops.Add(new SelectCardsOp(ZoneId.Draw, SelectionMode.Exact, new IntExpr.Const(1), pred, sel));
            ops.Add(new MoveCardsOp(sel, ZoneId.Hand, ExplicitSource: ZoneId.Draw));
        }
        else
        {
            // Discard -> DrawTop (Headbutt / Cosmic Indifference)
            var sel = new SsaValue(fresh("mv_ddt"), SsaType.CardBag);
            ops.Add(new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, new IntExpr.Const(1, Upgradable: false), "any", sel));
            ops.Add(new MoveCardsOp(sel, ZoneId.Draw, ExplicitSource: ZoneId.Discard, DestinationPosition: ZoneEdge.Top));
        }
    }

    internal static MoveCardsOp BuildVanillaPostPlaySelfMove(Random rng, SsaValue selfRef)
    {
        // Vanilla post-play self destinations weighted across DrawTop (2), Hand (2), Draw (1), Discard (1).
        return rng.Next(6) switch
        {
            0 or 1 => new MoveCardsOp(selfRef, ZoneId.Draw, ExplicitSource: ZoneId.Play, DestinationPosition: ZoneEdge.Top),
            2 or 3 => new MoveCardsOp(selfRef, ZoneId.Hand, ExplicitSource: ZoneId.Play),
            4 => new MoveCardsOp(selfRef, ZoneId.Draw, ExplicitSource: ZoneId.Play),
            _ => new MoveCardsOp(selfRef, ZoneId.Discard, ExplicitSource: ZoneId.Play)
        };
    }

    public static SynthesisBlueprint? TryBuild(SsaSynthesisContext ctx, PoolVarietyState variety, bool relaxCaps = false)
    {
        var isX = ctx.HasEnergyCostX || ctx.HasStarCostX;
        var allRecipes = ctx.Registry.CuratedRecipes.Count == 0
            ? (IEnumerable<CuratedRecipe>)Recipes
            : Recipes.Concat(ctx.Registry.CuratedRecipes);
        var candidates = allRecipes
            .Where(r => r.Type == ctx.CardType
                && (isX ? r.Id.StartsWith("cur_x_", StringComparison.Ordinal) : !r.Id.StartsWith("cur_x_", StringComparison.Ordinal))
                && (isX || ctx.Rarity >= r.MinRarity)
                && (isX || (ctx.BaseCost >= r.MinCost && ctx.BaseCost <= r.MaxCost))
                && (isX || relaxCaps || variety.CuratedIdCounts.GetValueOrDefault(r.Id) < r.MaxPerPool)
                && ctx.Tracker.IdiomWeight(r.Id) > 0.0
                && r.Eligible(ctx))
            .ToArray();
        if (candidates.Length == 0) return null;

        // Try up to 4 weighted curated picks in case one yields null on edge slots.
        for (var i = 0; i < 4; i++)
        {
            var picked = ctx.PickWeighted(candidates, r => r.BaseWeight * ctx.Tracker.IdiomWeight(r.Id));
            var bp = picked.Lower(ctx);
            if (bp is not null && (bp.Body.Count > 0 || bp.Passives.Count > 0))
                return bp with { CuratedId = picked.Id };
        }
        return null;
    }

    private static List<CuratedRecipe> BuildRecipes()
    {
        var list = new List<CuratedRecipe>();

        // ── X-COST CURATED ARCHETYPES (Energy-X across characters + Regent Star-X) ─────
        list.Add(new("cur_x_atk_energy", CardType.Attack, CardRarity.Uncommon, 0, 0, 3.0, 4,
            c => c.HasEnergyCostX,
            c =>
            {
                var xVar = new IntExpr.Var(SsaPrelude.EnergyXValue);
                if (c.IsChar("fool"))
                {
                    // RepeatShot: Shoot 1 Arrow, deal A damage X times
                    return new([ShootArrowCustomOpHandler.Create(c.EnemyTarget, c.Rng.Next(8, 12), xVar)], []);
                }
                if (c.IsChar("ironclad"))
                {
                    // Whirlwind: AoE X times
                    return new([new DealDamageOp(c.AllEnemies, new IntExpr.Const(c.Rng.Next(4, 7)), xVar, DamageProps.Powered)], []);
                }
                var tgt = c.EnemyTarget;
                var baseDmg = tgt is TargetExpr.AllEnemies ? c.Rng.Next(4, 7) : c.Rng.Next(7, 10);
                return new([new DealDamageOp(tgt, new IntExpr.Const(baseDmg), xVar, DamageProps.Powered)], []);
            }));

        list.Add(new("cur_x_sk_energy", CardType.Skill, CardRarity.Uncommon, 0, 0, 3.0, 4,
            c => c.HasEnergyCostX,
            c =>
            {
                var xVar = new IntExpr.Var(SsaPrelude.EnergyXValue);
                if (c.IsChar("fool"))
                {
                    // Brace: Gain Aim X times
                    return new([new RepeatOp(xVar, SsaRegion.FromOps(new ModifyPowerOp(c.Player, "aim", new IntExpr.Const(c.Rng.Next(5, 9)))))], []);
                }
                if (c.IsChar("defect") && c.HasOrb())
                {
                    var orb = c.PickOrbId();
                    var defectOps = new List<SsaOp> { new ChannelOrbOp(orb, new IntExpr.Const(1)) };
                    if (orb != "plasma")
                        defectOps.Add(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(2, 5)), DamageProps.Powered));
                    return new([new RepeatOp(xVar, SsaRegion.FromOps([.. defectOps]))], []);
                }
                if (c.IsChar("necrobinder"))
                {
                    // Dirge: Summon Osty A X times (+ optional Soul)
                    return new([
                        new RepeatOp(xVar, SsaRegion.FromOps(new GainResourceOp("osty_summon", new IntExpr.Const(c.Rng.Next(3, 5)))))
                    ], []);
                }
                if (c.IsChar("ironclad"))
                {
                    // Cascade: AutoPlay top X cards from Draw pile
                    var top = new SsaValue(c.Fresh("top_x"), SsaType.CardBag);
                    var cascadeOps = new List<SsaOp>
                    {
                        new PeekZoneOp(ZoneId.Draw, ZoneEdge.Top, xVar, top),
                        new AutoPlayOp(top)
                    };
                    if (c.Rarity >= CardRarity.Rare)
                        cascadeOps.Add(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Powered));
                    return new(cascadeOps, []);
                }
                if (c.IsChar("silent"))
                {
                    // Malaise: Apply X Weak + X Strength loss this turn
                    return new([
                        new RepeatOp(xVar, SsaRegion.FromOps(
                            new ModifyPowerOp(c.AllEnemies, "weak", new IntExpr.Const(1)),
                            new ModifyPowerOp(c.AllEnemies, "strength_loss_this_turn", new IntExpr.Const(2))))
                    ], []);
                }
                return new([
                    new RepeatOp(xVar, SsaRegion.FromOps(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(6, 8)), DamageProps.Powered)))
                ], []);
            }));

        list.Add(new("cur_x_atk_star", CardType.Attack, CardRarity.Uncommon, 0, 0, 3.0, 2,
            c => c.HasStarCostX,
            c =>
            {
                var xStar = new IntExpr.Var(SsaPrelude.StarXValue);
                var tgt = c.Rng.Next(4) == 0 ? c.AllEnemies : c.EnemyTarget;
                return new([new DealDamageOp(tgt, new IntExpr.Const(c.Rng.Next(4, 7)), xStar, DamageProps.Powered)], []);
            }));

        list.Add(new("cur_x_sk_star", CardType.Skill, CardRarity.Uncommon, 0, 0, 3.0, 2,
            c => c.HasStarCostX,
            c =>
            {
                var xStar = new IntExpr.Var(SsaPrelude.StarXValue);
                SsaOp bodyOp = c.Rng.Next(3) switch
                {
                    0 => new GainResourceOp("forge", new IntExpr.Const(c.Rng.Next(2, 5))),
                    1 => new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Powered),
                    _ => new ModifyPowerOp(c.Player, "vigor", new IntExpr.Const(c.Rng.Next(2, 4)))
                };
                return new([new RepeatOp(xStar, SsaRegion.FromOps(bodyOp))], []);
            }));

        // ── ATTACK CURATED ARCHETYPES ────────────────────────────────────────────────
        list.Add(new("cur_atk_heavy_or_aoe", CardType.Attack, CardRarity.Common, 0, 3, 2.2, 4,
            _ => true,
            c =>
            {
                var hits = c.BaseCost >= 1 && c.Rng.Next(4) == 0 ? c.Rng.Next(2, 4) : 1;
                var tgt = hits >= 2 && c.Rng.Next(6) == 0
                    ? new TargetExpr.RandomEnemy()
                    : (c.Rng.Next(3) == 0 ? c.AllEnemies : c.EnemyTarget);
                var ops = new List<SsaOp>
                {
                    new DealDamageOp(tgt, new IntExpr.Const(c.Rng.Next(6, 12)), new IntExpr.Const(hits), DamageProps.Powered)
                };
                if (c.Rarity >= CardRarity.Uncommon && c.Rng.Next(2) == 0)
                {
                    ops.Add(c.Rng.Next(2) == 0 && c.Tracker.ActionWeight("block") > 0
                        ? new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 7)), DamageProps.Powered)
                        : new DrawCardsOp(new IntExpr.Const(1)));
                }
                return new(ops, []);
            }));

        list.Add(new("cur_atk_iron_wave", CardType.Attack, CardRarity.Common, 1, 2, 2.5, 4,
            c => c.Tracker.ActionWeight("block") > 0,
            c => new([
                new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(5, 9)), new IntExpr.Const(1), DamageProps.Powered),
                new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 8)), DamageProps.Powered)
            ], [])));

        list.Add(new("cur_atk_debuff", CardType.Attack, CardRarity.Common, 0, 2, 2.8, 6,
            c => c.Tracker.ActionWeight("power_debuff") > 0,
            c =>
            {
                var deb = c.PickDebuffId("vulnerable", "weak", "poison", "doom");
                var dmgTgt = c.Rng.Next(3) == 0 ? c.AllEnemies : c.EnemyTarget;
                var debTgt = dmgTgt is TargetExpr.AllEnemies && c.Rng.Next(2) == 0 ? c.AllEnemies : c.EnemyTarget;
                var amt = deb == "doom" ? c.Rng.Next(6, 12) : c.Rng.Next(1, 3);
                return new([
                    new DealDamageOp(dmgTgt, new IntExpr.Const(c.Rng.Next(5, 9)), new IntExpr.Const(1), DamageProps.Powered),
                    new ModifyPowerOp(debTgt, deb, new IntExpr.Const(amt))
                ], []);
            }));

        list.Add(new("cur_atk_pommel_draw", CardType.Attack, CardRarity.Common, 0, 2, 2.4, 5,
            c => c.Tracker.ActionWeight("draw") > 0,
            c => new([
                new DealDamageOp(c.Rng.Next(3) == 0 ? c.AllEnemies : c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 10)), new IntExpr.Const(1), DamageProps.Powered),
                new DrawCardsOp(new IntExpr.Const(1))
            ], [])));

        list.Add(new("cur_atk_anger_clone", CardType.Attack, CardRarity.Common, 0, 1, 1.3, 2,
            c => c.IsChar("ironclad") || c.IsChar("defect"),
            c =>
            {
                var cp = new SsaValue(c.Fresh("cp"), SsaType.CardBag);
                var ops = new List<SsaOp>
                {
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 9)), new IntExpr.Const(1), DamageProps.Powered),
                    new CloneCardOp(c.SelfRef, new IntExpr.Const(1, false), cp),
                    new MoveCardsOp(cp, ZoneId.Discard)
                };
                if (c.IsChar("defect"))
                    ops.Add(new ModifyCardOp(cp, CardModKind.SetCost, new IntExpr.Const(0, false), CardModLifetime.Combat));
                return new(ops, []);
            }));

        list.Add(new("cur_atk_headbutt_top", CardType.Attack, CardRarity.Common, 1, 2, 1.5, 2,
            c => c.IsChar("ironclad"),
            c =>
            {
                var sel = new SsaValue(c.Fresh("hb"), SsaType.CardBag);
                return new([
                    new DealDamageOp(c.Rng.Next(3) == 0 ? c.AllEnemies : c.EnemyTarget, new IntExpr.Const(c.Rng.Next(7, 11)), new IntExpr.Const(1), DamageProps.Powered),
                    new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, new IntExpr.Const(1), "any", sel),
                    new MoveCardsOp(sel, ZoneId.Draw, ExplicitSource: ZoneId.Discard, DestinationPosition: ZoneEdge.Top)
                ], []);
            }));

        list.Add(new("cur_atk_rampage_grow", CardType.Attack, CardRarity.Uncommon, 1, 2, 1.3, 2,
            c => c.IsChar("ironclad"),
            c => new([
                new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(7, 11)), new IntExpr.Const(1), DamageProps.Powered),
                new ModifyCardOp(c.SelfRef, CardModKind.DamageDelta, new IntExpr.Const(c.Rng.Next(4, 7)), CardModLifetime.Combat)
            ], [], ForbidExhaust: true)));

        list.Add(new("cur_atk_hp_cost", CardType.Attack, CardRarity.Common, 0, 2, 2.2, 4,
            c => c.IsChar("ironclad"),
            c => new([
                new SpendResourceOp("hp", new IntExpr.Const(c.Rng.Next(2, 4))),
                new DealDamageOp(c.Rng.Next(3) == 0 ? c.AllEnemies : c.EnemyTarget, new IntExpr.Const(c.Rng.Next(12, 18)), new IntExpr.Const(1), DamageProps.Powered)
            ], [])));

        list.Add(new("cur_atk_status_downside", CardType.Attack, CardRarity.Common, 0, 2, 2.0, 4,
            c => (c.PickStatusToken() is not null || (c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos && c.Registry.Tokens.Values.Any(t => t.Category == DerivedCardCategory.Curse)))
                && (!c.IsChar("ironclad") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos),
            c =>
            {
                var (tok, dest) = PickDownsideTokenAndZone(c, ZoneId.Discard);
                var bag = new SsaValue(c.Fresh("st"), SsaType.CardBag);
                var hits = c.Rng.Next(3) == 0 ? 3 : 1;
                return new([
                    new DealDamageOp(hits > 1 ? c.EnemyTarget : (c.Rng.Next(2) == 0 ? c.AllEnemies : c.EnemyTarget),
                        new IntExpr.Const(hits > 1 ? 4 : c.Rng.Next(10, 16)), new IntExpr.Const(hits), DamageProps.Powered),
                    new InstantiateTokenOp(tok.Id, null, Upgraded: false, new IntExpr.Const(1, false), bag),
                    new MoveCardsOp(bag, dest)
                ], []);
            }));

        list.Add(new("cur_atk_fool_shoot", CardType.Attack, CardRarity.Common, 0, 2, 4.8, 7,
            c => c.IsCharOrChaos("fool"),
            c =>
            {
                var tgt = c.Rng.Next(4) == 0 ? c.AllEnemies : c.EnemyTarget;
                var hits = c.BaseCost >= 1 && c.Rng.Next(3) == 0 ? c.Rng.Next(2, 4) : 1;
                var dmg = hits > 1 ? c.Rng.Next(4, 7) : c.Rng.Next(9, 15);
                SsaRegion? followUp = c.Rng.Next(4) switch
                {
                    0 => SsaRegion.FromOps(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 8)), DamageProps.Powered)),
                    1 => SsaRegion.FromOps(new DrawCardsOp(new IntExpr.Const(c.BaseCost >= 2 ? 2 : 1))),
                    2 => SsaRegion.FromOps(new ModifyPowerOp(tgt is TargetExpr.AllEnemies ? c.AllEnemies : c.EnemyTarget, c.PickDebuffId("vulnerable", "weak"), new IntExpr.Const(c.Rng.Next(1, 3)))),
                    _ => c.BaseCost >= 1 && c.Rng.Next(2) == 0
                        ? SsaRegion.FromOps(new GainResourceOp("energy", new IntExpr.Const(1)))
                        : null
                };
                return new([ShootArrowCustomOpHandler.Create(tgt, dmg, hits, arrows: 1, followUp: followUp)], []);
            }));

        list.Add(new("cur_atk_fool_dislodge", CardType.Attack, CardRarity.Common, 1, 2, 2.2, 2,
            c => c.IsChar("fool"),
            c =>
            {
                var fuRoll = c.Rng.Next(3);
                SsaRegion? fu = fuRoll switch
                {
                    0 => SsaRegion.FromOps(new DrawCardsOp(new IntExpr.Const(c.Rng.Next(1, 3)))),
                    1 => SsaRegion.FromOps(new ModifyPowerOp(c.Player, c.Rng.Next(2) == 0 ? "aim" : "stretch", new IntExpr.Const(c.Rng.Next(4, 8)))),
                    _ => SsaRegion.FromOps(new GainResourceOp("energy", new IntExpr.Const(1)))
                };
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 11)), new IntExpr.Const(1), DamageProps.Powered),
                    DislodgeArrowsCustomOpHandler.Create(c.EnemyTarget, fu)
                ], []);
            }));

        list.Add(new("cur_atk_discard_draw", CardType.Attack, CardRarity.Common, 0, 2, 2.0, 4,
            c => c.IsChar("silent"),
            c =>
            {
                var ds = new SsaValue(c.Fresh("ds"), SsaType.CardBag);
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(7, 11)), new IntExpr.Const(1), DamageProps.Powered),
                    new DrawCardsOp(new IntExpr.Const(1)),
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", ds),
                    new DiscardCardsOp(ds)
                ], []);
            }));

        list.Add(new("cur_atk_add_token", CardType.Attack, CardRarity.Common, 0, 2, 2.2, 5,
            c => c.Registry.GetAllowedTokens(c.CharacterId, randomSlotOnly: true).Any(t => t.BaseValue > 0 && t.Category != DerivedCardCategory.Status && c.Tracker.TokenSlotWeight(t.Id) > 0),
            c =>
            {
                var tokId = c.PickPositiveTokenId();
                var bag = new SsaValue(c.Fresh("tk"), SsaType.CardBag);
                return new([
                    new DealDamageOp(c.Rng.Next(3) == 0 ? c.AllEnemies : c.EnemyTarget, new IntExpr.Const(c.Rng.Next(5, 9)), new IntExpr.Const(1), DamageProps.Powered),
                    new InstantiateTokenOp(tokId, null, Upgraded: c.Rarity >= CardRarity.Rare && c.Rng.Next(3) == 0, new IntExpr.Const(1), bag),
                    new MoveCardsOp(bag, PickGeneratedCardDestination(c.Rng, isDownside: false))
                ], []);
            }));

        list.Add(new("cur_atk_channel_orb", CardType.Attack, CardRarity.Common, 0, 2, 3.2, 6,
            c => c.IsCharOrChaos("defect") && c.HasOrb(),
            c => new([
                new DealDamageOp(c.Rng.Next(3) == 0 ? c.AllEnemies : c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 10)), new IntExpr.Const(1), DamageProps.Powered),
                new ChannelOrbOp(c.PickOrbId(), new IntExpr.Const(c.BaseCost >= 2 ? 2 : 1))
            ], [])));

        list.Add(new("cur_atk_osty_or_forge", CardType.Attack, CardRarity.Common, 0, 2, 3.0, 6,
            c => c.IsCharOrChaos("necrobinder", "regent"),
            c =>
            {
                var resId = c.IsChar("necrobinder")
                    ? "osty_summon"
                    : (c.IsChar("regent")
                        ? (c.Rng.Next(2) == 0 ? "star" : "forge")
                        : (c.Rng.Next(3) switch { 0 => "osty_summon", 1 => "star", _ => "forge" }));
                var amt = resId is "osty_summon" or "forge" ? c.Rng.Next(4, 8) : c.Rng.Next(1, 3);
                var ops = new List<SsaOp>
                {
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 10)), new IntExpr.Const(1), DamageProps.Powered),
                    new GainResourceOp(resId, new IntExpr.Const(amt))
                };
                if (resId == "star" && c.Rarity >= CardRarity.Uncommon && c.Rng.Next(3) == 0)
                    ops.Add(new DrawCardsOp(new IntExpr.Const(1)));
                return new(ops, []);
            }));

        // Regent Radiate (deal AoE damage per Star gained this turn) & Star Strike payoffs
        list.Add(new("cur_atk_regent_star_scale", CardType.Attack, CardRarity.Common, 0, 2, 3.4, 5,
            c => c.IsCharOrChaos("regent"),
            c =>
            {
                if (c.Rng.Next(2) == 0)
                {
                    var sg = new SsaValue(c.Fresh("sg"), SsaType.Int);
                    return new([
                        new QueryCounterOp("stars_gained_this_turn", sg),
                        new DealDamageOp(c.AllEnemies, new IntExpr.Const(c.Rng.Next(3, 6)), new IntExpr.Var(sg), DamageProps.Powered)
                    ], []);
                }
                return new([
                    new DealDamageOp(c.Rng.Next(3) == 0 ? c.AllEnemies : c.EnemyTarget, new IntExpr.Const(c.Rng.Next(7, 11)), new IntExpr.Const(1), DamageProps.Powered),
                    new GainResourceOp("star", new IntExpr.Const(c.Rng.Next(1, 3)))
                ], []);
            }));

        list.Add(new("cur_atk_self_cost_standalone", CardType.Attack, CardRarity.Uncommon, 1, 3, 1.4, 2,
            c => c.IsChar("ironclad") || c.IsChar("defect") || c.IsChar("silent"),
            c =>
            {
                if (c.IsChar("ironclad") && c.BaseCost >= 2 && c.Rng.Next(2) == 0)
                {
                    return new(
                        [new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(4, 7)), new IntExpr.Const(1), DamageProps.Powered)],
                        [new OnEventOp("owner_hp_lost_during_turn", EventLifetime.Combat, SsaRegion.FromOps(
                            new ModifyCardOp(c.SelfRef, CardModKind.CostDelta, new IntExpr.Const(-1, false), CardModLifetime.Combat)))],
                        ForbidExhaust: true);
                }
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(5, 9)), new IntExpr.Const(1), DamageProps.Powered),
                    new ModifyCardOp(c.SelfRef, CardModKind.CostDelta, new IntExpr.Const(-1, false), CardModLifetime.Combat)
                ], [], ForbidExhaust: true);
            }));

        list.Add(new("cur_atk_self_cost_reduce", CardType.Attack, CardRarity.Uncommon, 1, 3, 1.5, 2,
            c => c.IsChar("ironclad") || c.IsChar("silent") || c.IsChar("defect") || c.IsChar("regent"),
            c =>
            {
                var evC = new SsaValue(c.Fresh("evc"), SsaType.CardRef);
                var chk = new SsaValue(c.Fresh("chk"), SsaType.Bool);
                var roll = c.Rng.Next(3);
                // Decomposed in-hand passive patterns (decoupled trigger x decoupled payoff)
                if (roll == 0 && (c.IsChar("silent") || c.IsChar("regent")))
                {
                    // Retain + in-hand turn-end scaling (DamageDelta / Star / Block)
                    SsaOp payoff = c.IsChar("regent") && c.Rng.Next(2) == 0
                        ? new GainResourceOp("star", new IntExpr.Const(1))
                        : (c.Rng.Next(2) == 0
                            ? new ModifyCardOp(c.SelfRef, CardModKind.DamageDelta, new IntExpr.Const(c.Rng.Next(3, 6)), CardModLifetime.Combat)
                            : new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Powered));
                    return new(
                        [new DealDamageOp(c.Rng.Next(2) == 0 ? c.AllEnemies : c.EnemyTarget, new IntExpr.Const(c.Rng.Next(8, 13)), new IntExpr.Const(1), DamageProps.Powered)],
                        [new OnEventOp("turn_end", EventLifetime.WhileInZone, SsaRegion.FromOps(payoff), RequiredSelfZone: ZoneId.Hand)],
                        ForceRetain: true, ForbidExhaust: payoff is ModifyCardOp);
                }
                if (roll == 1 && (c.IsChar("ironclad") || c.IsChar("silent")))
                {
                    // Exhaust / Discard while in Hand -> DamageDelta, CostDelta (ThisTurn/Combat), or GainBlock
                    var ev = c.IsChar("silent") ? "card_discarded" : "card_exhausted";
                    SsaOp payoff = c.Rng.Next(3) switch
                    {
                        0 when c.BaseCost >= 2 => new ModifyCardOp(c.SelfRef, CardModKind.CostDelta, new IntExpr.Const(-1, false), c.Rng.Next(2) == 0 ? CardModLifetime.ThisTurn : CardModLifetime.Combat),
                        1 => new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Powered),
                        _ => new ModifyCardOp(c.SelfRef, CardModKind.DamageDelta, new IntExpr.Const(c.Rng.Next(3, 6)), CardModLifetime.Combat)
                    };
                    return new(
                        [new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(9, 15)), new IntExpr.Const(1), DamageProps.Powered)],
                        [new OnEventOp(ev, EventLifetime.WhileInZone, new SsaRegion([evC], [payoff]), RequiredSelfZone: ZoneId.Hand)],
                        ForbidExhaust: true);
                }
                var trigEv = c.IsChar("silent") && c.Rng.Next(2) == 0 ? "card_discarded" : "card_played";
                var pred = trigEv == "card_played" ? c.PickPredicateId(allowAny: true) : "any";
                SsaOp cardPayoff = c.Rng.Next(3) switch
                {
                    0 when c.BaseCost >= 2 => new ModifyCardOp(c.SelfRef, CardModKind.CostDelta, new IntExpr.Const(-1, false), c.Rng.Next(2) == 0 ? CardModLifetime.Combat : CardModLifetime.ThisTurn),
                    1 => new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(2, 5)), DamageProps.Powered),
                    _ => new ModifyCardOp(c.SelfRef, CardModKind.DamageDelta, new IntExpr.Const(c.Rng.Next(3, 5)), CardModLifetime.Combat)
                };
                var body = pred == "any"
                    ? new SsaRegion([evC], [cardPayoff])
                    : new SsaRegion([evC], [new CheckCardOp(evC, pred, chk), new IfOp(chk, SsaRegion.FromOps(cardPayoff))]);
                return new(
                    [new DealDamageOp(c.Rng.Next(2) == 0 ? c.AllEnemies : c.EnemyTarget, new IntExpr.Const(c.Rng.Next(9, 14)), new IntExpr.Const(1), DamageProps.Powered)],
                    [new OnEventOp(trigEv, EventLifetime.WhileInZone, body, RequiredSelfZone: ZoneId.Hand)],
                    ForbidExhaust: true);
            }));

        list.Add(new("cur_sk_in_hand_passive", CardType.Skill, CardRarity.Uncommon, 1, 2, 1.4, 2,
            c => c.IsChar("ironclad") || c.IsChar("silent") || c.IsChar("necrobinder") || c.IsChar("regent"),
            c =>
            {
                if (c.Rng.Next(2) == 0)
                {
                    // Retain + in-hand turn-end BlockDelta / GainBlock / Star
                    SsaOp inHandOp = c.IsChar("regent") && c.Rng.Next(2) == 0
                        ? new GainResourceOp("star", new IntExpr.Const(1))
                        : (c.Rng.Next(2) == 0
                            ? new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Powered)
                            : new ModifyCardOp(c.SelfRef, CardModKind.BlockDelta, new IntExpr.Const(c.Rng.Next(2, 5)), CardModLifetime.Combat));
                    return new(
                        [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(6, 10)), DamageProps.Powered)],
                        [new OnEventOp("turn_end", EventLifetime.WhileInZone, SsaRegion.FromOps(inHandOp), RequiredSelfZone: ZoneId.Hand)],
                        ForceRetain: true, ForbidExhaust: inHandOp is ModifyCardOp);
                }
                var evC = new SsaValue(c.Fresh("ihs"), SsaType.CardRef);
                var ev = c.IsChar("silent") ? "card_discarded" : (c.IsChar("ironclad") ? "card_exhausted" : "card_played");
                SsaOp react = c.BaseCost >= 2 && c.Rng.Next(3) == 0
                    ? new ModifyCardOp(c.SelfRef, CardModKind.CostDelta, new IntExpr.Const(-1, false), CardModLifetime.ThisTurn)
                    : (c.Rng.Next(2) == 0
                        ? new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(2, 5)), DamageProps.Powered)
                        : new ModifyCardOp(c.SelfRef, CardModKind.BlockDelta, new IntExpr.Const(c.Rng.Next(2, 4)), CardModLifetime.Combat));
                return new(
                    [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(6, 10)), DamageProps.Powered)],
                    [new OnEventOp(ev, EventLifetime.WhileInZone, new SsaRegion([evC], [react]), RequiredSelfZone: ZoneId.Hand)],
                    ForbidExhaust: true);
            }));

        list.Add(new("cur_atk_fatal_reward", CardType.Attack, CardRarity.Uncommon, 1, 2, 1.7, 2,
            c => (c.IsChar("ironclad") && c.Rarity >= CardRarity.Rare)
                || c.IsChar("defect")
                || (c.IsChar("colorless") && c.Rarity >= CardRarity.Rare),
            c =>
            {
                var kills = new SsaValue(c.Fresh("kills"), SsaType.Int);
                var killed = new SsaValue(c.Fresh("fatal"), SsaType.Bool);
                List<SsaOp> reward = c.IsChar("colorless")
                    ? [new GainResourceOp("gold", new IntExpr.Const(20))]
                    : c.IsChar("ironclad")
                        ? [new GainResourceOp("max_hp", new IntExpr.Const(3))]
                        : [new GainResourceOp("energy", new IntExpr.Const(2)), new DrawCardsOp(new IntExpr.Const(1))];
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(10, 16)), new IntExpr.Const(1), DamageProps.Powered, FatalCountResult: kills),
                    new CompareIntOp(new IntExpr.Var(kills), CompareOp.GreaterThan, new IntExpr.Const(0, false), killed),
                    new IfOp(killed, SsaRegion.FromOps(reward.ToArray()))
                ], [], ForceExhaust: reward.Any(o => o is GainResourceOp { ResourceId: "max_hp" }));
            }));

        list.Add(new("cur_atk_fiend_fire", CardType.Attack, CardRarity.Rare, 2, 3, 1.4, 1,
            c => c.IsChar("ironclad"),
            c =>
            {
                var bag = new SsaValue(c.Fresh("ff_b"), SsaType.CardBag);
                var exh = new SsaValue(c.Fresh("ff_e"), SsaType.CardBag);
                var it = new SsaValue(c.Fresh("ff_i"), SsaType.CardRef);
                return new([
                    new FilterZoneOp(ZoneId.Hand, "any", bag),
                    new ExhaustCardsOp(bag, exh),
                    new ForEachOp(exh, new SsaRegion([it], [new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 9)), new IntExpr.Const(1), DamageProps.Powered)]))
                ], [], ForceExhaust: true);
            }));

        list.Add(new("cur_atk_body_slam", CardType.Attack, CardRarity.Common, 0, 2, 1.5, 2,
            c => c.IsChar("ironclad"),
            c =>
            {
                var blk = new SsaValue(c.Fresh("blk"), SsaType.Int);
                return new([
                    new QueryStatOp(c.Player, "block", blk),
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Var(blk), new IntExpr.Const(1), DamageProps.Powered)
                ], []);
            }));

        list.Add(new("cur_atk_counter_hits", CardType.Attack, CardRarity.Uncommon, 0, 2, 2.0, 3,
            c => c.IsChar("silent") || c.IsChar("defect") || c.IsChar("necrobinder")
                || c.IsChar("regent") || c.IsChar("colorless"),
            c =>
            {
                var ctrs = c.Registry.GetAllowedCounters(c.CharacterId).Where(ct => c.Tracker.CounterSlotWeight(ct) > 0).ToArray();
                if (ctrs.Length == 0) return null;
                var ctr = c.PickWeighted(ctrs, ct => c.Tracker.CounterSlotWeight(ct));
                var cv = new SsaValue(c.Fresh("cv"), SsaType.Int);
                if (ctr.Id != "ethereal_cards_played_combat" && c.Rng.Next(2) == 0)
                {
                    var hits = new SsaValue(c.Fresh("hits"), SsaType.Int);
                    return new([
                        new QueryCounterOp(ctr.Id, cv),
                        new AddIntOp(new IntExpr.Const(1, false), new IntExpr.Var(cv), hits),
                        new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(4, 7)), new IntExpr.Var(hits), DamageProps.Powered)
                    ], []);
                }
                var bonus = new SsaValue(c.Fresh("bon"), SsaType.Int);
                var sum = new SsaValue(c.Fresh("sum"), SsaType.Int);
                return new([
                    new QueryCounterOp(ctr.Id, cv),
                    new RatioScaleOp(cv, c.Rng.Next(2, 4), 1, bonus),
                    new AddIntOp(new IntExpr.Const(c.Rng.Next(5, 9)), new IntExpr.Var(bonus), sum),
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Var(sum), new IntExpr.Const(1), DamageProps.Powered)
                ], []);
            }));

        list.Add(new("cur_atk_cond_bonus", CardType.Attack, CardRarity.Common, 0, 2, 2.0, 4,
            c => c.IsChar("defect") || c.IsChar("silent") || c.IsChar("ironclad") || c.IsChar("necrobinder") || c.IsChar("fool"),
            c =>
            {
                var cond = new SsaValue(c.Fresh("cond"), SsaType.Bool);
                SsaOp condSetup;
                if (c.IsChar("defect") && c.HasOrb())
                {
                    condSetup = new HasOrbOp(c.Player, c.PickOrbId(), cond);
                }
                else
                {
                    var deb = c.IsChar("fool") ? "impaled" : c.PickDebuffId("poison", "vulnerable", "weak", "doom");
                    var pv = new SsaValue(c.Fresh("pv"), SsaType.Int);
                    var ops = new List<SsaOp>
                    {
                        new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 10)), new IntExpr.Const(1), DamageProps.Powered),
                        new QueryPowerOp(c.EnemyTarget, deb, pv),
                        new CompareIntOp(new IntExpr.Var(pv), CompareOp.GreaterThan, new IntExpr.Const(0, false), cond),
                        new IfOp(cond, SsaRegion.FromOps(
                            c.Rng.Next(3) switch
                            {
                                0 => new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(5, 9)), new IntExpr.Const(1), DamageProps.Powered),
                                1 => new GainResourceOp("energy", new IntExpr.Const(1)),
                                _ => new DrawCardsOp(new IntExpr.Const(1))
                            }))
                    };
                    return new(ops, []);
                }
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 10)), new IntExpr.Const(1), DamageProps.Powered),
                    condSetup,
                    new IfOp(cond, SsaRegion.FromOps(new ChannelOrbOp(c.PickOrbId(), new IntExpr.Const(1))))
                ], []);
            }));

        // Defect Faster-Than-Light conditional Attack (< K cards played this turn)
        list.Add(new("cur_atk_cards_below_cond", CardType.Attack, CardRarity.Common, 0, 1, 1.9, 2,
            c => c.IsChar("defect") && c.HasCounter("cards_played_this_turn"),
            c =>
            {
                var cnt = new SsaValue(c.Fresh("cp"), SsaType.Int);
                var cond = new SsaValue(c.Fresh("gd"), SsaType.Bool);
                var limit = c.Rng.Next(2, 4);
                SsaOp[] reward = c.Rng.Next(3) switch
                {
                    0 when c.HasOrb() => [new ChannelOrbOp(c.PickOrbId(), new IntExpr.Const(1))],
                    1 => [new DrawCardsOp(new IntExpr.Const(1))],
                    _ => [new GainResourceOp("energy", new IntExpr.Const(1))]
                };
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(5, 8)), new IntExpr.Const(1), DamageProps.Powered),
                    new QueryCounterOp("cards_played_this_turn", cnt),
                    new CompareIntOp(new IntExpr.Var(cnt), CompareOp.LessThan, new IntExpr.Const(limit, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(reward))
                ], []);
            }));

        // Regent Crash Landing (fill Hand with Debris + heavy damage) & Forge Attack
        list.Add(new("cur_atk_regent_fill_hand", CardType.Attack, CardRarity.Rare, 1, 1, 1.8, 2,
            c => c.IsChar("regent"),
            c =>
            {
                var hs = new SsaValue(c.Fresh("hs"), SsaType.Int);
                var bag = new SsaValue(c.Fresh("fh"), SsaType.CardBag);
                return new([
                    new DealDamageOp(c.AllEnemies, new IntExpr.Const(c.Rng.Next(14, 22)), new IntExpr.Const(1), DamageProps.Powered),
                    new QueryStatOp(c.Player, "hand_space", hs),
                    new InstantiateTokenOp("debris", null, false, new IntExpr.Var(hs), bag),
                    new MoveCardsOp(bag, ZoneId.Hand)
                ], []);
            }));

        // Defect Barrage / CompileDriver (live orb_count & unique_orb_count queries)
        list.Add(new("cur_atk_defect_orb_scale", CardType.Attack, CardRarity.Common, 1, 2, 2.8, 3,
            c => c.IsCharOrChaos("defect"),
            c =>
            {
                var oc = new SsaValue(c.Fresh("oc"), SsaType.Int);
                if (c.Rng.Next(2) == 0)
                {
                    // Barrage: deal A damage for each Orb
                    return new([
                        new QueryStatOp(c.Player, "orb_count", oc),
                        new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(4, 7)), new IntExpr.Var(oc), DamageProps.Powered)
                    ], []);
                }
                // CompileDriver: deal A damage + draw per unique Orb
                var uoc = new SsaValue(c.Fresh("uoc"), SsaType.Int);
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 10)), new IntExpr.Const(1), DamageProps.Powered),
                    new QueryStatOp(c.Player, "unique_orb_count", uoc),
                    new DrawCardsOp(new IntExpr.Var(uoc))
                ], []);
            }));

        // Fool Impaled gate (Nail heavy impaled payoff) + Melody count attacks (RhythmStrike / MelodicShot / SteadyCadence)
        list.Add(new("cur_atk_fool_impaled_cond", CardType.Attack, CardRarity.Uncommon, 1, 2, 2.4, 2,
            c => c.IsChar("fool"),
            c =>
            {
                var pv = new SsaValue(c.Fresh("imp"), SsaType.Int);
                var cond = new SsaValue(c.Fresh("is_imp"), SsaType.Bool);
                return new([
                    new QueryPowerOp(c.EnemyTarget, "impaled", pv),
                    new CompareIntOp(new IntExpr.Var(pv), CompareOp.GreaterThan, new IntExpr.Const(0, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(
                        new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(14, 21)), new IntExpr.Const(1), DamageProps.Powered),
                        new ModifyPowerOp(c.EnemyTarget, c.Rng.Next(2) == 0 ? "vulnerable" : "weak", new IntExpr.Const(2))))
                ], []);
            }));

        list.Add(new("cur_atk_fool_melody_scale", CardType.Attack, CardRarity.Common, 0, 2, 2.8, 3,
            c => c.IsChar("fool"),
            c =>
            {
                var mel = new SsaValue(c.Fresh("mel"), SsaType.Int);
                var hits = new SsaValue(c.Fresh("mh"), SsaType.Int);
                var roll = c.Rng.Next(3);
                if (roll == 0)
                {
                    // MelodicShot: Shoot 1 Arrow dealing dmg (1 + melodies) times
                    return new([
                        new QueryCounterOp("melodies_played_this_turn", mel),
                        new AddIntOp(new IntExpr.Const(1, false), new IntExpr.Var(mel), hits),
                        ShootArrowCustomOpHandler.Create(c.EnemyTarget, c.Rng.Next(7, 11), new IntExpr.Var(hits))
                    ], []);
                }
                if (roll == 1)
                {
                    // RhythmStrike: deal dmg (1 + melodies) times
                    return new([
                        new QueryCounterOp("melodies_played_this_turn", mel),
                        new AddIntOp(new IntExpr.Const(1, false), new IntExpr.Var(mel), hits),
                        new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(4, 6)), new IntExpr.Var(hits), DamageProps.Powered)
                    ], []);
                }
                // SteadyCadence: deal dmg + draw melodies cards
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(8, 12)), new IntExpr.Const(1), DamageProps.Powered),
                    new QueryCounterOp("melodies_played_this_turn", mel),
                    new DrawCardsOp(new IntExpr.Var(mel))
                ], []);
            }));

        list.Add(new("cur_atk_gold_ratio", CardType.Attack, CardRarity.Uncommon, 0, 2, 1.8, 2,
            c => c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos && c.HasResource("gold"),
            c =>
            {
                var g = new SsaValue(c.Fresh("gold"), SsaType.Int);
                var sc = new SsaValue(c.Fresh("sc"), SsaType.Int);
                return new([
                    new QueryResourceOp(c.Player, "gold", g),
                    new RatioScaleOp(g, 1, c.Rng.Next(8, 15), sc),
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Var(sc), new IntExpr.Const(1), DamageProps.Powered)
                ], []);
            }));

        // ── SKILL CURATED ARCHETYPES ─────────────────────────────────────────────────
        list.Add(new("cur_sk_shrug_block_draw", CardType.Skill, CardRarity.Common, 0, 3, 2.8, 7,
            c => c.Tracker.ActionWeight("block") > 0,
            c =>
            {
                var ops = new List<SsaOp> { new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(5, 9)), DamageProps.Powered) };
                if (c.Rng.Next(3) != 0)
                    ops.Add(new DrawCardsOp(new IntExpr.Const(c.BaseCost >= 2 ? 2 : 1)));
                else if (c.HasPower("block_next_turn"))
                    ops.Add(new ModifyPowerOp(c.Player, "block_next_turn", new IntExpr.Const(c.Rng.Next(4, 8))));
                return new(ops, []);
            }));

        list.Add(new("cur_sk_secret_prep", CardType.Skill, CardRarity.Common, 0, 3, 2.0, 5,
            c => c.Tracker.ActionWeight("draw") > 0 && !c.IsChar("ironclad"),
            c =>
            {
                var ops = new List<SsaOp> { new DrawCardsOp(new IntExpr.Const(c.BaseCost >= 2 ? 3 : 2)) };
                if (c.BaseCost >= 1 && c.Rng.Next(2) == 0)
                    ops.Add(new GainResourceOp("energy", new IntExpr.Const(1)));
                return new(ops, []);
            }));

        list.Add(new("cur_sk_debuff_block", CardType.Skill, CardRarity.Common, 0, 2, 2.6, 5,
            c => c.Tracker.ActionWeight("power_debuff") > 0,
            c =>
            {
                var deb = c.PickDebuffId("vulnerable", "weak", "poison", "doom");
                var tgt = c.Rng.Next(2) == 0 ? c.AllEnemies : c.EnemyTarget;
                var amt = deb == "doom" ? c.Rng.Next(9, 16) : c.Rng.Next(1, 4);
                var ops = new List<SsaOp> { new ModifyPowerOp(tgt, deb, new IntExpr.Const(amt)) };
                if (c.Rng.Next(2) == 0)
                    ops.Add(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 8)), DamageProps.Powered));
                return new(ops, []);
            }));

        list.Add(new("cur_sk_armaments_upgrade", CardType.Skill, CardRarity.Common, 0, 2, 1.4, 2,
            c => c.IsChar("ironclad"),
            c =>
            {
                var sel = new SsaValue(c.Fresh("up"), SsaType.CardBag);
                return new([
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 8)), DamageProps.Powered),
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", sel),
                    new UpgradeCardsOp(sel)
                ], []);
            }));

        list.Add(new("cur_sk_ironclad_primal", CardType.Skill, CardRarity.Rare, 1, 2, 2.2, 2,
            c => c.IsChar("ironclad"),
            c =>
            {
                var bag = new SsaValue(c.Fresh("pf_b"), SsaType.CardBag);
                return new([
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.All, new IntExpr.Const(1), "attack", bag),
                    new TransformCardsOp(bag, "giant_rock")
                ], []);
            }));

        list.Add(new("cur_sk_burning_pact", CardType.Skill, CardRarity.Common, 1, 2, 1.7, 3,
            c => c.IsChar("ironclad"),
            c =>
            {
                var sel = new SsaValue(c.Fresh("ex"), SsaType.CardBag);
                return new([
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", sel),
                    new ExhaustCardsOp(sel),
                    c.Rng.Next(2) == 0
                        ? new DrawCardsOp(new IntExpr.Const(c.Rng.Next(2, 4)))
                        : new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(6, 10)), DamageProps.Powered)
                ], []);
            }));

        list.Add(new("cur_sk_second_wind", CardType.Skill, CardRarity.Uncommon, 1, 2, 1.5, 2,
            c => c.IsChar("ironclad"),
            c =>
            {
                var bag = new SsaValue(c.Fresh("sw_b"), SsaType.CardBag);
                var exh = new SsaValue(c.Fresh("sw_e"), SsaType.CardBag);
                var it = new SsaValue(c.Fresh("sw_i"), SsaType.CardRef);
                return new([
                    new FilterZoneOp(ZoneId.Hand, c.Rng.Next(2) == 0 ? "non_attack" : c.PickPredicateId(allowAny: true), bag),
                    new ExhaustCardsOp(bag, exh),
                    new ForEachOp(exh, new SsaRegion([it], [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 7)), DamageProps.Powered)]))
                ], []);
            }));

        list.Add(new("cur_sk_bloodletting", CardType.Skill, CardRarity.Common, 0, 1, 2.0, 3,
            c => c.IsChar("ironclad"),
            c =>
            {
                var ops = new List<SsaOp>
                {
                    new SpendResourceOp("hp", new IntExpr.Const(c.Rng.Next(2, 4))),
                    new GainResourceOp("energy", new IntExpr.Const(2))
                };
                if (c.Rarity >= CardRarity.Rare)
                {
                    ops.Add(new DrawCardsOp(new IntExpr.Const(3)));
                    return new(ops, [], ForceExhaust: true);
                }
                return new(ops, []);
            }));

        list.Add(new("cur_sk_battle_trance", CardType.Skill, CardRarity.Uncommon, 0, 1, 1.4, 1,
            c => c.IsChar("ironclad") || c.IsChar("colorless"),
            c => new([
                new DrawCardsOp(new IntExpr.Const(c.Rng.Next(3, 5))),
                new TurnActionLimitOp(TurnActionKind.CardDraw, new IntExpr.Const(0, false), EventLifetime.ThisTurn)
            ], [])));

        list.Add(new("cur_sk_bullet_time", CardType.Skill, CardRarity.Rare, 2, 3, 1.2, 1,
            c => c.IsChar("silent"),
            _ => new([
                new ModifyCardCostRuleOp("any", new IntExpr.Const(0, false), EventLifetime.ThisTurn),
                new TurnActionLimitOp(TurnActionKind.CardDraw, new IntExpr.Const(0, false), EventLifetime.ThisTurn)
            ], [])));

        list.Add(new("cur_sk_acrobatics_gamble", CardType.Skill, CardRarity.Common, 0, 2, 2.8, 5,
            c => c.IsChar("silent"),
            c =>
            {
                if (c.Rarity >= CardRarity.Uncommon && c.Rng.Next(3) == 0)
                {
                    var hb = new SsaValue(c.Fresh("hb"), SsaType.CardBag);
                    var db = new SsaValue(c.Fresh("db"), SsaType.CardBag);
                    var cnt = new SsaValue(c.Fresh("cnt"), SsaType.Int);
                    return new([
                        new FilterZoneOp(ZoneId.Hand, "any", hb),
                        new DiscardCardsOp(hb, db),
                        new CountBagOp(db, cnt),
                        new DrawCardsOp(new IntExpr.Var(cnt))
                    ], [], ForceExhaust: true);
                }
                var sel = new SsaValue(c.Fresh("ac"), SsaType.CardBag);
                return new([
                    new DrawCardsOp(new IntExpr.Const(c.Rng.Next(2, 4))),
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", sel),
                    new DiscardCardsOp(sel)
                ], []);
            }));

        list.Add(new("cur_sk_reflex_unplayable", CardType.Skill, CardRarity.Uncommon, 0, 2, 1.5, 2,
            c => c.IsChar("silent") && c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var evC = new SsaValue(c.Fresh("evc"), SsaType.CardRef);
                var body = c.Rng.Next(2) == 0
                    ? new SsaOp[] { new DrawCardsOp(new IntExpr.Const(2)) }
                    : [new GainResourceOp("energy", new IntExpr.Const(2))];
                return new([], [
                    new OnEventOp("self_discarded", EventLifetime.WhileInZone,
                        new SsaRegion([evC], body), RequiredSelfZone: ZoneId.Discard)
                ], ForceUnplayable: true, ForbidExhaust: true, ForbidRetain: true);
            }));

        list.Add(new("cur_sk_blade_dance", CardType.Skill, CardRarity.Common, 0, 2, 2.6, 6,
            c => !c.IsChar("ironclad")
                && c.Registry.GetAllowedTokens(c.CharacterId, randomSlotOnly: true).Any(t => t.BaseValue > 0 && t.Category != DerivedCardCategory.Status && c.Tracker.TokenSlotWeight(t.Id) > 0),
            c =>
            {
                var tokId = c.PickPositiveTokenId();
                var bag = new SsaValue(c.Fresh("tk"), SsaType.CardBag);
                var ops = new List<SsaOp>
                {
                    new InstantiateTokenOp(tokId, null, false, new IntExpr.Const(c.Rng.Next(1, 3)), bag),
                    new MoveCardsOp(bag, ZoneId.Hand)
                };
                if (c.Rng.Next(2) == 0)
                    ops.Add(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 7)), DamageProps.Powered));
                return new(ops, []);
            }));

        list.Add(new("cur_sk_fuel_transform", CardType.Skill, CardRarity.Uncommon, 0, 2, 1.8, 3,
            c => c.HasToken("fuel") && c.Registry.GetAllowedPredicates(c.CharacterId).Any(p => p.Id == "status"),
            c =>
            {
                var st = new SsaValue(c.Fresh("st"), SsaType.CardBag);
                return new([
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(5, 9)), DamageProps.Powered),
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.All, new IntExpr.Const(1), "status", st),
                    new TransformCardsOp(st, "fuel")
                ], []);
            }));

        list.Add(new("cur_sk_defect_orb", CardType.Skill, CardRarity.Common, 0, 3, 3.6, 8,
            c => c.IsCharOrChaos("defect") && c.HasOrb(),
            c =>
            {
                var ops = new List<SsaOp> { new ChannelOrbOp(c.PickOrbId(), new IntExpr.Const(c.BaseCost >= 2 ? 2 : 1)) };
                var second = c.Rng.Next(4);
                if (second == 0) ops.Add(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 8)), DamageProps.Powered));
                else if (second == 1) ops.Add(new DrawCardsOp(new IntExpr.Const(1)));
                else if (second == 2 && c.HasResource("orb_slot")) ops.Add(new GainResourceOp("orb_slot", new IntExpr.Const(1)));
                return new(ops, []);
            }));

        list.Add(new("cur_sk_status_trade", CardType.Skill, CardRarity.Common, 0, 2, 2.2, 4,
            c => (c.PickStatusToken() is not null || (c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos && c.Registry.Tokens.Values.Any(t => t.Category == DerivedCardCategory.Curse)))
                && (!c.IsChar("ironclad") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos),
            c =>
            {
                var (tok, dest) = PickDownsideTokenAndZone(c, ZoneId.Discard);
                var bag = new SsaValue(c.Fresh("st"), SsaType.CardBag);
                var payload = c.Rng.Next(2) == 0
                    ? (SsaOp)new GainResourceOp("energy", new IntExpr.Const(2))
                    : new DrawCardsOp(new IntExpr.Const(2));
                return new([
                    payload,
                    new InstantiateTokenOp(tok.Id, null, false, new IntExpr.Const(1, false), bag),
                    new MoveCardsOp(bag, dest)
                ], []);
            }));

        list.Add(new("cur_sk_regent_fill_hand", CardType.Skill, CardRarity.Uncommon, 0, 1, 2.0, 2,
            c => c.IsCharOrChaos("regent"),
            c =>
            {
                var hs = new SsaValue(c.Fresh("hs"), SsaType.Int);
                var bag = new SsaValue(c.Fresh("fh"), SsaType.CardBag);
                var tokId = "debris";
                if (c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos && c.Rng.Next(18) == 0)
                {
                    var easterEggs = c.Registry.Tokens.Values
                        .Where(t => t.Category is DerivedCardCategory.Curse or DerivedCardCategory.Status && t.Id != "debris")
                        .ToArray();
                    if (easterEggs.Length > 0)
                        tokId = easterEggs[c.Rng.Next(easterEggs.Length)].Id;
                }
                var ops = new List<SsaOp>
                {
                    c.Rng.Next(3) switch
                    {
                        0 => new GainResourceOp("energy", new IntExpr.Const(2)),
                        1 => new GainResourceOp("star", new IntExpr.Const(3)),
                        _ => new GainResourceOp("forge", new IntExpr.Const(c.Rng.Next(8, 13)))
                    },
                    new QueryStatOp(c.Player, "hand_space", hs),
                    new InstantiateTokenOp(tokId, null, false, new IntExpr.Var(hs), bag),
                    new MoveCardsOp(bag, ZoneId.Hand)
                };
                return new(ops, []);
            }));

        // Regent Transform-to-Minion (Begone / Charge / Guards) + Vigor Skills (Patter / Terraforming)
        list.Add(new("cur_sk_regent_transform_minion", CardType.Skill, CardRarity.Common, 0, 2, 2.8, 3,
            c => c.IsChar("regent"),
            c =>
            {
                var sel = new SsaValue(c.Fresh("trm"), SsaType.CardBag);
                var minionId = c.Rng.Next(3) switch
                {
                    0 => "minion_strike",
                    1 => "minion_dive_bomb",
                    _ => "minion_sacrifice"
                };
                var zone = minionId == "minion_dive_bomb" ? ZoneId.Draw : ZoneId.Hand;
                var cnt = c.Rng.Next(1, 3);
                return new([
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 7)), DamageProps.Powered),
                    new SelectCardsOp(zone, SelectionMode.Exact, new IntExpr.Const(cnt), "any", sel),
                    new TransformCardsOp(sel, minionId)
                ], []);
            }));

        list.Add(new("cur_sk_vigor_buff", CardType.Skill, CardRarity.Common, 0, 2, 2.4, 3,
            c => c.HasPower("vigor"),
            c =>
            {
                var ops = new List<SsaOp> { new ModifyPowerOp(c.Player, "vigor", new IntExpr.Const(c.Rng.Next(4, 8))) };
                if (c.Rng.Next(2) == 0)
                    ops.Insert(0, new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 7)), DamageProps.Powered));
                else if (c.HasResource("forge"))
                    ops.Add(new GainResourceOp("forge", new IntExpr.Const(c.Rng.Next(3, 6))));
                return new(ops, []);
            }));

        list.Add(new("cur_sk_regent_sovereign", CardType.Skill, CardRarity.Rare, 1, 2, 1.5, 2,
            c => c.IsCharOrChaos("regent"),
            c =>
            {
                var sb = new SsaValue(c.Fresh("sb"), SsaType.CardBag);
                return new([
                    new GainResourceOp("forge", new IntExpr.Const(c.Rng.Next(6, 11))),
                    new InstantiateTokenOp("sovereign_blade", null, false, new IntExpr.Const(1, false), sb),
                    new MoveCardsOp(sb, ZoneId.Hand)
                ], []);
            }));

        list.Add(new("cur_sk_necro_grant_ethereal", CardType.Skill, CardRarity.Common, 0, 1, 2.8, 3,
            c => c.IsChar("necrobinder"),
            c =>
            {
                var sel = new SsaValue(c.Fresh("eth"), SsaType.CardBag);
                var ops = new List<SsaOp>();
                if (c.Rng.Next(2) == 0)
                    ops.Add(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(7, 11)), DamageProps.Powered));
                else
                    ops.Add(new DrawCardsOp(new IntExpr.Const(2)));
                ops.Add(new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", sel));
                ops.Add(new ModifyCardOp(sel, CardModKind.AddEthereal, new IntExpr.Const(0, false), CardModLifetime.Combat));
                return new(ops, []);
            }));

        list.Add(new("cur_sk_blur_or_stance", CardType.Skill, CardRarity.Uncommon, 1, 2, 1.4, 2,
            c => c.IsChar("silent") && c.Tracker.RuleSlotWeight("keep_block_next_turn", 0.0) > 0,
            c => new([
                new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(5, 9)), DamageProps.Powered),
                new ApplyRuleOp("keep_block_next_turn")
            ], [])));

        list.Add(new("cur_sk_cards_below_cond", CardType.Skill, CardRarity.Common, 0, 2, 1.5, 2,
            c => c.IsChar("defect") && c.HasCounter("cards_played_this_turn"),
            c =>
            {
                var cnt = new SsaValue(c.Fresh("cp"), SsaType.Int);
                var cond = new SsaValue(c.Fresh("gd"), SsaType.Bool);
                var limit = c.Rng.Next(2, 4);
                SsaOp[] reward = c.Rng.Next(4) switch
                {
                    0 => [new DrawCardsOp(new IntExpr.Const(c.Rng.Next(1, 3)))],
                    1 => [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(5, 9)), DamageProps.Powered)],
                    2 => [new GainResourceOp("energy", new IntExpr.Const(1))],
                    _ => c.HasOrb() ? [new ChannelOrbOp(c.PickOrbId(), new IntExpr.Const(1))] : [new DrawCardsOp(new IntExpr.Const(1))]
                };
                return new([
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 8)), DamageProps.Powered),
                    new QueryCounterOp("cards_played_this_turn", cnt),
                    new CompareIntOp(new IntExpr.Var(cnt), CompareOp.LessThan, new IntExpr.Const(limit, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(reward))
                ], []);
            }));

        list.Add(new("cur_sk_defect_orb_scale", CardType.Skill, CardRarity.Uncommon, 1, 2, 2.2, 2,
            c => c.IsCharOrChaos("defect"),
            c =>
            {
                var uoc = new SsaValue(c.Fresh("uoc"), SsaType.Int);
                if (c.Rng.Next(2) == 0 && c.HasPower("focus_this_turn"))
                {
                    return new([
                        new QueryStatOp(c.Player, "unique_orb_count", uoc),
                        new ModifyPowerOp(c.Player, "focus_this_turn", new IntExpr.Var(uoc))
                    ], []);
                }
                var blk = new SsaValue(c.Fresh("oblk"), SsaType.Int);
                return new([
                    new QueryStatOp(c.Player, "orb_count", uoc),
                    new RatioScaleOp(uoc, c.Rng.Next(3, 5), 1, blk),
                    new GainBlockOp(c.Player, new IntExpr.Var(blk), DamageProps.Powered),
                    new ChannelOrbOp(c.PickOrbId(), new IntExpr.Const(1))
                ], []);
            }));

        list.Add(new("cur_sk_fool_wrest", CardType.Skill, CardRarity.Common, 0, 1, 2.8, 3,
            c => c.IsChar("fool"),
            c =>
            {
                SsaRegion fu = c.Rng.Next(4) switch
                {
                    0 => SsaRegion.FromOps(new DrawCardsOp(new IntExpr.Const(c.Rng.Next(2, 4)))),
                    1 => SsaRegion.FromOps(new GainResourceOp("energy", new IntExpr.Const(2))),
                    2 => SsaRegion.FromOps(new ModifyPowerOp(c.Player, c.Rng.Next(2) == 0 ? "aim" : "stretch", new IntExpr.Const(c.Rng.Next(5, 9)))),
                    _ => SsaRegion.FromOps(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(6, 10)), DamageProps.Powered))
                };
                var tgt = c.Rng.Next(2) == 0 ? c.EnemyTarget : c.AllEnemies;
                return new([DislodgeArrowsCustomOpHandler.Create(tgt, fu)], []);
            }));

        list.Add(new("cur_sk_fool_impaled_cond", CardType.Skill, CardRarity.Common, 0, 2, 2.5, 3,
            c => c.IsChar("fool"),
            c =>
            {
                var pv = new SsaValue(c.Fresh("imp"), SsaType.Int);
                var cond = new SsaValue(c.Fresh("is_imp"), SsaType.Bool);
                var baseOp = c.Rng.Next(2) == 0
                    ? (SsaOp)new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 8)), DamageProps.Powered)
                    : new ModifyPowerOp(c.Player, c.Rng.Next(2) == 0 ? "aim" : "stretch", new IntExpr.Const(c.Rng.Next(4, 7)));
                var bonusOp = c.Rng.Next(3) switch
                {
                    0 => (SsaOp)new DrawCardsOp(new IntExpr.Const(c.BaseCost >= 1 ? 2 : 1)),
                    1 => new GainResourceOp("energy", new IntExpr.Const(1)),
                    _ => new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(6, 11)), DamageProps.Powered)
                };
                return new([
                    baseOp,
                    new QueryPowerOp(c.EnemyTarget, "impaled", pv),
                    new CompareIntOp(new IntExpr.Var(pv), CompareOp.GreaterThan, new IntExpr.Const(0, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(bonusOp))
                ], []);
            }));

        list.Add(new("cur_sk_retrieve_discard", CardType.Skill, CardRarity.Uncommon, 0, 2, 1.8, 3,
            c => c.IsChar("defect") || c.IsChar("necrobinder") || c.IsChar("ironclad") || c.IsChar("regent") || c.IsChar("colorless"),
            c =>
            {
                var ops = new List<SsaOp>
                {
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 8)), DamageProps.Powered)
                };
                AppendVanillaExistingCardMove(c.Rng, c.Fresh, c.Registry, c.CharacterId, c.Tracker, ops);
                return new(ops, [], ForceExhaust: c.Rarity >= CardRarity.Rare && ops.OfType<MoveCardsOp>().Any(m => m.ExplicitSource == ZoneId.Draw && m.Destination == ZoneId.Hand));
            }));

        list.Add(new("cur_atk_self_relocate", CardType.Attack, CardRarity.Uncommon, 1, 2, 1.1, 1,
            c => c.IsChar("regent") || c.IsChar("ironclad") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c => new([
                new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(7, 11)), new IntExpr.Const(1), DamageProps.Powered),
                BuildVanillaPostPlaySelfMove(c.Rng, c.SelfRef)
            ], [], ForbidExhaust: true)));

        // Regent dedicated Star generation & Star+Draw/Block/NextTurn skills (Venerate / GatherLight / Glow / HiddenCache / RoyalGamble)
        list.Add(new("cur_sk_regent_star_burst", CardType.Skill, CardRarity.Common, 0, 2, 3.6, 5,
            c => c.IsChar("regent"),
            c =>
            {
                var starAmt = c.StarCost > 0 ? c.Rng.Next(5, 9) : c.Rng.Next(2, 4);
                var ops = new List<SsaOp> { new GainResourceOp("star", new IntExpr.Const(starAmt)) };
                var second = c.Rng.Next(4);
                if (second == 0) ops.Add(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(6, 10)), DamageProps.Powered));
                else if (second == 1) ops.Add(new DrawCardsOp(new IntExpr.Const(1)));
                else if (second == 2) ops.Add(new GainResourceOp("forge", new IntExpr.Const(c.Rng.Next(4, 7))));
                return new(ops, [], ForceExhaust: starAmt >= 6);
            }));

        list.Add(new("cur_sk_next_card_free", CardType.Skill, CardRarity.Uncommon, 0, 2, 1.4, 2,
            c => c.IsChar("silent") || c.IsChar("defect") || c.IsChar("necrobinder"),
            c =>
            {
                var validPreds = c.Registry.GetAllowedPredicates(c.CharacterId)
                    .Where(p => p.Id is not ("any" or "non_attack" or "status" or "shiv") && c.Tracker.PredicateSlotWeight(p) > 0.0)
                    .Select(p => p.Id)
                    .ToArray();
                var pred = validPreds.Length > 0 ? validPreds[c.Rng.Next(validPreds.Length)] : "skill";
                return new([
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 7)), DamageProps.Powered),
                    new ModifyCardCostRuleOp(pred, new IntExpr.Const(0, false), EventLifetime.ThisTurn, new IntExpr.Const(1))
                ], []);
            }));

        list.Add(new("cur_sk_delayed_next_turn", CardType.Skill, CardRarity.Uncommon, 1, 2, 1.4, 2,
            c => c.IsChar("silent") || c.IsChar("defect") || c.IsChar("necrobinder") || c.IsChar("regent"),
            c =>
            {
                var delayed = (c.IsChar("regent") && c.HasPower("star_next_turn") && c.Rng.Next(2) == 0)
                    ? [new ModifyPowerOp(c.Player, "star_next_turn", new IntExpr.Const(2))]
                    : c.Rng.Next(2) == 0
                        ? new SsaOp[] { new GainResourceOp("energy", new IntExpr.Const(2)), new RemoveSelfPowerOp() }
                        : [new DrawCardsOp(new IntExpr.Const(2)), new RemoveSelfPowerOp()];
                return new([
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(5, 9)), DamageProps.Powered),
                    new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(delayed), Algebra: PowerAlgebraKind.InstancedStateful)
                ], []);
            }));

        list.Add(new("cur_sk_colorless_prolong", CardType.Skill, CardRarity.Uncommon, 1, 2, 1.8, 2,
            c => c.IsChar("colorless") && c.HasPower("block_next_turn"),
            c =>
            {
                var blk = new SsaValue(c.Fresh("blk"), SsaType.Int);
                return new([
                    new QueryStatOp(c.Player, "block", blk),
                    new ModifyPowerOp(c.Player, "block_next_turn", new IntExpr.Var(blk))
                ], []);
            }));

        list.Add(new("cur_sk_resource_gain", CardType.Skill, CardRarity.Common, 0, 2, 2.8, 6,
            c => c.IsChar("regent") || c.IsChar("necrobinder") || c.IsChar("colorless"),
            c =>
            {
                var ops = new List<SsaOp>();
                if (c.IsChar("colorless"))
                {
                    var pb = new SsaValue(c.Fresh("cp"), SsaType.CardBag);
                    ops.Add(new SamplePoolOp("colorless_pool", new IntExpr.Const(1), "any", pb));
                    ops.Add(new MoveCardsOp(pb, ZoneId.Hand));
                    if (c.Rng.Next(2) == 0) ops.Add(new UpgradeCardsOp(pb));
                    return new(ops, [], ForceExhaust: true);
                }
                var resId = c.IsChar("necrobinder") ? "osty_summon" : "forge";
                var amt = c.Rng.Next(4, 8);
                ops.Add(new GainResourceOp(resId, new IntExpr.Const(amt)));
                if (c.Rng.Next(2) == 0)
                    ops.Add(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 7)), DamageProps.Powered));
                return new(ops, []);
            }));

        list.Add(new("cur_sk_exhaust_synergy", CardType.Skill, CardRarity.Uncommon, 1, 2, 1.5, 2,
            c => c.HasCounter("cards_exhausted_this_turn"),
            c =>
            {
                var exC = new SsaValue(c.Fresh("exc"), SsaType.Int);
                var cond = new SsaValue(c.Fresh("exgd"), SsaType.Bool);
                return new([
                    new QueryCounterOp("cards_exhausted_this_turn", exC),
                    new CompareIntOp(new IntExpr.Var(exC), CompareOp.GreaterThan, new IntExpr.Const(0, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(new GainResourceOp("energy", new IntExpr.Const(2)), new DrawCardsOp(new IntExpr.Const(1)))),
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(5, 9)), DamageProps.Powered)
                ], []);
            }));

        // ── POWER CURATED ARCHETYPES ─────────────────────────────────────────────────
        list.Add(new("cur_pwr_barricade", CardType.Power, CardRarity.Rare, 2, 3, 1.2, 1,
            c => c.Tracker.RuleSlotWeight("retain_block_between_turns", 0.0) > 0,
            _ => new([new ApplyRuleOp("retain_block_between_turns")], [])));

        list.Add(new("cur_pwr_corruption", CardType.Power, CardRarity.Rare, 2, 3, 1.1, 1,
            c => c.IsChar("ironclad") && c.Tracker.RuleSlotWeight("corruption_skills_free", 0.0) > 0,
            c =>
            {
                var evc = new SsaValue(c.Fresh("cevc"), SsaType.CardRef);
                var chk = new SsaValue(c.Fresh("cchk"), SsaType.Bool);
                return new([
                    new ModifyCardCostRuleOp("skill", new IntExpr.Const(0, false), EventLifetime.Combat),
                    new OnEventOp("card_played", EventLifetime.Combat, new SsaRegion([evc], [
                        new CheckCardOp(evc, "skill", chk),
                        new IfOp(chk, SsaRegion.FromOps(new ExhaustCardsOp(evc)))
                    ]))
                ], []);
            }));

        list.Add(new("cur_pwr_turn_card_mult", CardType.Power, CardRarity.Rare, 1, 2, 1.3, 1,
            c => (c.IsChar("ironclad") || c.IsChar("necrobinder")) && c.Tracker.RuleSlotWeight("turn_card_mult_rule", 0.0) > 0,
            c => new([
                c.IsChar("necrobinder")
                    ? new TurnCardMultiplierOp(CombatStatKind.Damage, "attack", new IntExpr.Const(50), new IntExpr.Const(1, false), EventLifetime.Combat)
                    : new TurnCardMultiplierOp(CombatStatKind.Block, "gains_block", new IntExpr.Const(100, false), new IntExpr.Const(1, false), EventLifetime.Combat)
            ], [])));

        list.Add(new("cur_pwr_dmg_mult_and_event", CardType.Power, CardRarity.Uncommon, 1, 2, 1.8, 2,
            c => (c.IsChar("ironclad") || c.IsChar("silent") || c.IsChar("fool")) && c.Tracker.RuleSlotWeight("damage_mult_rule", 0.0) > 0,
            c =>
            {
                var deb = c.IsChar("ironclad") ? "vulnerable" : c.IsChar("silent") ? "weak" : "impaled";
                var ops = new List<SsaOp>
                {
                    new DamageMultiplierRuleOp(DamageSide.Outgoing, deb, new IntExpr.Const(25), EventLifetime.Combat)
                };
                if (c.Rng.Next(2) == 0)
                {
                    var ev = BuildCuratedEventTriggerOp(c);
                    if (ev is not null) ops.Add(ev);
                }
                return new(ops, []);
            }));

        list.Add(new("cur_pwr_hybrid_buff_event", CardType.Power, CardRarity.Uncommon, 1, 3, 2.4, 5,
            c => c.HasOngoingPowerBuff(),
            c =>
            {
                var ev = BuildCuratedEventTriggerOp(c);
                if (ev is null) return null;
                return new([
                    new ModifyPowerOp(c.Player, c.PickOngoingPowerBuffId(), new IntExpr.Const(1)),
                    ev
                ], []);
            }));

        list.Add(new("cur_pwr_buff_foundation", CardType.Power, CardRarity.Uncommon, 1, 3, 2.2, 5,
            c => c.HasOngoingPowerBuff(),
            c =>
            {
                var buff = c.PickOngoingPowerBuffId();
                var ops = new List<SsaOp> { new ModifyPowerOp(c.Player, buff, new IntExpr.Const(c.BaseCost >= 2 ? 2 : 1)) };
                if (c.Rng.Next(2) == 0 && c.BaseCost >= 2)
                {
                    var buff2 = c.PickOngoingPowerBuffId();
                    if (buff2 != buff)
                        ops.Add(new ModifyPowerOp(c.Player, buff2, new IntExpr.Const(1)));
                }
                return new(ops, []);
            }));

        list.Add(new("cur_pwr_fool_quiver", CardType.Power, CardRarity.Uncommon, 1, 2, 2.0, 1,
            c => c.IsChar("fool"),
            c => new([new GainResourceOp("arrow_slot", new IntExpr.Const(1))], [])));

        list.Add(new("cur_pwr_prep_time", CardType.Power, CardRarity.Uncommon, 1, 2, 2.0, 2,
            c => c.IsChar("colorless") && c.HasPower("vigor"),
            c => new([new OnEventOp("turn_start", EventLifetime.Combat,
                SsaRegion.FromOps(new ModifyPowerOp(c.Player, "vigor", new IntExpr.Const(c.Rng.Next(4, 7)))))], [])));

        list.Add(new("cur_pwr_event_engine", CardType.Power, CardRarity.Uncommon, 1, 3, 3.0, 8,
            _ => true,
            c =>
            {
                var ev = BuildCuratedEventTriggerOp(c);
                return ev is not null ? new([ev], []) : null;
            }));

        list.Add(new("cur_pwr_regent_star_power", CardType.Power, CardRarity.Uncommon, 1, 2, 3.2, 3,
            c => c.IsChar("regent"),
            c => c.Rng.Next(3) switch
            {
                0 => new([new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(new GainResourceOp("star", new IntExpr.Const(c.BaseCost >= 2 ? 2 : 1))), Algebra: PowerAlgebraKind.InstancedStateful)], []),
                1 => new([new OnEventOp("star_gained", EventLifetime.Combat, SsaRegion.FromOps(new DealDamageOp(c.AllEnemies, new IntExpr.Const(c.Rng.Next(3, 6)), new IntExpr.Const(1), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.InstancedStateful)], []),
                _ => new([new OnEventOp("star_spent", EventLifetime.Combat, SsaRegion.FromOps(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.InstancedStateful)], [])
            }));

        list.Add(new("cur_pwr_stateful_boulder", CardType.Power, CardRarity.Uncommon, 1, 3, 1.4, 2,
            c => c.IsChar("colorless"),
            c =>
            {
                if (c.Rarity >= CardRarity.Rare && c.BaseCost >= 2 && c.IsChar("colorless"))
                {
                    var cur = new SsaValue(c.Fresh("cd"), SsaType.Int);
                    var nxt = new SsaValue(c.Fresh("cdn"), SsaType.Int);
                    var dn = new SsaValue(c.Fresh("dn"), SsaType.Bool);
                    return new([new OnEventOp("turn_end", EventLifetime.Combat, SsaRegion.FromOps(
                        new ReadStateOp("countdown", cur),
                        new AddIntOp(new IntExpr.Var(cur), new IntExpr.Const(-1, false), nxt),
                        new WriteStateOp("countdown", new IntExpr.Var(nxt)),
                        new CompareIntOp(new IntExpr.Var(nxt), CompareOp.LessOrEqual, new IntExpr.Const(0, false), dn),
                        new IfOp(dn, SsaRegion.FromOps(
                            new DealDamageOp(c.AllEnemies, new IntExpr.Const(30), new IntExpr.Const(1), DamageProps.Unpowered),
                            new RemoveSelfPowerOp()))),
                        Algebra: PowerAlgebraKind.InstancedStateful,
                        StateSlots: [new PowerStateSlot("countdown", SsaType.Int, new IntExpr.Const(3, false), ExposedAsAmount: true)])], []);
                }
                var curV = new SsaValue(c.Fresh("pc"), SsaType.Int);
                var nxtV = new SsaValue(c.Fresh("pn"), SsaType.Int);
                var isDmg = c.Rng.Next(2) == 0;
                var body = isDmg
                    ? SsaRegion.FromOps(
                        new ReadStateOp("counter", curV),
                        new DealDamageOp(c.AllEnemies, new IntExpr.Var(curV), new IntExpr.Const(1), DamageProps.Unpowered),
                        new AddIntOp(new IntExpr.Var(curV), new IntExpr.Const(c.Rng.Next(2, 5)), nxtV),
                        new WriteStateOp("counter", new IntExpr.Var(nxtV)))
                    : SsaRegion.FromOps(
                        new ReadStateOp("counter", curV),
                        new GainBlockOp(c.Player, new IntExpr.Var(curV), DamageProps.Unpowered),
                        new AddIntOp(new IntExpr.Var(curV), new IntExpr.Const(c.Rng.Next(2, 5)), nxtV),
                        new WriteStateOp("counter", new IntExpr.Var(nxtV)));
                return new([new OnEventOp(c.Rng.Next(2) == 0 ? "turn_start" : "turn_end", EventLifetime.Combat, body,
                    Algebra: PowerAlgebraKind.InstancedStateful,
                    StateSlots: [new PowerStateSlot("counter", SsaType.Int, new IntExpr.Const(c.Rng.Next(4, 7)), ExposedAsAmount: true)])], []);
            }));

        list.Add(new("cur_atk_same_card_scale", CardType.Attack, CardRarity.Common, 0, 1, 2.2, 2,
            c => VanillaExtensionDefinitions.GetSynthesizableAtomicIds(c.CharacterId, c.Tracker.FreedomMode, CardType.Attack, c.Rarity)
                .Contains("increase_same_card_damage"),
            c => new([
                new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(3, 6)), new IntExpr.Const(1), DamageProps.Powered),
                VanillaExtensionDefinitions.BuildSynthesizableAtomicOp("increase_same_card_damage", c.Rng)
            ], [], ForbidExhaust: true)));

        list.Add(new("cur_atk_same_card_double", CardType.Attack, CardRarity.Rare, 1, 2, 1.8, 1,
            c => VanillaExtensionDefinitions.GetSynthesizableAtomicIds(c.CharacterId, c.Tracker.FreedomMode, CardType.Attack, c.Rarity)
                .Contains("double_same_card_damage"),
            c => new([
                new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(8, 13)), new IntExpr.Const(1), DamageProps.Powered),
                VanillaExtensionDefinitions.BuildSynthesizableAtomicOp("double_same_card_damage", c.Rng, c.EnemyTarget)
            ], [])));

        list.Add(new("cur_skl_vanilla_atomic", CardType.Skill, CardRarity.Uncommon, 1, 2, 2.1, 4,
            c => VanillaExtensionDefinitions.GetSynthesizableAtomicIds(c.CharacterId, c.Tracker.FreedomMode, CardType.Skill, c.Rarity)
                .Any(id => !VanillaExtensionDefinitions.AtomicRequiresSelectedEnemy(id)),
            c =>
            {
                var ids = VanillaExtensionDefinitions.GetSynthesizableAtomicIds(c.CharacterId, c.Tracker.FreedomMode, CardType.Skill, c.Rarity)
                    .Where(id => !VanillaExtensionDefinitions.AtomicRequiresSelectedEnemy(id))
                    .ToArray();
                if (ids.Length == 0) return null;
                var picked = ids[c.Rng.Next(ids.Length)];
                return new([
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 9)), DamageProps.Powered),
                    VanillaExtensionDefinitions.BuildSynthesizableAtomicOp(picked, c.Rng)
                ], []);
            }));

        list.Add(new("cur_pwr_promoted_rule", CardType.Power, CardRarity.Uncommon, 1, 3, 2.3, 3,
            c => c.Registry.GetAllowedRules(c.CharacterId).Any(r => r.AllowInSynthesis
                && r.Id is not ("retain_block_between_turns" or "silent_played_skills_gain_sly"
                    or "silent_replay_next_skills" or "silent_double_block_this_turn" or "silent_double_attack_next_turn")
                && c.Tracker.RuleSlotWeight(r.Id, 0.0) > 0.0),
            c =>
            {
                var ruleIds = c.Registry.GetAllowedRules(c.CharacterId)
                    .Where(r => r.AllowInSynthesis
                        && r.Id is not ("retain_block_between_turns" or "silent_played_skills_gain_sly"
                            or "silent_replay_next_skills" or "silent_double_block_this_turn" or "silent_double_attack_next_turn")
                        && c.Tracker.RuleSlotWeight(r.Id, 0.0) > 0.0)
                    .Select(r => r.Id)
                    .ToArray();
                if (ruleIds.Length == 0) return null;
                var ruleId = ruleIds[c.Rng.Next(ruleIds.Length)];
                IntExpr? amt = ruleId switch
                {
                    "silent_poison_extra_triggers" or "silent_replay_next_skills" or "defect_signal_boost" or "regent_sovereign_blade_replay" => new IntExpr.Const(1),
                    "silent_shiv_bonus_damage" or "necro_calcify" => new IntExpr.Const(c.Rng.Next(3, 6)),
                    "defect_buffer" => new IntExpr.Const(c.Rng.Next(1, 3)),
                    "regent_sovereign_blade_block" => new IntExpr.Const(c.Rng.Next(4, 8)),
                    _ => null
                };
                return new([new ApplyRuleOp(ruleId, amt)], []);
            }));

        // Decomposed Fine-Grained Combinatorial Recipes (Discover, LowestHP, Retain/Sly, Guarded %ev_card Moves, N-Threshold Accumulators)
        list.Add(new("cur_sk_discover_pool", CardType.Skill, CardRarity.Uncommon, 0, 2, 2.6, 4,
            _ => true,
            c =>
            {
                var cand = new SsaValue(c.Fresh("disc_p"), SsaType.CardBag);
                var sel = new SsaValue(c.Fresh("disc_s"), SsaType.CardBag);
                var poolRoll = c.Rng.Next(4);
                var poolId = poolRoll switch
                {
                    0 => "colorless_pool",
                    1 when c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos || c.Rarity >= CardRarity.Rare => "other_character_pool",
                    2 => "any_power_pool",
                    _ => "current_character_pool"
                };
                var pred = poolId == "other_character_pool" && c.Rng.Next(2) == 0 ? "attack" : "any";
                var ops = new List<SsaOp>
                {
                    new SamplePoolOp(poolId, new IntExpr.Const(3, false), pred, cand),
                    new SelectFromBagOp(cand, new IntExpr.Const(1, false), sel)
                };
                if (c.Rng.Next(3) == 0 && c.BaseCost >= 1)
                    ops.Add(new ModifyCardOp(sel, CardModKind.SetCost, new IntExpr.Const(0, false), CardModLifetime.ThisTurn));
                else if (c.Rng.Next(3) == 0)
                    ops.Add(new ModifyCardOp(sel, c.Rng.Next(2) == 0 ? CardModKind.AddRetain : CardModKind.AddSly,
                        new IntExpr.Const(1, false), CardModLifetime.ThisTurn));
                ops.Add(new MoveCardsOp(sel, ZoneId.Hand));
                return new(ops, []);
            }));

        list.Add(new("cur_sk_draw_choose_3", CardType.Skill, CardRarity.Common, 0, 2, 2.2, 3,
            _ => true,
            c =>
            {
                var cand = new SsaValue(c.Fresh("dr3"), SsaType.CardBag);
                var sel = new SsaValue(c.Fresh("dr1"), SsaType.CardBag);
                var ops = new List<SsaOp>
                {
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 8)), DamageProps.Powered),
                    new SampleZoneOp(ZoneId.Draw, new IntExpr.Const(3, false), "any", cand),
                    new SelectFromBagOp(cand, new IntExpr.Const(1, false), sel)
                };
                if (c.Rng.Next(3) == 0)
                    ops.Add(new ModifyCardOp(sel, CardModKind.AddRetain, new IntExpr.Const(1, false), CardModLifetime.ThisTurn));
                ops.Add(new MoveCardsOp(sel, ZoneId.Hand, ExplicitSource: ZoneId.Draw));
                return new(ops, []);
            }));

        list.Add(new("cur_atk_lowest_hp_sniper", CardType.Attack, CardRarity.Common, 0, 2, 2.4, 3,
            _ => true,
            c =>
            {
                var ops = new List<SsaOp>
                {
                    new DealDamageOp(new TargetExpr.LowestHpEnemy(), new IntExpr.Const(c.Rng.Next(9, 15)), new IntExpr.Const(1), DamageProps.Powered)
                };
                var bonus = c.Rng.Next(3);
                if (bonus == 0)
                    ops.Add(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 7)), DamageProps.Powered));
                else if (bonus == 1)
                    ops.Add(new DrawCardsOp(new IntExpr.Const(1)));
                else if (c.HasPower("weak") || c.HasPower("vulnerable"))
                    ops.Add(new ModifyPowerOp(new TargetExpr.LowestHpEnemy(), c.HasPower("vulnerable") ? "vulnerable" : "weak", new IntExpr.Const(2)));
                return new(ops, []);
            }));

        list.Add(new("cur_sk_grant_keyword", CardType.Skill, CardRarity.Uncommon, 0, 2, 2.3, 3,
            c => c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos || c.IsChar("silent") || c.IsChar("necrobinder"),
            c =>
            {
                var sel = new SsaValue(c.Fresh("kw_s"), SsaType.CardBag);
                var kind = c.IsChar("silent") || (c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos && c.Rng.Next(2) == 0)
                    ? CardModKind.AddSly
                    : CardModKind.AddRetain;
                var pred = kind == CardModKind.AddSly ? "skill" : "any";
                var life = kind == CardModKind.AddRetain && c.Rng.Next(2) == 0 ? CardModLifetime.Combat : CardModLifetime.ThisTurn;
                return new([
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(5, 9)), DamageProps.Powered),
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1, false), pred, sel),
                    new ModifyCardOp(sel, kind, new IntExpr.Const(1, false), life)
                ], []);
            }));

        list.Add(new("cur_pwr_guard_card_return", CardType.Power, CardRarity.Uncommon, 1, 2, 2.0, 2,
            _ => true,
            c =>
            {
                var evCard = new SsaValue(c.Fresh("evc"), SsaType.CardRef);
                var chk = new SsaValue(c.Fresh("chk"), SsaType.Bool);
                var cur = new SsaValue(c.Fresh("ul"), SsaType.Int);
                var cond = new SsaValue(c.Fresh("cnd"), SsaType.Bool);
                var nxt = new SsaValue(c.Fresh("uln"), SsaType.Int);
                var pred = c.PickPredicateId(allowAny: false);
                var toDrawTop = c.Rng.Next(2) == 0;
                var innerOps = new List<SsaOp>
                {
                    new AddIntOp(new IntExpr.Var(cur), new IntExpr.Const(-1, false), nxt),
                    new WriteStateOp("uses_left", new IntExpr.Var(nxt)),
                    toDrawTop
                        ? new MoveCardsOp(evCard, ZoneId.Draw, ZoneId.Play, ZoneEdge.Top)
                        : new MoveCardsOp(evCard, ZoneId.Hand, ZoneId.Play)
                };
                var evBody = new SsaRegion([evCard],
                [
                    new CheckCardOp(evCard, pred, chk),
                    new IfOp(chk, SsaRegion.FromOps(
                        new ReadStateOp("uses_left", cur),
                        new CompareIntOp(new IntExpr.Var(cur), CompareOp.GreaterThan, new IntExpr.Const(0, false), cond),
                        new IfOp(cond, SsaRegion.FromOps(innerOps.ToArray()))))
                ]);
                return new([new OnEventOp("card_played", EventLifetime.Combat, evBody,
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots: [new PowerStateSlot("uses_left", SsaType.Int, new IntExpr.Const(1, false), ExposedAsAmount: true)])], []);
            }));

        list.Add(new("cur_pwr_threshold_accum", CardType.Power, CardRarity.Uncommon, 1, 2, 2.5, 2,
            c => c.IsChar("regent") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var cur = new SsaValue(c.Fresh("sp"), SsaType.Int);
                var evAmt = new SsaValue(c.Fresh("eva"), SsaType.Int);
                var sum = new SsaValue(c.Fresh("sum"), SsaType.Int);
                var trig = new SsaValue(c.Fresh("tr"), SsaType.Int);
                var used = new SsaValue(c.Fresh("usd"), SsaType.Int);
                var rem = new SsaValue(c.Fresh("rem"), SsaType.Int);
                var gain = new SsaValue(c.Fresh("gn"), SsaType.Int);
                var step = c.Rng.Next(3, 6);
                var useStar = c.IsChar("regent") && c.Rng.Next(2) == 0;
                var evId = useStar ? "star_gained_or_spent" : "energy_spent";
                SsaOp payoff = c.Rng.Next(4) switch
                {
                    0 => new GainResourceOp("energy", new IntExpr.Var(gain)),
                    1 => new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(5, 9)), DamageProps.Unpowered),
                    2 => new DealDamageOp(c.AllEnemies, new IntExpr.Const(c.Rng.Next(5, 9)), new IntExpr.Const(1, false), DamageProps.Unpowered),
                    _ => new DrawCardsOp(new IntExpr.Const(1))
                };
                var body = SsaRegion.FromOps(
                    new ReadStateOp("spent", cur),
                    new QueryStatOp(c.Player, "event_amount", evAmt),
                    new AddIntOp(new IntExpr.Var(cur), new IntExpr.Var(evAmt), sum),
                    new RatioScaleOp(sum, 1, step, trig, UpgradableMultiplier: false, UpgradableDivisor: false),
                    new RatioScaleOp(trig, step, 1, used, UpgradableMultiplier: false, UpgradableDivisor: false),
                    new SubIntOp(new IntExpr.Var(sum), new IntExpr.Var(used), rem),
                    new WriteStateOp("spent", new IntExpr.Var(rem)),
                    new ReadStateOp("amt", gain),
                    new RepeatOp(new IntExpr.Var(trig), SsaRegion.FromOps(payoff)));
                return new([new OnEventOp(evId, EventLifetime.Combat, body,
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots:
                    [
                        new PowerStateSlot("spent", SsaType.Int, new IntExpr.Const(0, false)),
                        new PowerStateSlot("amt", SsaType.Int, new IntExpr.Const(1, false), ExposedAsAmount: true)
                    ])], []);
            }));

        list.Add(new("cur_pwr_on_power_played", CardType.Power, CardRarity.Uncommon, 0, 2, 2.8, 2,
            c => c.IsChar("defect") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var evCard = new SsaValue(c.Fresh("pwc"), SsaType.CardRef);
                var chk = new SsaValue(c.Fresh("pwk"), SsaType.Bool);
                SsaOp[] payoffs = c.Rng.Next(4) switch
                {
                    0 => [new DrawCardsOp(new IntExpr.Const(2))],
                    1 => [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(8, 12)), DamageProps.Unpowered)],
                    2 => [new DealDamageOp(c.AllEnemies, new IntExpr.Const(c.Rng.Next(8, 12)), new IntExpr.Const(1, false), DamageProps.Unpowered)],
                    _ => [new GainResourceOp("energy", new IntExpr.Const(1)), new DrawCardsOp(new IntExpr.Const(1))]
                };
                return new([new OnEventOp("card_played", EventLifetime.Combat,
                    new SsaRegion([evCard], [
                        new CheckCardOp(evCard, "power", chk),
                        new IfOp(chk, SsaRegion.FromOps(payoffs))
                    ]))], []);
            }));

        // ── DECOMPOSED VANILLA CLASSIC COMBINATIONS (preserved curated recipes on orthogonal IR) ──
        list.Add(new("cur_atk_hp_loss", CardType.Attack, CardRarity.Uncommon, 0, 2, 1.4, 2,
            c => c.IsChar("necrobinder") || c.IsChar("silent") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var ops = new List<SsaOp>
                {
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 11)), new IntExpr.Const(1, false), DamageProps.Unblockable)
                };
                if (c.BaseCost >= 1 && c.Rng.Next(2) == 0)
                    ops.Add(new DrawCardsOp(new IntExpr.Const(1)));
                return new(ops, []);
            }));

        list.Add(new("cur_atk_omnislice", CardType.Attack, CardRarity.Uncommon, 0, 2, 1.5, 2,
            c => c.IsChar("colorless") || c.IsChar("fool") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                if (c.EnemyTarget is not TargetExpr.SelectedEnemy se) return null;
                var dealt = new SsaValue(c.Fresh("dealt"), SsaType.Int);
                var follow = SsaRegion.FromOps(new DealDamageOp(new TargetExpr.AllOtherEnemies(se.EnemyVar),
                    new IntExpr.Var(dealt), new IntExpr.Const(1, false), DamageProps.Unpowered));
                if (c.IsChar("fool"))
                    return new([ShootArrowCustomOpHandler.Create(c.EnemyTarget, c.Rng.Next(9, 13), followUp: follow, dealtResult: dealt)], []);
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(7, 11)), new IntExpr.Const(1, false), DamageProps.Powered, DealtResult: dealt),
                    new DealDamageOp(new TargetExpr.AllOtherEnemies(se.EnemyVar), new IntExpr.Var(dealt), new IntExpr.Const(1, false), DamageProps.Unpowered)
                ], []);
            }));

        list.Add(new("cur_atk_osty_hp_scale", CardType.Attack, CardRarity.Common, 1, 2, 2.2, 2,
            c => c.IsChar("necrobinder"),
            c =>
            {
                var st = new SsaValue(c.Fresh("ost"), SsaType.Int);
                var sum = new SsaValue(c.Fresh("osum"), SsaType.Int);
                var statId = c.Rarity >= CardRarity.Rare || c.Rng.Next(2) == 0 ? "osty_max_hp" : "osty_hp";
                return new([
                    new QueryStatOp(c.Player, statId, st),
                    new AddIntOp(new IntExpr.Const(c.Rng.Next(6, 11)), new IntExpr.Var(st), sum),
                    VanillaCatalogBuilder.VanillaOp("osty_damage", target: c.EnemyTarget, isDamage: true, amountExpr: new IntExpr.Var(sum))
                ], []);
            }));

        list.Add(new("cur_atk_doom_scaled", CardType.Attack, CardRarity.Rare, 1, 2, 1.5, 1,
            c => c.IsChar("necrobinder") && c.HasPower("doom"),
            c =>
            {
                var dv = new SsaValue(c.Fresh("dv"), SsaType.Int);
                return new([
                    new ModifyPowerOp(c.EnemyTarget, "doom", new IntExpr.Const(c.Rng.Next(5, 9))),
                    new QueryPowerOp(c.EnemyTarget, "doom", dv),
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Var(dv), new IntExpr.Const(1, false), DamageProps.Powered)
                ], []);
            }));

        list.Add(new("cur_sk_target_lose_str", CardType.Skill, CardRarity.Uncommon, 0, 2, 1.6, 2,
            c => c.IsChar("necrobinder") || c.IsChar("regent") || c.IsChar("silent") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var aoe = c.Rng.Next(2) == 0;
                var tgt = aoe ? c.AllEnemies : c.EnemyTarget;
                var ops = new List<SsaOp>
                {
                    new ModifyPowerOp(tgt, "strength", new IntExpr.Const(-c.Rng.Next(1, 3)))
                };
                if (c.BaseCost >= 1)
                    ops.Insert(0, new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(5, 9)), DamageProps.Powered));
                return new(ops, []);
            }));

        list.Add(new("cur_sk_defect_orb_evoke", CardType.Skill, CardRarity.Common, 1, 2, 2.2, 3,
            c => c.IsCharOrChaos("defect") && c.HasOrb(),
            c =>
            {
                var roll = c.Rng.Next(3);
                if (roll == 0)
                    return new([new ChannelOrbOp("random", new IntExpr.Const(c.Rng.Next(1, 3)))], []);
                if (roll == 1 && c.Rarity >= CardRarity.Rare)
                    return new([new EvokeOrbOp("all", new IntExpr.Const(2))], [], ForceExhaust: true);
                return new([new EvokeOrbOp("rightmost", new IntExpr.Const(c.Rng.Next(2, 4)))], []);
            }));

        list.Add(new("cur_sk_defect_orb_passive", CardType.Skill, CardRarity.Uncommon, 1, 2, 1.8, 2,
            c => c.IsCharOrChaos("defect") && c.HasOrb(),
            c =>
            {
                var orb = c.Rng.Next(2) == 0 ? "dark" : "lightning";
                return new([
                    new ChannelOrbOp(orb, new IntExpr.Const(1)),
                    new TriggerOrbPassiveOp(orb, new IntExpr.Const(1, false))
                ], []);
            }));

        list.Add(new("cur_sk_double_energy", CardType.Skill, CardRarity.Uncommon, 1, 2, 1.4, 1,
            c => c.IsChar("defect") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var cur = new SsaValue(c.Fresh("en"), SsaType.Int);
                return new([
                    new QueryResourceOp(c.Player, "energy", cur),
                    new GainResourceOp("energy", new IntExpr.Var(cur))
                ], [], ForceExhaust: true);
            }));

        list.Add(new("cur_sk_white_noise", CardType.Skill, CardRarity.Uncommon, 0, 2, 1.5, 2,
            c => c.IsChar("defect") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var bag = new SsaValue(c.Fresh("wn"), SsaType.CardBag);
                return new([
                    new SamplePoolOp("any_power_pool", new IntExpr.Const(1, false), "power", bag),
                    new ModifyCardOp(bag, CardModKind.SetCost, new IntExpr.Const(0, false), CardModLifetime.ThisTurn),
                    new MoveCardsOp(bag, ZoneId.Hand)
                ], [], ForceExhaust: true);
            }));

        list.Add(new("cur_atk_thrash_absorb", CardType.Attack, CardRarity.Rare, 1, 2, 1.5, 1,
            c => c.IsChar("ironclad") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var rnd = new SsaValue(c.Fresh("thr_r"), SsaType.CardBag);
                var exh = new SsaValue(c.Fresh("thr_e"), SsaType.CardBag);
                var item = new SsaValue(c.Fresh("thr_i"), SsaType.CardRef);
                var baseDmg = new SsaValue(c.Fresh("thr_d"), SsaType.Int);
                var selfRef = c.SelfRef;
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(4, 7)), new IntExpr.Const(2, false), DamageProps.Powered),
                    new SampleZoneOp(ZoneId.Hand, new IntExpr.Const(1, false), "attack", rnd),
                    new ExhaustCardsOp(rnd, exh),
                    new ForEachOp(exh, SsaRegion.WithParams([item],
                        new QueryStatOp(new TargetExpr.BoundCard(item), "base_damage", baseDmg),
                        new ModifyCardOp(selfRef, CardModKind.DamageDelta, new IntExpr.Var(baseDmg), CardModLifetime.Combat)))
                ], []);
            }));

        list.Add(new("cur_atk_uproar_random_draw", CardType.Attack, CardRarity.Common, 1, 2, 1.6, 2,
            c => c.IsChar("defect") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var bag = new SsaValue(c.Fresh("upr"), SsaType.CardBag);
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(5, 8)), new IntExpr.Const(2, false), DamageProps.Powered),
                    new SampleZoneOp(ZoneId.Draw, new IntExpr.Const(1, false), "attack", bag),
                    new AutoPlayOp(bag)
                ], []);
            }));

        list.Add(new("cur_atk_all_for_one", CardType.Attack, CardRarity.Rare, 2, 2, 1.5, 1,
            c => c.IsChar("defect") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var bag = new SsaValue(c.Fresh("afo"), SsaType.CardBag);
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(9, 13)), new IntExpr.Const(1, false), DamageProps.Powered),
                    new FilterZoneOp(ZoneId.Discard, "zero_cost", bag),
                    new MoveCardsOp(bag, ZoneId.Hand, ZoneId.Discard)
                ], []);
            }));

        list.Add(new("cur_sk_decisions_replay", CardType.Skill, CardRarity.Rare, 2, 3, 1.3, 1,
            c => c.IsChar("regent") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var sel = new SsaValue(c.Fresh("dec_s"), SsaType.CardBag);
                var times = c.Rng.Next(2, 4);
                return new([
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1, false), "skill", sel),
                    new RepeatOp(new IntExpr.Const(times, false), SsaRegion.FromOps(new AutoPlayOp(sel)))
                ], [], ForceExhaust: true);
            }));

        list.Add(new("cur_sk_fill_hand_positive", CardType.Skill, CardRarity.Rare, 1, 2, 1.4, 1,
            c => (c.IsChar("silent") && c.HasToken("shiv"))
                || (c.IsChar("necrobinder") && c.HasToken("soul"))
                || (c.IsChar("fool") && c.HasToken("the_shot"))
                || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var tokId = c.IsChar("silent") ? "shiv"
                    : c.IsChar("necrobinder") ? "soul"
                    : c.IsChar("fool") ? "the_shot"
                    : "shiv";
                var hs = new SsaValue(c.Fresh("fhp_n"), SsaType.Int);
                var bag = new SsaValue(c.Fresh("fhp_b"), SsaType.CardBag);
                return new([
                    new QueryStatOp(c.Player, "hand_space", hs),
                    new InstantiateTokenOp(tokId, null, false, new IntExpr.Var(hs), bag),
                    new MoveCardsOp(bag, ZoneId.Hand)
                ], [], ForceExhaust: true);
            }));

        list.Add(new("cur_sk_tarot_pool", CardType.Skill, CardRarity.Uncommon, 1, 2, 1.6, 2,
            c => c.IsChar("fool") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var bag = new SsaValue(c.Fresh("tar_b"), SsaType.CardBag);
                return new([
                    new SamplePoolOp("tarot_pool", new IntExpr.Const(c.Rng.Next(1, 3)), "any", bag),
                    new MoveCardsOp(bag, ZoneId.Hand)
                ], [], ForceExhaust: c.Rng.Next(2) == 0);
            }));

        list.Add(new("cur_sk_top_of_draw_autoplay", CardType.Skill, CardRarity.Rare, 1, 2, 1.4, 1,
            c => c.IsChar("regent") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var st = new SsaValue(c.Fresh("td_s"), SsaType.Int);
                var cond = new SsaValue(c.Fresh("td_c"), SsaType.Bool);
                var body = c.Rng.Next(2) == 0
                    ? new List<SsaOp> { new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(9, 13)), DamageProps.Powered) }
                    : new List<SsaOp> { new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(6, 9)), DamageProps.Powered), new DrawCardsOp(new IntExpr.Const(1)) };
                return new(body, [
                    new OnEventOp("turn_end", EventLifetime.WhileInZone, SsaRegion.FromOps(
                        new QueryStatOp(c.Player, "top_of_draw", st),
                        new CompareIntOp(new IntExpr.Var(st), CompareOp.GreaterThan, new IntExpr.Const(0, false), cond),
                        new IfOp(cond, SsaRegion.FromOps(new AutoPlayOp(c.SelfRef)))), RequiredSelfZone: ZoneId.Draw)
                ]);
            }));

        list.Add(new("cur_atk_exhaust_zone_autoplay", CardType.Attack, CardRarity.Rare, 2, 3, 1.4, 1,
            c => c.IsChar("ironclad") || c.IsChar("regent") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var isStart = c.IsChar("regent") || (c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos && c.Rng.Next(2) == 0);
                var evId = isStart ? "turn_start" : "turn_end";
                var tgt = isStart ? c.EnemyTarget : c.AllEnemies;
                return new([new DealDamageOp(tgt, new IntExpr.Const(c.Rng.Next(15, 21)), new IntExpr.Const(1, false), DamageProps.Powered)], [
                    new OnEventOp(evId, EventLifetime.WhileInZone, SsaRegion.FromOps(new AutoPlayOp(c.SelfRef)), RequiredSelfZone: ZoneId.Exhaust)
                ], ForceExhaust: isStart);
            }));

        list.Add(new("cur_sk_particle_wall_return", CardType.Skill, CardRarity.Uncommon, 1, 2, 1.5, 2,
            c => c.IsChar("regent") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c => new([
                new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(7, 11)), DamageProps.Powered),
                new MoveCardsOp(c.SelfRef, ZoneId.Hand, ZoneId.Play)
            ], [], ForbidExhaust: true)));

        list.Add(new("cur_sk_exhausted_shivs", CardType.Skill, CardRarity.Rare, 1, 2, 1.4, 1,
            c => c.IsChar("silent") && c.HasToken("shiv"),
            c =>
            {
                var bag = new SsaValue(c.Fresh("shv"), SsaType.CardBag);
                return new([
                    new FilterZoneOp(ZoneId.Exhaust, "shiv", bag),
                    new AutoPlayOp(bag, c.EnemyTarget)
                ], []);
            }));

        list.Add(new("cur_sk_nightmare_clone", CardType.Skill, CardRarity.Rare, 2, 3, 1.3, 1,
            c => c.IsChar("silent") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var sel = new SsaValue(c.Fresh("nms"), SsaType.CardBag);
                var toks = new SsaValue(c.Fresh("nmt"), SsaType.CardBag);
                return new([
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1, false), "any", sel),
                    new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                        new CloneCardOp(sel, new IntExpr.Const(3, false), toks),
                        new MoveCardsOp(toks, ZoneId.Hand),
                        new RemoveSelfPowerOp()), Algebra: PowerAlgebraKind.InstancedStateful)
                ], [], ForceExhaust: true);
            }));

        list.Add(new("cur_sk_osty_max_block", CardType.Skill, CardRarity.Rare, 1, 2, 1.4, 1,
            c => c.IsChar("necrobinder"),
            c =>
            {
                var alive = new SsaValue(c.Fresh("oa"), SsaType.Int);
                var omax = new SsaValue(c.Fresh("om"), SsaType.Int);
                var scaled = new SsaValue(c.Fresh("os"), SsaType.Int);
                var cond = new SsaValue(c.Fresh("oc"), SsaType.Bool);
                return new([
                    new QueryStatOp(c.Player, "osty_alive", alive),
                    new CompareIntOp(new IntExpr.Var(alive), CompareOp.GreaterThan, new IntExpr.Const(0, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(
                        VanillaCatalogBuilder.VanillaOp("kill_osty"),
                        new QueryStatOp(c.Player, "osty_max_hp", omax),
                        new RatioScaleOp(omax, 3, 1, scaled, UpgradableMultiplier: false, UpgradableDivisor: false),
                        new GainBlockOp(c.Player, new IntExpr.Var(scaled), DamageProps.Powered)))
                ], [], ForceRetain: true);
            }));

        list.Add(new("cur_sk_transfigure_replay", CardType.Skill, CardRarity.Rare, 1, 2, 1.5, 2,
            c => c.IsChar("necrobinder") || c.IsChar("colorless") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                if (c.Rng.Next(2) == 0)
                {
                    var bag = new SsaValue(c.Fresh("hgr"), SsaType.CardBag);
                    return new([
                        new SampleZoneOp(ZoneId.Draw, new IntExpr.Const(1, false), "no_replay", bag),
                        new ModifyCardOp(bag, CardModKind.AddReplay, new IntExpr.Const(2), CardModLifetime.Combat)
                    ], []);
                }
                var sel = new SsaValue(c.Fresh("trs"), SsaType.CardBag);
                return new([
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1, false), "any", sel),
                    new ModifyCardOp(sel, CardModKind.AddReplay, new IntExpr.Const(1, false), CardModLifetime.Combat),
                    new ModifyCardOp(sel, CardModKind.CostDelta, new IntExpr.Const(1, false), CardModLifetime.Combat)
                ], [], ForceExhaust: true);
            }));

        list.Add(new("cur_sk_eidolon_play", CardType.Skill, CardRarity.Rare, 2, 2, 1.2, 1,
            c => c.IsChar("necrobinder") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var bag = new SsaValue(c.Fresh("eid"), SsaType.CardBag);
                return new([
                    new FilterZoneOp(ZoneId.Exhaust, "ethereal", bag),
                    new AutoPlayOp(bag)
                ], [], ForceExhaust: true);
            }));

        list.Add(new("cur_sk_jackpot_zero_cost", CardType.Skill, CardRarity.Rare, 2, 3, 1.3, 1,
            c => c.IsChar("colorless") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var bag = new SsaValue(c.Fresh("jp"), SsaType.CardBag);
                return new([
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(10, 15)), DamageProps.Powered),
                    new SamplePoolOp("current_character_pool", new IntExpr.Const(2), "zero_cost", bag),
                    new MoveCardsOp(bag, ZoneId.Hand)
                ], []);
            }));

        list.Add(new("cur_sk_retain_hand", CardType.Skill, CardRarity.Uncommon, 1, 2, 1.6, 2,
            c => c.IsChar("silent") || c.IsChar("regent") || c.IsChar("colorless") || c.IsChar("fool"),
            c =>
            {
                var ops = new List<SsaOp>
                {
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(8, 13)), DamageProps.Powered),
                    new ApplyRuleOp("retain_hand_this_turn")
                };
                if (c.Rng.Next(2) == 0 && c.HasPower("energy_next_turn"))
                    ops.Add(new ModifyPowerOp(c.Player, "energy_next_turn", new IntExpr.Const(1)));
                return new(ops, []);
            }));

        list.Add(new("cur_pwr_entropy_transform", CardType.Power, CardRarity.Rare, 1, 2, 1.3, 1,
            c => c.IsChar("colorless") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var sel = new SsaValue(c.Fresh("ens"), SsaType.CardBag);
                var rnd = new SsaValue(c.Fresh("enr"), SsaType.CardBag);
                return new([
                    new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                        new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1, false), "any", sel),
                        new SamplePoolOp("current_character_pool", new IntExpr.Const(1, false), "any", rnd),
                        new TransformCardsOp(sel, "", TargetCardOrBag: rnd)), Algebra: PowerAlgebraKind.AdditiveGroup)
                ], []);
            }));

        list.Add(new("cur_pwr_mayhem_power", CardType.Power, CardRarity.Rare, 2, 3, 1.3, 1,
            c => c.IsChar("colorless") || c.Tracker.FreedomMode == SynthesisFreedomMode.FreeChaos,
            c =>
            {
                var bag = new SsaValue(c.Fresh("mh"), SsaType.CardBag);
                return new([
                    new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                        new PeekZoneOp(ZoneId.Draw, ZoneEdge.Top, new IntExpr.Const(1, false), bag),
                        new AutoPlayOp(bag)), Algebra: PowerAlgebraKind.AdditiveGroup)
                ], []);
            }));

        list.Add(new("cur_pwr_defect_evoke_loop", CardType.Power, CardRarity.Uncommon, 1, 2, 1.8, 2,
            c => c.IsCharOrChaos("defect") && c.HasOrb(),
            c => c.Rng.Next(2) == 0
                ? new([new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new TriggerOrbPassiveOp("rightmost", new IntExpr.Const(1, false))), Algebra: PowerAlgebraKind.AdditiveGroup)], [])
                : new([new OnEventOp("turn_end", EventLifetime.Combat, SsaRegion.FromOps(
                    new EvokeOrbOp("leftmost", new IntExpr.Const(1, false))), Algebra: PowerAlgebraKind.AdditiveGroup)], [])));

        list.Add(new("cur_pwr_fool_melody", CardType.Power, CardRarity.Uncommon, 1, 2, 2.2, 3,
            c => c.IsCharOrChaos("fool"),
            c => c.Rng.Next(2) == 0
                ? new([new OnEventOp("all_melodies_collected", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(10, 14)), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup)], [])
                : new([new OnEventOp("melody_gained", EventLifetime.Combat, SsaRegion.FromOps(
                    new DrawCardsOp(new IntExpr.Const(1, false))), Algebra: PowerAlgebraKind.InstancedStateful)], [])));

        return list;
    }

    private static List<SsaOp> BuildCuratedEventPayload(SsaSynthesisContext c, EventDescriptor ev)
    {
        var evActorParam = ev.PayloadParameters.FirstOrDefault(p => p.Type == SsaType.Actor);
        var targetExpr = ev.ImplicitTargetIsEventActor && evActorParam is not null
            ? (TargetExpr)new TargetExpr.BoundActor(evActorParam)
            : c.AllEnemies;

        if (ev.Id is "attack_unblocked_damage" or "attack_damages_enemy" or "debuff_applied")
        {
            if (ev.Id is "attack_unblocked_damage" or "attack_damages_enemy" && c.Rng.Next(3) == 0)
            {
                var evAmt = new SsaValue(c.Fresh("eva"), SsaType.Int);
                if (c.HasPower("doom") || c.HasPower("poison"))
                {
                    return
                    [
                        new QueryStatOp(c.Player, "event_amount", evAmt),
                        new ModifyPowerOp(targetExpr, c.HasPower("doom") ? "doom" : "poison", new IntExpr.Var(evAmt))
                    ];
                }
                return
                [
                    new QueryStatOp(c.Player, "event_amount", evAmt),
                    new GainBlockOp(c.Player, new IntExpr.Var(evAmt), DamageProps.Unpowered)
                ];
            }
            if (c.HasPower("poison") || c.HasPower("doom") || c.HasPower("weak") || c.HasPower("vulnerable"))
                return [new ModifyPowerOp(targetExpr, c.PickDebuffId(), new IntExpr.Const(c.Rng.Next(1, 3)))];
            return [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Unpowered)];
        }
        if (ev.Id == "lightning_evoked")
        {
            return c.Rng.Next(2) == 0
                ? [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Unpowered)]
                : [new DealDamageOp(targetExpr, new IntExpr.Const(c.Rng.Next(3, 6)), new IntExpr.Const(1), DamageProps.Unpowered)];
        }
        if (ev.Id is "status_generated" or "status_drawn_first")
        {
            if (c.HasOrb() && c.Rng.Next(2) == 0)
                return [new ChannelOrbOp(c.Rng.Next(2) == 0 ? "random" : c.PickOrbId(), new IntExpr.Const(1))];
            return [new DrawCardsOp(new IntExpr.Const(1))];
        }
        if (ev.Id == "osty_hits_enemy")
        {
            return c.Rng.Next(2) == 0
                ? [new GainResourceOp("osty_summon", new IntExpr.Const(c.Rng.Next(2, 5)))]
                : [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Unpowered)];
        }
        if (ev.Id is "melody_gained" or "melody_wah_gained" or "melody_cho_gained" or "melody_ki_gained")
        {
            return c.Rng.Next(3) switch
            {
                0 => [new DrawCardsOp(new IntExpr.Const(1, false))],
                1 => [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Unpowered)],
                _ => [new ModifyPowerOp(c.Player, c.Rng.Next(2) == 0 ? "aim" : "stretch", new IntExpr.Const(c.Rng.Next(4, 7)))]
            };
        }
        if (ev.Id is "first_arrow_dislodged" or "enemy_impaled")
        {
            return c.Rng.Next(3) switch
            {
                0 => [new GainResourceOp("energy", new IntExpr.Const(1, false))],
                1 => [new DrawCardsOp(new IntExpr.Const(c.Rng.Next(1, 3)))],
                _ => [new ModifyPowerOp(c.Player, c.Rng.Next(2) == 0 ? "aim" : "stretch", new IntExpr.Const(c.Rng.Next(4, 8)))]
            };
        }
        if (ev.Id == "all_melodies_collected")
        {
            return c.Rng.Next(3) switch
            {
                0 => [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(9, 14)), DamageProps.Unpowered)],
                1 => [new GainResourceOp("energy", new IntExpr.Const(c.Rng.Next(1, 3)))],
                _ => [new DrawCardsOp(new IntExpr.Const(c.Rng.Next(2, 4)))]
            };
        }
        if (ev.Id is "soul_played" or "ethereal_drawn" or "ethereal_played" or "doom_applied" or "osty_loses_hp" or "creature_dies")
        {
            if (ev.Id != "doom_applied" && c.HasPower("doom") && c.Rng.Next(2) == 0)
                return [new ModifyPowerOp(c.AllEnemies, "doom", new IntExpr.Const(c.Rng.Next(5, 9)))];
            return c.Rng.Next(2) == 0
                ? [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Unpowered)]
                : [new DealDamageOp(c.AllEnemies, new IntExpr.Const(c.Rng.Next(3, 6)), new IntExpr.Const(1), DamageProps.Unpowered)];
        }
        if (ev.Id is "energy_spent" or "draw_pile_shuffled")
        {
            return c.Rng.Next(2) == 0
                ? [new DrawCardsOp(new IntExpr.Const(1))]
                : [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(2, 5)), DamageProps.Unpowered)];
        }
        if (ev.Id == "turn_start")
        {
            if (c.IsChar("ironclad") && c.Rng.Next(3) == 0)
                return [new SpendResourceOp("hp", new IntExpr.Const(1, false)), new DrawCardsOp(new IntExpr.Const(1))];
            if (c.IsChar("silent") && c.Rng.Next(2) == 0)
                return [new ModifyPowerOp(c.AllEnemies, "poison", new IntExpr.Const(c.Rng.Next(2, 4)))];
            if (c.IsChar("defect") && c.HasOrb() && c.Rng.Next(2) == 0)
                return [new ChannelOrbOp(c.PickOrbId(), new IntExpr.Const(1))];
            if (c.HasOngoingPowerBuff())
                return [new ModifyPowerOp(c.Player, c.PickOngoingPowerBuffId(), new IntExpr.Const(1))];
            return [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Unpowered)];
        }
        if (ev.Id == "card_exhausted")
        {
            return c.Rng.Next(2) == 0
                ? [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Unpowered)]
                : [new DrawCardsOp(new IntExpr.Const(1))];
        }
        if (ev.Id == "owner_hp_lost_during_turn")
        {
            return c.Rng.Next(2) == 0
                ? [new ModifyPowerOp(c.Player, "strength", new IntExpr.Const(1))]
                : [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(3, 6)), DamageProps.Unpowered)];
        }
        if (ev.Id == "card_discarded")
        {
            return c.Rng.Next(2) == 0
                ? [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(2, 5)), DamageProps.Unpowered)]
                : [new DealDamageOp(c.AllEnemies, new IntExpr.Const(c.Rng.Next(2, 5)), new IntExpr.Const(1), DamageProps.Unpowered)];
        }
        return c.Rng.Next(3) switch
        {
            0 => [new DealDamageOp(c.AllEnemies, new IntExpr.Const(c.Rng.Next(2, 6)), new IntExpr.Const(1), DamageProps.Unpowered)],
            1 => [new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(2, 5)), DamageProps.Unpowered)],
            _ => [new ModifyPowerOp(c.AllEnemies, c.PickDebuffId(), new IntExpr.Const(1))]
        };
    }

    private static OnEventOp? BuildCuratedEventTriggerOp(SsaSynthesisContext c)
    {
        var evs = c.Registry.GetAllowedEvents(c.QueryCharId)
            .Where(e => e.AllowInRandomEventSlot && c.Tracker.EventSlotWeight(e.Id) > 0)
            .ToArray();
        if (evs.Length == 0) return null;
        var evDesc = c.PickWeighted(evs, e => c.Tracker.EventSlotWeight(e.Id));
        var payload = BuildCuratedEventPayload(c, evDesc);
        if (evDesc.Id is "card_played" or "card_drawn"
            && evDesc.PayloadParameters.FirstOrDefault(p => p.Type == SsaType.CardRef) is { } cp
            && c.Rng.Next(2) == 0)
        {
            var chk = new SsaValue(c.Fresh("chk"), SsaType.Bool);
            var pred = c.PickPredicateId(allowAny: false);
            if (evDesc.Id == "card_drawn" && pred == "power")
                return new OnEventOp(evDesc.Id, EventLifetime.Combat, new SsaRegion(evDesc.PayloadParameters, payload),
                    Algebra: PowerAlgebraKind.InstancedStateful);
            return new OnEventOp(evDesc.Id, EventLifetime.Combat, new SsaRegion(evDesc.PayloadParameters, [
                new CheckCardOp(cp, pred, chk),
                new IfOp(chk, SsaRegion.FromOps(payload.ToArray()))
            ]), Algebra: PowerAlgebraKind.InstancedStateful);
        }
        return new OnEventOp(evDesc.Id, EventLifetime.Combat, new SsaRegion(evDesc.PayloadParameters, payload),
            Algebra: PowerAlgebraKind.InstancedStateful);
    }
}
