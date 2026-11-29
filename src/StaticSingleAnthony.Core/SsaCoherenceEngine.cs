using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record CardCoherenceTags(
    IReadOnlySet<string> Provides,
    IReadOnlySet<string> Requires);

public sealed record PoolCoherenceReport(
    double CoherenceScore,
    IReadOnlyList<string> OrphanTags,
    IReadOnlyDictionary<string, int> SupplyCounts,
    IReadOnlyDictionary<string, int> DemandCounts,
    int RepairedOrphanCount);

/// <summary>
/// Statically extracts concept-level Provides (enablers) and Requires (payoffs) tags from any SSA card
/// with zero manual card annotations.
/// </summary>
public static class SsaCoherenceAnalyzer
{
    public static CardCoherenceTags Analyze(SsaCard card, SsaExtensionRegistry registry)
    {
        var provides = new HashSet<string>(StringComparer.Ordinal);
        var requires = new HashSet<string>(StringComparer.Ordinal);

        if (card.Shell.Type == CardType.Power)
            provides.Add("card_type:power");
        if (SsaPrelude.GetDisplayEnergyCost(card) == 0 && !card.Shell.HasEnergyCostX)
            provides.Add("cost:0");
        if (card.Shell.Keywords.Contains(CardKeyword.Exhaust))
            provides.Add("mechanic:exhaust");
        if (card.Shell.Keywords.Contains(CardKeyword.Ethereal))
        {
            provides.Add("keyword:ethereal");
            provides.Add("mechanic:exhaust");
        }
        if (card.Shell.Keywords.Contains(CardKeyword.Sly))
            requires.Add("mechanic:discard");
        if (card.Shell.StarCost > 0 || card.Shell.HasStarCostX)
            requires.Add("resource:star");

        foreach (var ck in card.Shell.CustomKeywords)
        {
            if (ck is "wah" or "cho" or "ki")
            {
                provides.Add("mechanic:melody");
                provides.Add($"melody:{ck}");
            }
        }

        WalkRegion(card.Passives, registry, provides, requires, isPassive: true);
        WalkRegion(card.Body, registry, provides, requires, isPassive: false);

        // Self-sufficient cards do not demand external supply for concepts they themselves provide.
        requires.ExceptWith(provides);
        return new CardCoherenceTags(provides, requires);
    }

    private static void WalkRegion(
        SsaRegion region,
        SsaExtensionRegistry registry,
        HashSet<string> provides,
        HashSet<string> requires,
        bool isPassive)
    {
        foreach (var op in region.Operations)
        {
            switch (op)
            {
                case InstantiateTokenOp tk:
                    provides.Add($"token:{tk.TokenId}");
                    if (tk.TokenId == "shiv")
                    {
                        provides.Add("cost:0");
                        provides.Add("mechanic:exhaust");
                    }
                    else if (tk.TokenId == "soul")
                    {
                        provides.Add("cost:0");
                        provides.Add("mechanic:exhaust");
                    }
                    else if (tk.TokenId == "the_shot")
                    {
                        provides.Add("cost:0");
                    }
                    if (registry.Tokens.TryGetValue(tk.TokenId, out var td)
                        && td.Category is DerivedCardCategory.Status or DerivedCardCategory.Curse)
                    {
                        provides.Add("token:status");
                    }
                    break;

                case ChannelOrbOp ch:
                    provides.Add("orb:any");
                    provides.Add($"orb:{ch.OrbId}");
                    break;

                case EvokeOrbOp:
                case TriggerOrbPassiveOp:
                    requires.Add("orb:any");
                    break;

                case HasOrbOp ho:
                    requires.Add("orb:any");
                    if (!string.Equals(ho.OrbId, "any", StringComparison.OrdinalIgnoreCase))
                        requires.Add($"orb:{ho.OrbId}");
                    break;

                case ExhaustCardsOp:
                    provides.Add("mechanic:exhaust");
                    break;

                case DiscardCardsOp:
                    provides.Add("mechanic:discard");
                    break;

                case GainResourceOp gr:
                    if (registry.Resources.TryGetValue(gr.ResourceId, out var grd))
                    {
                        if (grd.CoherenceProvideTag is not null) provides.Add(grd.CoherenceProvideTag);
                        else if (grd.CoherenceRequireTag is null && gr.ResourceId is not ("energy" or "hp" or "max_hp" or "gold"))
                            provides.Add($"resource:{gr.ResourceId}");
                        if (grd.CoherenceRequireTag is not null) requires.Add(grd.CoherenceRequireTag);
                    }
                    else if (gr.ResourceId is not ("energy" or "hp" or "max_hp" or "gold"))
                    {
                        provides.Add($"resource:{gr.ResourceId}");
                    }
                    break;

                case SpendResourceOp sr:
                    if (sr.ResourceId is not ("energy" or "hp" or "max_hp" or "gold"))
                        requires.Add($"resource:{sr.ResourceId}");
                    break;

                case TrySpendResourceOp tsr:
                    if (tsr.ResourceId is not ("energy" or "hp" or "max_hp" or "gold"))
                        requires.Add($"resource:{tsr.ResourceId}");
                    break;

                case SpendAllResourceOp sar:
                    if (sar.ResourceId is not ("energy" or "hp" or "max_hp" or "gold"))
                        requires.Add($"resource:{sar.ResourceId}");
                    break;

                case QueryResourceOp qr:
                    if (qr.ResourceId is not ("energy" or "hp" or "max_hp" or "gold"))
                        requires.Add($"resource:{qr.ResourceId}");
                    break;

                case QueryStatOp qs:
                    if (qs.StatId is "orb_count" or "unique_orb_count") requires.Add("orb:any");
                    else if (qs.StatId is "osty_alive" or "osty_hp" or "osty_max_hp") requires.Add("mechanic:osty");
                    else if (qs.StatId is "has_wah_or_ki" or "has_cho_or_ki" or "has_wah_or_cho") requires.Add("mechanic:melody");
                    break;

                case QueryCounterOp qc:
                    if (qc.CounterId == "lightning_channeled_combat") requires.Add("orb:lightning");
                    else if (qc.CounterId == "frost_channeled_combat") requires.Add("orb:frost");
                    else if (qc.CounterId == "dark_channeled_combat") requires.Add("orb:dark");
                    else if (qc.CounterId == "plasma_channeled_combat") requires.Add("orb:plasma");
                    else if (qc.CounterId == "glass_channeled_combat") requires.Add("orb:glass");
                    else if (qc.CounterId is "cards_exhausted_this_turn") requires.Add("mechanic:exhaust");
                    else if (qc.CounterId is "cards_discarded_this_turn") requires.Add("mechanic:discard");
                    else if (qc.CounterId is "stars_gained_this_turn") requires.Add("resource:star");
                    else if (qc.CounterId is "osty_attacks_this_turn") requires.Add("mechanic:osty");
                    else if (qc.CounterId.StartsWith("melod", StringComparison.Ordinal)) requires.Add("mechanic:melody");
                    break;

                case FilterZoneOp fz:
                    AddPredicateRequirement(fz.PredicateId, requires);
                    if (fz.Zone == ZoneId.Exhaust) requires.Add("mechanic:exhaust");
                    break;

                case ModifyPowerOp mp when mp.PowerId == "focus":
                    requires.Add("orb:any");
                    break;

                case SelectCardsOp sc:
                    AddPredicateRequirement(sc.PredicateId, requires);
                    if (sc.Zone == ZoneId.Exhaust) requires.Add("mechanic:exhaust");
                    break;

                case SampleZoneOp sz:
                    AddPredicateRequirement(sz.PredicateId, requires);
                    if (sz.Zone == ZoneId.Exhaust) requires.Add("mechanic:exhaust");
                    break;

                case CheckCardOp chk:
                    AddPredicateRequirement(chk.PredicateId, requires);
                    break;

                case OnEventOp ev:
                    if (ev.RequiredSelfZone == ZoneId.Exhaust)
                        requires.Add("mechanic:exhaust");
                    if (ev.EventId is "card_exhausted" or "self_exhausted")
                        requires.Add("mechanic:exhaust");
                    else if (ev.EventId is "card_discarded" or "self_discarded")
                        requires.Add("mechanic:discard");
                    else if (ev.EventId is "status_generated" or "status_drawn_first")
                        requires.Add("token:status");
                    else if (ev.EventId is "lightning_evoked")
                        requires.Add("orb:lightning");
                    else if (ev.EventId is "star_gained" or "star_spent" or "star_gained_or_spent")
                        requires.Add("resource:star");
                    else if (ev.EventId is "soul_played")
                        requires.Add("token:soul");
                    else if (ev.EventId is "ethereal_played" or "ethereal_drawn")
                        requires.Add("keyword:ethereal");
                    else if (ev.EventId.StartsWith("melody_", StringComparison.Ordinal) || ev.EventId == "all_melodies_collected")
                        requires.Add("mechanic:melody");
                    break;

                case CustomOp cu:
                    if (registry.CustomOps.TryGetValue($"{cu.Namespace}:{cu.Opcode}", out var cuHandler))
                        cuHandler.CollectCoherenceTags(cu, provides, requires);
                    if (cu.SymbolArgs.GetValueOrDefault("id") is "osty_damage" or "osty_damage_bonus_hp" or "osty_damage_bonus_max_hp" or "osty_all_damage" or "heal_osty")
                        requires.Add("mechanic:osty");
                    break;


            }

            foreach (var extractor in registry.CoherenceExtractors)
                extractor(op, provides, requires);

            foreach (var child in op.ChildRegions())
                WalkRegion(child.Region, registry, provides, requires, isPassive);
        }
    }

    private static void AddPredicateRequirement(string predId, HashSet<string> requires)
    {
        switch (predId)
        {
            case "shiv": requires.Add("token:shiv"); break;
            case "soul": requires.Add("token:soul"); break;
            case "status": requires.Add("token:status"); break;
            case "ethereal": requires.Add("keyword:ethereal"); break;
            case "power": requires.Add("card_type:power"); break;
            case "zero_cost": requires.Add("cost:0"); break;
            case "wah" or "cho" or "ki": requires.Add("mechanic:melody"); break;
        }
    }
}

/// <summary>
/// Live pool-level supply/demand tracker used during 82-card generation to provide
/// bidirectional coherence feedback (Payoff -> boosts Enablers; Enabler -> mildly attracts Payoffs)
/// and Pass 3 orphan-tag detection.
/// </summary>
public sealed class PoolCoherenceState(SsaExtensionRegistry registry)
{
    public Dictionary<string, int> Supply { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> Demand { get; } = new(StringComparer.Ordinal);

    public void Record(SsaCard card)
    {
        var tags = SsaCoherenceAnalyzer.Analyze(card, registry);
        foreach (var p in tags.Provides)
            Supply[p] = Supply.GetValueOrDefault(p) + 1;
        foreach (var r in tags.Requires)
            Demand[r] = Demand.GetValueOrDefault(r) + 1;
    }

    public double UnmetDeficit(string tag)
    {
        var dem = Demand.GetValueOrDefault(tag);
        if (dem <= 0) return 0.0;
        var sup = Supply.GetValueOrDefault(tag);
        var targetSupply = Math.Max(2.0, dem * 1.5);
        return Math.Max(0.0, targetSupply - sup);
    }

    public double SupplyBoostForTag(string tag)
    {
        var deficit = UnmetDeficit(tag);
        return deficit <= 0.0 ? 1.0 : Math.Min(4.5, 1.0 + deficit * 0.75);
    }

    public double PayoffSynergyBoostForTag(string tag)
    {
        var sup = Supply.GetValueOrDefault(tag);
        return sup <= 0 ? 1.0 : Math.Min(2.0, 1.0 + sup * 0.18);
    }

    public IReadOnlyList<string> GetOrphanTags() =>
        Demand.Where(kv => kv.Value > 0 && Supply.GetValueOrDefault(kv.Key) == 0)
            .Select(kv => kv.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();

    public double ComputeCoherenceScore()
    {
        var totalDemand = Demand.Values.Sum();
        if (totalDemand == 0) return 1.0;
        var unmet = 0.0;
        foreach (var (tag, dem) in Demand)
        {
            var sup = Supply.GetValueOrDefault(tag);
            if (sup == 0)
                unmet += dem;
            else if (sup < dem)
                unmet += (dem - sup) * 0.35;
        }
        return Math.Clamp(1.0 - unmet / totalDemand, 0.0, 1.0);
    }

    public PoolCoherenceReport BuildReport(int repairedOrphans = 0) => new(
        ComputeCoherenceScore(),
        GetOrphanTags(),
        new Dictionary<string, int>(Supply, StringComparer.Ordinal),
        new Dictionary<string, int>(Demand, StringComparer.Ordinal),
        repairedOrphans);
}
