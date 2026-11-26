using System.Text;
using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record GeneratedBilingualName(
    string Chinese,
    string English,
    IReadOnlyList<string> SourceCardIds);

/// <summary>
/// Structural-SSA bilingual card name generator replicating AutoAnthony's morphology rules
/// (Strike/Hang/Morphology guards, 92% 2-char Chinese word preservation, semantic Dice ranking,
/// and per-pool Chinese+English uniqueness).
/// </summary>
public static class SsaCardNameGenerator
{
    private readonly record struct NameSourceEntry(
        SsaNameParts Parts,
        SsaCard Card,
        SsaCardFeatureProfile Profile);

    private readonly record struct WeightedSource(SsaNameParts Parts, long Weight);

    public static GeneratedBilingualName Generate(
        SsaCard generatedCard,
        IReadOnlyList<SsaCard> referenceCards,
        Random rng,
        ISet<string>? usedChineseNames = null,
        ISet<string>? usedEnglishNames = null)
    {
        var entries = BuildReferenceEntries(referenceCards);
        if (entries.Length == 0)
            entries = BuildReferenceEntries(VanillaCatalogRegistry.AllEntries.Select(e => e.Card).ToArray());

        var isStrike = generatedCard.Shell.Id.Contains("Strike", StringComparison.OrdinalIgnoreCase)
            || generatedCard.Shell.CustomKeywords.Contains("strike", StringComparer.OrdinalIgnoreCase)
            || ContainsStrikeKeywordUsage(generatedCard);

        var hangSource = entries.FirstOrDefault(e => e.Parts.Id == "Hang").Parts;
        var isHang = (generatedCard.Shell.Id.EndsWith("/Hang", StringComparison.Ordinal)
                || string.Equals(generatedCard.Shell.Id, "Hang", StringComparison.Ordinal))
            && hangSource is not null;

        var genProfile = SsaSemanticMatcher.ExtractProfile(generatedCard);

        var sources = BuildWeightedPool(entries, generatedCard, genProfile, excludeStrikeSources: !isStrike, excludeHang: !isHang);
        var suffixSources = isStrike
            ? BuildWeightedPool(entries, generatedCard, genProfile, excludeStrikeSources: false, excludeHang: true)
            : sources;

        var preserveTwoChar = entries
            .Select(e => e.Parts)
            .DistinctBy(p => p.Id)
            .Where(IsSplittableTwoCharName)
            .ToDictionary(p => p.Id, _ => rng.Next(100) < 92, StringComparer.Ordinal);

        GeneratedBilingualName? fallback = null;
        var attempts = Math.Max(512, sources.Length * 24);
        for (var i = 0; i < attempts; i++)
        {
            var first = isHang ? hangSource! : SampleWeighted(sources, rng);
            var second = isStrike && !isHang ? first : SampleWeighted(suffixSources, rng);
            if (TryMakeUnique(first, second, isStrike, isHang, generatedCard.Shell.Type, preserveTwoChar,
                    usedChineseNames, usedEnglishNames, ref fallback) is { } candidate)
            {
                return candidate;
            }
        }

        var orderedFirst = sources.OrderByDescending(s => s.Weight).Select(s => s.Parts).ToArray();
        var orderedSecond = suffixSources.OrderByDescending(s => s.Weight).Select(s => s.Parts).ToArray();
        foreach (var first in isHang ? [hangSource!] : orderedFirst)
        {
            foreach (var second in isStrike && !isHang ? [first] : orderedSecond)
            {
                if (TryMakeUnique(first, second, isStrike, isHang, generatedCard.Shell.Type, preserveTwoChar,
                        usedChineseNames, usedEnglishNames, ref fallback) is { } candidate)
                {
                    return candidate;
                }
            }
        }

        // Last-resort deterministic disambiguation if a giant external pool exhausts combinations.
        var baseName = fallback ?? new GeneratedBilingualName("重构术", "Synthesized Card", []);
        for (var n = 2; n < 999; n++)
        {
            var zh = $"{baseName.Chinese}·{n}";
            var en = $"{baseName.English} {n}";
            if (!(usedChineseNames?.Contains(zh) ?? false) && !(usedEnglishNames?.Contains(en) ?? false))
            {
                usedChineseNames?.Add(zh);
                usedEnglishNames?.Add(en);
                return baseName with { Chinese = zh, English = en };
            }
        }
        return baseName;
    }

    private static NameSourceEntry[] BuildReferenceEntries(IEnumerable<SsaCard> cards)
    {
        var list = new List<NameSourceEntry>();
        foreach (var card in cards)
        {
            var id = card.Shell.PortraitSourceId
                ?? (card.Shell.Id.Contains('/') ? card.Shell.Id.Split('/')[1] : card.Shell.Id);
            if (!VanillaNamePartsCatalog.TryGet(id, out var parts)) continue;
            list.Add(new NameSourceEntry(parts, card, SsaSemanticMatcher.ExtractProfile(card)));
        }
        return list.DistinctBy(e => e.Parts.Id).ToArray();
    }

    private static WeightedSource[] BuildWeightedPool(
        NameSourceEntry[] entries,
        SsaCard targetCard,
        SsaCardFeatureProfile targetProfile,
        bool excludeStrikeSources,
        bool excludeHang)
    {
        var list = new List<WeightedSource>(entries.Length);
        foreach (var entry in entries)
        {
            if (excludeStrikeSources && IsStrikeSource(entry.Parts)) continue;
            if (excludeHang && entry.Parts.Id == "Hang") continue;

            var descSim = SsaSemanticMatcher.DescriptionSimilarity(targetProfile, entry.Profile);
            var primarySim = SsaSemanticMatcher.PrimaryEffectSimilarity(targetProfile, entry.Profile);
            var sameType = entry.Card.Shell.Type == targetCard.Shell.Type;
            var sameCost = sameType && SsaSemanticMatcher.SamePrintedCost(targetCard, entry.Card);
            var weight = 1L + descSim / 50L + primarySim * 80L + (sameCost ? 30L : 0L) + (sameType ? 10L : 0L);
            list.Add(new WeightedSource(entry.Parts, weight));
        }
        if (list.Count == 0 && entries.Length > 0)
            list.Add(new WeightedSource(entries[0].Parts, 1L));
        return list.ToArray();
    }

    private static SsaNameParts SampleWeighted(WeightedSource[] sources, Random rng)
    {
        var total = 0L;
        foreach (var s in sources) total += s.Weight;
        var roll = rng.NextInt64(Math.Max(1L, total)) + 1L;
        var acc = 0L;
        foreach (var s in sources)
        {
            acc += s.Weight;
            if (roll <= acc) return s.Parts;
        }
        return sources[^1].Parts;
    }

    private static GeneratedBilingualName? TryMakeUnique(
        SsaNameParts first,
        SsaNameParts second,
        bool isStrike,
        bool isHang,
        CardType cardType,
        IReadOnlyDictionary<string, bool> preserveTwoChar,
        ISet<string>? usedChinese,
        ISet<string>? usedEnglish,
        ref GeneratedBilingualName? fallback)
    {
        var chinese = isStrike
            ? (cardType == CardType.Attack
                ? ComposeChineseStrike(first, second, preserveTwoChar)
                : ComposeChineseSpecialStrike(first, second, preserveTwoChar))
            : ComposeChinese(first, second, preserveTwoChar);
        var english = ComposeEnglish(first, second, isStrike);
        var candidate = new GeneratedBilingualName(chinese, english, new[] { first.Id, second.Id }.Distinct().ToArray());

        if (!FitsType(candidate, cardType) || !RespectsStrikeRule(candidate, isStrike, cardType)
            || !RespectsHangRule(candidate, isHang))
        {
            return null;
        }

        fallback ??= candidate;
        if ((usedChinese?.Contains(chinese) ?? false) || (usedEnglish?.Contains(english) ?? false))
            return null;

        usedChinese?.Add(chinese);
        usedEnglish?.Add(english);
        return candidate;
    }

    private static string ComposeChinese(SsaNameParts first, SsaNameParts second, IReadOnlyDictionary<string, bool> preserve) =>
        first.Id == second.Id
            ? string.Concat(first.ChineseParts)
            : ChineseComponent(first, takeFirst: true, preserve) + ChineseComponent(second, takeFirst: false, preserve);

    private static string ComposeChineseStrike(SsaNameParts first, SsaNameParts second, IReadOnlyDictionary<string, bool> preserve)
    {
        var p1 = StrikePrefix(first, preserve);
        var p2 = first.Id == second.Id ? "" : StrikePrefix(second, preserve);
        return p1 + p2 + "打击";
    }

    private static string ComposeChineseSpecialStrike(SsaNameParts first, SsaNameParts second, IReadOnlyDictionary<string, bool> preserve)
    {
        var p1 = StrikePrefix(first, preserve);
        var p2 = first.Id == second.Id ? "" : StrikePrefix(second, preserve);
        return "打击" + p1 + p2;
    }

    private static string StrikePrefix(SsaNameParts source, IReadOnlyDictionary<string, bool> preserve) =>
        ChineseComponent(source, takeFirst: true, preserve).Replace("打击", "", StringComparison.Ordinal);

    private static string ChineseComponent(SsaNameParts source, bool takeFirst, IReadOnlyDictionary<string, bool> preserve)
    {
        var full = string.Concat(source.ChineseParts);
        if (IsSplittableTwoCharName(source) && preserve.GetValueOrDefault(source.Id, true))
            return full;
        var semantic = source.ChineseParts.Where(p => p.Any(char.IsLetterOrDigit)).ToArray();
        if (semantic.Length == 0) semantic = source.ChineseParts.ToArray();
        return takeFirst ? semantic[0] : semantic[^1];
    }

    private static bool IsSplittableTwoCharName(SsaNameParts source) =>
        string.Concat(source.ChineseParts).EnumerateRunes().Count() == 2 && source.ChineseParts.Count > 1;

    private static string ComposeEnglish(SsaNameParts first, SsaNameParts second, bool isStrike)
    {
        var prefix = first.Id == "Hang" && first.Id != second.Id
            ? first.EnglishMiddle + " "
            : first.EnglishPrefix;
        var middle = prefix.Length == 0 || char.IsWhiteSpace(prefix[^1])
            ? CapitalizeFirstLetter(second.EnglishMiddle)
            : second.EnglishMiddle;
        var suffix = isStrike ? " Strike" : second.EnglishSuffix;
        if (suffix.Length > 0 && char.IsWhiteSpace(suffix[0]))
            suffix = CapitalizeFirstLetter(suffix);
        var result = prefix + middle + suffix;
        if (result.Trim().Length < 4)
            result = first.EnglishPrefix + first.EnglishMiddle + first.EnglishSuffix;
        return result;
    }

    private static string CapitalizeFirstLetter(string segment)
    {
        for (var i = 0; i < segment.Length; i++)
        {
            if (!char.IsLetter(segment[i])) continue;
            return segment[..i] + char.ToUpperInvariant(segment[i]) + segment[(i + 1)..];
        }
        return segment;
    }

    private static bool IsStrikeSource(SsaNameParts parts) =>
        parts.ChineseParts[^1] == "打击" || parts.EnglishSuffix == " Strike";

    private static bool FitsType(GeneratedBilingualName name, CardType type) =>
        type == CardType.Power || !name.Chinese.EndsWith("形态", StringComparison.Ordinal);

    private static bool RespectsStrikeRule(GeneratedBilingualName name, bool isStrike, CardType type)
    {
        var specialStrike = isStrike && type is CardType.Skill or CardType.Power;
        var zhRem = specialStrike && name.Chinese.StartsWith("打击", StringComparison.Ordinal)
            ? name.Chinese[2..]
            : name.Chinese.EndsWith("打击", StringComparison.Ordinal)
                ? name.Chinese[..^2]
                : name.Chinese;
        var enPrefix = name.English.EndsWith(" Strike", StringComparison.OrdinalIgnoreCase)
            ? name.English[..^7]
            : name.English;
        return isStrike
            ? (specialStrike
                  ? name.Chinese.StartsWith("打击", StringComparison.Ordinal)
                  : name.Chinese.EndsWith("打击", StringComparison.Ordinal))
              && !zhRem.Contains("打击", StringComparison.Ordinal)
              && name.English.EndsWith(" Strike", StringComparison.OrdinalIgnoreCase)
              && !enPrefix.Contains("Strike", StringComparison.OrdinalIgnoreCase)
            : !name.Chinese.Contains("打击", StringComparison.Ordinal)
              && !name.English.Contains("Strike", StringComparison.OrdinalIgnoreCase);
    }

    private static bool RespectsHangRule(GeneratedBilingualName name, bool isHang) =>
        name.SourceCardIds.Contains("Hang", StringComparer.Ordinal) == isHang;

    private static bool ContainsStrikeKeywordUsage(SsaCard card)
    {
        static bool Walk(SsaRegion region) => region.Operations.Any(op =>
            (op is QueryCounterOp { CounterId: "cards_with_strike_tag_or_name" })
            || (op is FilterZoneOp { PredicateId: "strike" })
            || (op is SelectCardsOp { PredicateId: "strike" })
            || op.ChildRegions().Any(r => Walk(r.Region)));
        return Walk(card.Body) || Walk(card.Passives);
    }

    private static bool ContainsCustomId(SsaCard card, string id)
    {
        bool Walk(SsaRegion region) => region.Operations.Any(op =>
            (op is CustomOp cu && cu.SymbolArgs.TryGetValue("id", out var sid) && sid == id)
            || op.ChildRegions().Any(r => Walk(r.Region)));
        return Walk(card.Body) || Walk(card.Passives);
    }
}
