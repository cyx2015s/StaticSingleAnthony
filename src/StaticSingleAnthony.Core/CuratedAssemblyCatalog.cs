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

