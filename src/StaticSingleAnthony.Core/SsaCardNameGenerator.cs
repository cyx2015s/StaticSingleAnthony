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
        ISet<string>? usedEnglishNames = null,
        SsaExtensionRegistry? registry = null)
    {
        var entries = BuildReferenceEntries(referenceCards);
        if (entries.Length == 0)
            entries = BuildReferenceEntries(VanillaCatalogRegistry.SynthesisEntries.Select(e => e.Card).ToArray());

        var titlePrefixes = ResolveTitleKeywordPrefixes(generatedCard, registry);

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

        GeneratedBilingualName? fallback = null;
        var attempts = Math.Max(512, sources.Length * 24);
        for (var i = 0; i < attempts; i++)
        {
            var first = isHang ? hangSource! : SampleWeighted(sources, rng);
            var second = isStrike && !isHang ? first : SampleWeighted(suffixSources, rng);
            if (TryMakeUnique(first, second, isStrike, isHang, generatedCard.Shell.Type, titlePrefixes, rng,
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
                if (TryMakeUnique(first, second, isStrike, isHang, generatedCard.Shell.Type, titlePrefixes, rng,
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

    private static readonly HashSet<string> FoolMelodyChineseTokens = new(StringComparer.Ordinal)
    {
        "哇", "啾", "叽", "啾叽"
    };

    private static readonly HashSet<string> FoolMelodyEnglishWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "wah", "cho", "ki"
    };

    private static NameSourceEntry[] BuildReferenceEntries(IEnumerable<SsaCard> cards)
    {
        var list = new List<NameSourceEntry>();
        foreach (var card in cards)
        {
            var id = card.Shell.PortraitSourceId
                ?? (card.Shell.Id.Contains('/') ? card.Shell.Id.Split('/')[1] : card.Shell.Id);
            if (!VanillaNamePartsCatalog.TryGet(id, out var parts)) continue;
            if (TryNormalizeFoolMelodyParts(card, parts) is not { } normalized) continue;
            list.Add(new NameSourceEntry(normalized, card, SsaSemanticMatcher.ExtractProfile(card)));
        }
        return list.DistinctBy(e => e.Parts.Id).ToArray();
    }

    /// <summary>
    /// Fool cards place melody markers ("哇"/"啾"/"叽", "Wah "/"Cho "/"Ki ") directly in the card title
    /// rather than card body. Strip melody prefixes so random card names only borrow the rear semantic root
    /// and never randomly prepend unrelated melody words.
    /// </summary>
    private static SsaNameParts? TryNormalizeFoolMelodyParts(SsaCard card, SsaNameParts parts)
    {
        var hasMelodyTag = card.Shell.CustomKeywords.Any(k => FoolMelodyEnglishWords.Contains(k))
            || (parts.ChineseParts.Count > 0 && FoolMelodyChineseTokens.Contains(parts.ChineseParts[0]));
        if (!hasMelodyTag)
            return parts;

        var strippedZh = parts.ChineseParts
            .Where(p => !FoolMelodyChineseTokens.Contains(p))
            .ToArray();
        var enPrefix = StripLeadingFoolEnglishWords(parts.EnglishPrefix);
        var enMiddle = StripLeadingFoolEnglishWords(parts.EnglishMiddle);
        var enSuffix = StripLeadingFoolEnglishWords(parts.EnglishSuffix);

        if (strippedZh.Length == 0 || string.IsNullOrWhiteSpace(enPrefix + enMiddle + enSuffix))
            return null;

        return new SsaNameParts(parts.Id, strippedZh, enPrefix, enMiddle, enSuffix);
    }

    private static string StripLeadingFoolEnglishWords(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
            return string.Empty;
        var remaining = segment.TrimStart();
        while (remaining.Length > 0)
        {
            var space = remaining.IndexOf(' ');
            var token = space >= 0 ? remaining[..space] : remaining;
            if (!FoolMelodyEnglishWords.Contains(token))
                break;
            remaining = space >= 0 ? remaining[(space + 1)..].TrimStart() : string.Empty;
        }
        return remaining.Length == 0 ? string.Empty : remaining;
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
            var weight = 4L + descSim / 75L + primarySim * 35L + (sameCost ? 15L : 0L) + (sameType ? 8L : 0L);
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

    private static List<(string Chinese, string English)> ResolveTitleKeywordPrefixes(
        SsaCard card,
        SsaExtensionRegistry? registry)
    {
        var prefixes = new List<(string Chinese, string English)>();
        foreach (var kw in card.Shell.CustomKeywords)
        {
            if (registry is not null && registry.CustomKeywords.TryGetValue(kw, out var desc))
            {
                if (desc.ShowInCardTitleInsteadOfBody)
                    prefixes.Add((desc.ChineseName, desc.EnglishName));
                continue;
            }
            switch (kw.ToLowerInvariant())
            {
                case "wah": prefixes.Add(("哇", "Wah")); break;
                case "cho": prefixes.Add(("啾", "Cho")); break;
                case "ki": prefixes.Add(("叽", "Ki")); break;
            }
        }
        return prefixes;
    }

    private static GeneratedBilingualName? TryMakeUnique(
        SsaNameParts first,
        SsaNameParts second,
        bool isStrike,
        bool isHang,
        CardType cardType,
        IReadOnlyList<(string Chinese, string English)> titlePrefixes,
        Random rng,
        ISet<string>? usedChinese,
        ISet<string>? usedEnglish,
        ref GeneratedBilingualName? fallback)
    {
        var chinese = isStrike
            ? (cardType == CardType.Attack
                ? ComposeChineseStrike(first, second, rng)
                : ComposeChineseSpecialStrike(first, second, rng))
            : ComposeChinese(first, second, rng);
        var english = ComposeEnglish(first, second, isStrike);
        var semanticCandidate = new GeneratedBilingualName(chinese, english, new[] { first.Id, second.Id }.Distinct().ToArray());

        if (chinese.EnumerateRunes().Count() < 2
            || !FitsType(semanticCandidate, cardType) || !RespectsStrikeRule(semanticCandidate, isStrike, cardType)
            || !RespectsHangRule(semanticCandidate, isHang))
        {
            return null;
        }

        if (titlePrefixes.Count > 0)
        {
            chinese = $"{string.Join(' ', titlePrefixes.Select(p => p.Chinese))} {chinese}";
            english = $"{string.Join(' ', titlePrefixes.Select(p => p.English))} {english}";
        }
        var candidate = semanticCandidate with { Chinese = chinese, English = english };

        fallback ??= candidate;
        if ((usedChinese?.Contains(chinese) ?? false) || (usedEnglish?.Contains(english) ?? false))
            return null;

        usedChinese?.Add(chinese);
        usedEnglish?.Add(english);
        return candidate;
    }

    private static string ComposeChinese(SsaNameParts first, SsaNameParts second, Random rng) =>
        first.Id == second.Id
            ? string.Concat(first.ChineseParts)
            : ChineseComponent(first, takeFirst: true, rng) + ChineseComponent(second, takeFirst: false, rng);

    private static string ComposeChineseStrike(SsaNameParts first, SsaNameParts second, Random rng)
    {
        var p1 = StrikePrefix(first, rng);
        var p2 = first.Id == second.Id ? "" : StrikePrefix(second, rng);
        return p1 + p2 + "打击";
    }

    private static string ComposeChineseSpecialStrike(SsaNameParts first, SsaNameParts second, Random rng)
    {
        var p1 = StrikePrefix(first, rng);
        var p2 = first.Id == second.Id ? "" : StrikePrefix(second, rng);
        return "打击" + p1 + p2;
    }

    private static string StrikePrefix(SsaNameParts source, Random rng) =>
        ChineseComponent(source, takeFirst: true, rng).Replace("打击", "", StringComparison.Ordinal);

    private static string ChineseComponent(SsaNameParts source, bool takeFirst, Random rng)
    {
        var full = string.Concat(source.ChineseParts);
        var semantic = source.ChineseParts.Where(p => p.Any(char.IsLetterOrDigit)).ToArray();
        if (semantic.Length == 0) semantic = [.. source.ChineseParts];

        if (IsSplittableTwoCharName(source))
        {
            var twoCharRoll = rng.Next(100);
            if (twoCharRoll < 42)
                return full;
            if (twoCharRoll < 84)
                return takeFirst ? semantic[0] : semantic[^1];
            return takeFirst ? semantic[^1] : semantic[0];
        }

        var chunk = semantic.Length switch
        {
            1 => semantic[0],
            2 => rng.Next(100) < 82
                ? (takeFirst ? semantic[0] : semantic[^1])
                : (takeFirst ? semantic[^1] : semantic[0]),
            _ => rng.Next(100) switch
            {
                < 65 => takeFirst ? semantic[0] : semantic[^1],
                < 90 => takeFirst ? semantic[1] : semantic[^2],
                _ => semantic[rng.Next(semantic.Length)]
            }
        };

        if (chunk is not ("打击" or "形态"))
        {
            var runes = chunk.EnumerateRunes().ToArray();
            if (runes.Length >= 2 && runes.All(r => r.Value > 127))
            {
                var cutRoll = rng.Next(100);
                if (cutRoll < 58)
                    return chunk;
                if (cutRoll < 80)
                    return (takeFirst ? runes[0] : runes[^1]).ToString();
                if (cutRoll < 95 || runes.Length < 3)
                    return (takeFirst ? runes[^1] : runes[0]).ToString();
                return string.Concat(takeFirst ? runes[..2] : runes[^2..]);
            }
        }

        return chunk;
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
