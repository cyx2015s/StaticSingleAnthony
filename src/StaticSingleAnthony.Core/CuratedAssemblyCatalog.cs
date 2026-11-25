using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

internal sealed record SynthesisBlueprint(
    List<SsaOp> Body,
    List<SsaOp> Passives,
    bool ForceUnplayable = false,
    bool ForceExhaust = false,
    bool ForbidExhaust = false,
    bool ForbidRetain = false,
    string? CuratedId = null);

internal sealed class PoolVarietyState
{
    public int BareDamageCount;
    public int BareBlockCount;
    public int StatefulGrowingPowerCount;
    public int InfiniteCostRuleCount;
    public int RetainBlockRuleCount;
    public int TurnCardMultCount;
    public int DamageMultRuleCount;
    public Dictionary<string, int> SingleEventPowerCounts { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> CuratedIdCounts { get; } = new(StringComparer.Ordinal);
}

internal sealed class SsaSynthesisContext(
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
    Func<string, string> fresh)
{
    public SsaExtensionRegistry Registry => registry;
    public SsaFrequencyTracker Tracker => tracker;
    public Random Rng => rng;
    public string? CharacterId => characterId;
    public CardRarity Rarity => rarity;
    public CardType CardType => cardType;
    public int BaseCost => baseCost;
    public TargetExpr Player => player;
    public TargetExpr AllEnemies => allEnemies;
    public TargetExpr EnemyTarget => enemyTarget;
    public SsaValue SelfRef => env.First(v => v.Name == "%self");
    public string Fresh(string prefix) => fresh(prefix);

    public bool IsChar(string id) => string.Equals(characterId, id, StringComparison.OrdinalIgnoreCase);

    public bool HasPower(string powerId) =>
        registry.GetAllowedPowers(characterId).Any(p => p.Id == powerId && tracker.PowerSlotWeight(p) > 0.0);

    public bool HasToken(string tokenId) =>
        registry.GetAllowedTokens(characterId).Any(t => t.Id == tokenId && tracker.TokenSlotWeight(t.Id) > 0.0);

    public bool HasResource(string resourceId) =>
        registry.GetAllowedResources(characterId).Any(r => r.Id == resourceId && tracker.ResourceSlotWeight(r) > 0.0);

    public bool HasCounter(string counterId) =>
        registry.GetAllowedCounters(characterId).Any(c => c.Id == counterId && tracker.CounterSlotWeight(c) > 0.0);

    public bool HasOrb() => registry.GetAllowedOrbs(characterId).Any(o => tracker.OrbSlotWeight(o) > 0.0);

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
        var allowed = registry.GetAllowedPowers(characterId)
            .Where(p => p.IsDebuff && p.Algebra == PowerAlgebraKind.AdditiveGroup && p.Id != "strength_loss_this_turn" && tracker.PowerSlotWeight(p) > 0.0)
            .ToArray();
        var match = allowed.Where(p => preferred.Length == 0 || preferred.Contains(p.Id)).ToArray();
        if (match.Length > 0) return PickWeighted(match, p => tracker.PowerSlotWeight(p)).Id;
        return allowed.Length > 0 ? PickWeighted(allowed, p => tracker.PowerSlotWeight(p)).Id : "vulnerable";
    }

    public string PickBuffId(params string[] preferred)
    {
        var allowed = registry.GetAllowedPowers(characterId)
            .Where(p => !p.IsDebuff && p.Id is not ("strength_this_turn" or "strength_gain") && tracker.PowerSlotWeight(p) > 0.0)
            .ToArray();
        var match = allowed.Where(p => preferred.Length == 0 || preferred.Contains(p.Id)).ToArray();
        if (match.Length > 0) return PickWeighted(match, p => tracker.PowerSlotWeight(p)).Id;
        return allowed.Length > 0 ? PickWeighted(allowed, p => tracker.PowerSlotWeight(p)).Id : "strength";
    }

    public string PickOrbId()
    {
        var orbs = registry.GetAllowedOrbs(characterId).Where(o => tracker.OrbSlotWeight(o) > 0.0).ToArray();
        return orbs.Length > 0 ? PickWeighted(orbs, o => tracker.OrbSlotWeight(o)).Id : "lightning";
    }

    public string PickPositiveTokenId()
    {
        var toks = registry.GetAllowedTokens(characterId, randomSlotOnly: true)
            .Where(t => t.BaseValue > 0 && t.Category != DerivedCardCategory.Status && tracker.TokenSlotWeight(t.Id) > 0.0)
            .ToArray();
        return toks.Length > 0 ? PickWeighted(toks, t => tracker.TokenSlotWeight(t.Id)).Id : "shiv";
    }

    public TokenDescriptor? PickStatusToken()
    {
        var statuses = registry.GetAllowedTokens(characterId, DerivedCardCategory.Status)
            .Where(t => tracker.TokenSlotWeight(t.Id) > 0.0)
            .ToArray();
        return statuses.Length > 0 ? PickWeighted(statuses, t => tracker.TokenSlotWeight(t.Id)) : null;
    }

    public string PickPredicateId(bool allowAny = false)
    {
        var preds = registry.GetAllowedPredicates(characterId)
            .Where(p => (allowAny || p.Id is not ("any" or "non_attack" or "status")) && tracker.PredicateSlotWeight(p) > 0.0)
            .ToArray();
        return preds.Length > 0 ? PickWeighted(preds, p => tracker.PredicateSlotWeight(p)).Id : "attack";
    }
}

/// <summary>
/// Curated, pre-assembled compound card archetypes anchored to vanilla STS2 card idioms.
/// Used in VanillaCurated mode (default) so cards assemble from reviewed cohesive semantic units
/// that lower directly into SSA IR instead of arbitrary FreeChaos recombination.
/// </summary>
internal static class CuratedAssemblyCatalog
{
    internal sealed record CuratedRecipe(
        string Id,
        CardType Type,
        CardRarity MinRarity,
        int MinCost,
        int MaxCost,
        double BaseWeight,
        int MaxPerPool,
        Func<SsaSynthesisContext, bool> Eligible,
        Func<SsaSynthesisContext, SynthesisBlueprint?> Lower);

    private static readonly IReadOnlyList<CuratedRecipe> Recipes = BuildRecipes();

    public static SynthesisBlueprint? TryBuild(SsaSynthesisContext ctx, PoolVarietyState variety, bool relaxCaps = false)
    {
        var candidates = Recipes
            .Where(r => r.Type == ctx.CardType
                && ctx.Rarity >= r.MinRarity
                && ctx.BaseCost >= r.MinCost && ctx.BaseCost <= r.MaxCost
                && (relaxCaps || variety.CuratedIdCounts.GetValueOrDefault(r.Id) < r.MaxPerPool)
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

        // ── ATTACK CURATED ARCHETYPES ────────────────────────────────────────────────
        list.Add(new("cur_atk_heavy_or_aoe", CardType.Attack, CardRarity.Common, 0, 3, 2.2, 4,
            _ => true,
            c =>
            {
                var tgt = c.Rng.Next(3) == 0 ? c.AllEnemies : c.EnemyTarget;
                var hits = c.BaseCost >= 1 && c.Rng.Next(4) == 0 ? c.Rng.Next(2, 4) : 1;
                return new([new DealDamageOp(tgt, new IntExpr.Const(c.Rng.Next(6, 12)), new IntExpr.Const(hits), DamageProps.Powered)], []);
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
                var amt = deb == "doom" ? c.Rng.Next(4, 9) : c.Rng.Next(1, 3);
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
            c => c.IsChar("ironclad") || c.IsChar("silent") || c.IsChar("fool"),
            c =>
            {
                var cp = new SsaValue(c.Fresh("cp"), SsaType.CardBag);
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 9)), new IntExpr.Const(1), DamageProps.Powered),
                    new CloneCardOp(c.SelfRef, new IntExpr.Const(1, false), cp),
                    new MoveCardsOp(cp, ZoneId.Discard)
                ], []);
            }));

        list.Add(new("cur_atk_headbutt_top", CardType.Attack, CardRarity.Common, 1, 2, 1.5, 2,
            c => c.IsChar("ironclad") || c.IsChar("colorless") || c.IsChar("defect"),
            c =>
            {
                var sel = new SsaValue(c.Fresh("hb"), SsaType.CardBag);
                return new([
                    new DealDamageOp(c.Rng.Next(3) == 0 ? c.AllEnemies : c.EnemyTarget, new IntExpr.Const(c.Rng.Next(7, 11)), new IntExpr.Const(1), DamageProps.Powered),
                    new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, new IntExpr.Const(1), "any", sel),
                    new MoveCardsOp(sel, ZoneId.Draw, ExplicitSource: ZoneId.Discard)
                ], []);
            }));

        list.Add(new("cur_atk_rampage_grow", CardType.Attack, CardRarity.Uncommon, 1, 2, 1.3, 2,
            _ => true,
            c => new([
                new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(7, 11)), new IntExpr.Const(1), DamageProps.Powered),
                new ModifyCardOp(c.SelfRef, CardModKind.DamageDelta, new IntExpr.Const(c.Rng.Next(4, 7)), CardModLifetime.Combat)
            ], [], ForbidExhaust: true)));

        list.Add(new("cur_atk_hp_cost", CardType.Attack, CardRarity.Common, 0, 2, 2.2, 4,
            c => c.IsChar("ironclad") || (c.IsChar("necrobinder") && c.Rarity >= CardRarity.Uncommon),
            c => new([
                new SpendResourceOp("hp", new IntExpr.Const(c.Rng.Next(2, 4))),
                new DealDamageOp(c.Rng.Next(3) == 0 ? c.AllEnemies : c.EnemyTarget, new IntExpr.Const(c.Rng.Next(12, 18)), new IntExpr.Const(1), DamageProps.Powered)
            ], [])));

        list.Add(new("cur_atk_status_downside", CardType.Attack, CardRarity.Common, 0, 2, 2.0, 4,
            c => c.PickStatusToken() is not null && !c.IsChar("ironclad"),
            c =>
            {
                var st = c.PickStatusToken()!;
                var bag = new SsaValue(c.Fresh("st"), SsaType.CardBag);
                var hits = c.Rng.Next(3) == 0 ? 3 : 1;
                return new([
                    new DealDamageOp(hits > 1 ? c.EnemyTarget : (c.Rng.Next(2) == 0 ? c.AllEnemies : c.EnemyTarget),
                        new IntExpr.Const(hits > 1 ? 4 : c.Rng.Next(10, 16)), new IntExpr.Const(hits), DamageProps.Powered),
                    new InstantiateTokenOp(st.Id, null, Upgraded: false, new IntExpr.Const(1, false), bag),
                    new MoveCardsOp(bag, st.Id is "sadness" or "debris" ? ZoneId.Hand : ZoneId.Discard)
                ], []);
            }));

        list.Add(new("cur_atk_fool_shoot", CardType.Attack, CardRarity.Common, 0, 2, 4.8, 7,
            c => c.IsChar("fool"),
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

        list.Add(new("cur_atk_discard_draw", CardType.Attack, CardRarity.Common, 0, 2, 2.0, 4,
            c => c.IsChar("silent") || c.IsChar("fool"),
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
                    new MoveCardsOp(bag, ZoneId.Hand)
                ], []);
            }));

        list.Add(new("cur_atk_channel_orb", CardType.Attack, CardRarity.Common, 0, 2, 3.2, 6,
            c => c.IsChar("defect") && c.HasOrb(),
            c => new([
                new DealDamageOp(c.Rng.Next(3) == 0 ? c.AllEnemies : c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 10)), new IntExpr.Const(1), DamageProps.Powered),
                new ChannelOrbOp(c.PickOrbId(), new IntExpr.Const(c.BaseCost >= 2 ? 2 : 1))
            ], [])));

        list.Add(new("cur_atk_osty_or_forge", CardType.Attack, CardRarity.Common, 0, 2, 2.8, 5,
            c => c.IsChar("necrobinder") || c.IsChar("regent"),
            c =>
            {
                var resId = c.IsChar("necrobinder") ? "osty_summon" : (c.Rng.Next(2) == 0 ? "forge" : "star");
                var amt = resId is "osty_summon" or "forge" ? c.Rng.Next(4, 8) : c.Rng.Next(1, 3);
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 10)), new IntExpr.Const(1), DamageProps.Powered),
                    new GainResourceOp(resId, new IntExpr.Const(amt))
                ], []);
            }));

        list.Add(new("cur_atk_self_cost_reduce", CardType.Attack, CardRarity.Uncommon, 2, 4, 1.6, 2,
            c => c.IsChar("silent") || c.IsChar("fool") || c.IsChar("ironclad"),
            c =>
            {
                var evC = new SsaValue(c.Fresh("evc"), SsaType.CardRef);
                var chk = new SsaValue(c.Fresh("chk"), SsaType.Bool);
                var ev = c.IsChar("silent") && c.Rng.Next(2) == 0 ? "card_discarded" : "card_played";
                var pred = c.PickPredicateId(allowAny: false);
                return new(
                    [new DealDamageOp(c.Rng.Next(2) == 0 ? c.AllEnemies : c.EnemyTarget, new IntExpr.Const(c.Rng.Next(12, 18)), new IntExpr.Const(1), DamageProps.Powered)],
                    [new OnEventOp(ev, EventLifetime.WhileInZone, new SsaRegion([evC], [
                        new CheckCardOp(evC, pred, chk),
                        new IfOp(chk, SsaRegion.FromOps(new ModifyCardOp(c.SelfRef, CardModKind.CostDelta, new IntExpr.Const(-1, false), CardModLifetime.Combat)))
                    ]), RequiredSelfZone: ZoneId.Hand)],
                    ForbidExhaust: true);
            }));

        list.Add(new("cur_atk_fatal_reward", CardType.Attack, CardRarity.Uncommon, 1, 2, 1.7, 2,
            _ => true,
            c =>
            {
                var kills = new SsaValue(c.Fresh("kills"), SsaType.Int);
                var killed = new SsaValue(c.Fresh("fatal"), SsaType.Bool);
                List<SsaOp> reward = (c.IsChar("colorless") || (c.IsChar("regent") && c.Rng.Next(2) == 0))
                    ? [new GainResourceOp("gold", new IntExpr.Const(20))]
                    : c.IsChar("ironclad") && c.Rarity >= CardRarity.Rare
                        ? [new GainResourceOp("max_hp", new IntExpr.Const(3))]
                        : c.IsChar("defect") || c.Rng.Next(2) == 0
                            ? [new GainResourceOp("energy", new IntExpr.Const(2)), new DrawCardsOp(new IntExpr.Const(1))]
                            : [new ModifyPowerOp(c.Player, "strength", new IntExpr.Const(2))];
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
            c => c.IsChar("ironclad") || c.IsChar("defect"),
            c =>
            {
                var blk = new SsaValue(c.Fresh("blk"), SsaType.Int);
                return new([
                    new QueryStatOp(c.Player, "block", blk),
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Var(blk), new IntExpr.Const(1), DamageProps.Powered)
                ], []);
            }));

        list.Add(new("cur_atk_counter_hits", CardType.Attack, CardRarity.Uncommon, 0, 2, 2.0, 3,
            c => c.Registry.GetAllowedCounters(c.CharacterId).Any(ct => c.Tracker.CounterSlotWeight(ct) > 0),
            c =>
            {
                var ctrs = c.Registry.GetAllowedCounters(c.CharacterId).Where(ct => c.Tracker.CounterSlotWeight(ct) > 0).ToArray();
                var ctr = c.PickWeighted(ctrs, ct => c.Tracker.CounterSlotWeight(ct));
                var cv = new SsaValue(c.Fresh("cv"), SsaType.Int);
                if (c.Rng.Next(2) == 0)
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
            c => c.IsChar("defect") || c.IsChar("silent") || c.IsChar("ironclad") || c.IsChar("necrobinder"),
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
                    var deb = c.PickDebuffId("poison", "vulnerable", "weak", "doom");
                    var pv = new SsaValue(c.Fresh("pv"), SsaType.Int);
                    var ops = new List<SsaOp>
                    {
                        new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 10)), new IntExpr.Const(1), DamageProps.Powered),
                        new QueryPowerOp(c.EnemyTarget, deb, pv),
                        new CompareIntOp(new IntExpr.Var(pv), CompareOp.GreaterThan, new IntExpr.Const(0, false), cond),
                        new IfOp(cond, SsaRegion.FromOps(
                            c.Rng.Next(2) == 0
                                ? new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(5, 9)), new IntExpr.Const(1), DamageProps.Powered)
                                : new GainResourceOp("energy", new IntExpr.Const(1))))
                    };
                    return new(ops, []);
                }
                return new([
                    new DealDamageOp(c.EnemyTarget, new IntExpr.Const(c.Rng.Next(6, 10)), new IntExpr.Const(1), DamageProps.Powered),
                    condSetup,
                    new IfOp(cond, SsaRegion.FromOps(new ChannelOrbOp(c.PickOrbId(), new IntExpr.Const(1))))
                ], []);
            }));

        list.Add(new("cur_atk_gold_ratio", CardType.Attack, CardRarity.Uncommon, 0, 2, 1.8, 2,
            c => c.HasResource("gold"),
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
            c => c.Tracker.ActionWeight("draw") > 0,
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
                var amt = deb == "doom" ? c.Rng.Next(5, 10) : c.Rng.Next(1, 4);
                var ops = new List<SsaOp> { new ModifyPowerOp(tgt, deb, new IntExpr.Const(amt)) };
                if (c.Rng.Next(2) == 0)
                    ops.Add(new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 8)), DamageProps.Powered));
                return new(ops, []);
            }));

        list.Add(new("cur_sk_armaments_upgrade", CardType.Skill, CardRarity.Common, 0, 2, 1.4, 2,
            _ => true,
            c =>
            {
                var sel = new SsaValue(c.Fresh("up"), SsaType.CardBag);
                return new([
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 8)), DamageProps.Powered),
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", sel),
                    new UpgradeCardsOp(sel)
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
            c => c.IsChar("ironclad") || (c.IsChar("necrobinder") && c.Rarity >= CardRarity.Rare),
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
            c => c.IsChar("silent") || c.IsChar("fool"),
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
            c => c.IsChar("silent") || c.IsChar("fool"),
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
            c => c.IsChar("defect") && c.HasOrb(),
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
            c => c.PickStatusToken() is not null && !c.IsChar("ironclad"),
            c =>
            {
                var st = c.PickStatusToken()!;
                var bag = new SsaValue(c.Fresh("st"), SsaType.CardBag);
                var payload = c.Rng.Next(2) == 0
                    ? (SsaOp)new GainResourceOp("energy", new IntExpr.Const(2))
                    : new DrawCardsOp(new IntExpr.Const(2));
                return new([
                    payload,
                    new InstantiateTokenOp(st.Id, null, false, new IntExpr.Const(1, false), bag),
                    new MoveCardsOp(bag, st.Id is "sadness" or "debris" ? ZoneId.Hand : ZoneId.Discard)
                ], []);
            }));

        list.Add(new("cur_sk_regent_fill_hand", CardType.Skill, CardRarity.Uncommon, 0, 1, 2.2, 2,
            c => c.IsChar("regent"),
            c =>
            {
                var hs = new SsaValue(c.Fresh("hs"), SsaType.Int);
                var bag = new SsaValue(c.Fresh("fh"), SsaType.CardBag);
                var tokId = "debris";
                if (c.Rng.Next(7) == 0)
                {
                    var easterEggs = c.Registry.Tokens.Values
                        .Where(t => t.Category is DerivedCardCategory.Status or DerivedCardCategory.Curse && t.Id != "debris")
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

        list.Add(new("cur_sk_blur_or_stance", CardType.Skill, CardRarity.Uncommon, 1, 2, 1.5, 3,
            c => c.Tracker.RuleSlotWeight("keep_block_next_turn") > 0,
            c =>
            {
                if (c.Rarity >= CardRarity.Rare && c.Rng.Next(2) == 0)
                {
                    var cnt = new SsaValue(c.Fresh("cp"), SsaType.Int);
                    var cond = new SsaValue(c.Fresh("gd"), SsaType.Bool);
                    return new([
                        new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(6, 10)), DamageProps.Powered),
                        new QueryCounterOp("cards_played_this_turn", cnt),
                        new CompareIntOp(new IntExpr.Var(cnt), CompareOp.LessThan, new IntExpr.Const(2, false), cond),
                        new IfOp(cond, SsaRegion.FromOps(new DamageMultiplierRuleOp(DamageSide.Incoming, "any", new IntExpr.Const(-50), EventLifetime.UntilEnemyTurnEnd)))
                    ], []);
                }
                return new([
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(5, 9)), DamageProps.Powered),
                    new ApplyRuleOp("keep_block_next_turn")
                ], []);
            }));

        list.Add(new("cur_sk_retrieve_discard", CardType.Skill, CardRarity.Uncommon, 0, 2, 1.6, 3,
            _ => true,
            c =>
            {
                var sel = new SsaValue(c.Fresh("ret"), SsaType.CardBag);
                var ops = new List<SsaOp>
                {
                    new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, new IntExpr.Const(1), "any", sel)
                };
                if (c.Rarity >= CardRarity.Rare || c.BaseCost >= 1)
                    ops.Add(new ModifyCardOp(sel, CardModKind.SetCost, new IntExpr.Const(0, false), CardModLifetime.ThisTurn));
                ops.Add(new MoveCardsOp(sel, ZoneId.Hand, ExplicitSource: ZoneId.Discard));
                return new(ops, [], ForceExhaust: c.Rarity >= CardRarity.Rare);
            }));

        list.Add(new("cur_sk_next_card_free", CardType.Skill, CardRarity.Uncommon, 0, 2, 1.4, 2,
            _ => true,
            c => new([
                new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(4, 7)), DamageProps.Powered),
                new ModifyCardCostRuleOp(c.PickPredicateId(allowAny: false), new IntExpr.Const(0, false), EventLifetime.ThisTurn, new IntExpr.Const(1))
            ], [])));

        list.Add(new("cur_sk_delayed_next_turn", CardType.Skill, CardRarity.Uncommon, 1, 2, 1.4, 2,
            _ => true,
            c =>
            {
                var delayed = c.Rng.Next(2) == 0
                    ? new SsaOp[] { new GainResourceOp("energy", new IntExpr.Const(2)), new RemoveSelfPowerOp() }
                    : [new DrawCardsOp(new IntExpr.Const(2)), new RemoveSelfPowerOp()];
                return new([
                    new GainBlockOp(c.Player, new IntExpr.Const(c.Rng.Next(5, 9)), DamageProps.Powered),
                    new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(delayed), Algebra: PowerAlgebraKind.InstancedStateful)
                ], []);
            }));

        list.Add(new("cur_sk_resource_gain", CardType.Skill, CardRarity.Common, 0, 2, 2.8, 6,
            c => c.IsChar("regent") || c.IsChar("necrobinder") || c.IsChar("fool") || c.IsChar("colorless"),
            c =>
            {
                var ops = new List<SsaOp>();
                if (c.IsChar("colorless"))
                {
                    var pb = new SsaValue(c.Fresh("cp"), SsaType.CardBag);
                    ops.Add(new SamplePoolOp("colorless_pool", new IntExpr.Const(1), "any", pb));
                    if (c.Rng.Next(2) == 0) ops.Add(new UpgradeCardsOp(pb));
                    ops.Add(new MoveCardsOp(pb, ZoneId.Hand));
                    return new(ops, [], ForceExhaust: true);
                }
                var resId = c.IsChar("necrobinder") ? "osty_summon"
                    : c.IsChar("fool") ? "arrow_slot"
                    : (c.Rng.Next(2) == 0 ? "star" : "forge");
                var amt = resId is "osty_summon" or "forge" ? c.Rng.Next(4, 8) : c.Rng.Next(1, 3);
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
            c => c.Tracker.RuleSlotWeight("corruption_skills_free", 0.0) > 0,
            _ => new([new ModifyCardCostRuleOp("skill", new IntExpr.Const(0, false), EventLifetime.Combat)], [])));

        list.Add(new("cur_pwr_turn_card_mult", CardType.Power, CardRarity.Rare, 1, 2, 1.3, 1,
            c => c.Tracker.RuleSlotWeight("turn_card_mult_rule", 1.0) > 0,
            c => new([
                c.Rng.Next(2) == 0
                    ? new TurnCardMultiplierOp(CombatStatKind.Damage, "attack", new IntExpr.Const(50), new IntExpr.Const(1, false), EventLifetime.Combat)
                    : new TurnCardMultiplierOp(CombatStatKind.Block, "gains_block", new IntExpr.Const(100, false), new IntExpr.Const(1, false), EventLifetime.Combat)
            ], [])));

        list.Add(new("cur_pwr_dmg_mult_and_event", CardType.Power, CardRarity.Uncommon, 1, 2, 1.8, 2,
            c => c.Tracker.RuleSlotWeight("damage_mult_rule", 1.0) > 0,
            c =>
            {
                var deb = c.PickDebuffId("vulnerable", "poison", "weak", "doom");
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
            _ => true,
            c =>
            {
                var ev = BuildCuratedEventTriggerOp(c);
                if (ev is null) return null;
                return new([
                    new ModifyPowerOp(c.Player, c.PickBuffId(), new IntExpr.Const(1)),
                    ev
                ], []);
            }));

        list.Add(new("cur_pwr_buff_foundation", CardType.Power, CardRarity.Uncommon, 1, 3, 2.2, 5,
            _ => true,
            c =>
            {
                var buff = c.PickBuffId();
                var ops = new List<SsaOp> { new ModifyPowerOp(c.Player, buff, new IntExpr.Const(c.BaseCost >= 2 ? 2 : 1)) };
                if (c.Rng.Next(2) == 0 && c.BaseCost >= 2)
                {
                    var buff2 = c.PickBuffId();
                    if (buff2 != buff)
                        ops.Add(new ModifyPowerOp(c.Player, buff2, new IntExpr.Const(1)));
                }
                return new(ops, []);
            }));

        list.Add(new("cur_pwr_event_engine", CardType.Power, CardRarity.Uncommon, 1, 3, 3.0, 8,
            _ => true,
            c =>
            {
                var ev = BuildCuratedEventTriggerOp(c);
                return ev is not null ? new([ev], []) : null;
            }));

        list.Add(new("cur_pwr_stateful_boulder", CardType.Power, CardRarity.Uncommon, 1, 3, 1.1, 2,
            _ => true,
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

        return list;
    }

    private static List<SsaOp> BuildCuratedEventPayload(SsaSynthesisContext c, EventDescriptor ev)
    {
        if (ev.Id == "turn_start")
        {
            if (c.IsChar("ironclad") && c.Rng.Next(3) == 0)
                return [new SpendResourceOp("hp", new IntExpr.Const(1, false)), new DrawCardsOp(new IntExpr.Const(1))];
            if (c.IsChar("silent") && c.Rng.Next(2) == 0)
                return [new ModifyPowerOp(c.AllEnemies, "poison", new IntExpr.Const(c.Rng.Next(2, 4)))];
            if (c.IsChar("defect") && c.HasOrb() && c.Rng.Next(2) == 0)
                return [new ChannelOrbOp(c.PickOrbId(), new IntExpr.Const(1))];
            return [new ModifyPowerOp(c.Player, c.PickBuffId(), new IntExpr.Const(1))];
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
        var evs = c.Registry.GetAllowedEvents(c.CharacterId)
            .Where(e => e.AllowInRandomEventSlot && c.Tracker.EventSlotWeight(e.Id) > 0)
            .ToArray();
        if (evs.Length == 0) return null;
        var evDesc = c.PickWeighted(evs, e => c.Tracker.EventSlotWeight(e.Id));
        var payload = BuildCuratedEventPayload(c, evDesc);
        if (evDesc.Id is "card_played" or "card_drawn" or "card_generated"
            && evDesc.PayloadParameters.FirstOrDefault(p => p.Type == SsaType.CardRef) is { } cp
            && c.Rng.Next(2) == 0)
        {
            var chk = new SsaValue(c.Fresh("chk"), SsaType.Bool);
            var pred = c.PickPredicateId(allowAny: false);
            return new OnEventOp(evDesc.Id, EventLifetime.Combat, new SsaRegion(evDesc.PayloadParameters, [
                new CheckCardOp(cp, pred, chk),
                new IfOp(chk, SsaRegion.FromOps(payload.ToArray()))
            ]), Algebra: PowerAlgebraKind.InstancedStateful);
        }
        return new OnEventOp(evDesc.Id, EventLifetime.Combat, new SsaRegion(evDesc.PayloadParameters, payload),
            Algebra: PowerAlgebraKind.InstancedStateful);
    }
}
