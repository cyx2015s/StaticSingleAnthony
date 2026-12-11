using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record SsaPortraitSource(
    string CharacterId,
    string CardId,
    SsaCard Card,
    string DefaultPortraitPath);

public sealed record SelectedPortrait(
    string PortraitPath,
    string PortraitSourceId);

/// <summary>
/// Semantic SSA portrait selector replicating AutoAnthony's Ancient-boundary + ranked-group
/// Dice similarity matching across all vanilla STS2 character + Colorless portraits.
/// </summary>
public static class SsaPortraitSelector
{
    private readonly record struct IndexedSource(
        SsaPortraitSource Source,
        SsaCardFeatureProfile Profile);

    private readonly record struct PortraitRank(
        int Description,
        int PrimaryEffect,
        int SameColorTypeCost,
        int SameColorType,
        int SameTypeCost,
        int SameType) : IComparable<PortraitRank>
    {
        public int CompareTo(PortraitRank other)
        {
            var c = Description.CompareTo(other.Description);
            if (c != 0) return c;
            c = PrimaryEffect.CompareTo(other.PrimaryEffect);
            if (c != 0) return c;
            c = SameColorTypeCost.CompareTo(other.SameColorTypeCost);
            if (c != 0) return c;
            c = SameColorType.CompareTo(other.SameColorType);
            if (c != 0) return c;
            c = SameTypeCost.CompareTo(other.SameTypeCost);
            if (c != 0) return c;
            return SameType.CompareTo(other.SameType);
        }
    }

    public static IReadOnlyList<SsaPortraitSource> BuildDefaultSources() =>
        VanillaCatalogRegistry.SynthesisEntries
            .Select(e => new SsaPortraitSource(
                e.CharacterId,
                e.CardId,
                e.Card,
                $"res://images/atlases/card_atlas.sprites/{e.CharacterId.ToLowerInvariant()}/{VanillaCatalogRegistry.ToSnakeCase(e.CardId)}.tres"))
            .ToArray();

    public static IReadOnlyList<SelectedPortrait> SelectPoolPortraits(
        string characterId,
        IReadOnlyList<SsaCard> cards,
        Random rng,
        IReadOnlyList<SsaPortraitSource>? customSources = null,
        bool randomPortraits = false,
        Func<SsaPortraitSource, IEnumerable<string>>? variantPathsProvider = null)
    {
        var allSources = (customSources ?? BuildDefaultSources())
            .Select(s => new IndexedSource(s, SsaSemanticMatcher.ExtractProfile(s.Card)))
            .ToArray();
        var results = new SelectedPortrait[cards.Count];
        var usedPaths = new HashSet<string>(StringComparer.Ordinal);

        // 1. Ancient boundary: pair the character's Ancient cards strictly with its Ancient vanilla portraits first.
        var ancientSlots = Enumerable.Range(0, cards.Count)
            .Where(i => cards[i].Shell.Rarity == CardRarity.Ancient)
            .ToArray();
        var charAncients = allSources
            .Where(s => s.Source.Card.Shell.Rarity == CardRarity.Ancient
                && string.Equals(s.Source.CharacterId, characterId, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (charAncients.Length < ancientSlots.Length)
        {
            charAncients = allSources
                .Where(s => s.Source.Card.Shell.Rarity == CardRarity.Ancient)
                .ToArray();
        }

        if (ancientSlots.Length == 2 && charAncients.Length == 2)
        {
            var q0 = SsaSemanticMatcher.ExtractProfile(cards[ancientSlots[0]]);
            var q1 = SsaSemanticMatcher.ExtractProfile(cards[ancientSlots[1]]);
            var direct = AddRank(
                Rank(characterId, cards[ancientSlots[0]], q0, charAncients[0]),
                Rank(characterId, cards[ancientSlots[1]], q1, charAncients[1]));
            var crossed = AddRank(
                Rank(characterId, cards[ancientSlots[0]], q0, charAncients[1]),
                Rank(characterId, cards[ancientSlots[1]], q1, charAncients[0]));
            var useCrossed = crossed.CompareTo(direct) > 0 || (crossed.CompareTo(direct) == 0 && rng.Next(2) == 1);
            var a0 = charAncients[useCrossed ? 1 : 0].Source;
            var a1 = charAncients[useCrossed ? 0 : 1].Source;
            results[ancientSlots[0]] = PickVariant(a0, randomPortraits, variantPathsProvider, usedPaths, rng);
            results[ancientSlots[1]] = PickVariant(a1, randomPortraits, variantPathsProvider, usedPaths, rng);
        }
        else
        {
            foreach (var slot in ancientSlots)
                results[slot] = PickBestNonUsed(characterId, cards[slot], charAncients.Length > 0 ? charAncients : allSources,
                    randomPortraits, variantPathsProvider, usedPaths, rng);
        }

        // 2. Non-Ancient pool: prefer same character non-Ancient portraits and semantically matched portraits globally.
        var nonAncientSources = allSources
            .Where(s => s.Source.Card.Shell.Rarity != CardRarity.Ancient)
            .ToArray();
        if (nonAncientSources.Length == 0) nonAncientSources = allSources;

        for (var i = 0; i < cards.Count; i++)
        {
            if (results[i] is not null) continue;
            results[i] = PickBestNonUsed(characterId, cards[i], nonAncientSources,
                randomPortraits, variantPathsProvider, usedPaths, rng);
        }

        return results;
    }

    private static SelectedPortrait PickBestNonUsed(
        string characterId,
        SsaCard card,
        IndexedSource[] candidates,
        bool randomPortraits,
        Func<SsaPortraitSource, IEnumerable<string>>? variantPathsProvider,
        HashSet<string> usedPaths,
        Random rng)
    {
        var query = SsaSemanticMatcher.ExtractProfile(card);
        foreach (var group in candidates
                     .GroupBy(s => Rank(characterId, card, query, s))
                     .OrderByDescending(g => g.Key))
        {
            var available = new List<(SsaPortraitSource Source, string Path)>();
            foreach (var item in group)
            {
                foreach (var path in ExpandPaths(item.Source, randomPortraits, variantPathsProvider))
                {
                    if (!usedPaths.Contains(path))
                        available.Add((item.Source, path));
                }
            }
            if (available.Count > 0)
            {
                var chosen = available[rng.Next(available.Count)];
                usedPaths.Add(chosen.Path);
                return new SelectedPortrait(chosen.Path, chosen.Source.CardId);
            }
        }

        // Fallback if a huge pool exceeds unique non-Ancient portrait count: reuse best semantic match.
        var best = candidates.OrderByDescending(s => Rank(characterId, card, query, s)).First().Source;
        return new SelectedPortrait(best.DefaultPortraitPath, best.CardId);
    }

    private static SelectedPortrait PickVariant(
        SsaPortraitSource source,
        bool randomPortraits,
        Func<SsaPortraitSource, IEnumerable<string>>? variantPathsProvider,
        HashSet<string> usedPaths,
        Random rng)
    {
        var paths = ExpandPaths(source, randomPortraits, variantPathsProvider).ToArray();
        var unused = paths.Where(p => !usedPaths.Contains(p)).ToArray();
        var chosen = unused.Length > 0 ? unused[rng.Next(unused.Length)] : paths[rng.Next(paths.Length)];
        usedPaths.Add(chosen);
        return new SelectedPortrait(chosen, source.CardId);
    }

    private static IEnumerable<string> ExpandPaths(
        SsaPortraitSource source,
        bool randomPortraits,
        Func<SsaPortraitSource, IEnumerable<string>>? variantPathsProvider)
    {
        if (!randomPortraits || variantPathsProvider is null)
            return [source.DefaultPortraitPath];
        var variants = variantPathsProvider(source).Distinct(StringComparer.Ordinal).ToArray();
        return variants.Length > 0 ? variants : [source.DefaultPortraitPath];
    }

    private static PortraitRank Rank(
        string characterId,
        SsaCard generated,
        SsaCardFeatureProfile query,
        IndexedSource source)
    {
        var sameType = source.Source.Card.Shell.Type == generated.Shell.Type;
        var sameCost = SsaSemanticMatcher.SamePrintedCost(generated, source.Source.Card);
        var sameColor = string.Equals(source.Source.CharacterId, characterId, StringComparison.OrdinalIgnoreCase);
        return new PortraitRank(
            SsaSemanticMatcher.DescriptionSimilarity(query, source.Profile),
            SsaSemanticMatcher.PrimaryEffectSimilarity(query, source.Profile),
            sameColor && sameType && sameCost ? 1 : 0,
            sameColor && sameType ? 1 : 0,
            sameType && sameCost ? 1 : 0,
            sameType ? 1 : 0);
    }

    private static PortraitRank AddRank(PortraitRank left, PortraitRank right) => new(
        left.Description + right.Description,
        left.PrimaryEffect + right.PrimaryEffect,
        left.SameColorTypeCost + right.SameColorTypeCost,
        left.SameColorType + right.SameColorType,
        left.SameTypeCost + right.SameTypeCost,
        left.SameType + right.SameType);
}
