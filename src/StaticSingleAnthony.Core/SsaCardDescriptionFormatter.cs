using System.Text;
using System.Text.RegularExpressions;
using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Formats rendered SSA card text for STS2 display:
/// highlights registered keywords/tokens/powers/orbs/resources in [gold]...[/gold],
/// renders energy gains as {energyPrefix:energyIcons(N)}, and highlights upgraded deltas in [green]...[/green].
/// </summary>
public static partial class SsaCardDescriptionFormatter
{
    private sealed class HighlightTerms(Regex? chineseRegex, Regex? englishRegex)
    {
        public Regex? ChineseRegex { get; } = chineseRegex;
        public Regex? EnglishRegex { get; } = englishRegex;
    }

    private static readonly object CacheSync = new();
    private static int _cachedRegistrySignature = -1;
    private static HighlightTerms? _cachedTerms;

    private static readonly string[] CoreChineseKeywords =
    [
        "不能被打出", "拨出箭矢", "拔出箭矢",
        "格挡", "消耗", "保留", "虚无", "固有", "奇巧", "永恒",
        "充能", "激发", "重放", "重打", "召唤", "发射", "箭矢", "斩杀", "锻造",
        "旋律", "蓝星", "奥斯提",
        "力量", "敏捷", "集中", "活力", "荆棘", "覆甲", "无实体",
        "虚弱", "易伤", "中毒", "灾厄", "扎穿", "拉伸", "瞄准"
    ];

    private static readonly string[] CoreEnglishKeywords =
    [
        "Unplayable",
        "Exhausted", "Exhausts", "Exhaust",
        "Channeled", "Channels", "Channel",
        "Evoked", "Evokes", "Evoke",
        "Melodies", "Melody",
        "Arrows", "Arrow",
        "Block", "Retain", "Ethereal", "Innate", "Sly", "Eternal",
        "Replay", "Summon", "Fatal", "Forge", "Osty", "Shoot",
        "Strength", "Dexterity", "Focus", "Vigor", "Thorns", "Plating", "Intangible",
        "Weak", "Vulnerable", "Poison", "Doom", "Impaled", "Stretch", "Aim",
        "Energy", "Stars", "Star"
    ];

    [GeneratedRegex(@"获得(?<open>\[green\])?(?<num>\d+)(?<close>\[/green\])?点(?:\[gold\])?能量(?:\[/gold\])?", RegexOptions.CultureInvariant)]
    private static partial Regex ChineseEnergyRegex();

    [GeneratedRegex(@"Gain (?<open>\[green\])?(?<num>\d+)(?<close>\[/green\])? (?:\[gold\])?Energy(?:\[/gold\])?", RegexOptions.CultureInvariant)]
    private static partial Regex EnglishEnergyRegex();

    [GeneratedRegex(@"(\[gold\].*?\[/gold\]|\[[^\]]+\]|\{[^}]+\})", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ProtectedSpanRegex();

    [GeneratedRegex(@"\d+|[A-Za-z]+|\s+|[^\dA-Za-z\s]", RegexOptions.CultureInvariant)]
    private static partial Regex DiffTokenRegex();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex DigitsRegex();

    [GeneratedRegex(@"(?i)\b([a-z]{3,})s\b", RegexOptions.CultureInvariant)]
    private static partial Regex SimpleEnglishPluralRegex();

    public static string FormatForSts2(
        SsaCard card,
        SsaPrettyPrinter printer,
        SsaExtensionRegistry registry,
        bool chinese,
        bool includeBuiltInKeywords = false,
        SsaCard? baseCardForUpgradeDiff = null,
        bool highlightChanges = false,
        bool formatEnergyIcons = true,
        SsaCardPreviewMap? previewMap = null,
        SsaCardPreviewMap? basePreviewMap = null,
        IReadOnlySet<string>? suppressedCustomKeywords = null)
    {
        var text = chinese
            ? printer.RenderChinese(card, includeBuiltInKeywords, highlightKeywords: true, previewMap: previewMap, suppressedCustomKeywords: suppressedCustomKeywords)
            : printer.RenderEnglish(card, includeBuiltInKeywords, highlightKeywords: true, previewMap: previewMap, suppressedCustomKeywords: suppressedCustomKeywords);

        if (highlightChanges && baseCardForUpgradeDiff is not null)
        {
            var baseText = chinese
                ? printer.RenderChinese(baseCardForUpgradeDiff, includeBuiltInKeywords, highlightKeywords: true, previewMap: basePreviewMap, suppressedCustomKeywords: suppressedCustomKeywords)
                : printer.RenderEnglish(baseCardForUpgradeDiff, includeBuiltInKeywords, highlightKeywords: true, previewMap: basePreviewMap, suppressedCustomKeywords: suppressedCustomKeywords);
            if (!string.Equals(text, baseText, StringComparison.Ordinal))
                text = ApplyUpgradeDiffHighlight(baseText, text, chinese);
        }

        if (formatEnergyIcons)
        {
            text = chinese
                ? ChineseEnergyRegex().Replace(text, m =>
                    m.Groups["open"].Success && m.Groups["close"].Success
                        ? $"获得[green]{{energyPrefix:energyIcons({m.Groups["num"].Value})}}[/green]"
                        : $"获得{{energyPrefix:energyIcons({m.Groups["num"].Value})}}")
                : EnglishEnergyRegex().Replace(text, m =>
                    m.Groups["open"].Success && m.Groups["close"].Success
                        ? $"Gain [green]{{energyPrefix:energyIcons({m.Groups["num"].Value})}}[/green]"
                        : $"Gain {{energyPrefix:energyIcons({m.Groups["num"].Value})}}");
        }

        return ApplyKeywordHighlights(text, registry, chinese);
    }

    private static string ApplyKeywordHighlights(string text, SsaExtensionRegistry registry, bool chinese)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var terms = GetHighlightTerms(registry);
        var regex = chinese ? terms.ChineseRegex : terms.EnglishRegex;
        if (regex is null)
            return text;

        var protectedMatches = ProtectedSpanRegex().Matches(text);
        if (protectedMatches.Count == 0)
            return regex.Replace(text, "[gold]$0[/gold]");

        var sb = new StringBuilder(text.Length + 32);
        var cursor = 0;
        foreach (Match pm in protectedMatches)
        {
            if (pm.Index > cursor)
            {
                var segment = text[cursor..pm.Index];
                sb.Append(regex.Replace(segment, "[gold]$0[/gold]"));
            }
            sb.Append(pm.Value);
            cursor = pm.Index + pm.Length;
        }
        if (cursor < text.Length)
            sb.Append(regex.Replace(text[cursor..], "[gold]$0[/gold]"));

        return sb.ToString();
    }

    private static HighlightTerms GetHighlightTerms(SsaExtensionRegistry registry)
    {
        var sig = ComputeRegistrySignature(registry);
        lock (CacheSync)
        {
            if (_cachedTerms is not null && _cachedRegistrySignature == sig)
                return _cachedTerms;

            var zhSet = new HashSet<string>(StringComparer.Ordinal);
            var enSet = new HashSet<string>(StringComparer.Ordinal);

            foreach (var kw in CoreChineseKeywords) AddTerm(zhSet, kw);
            foreach (var kw in CoreEnglishKeywords) AddTerm(enSet, kw);

            foreach (var tok in registry.Tokens.Values)
            {
                AddTerm(zhSet, tok.ChineseName);
                AddTerm(enSet, tok.EnglishSingular);
                AddTerm(enSet, tok.EnglishPlural);
            }
            foreach (var pow in registry.Powers.Values)
            {
                if (!pow.AutoHighlightName)
                    continue;
                AddTerm(zhSet, pow.ChineseName);
                AddTerm(enSet, pow.EnglishName);
            }
            foreach (var orb in registry.Orbs.Values)
            {
                AddTerm(zhSet, orb.ChineseName);
                AddTerm(enSet, orb.EnglishName);
            }
            foreach (var res in registry.Resources.Values)
            {
                if (!res.AutoHighlightName)
                    continue;
                AddTerm(zhSet, res.ChineseName);
                AddTerm(enSet, res.EnglishName);
                if (!string.IsNullOrWhiteSpace(res.EnglishName) && res.EnglishName.EndsWith("s", StringComparison.Ordinal) && res.EnglishName.Length > 3)
                    AddTerm(enSet, res.EnglishName[..^1]);
            }
            foreach (var enc in registry.Enchants.Values)
            {
                AddTerm(zhSet, enc.ChinesePrefix);
                AddTerm(enSet, enc.EnglishPrefix);
            }
            foreach (var ck in registry.CustomKeywords.Values)
            {
                if (ck.ShowInCardTitleInsteadOfBody)
                    continue;
                AddTerm(zhSet, ck.ChineseName, minChineseRunes: 2);
                AddTerm(enSet, ck.EnglishName, minChineseRunes: 1);
            }

            // Never run unconstrained 1-char Chinese substring regex (prevents title/custom single chars like "基" corrupting "基础伤害").
            zhSet.RemoveWhere(t => t.EnumerateRunes().Count() < 2);

            _cachedTerms = new HighlightTerms(
                BuildHighlightRegex(zhSet, asciiWordBoundaries: false),
                BuildHighlightRegex(enSet, asciiWordBoundaries: true));
            _cachedRegistrySignature = sig;
            return _cachedTerms;
        }
    }

    private static void AddTerm(HashSet<string> set, string? value, int minChineseRunes = 2)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;
        var trimmed = value.Trim();
        if (minChineseRunes > 1 && trimmed.Any(c => c > 127) && trimmed.EnumerateRunes().Count() < minChineseRunes)
            return;
        set.Add(trimmed);
    }

    private static Regex? BuildHighlightRegex(HashSet<string> terms, bool asciiWordBoundaries)
    {
        if (terms.Count == 0)
            return null;

        var ordered = terms
            .OrderByDescending(t => t.Length)
            .ThenBy(t => t, StringComparer.Ordinal)
            .Select(t =>
            {
                var escaped = Regex.Escape(t);
                return asciiWordBoundaries && IsPureAsciiWordLike(t)
                    ? $@"(?<![A-Za-z0-9_]){escaped}(?![A-Za-z0-9_])"
                    : escaped;
            });

        return new Regex(string.Join("|", ordered), RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    private static bool IsPureAsciiWordLike(string s) =>
        s.All(c => c <= 0x7F && (char.IsLetterOrDigit(c) || c is ' ' or '-' or '\''));

    private static int ComputeRegistrySignature(SsaExtensionRegistry registry)
    {
        var hash = new HashCode();
        hash.Add(registry.Tokens.Count);
        foreach (var kv in registry.Tokens.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            hash.Add(kv.Key);
            hash.Add(kv.Value.ChineseName);
            hash.Add(kv.Value.EnglishSingular);
            hash.Add(kv.Value.EnglishPlural);
        }
        hash.Add(registry.Powers.Count);
        foreach (var kv in registry.Powers.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            hash.Add(kv.Key);
            hash.Add(kv.Value.ChineseName);
            hash.Add(kv.Value.EnglishName);
            hash.Add(kv.Value.AutoHighlightName);
        }
        hash.Add(registry.Orbs.Count);
        foreach (var kv in registry.Orbs.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            hash.Add(kv.Key);
            hash.Add(kv.Value.ChineseName);
            hash.Add(kv.Value.EnglishName);
        }
        hash.Add(registry.Resources.Count);
        foreach (var kv in registry.Resources.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            hash.Add(kv.Key);
            hash.Add(kv.Value.ChineseName);
            hash.Add(kv.Value.EnglishName);
            hash.Add(kv.Value.AutoHighlightName);
        }
        hash.Add(registry.CustomKeywords.Count);
        foreach (var kv in registry.CustomKeywords.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            hash.Add(kv.Key);
            hash.Add(kv.Value.ChineseName);
            hash.Add(kv.Value.EnglishName);
        }
        return hash.ToHashCode();
    }

    private static string ApplyUpgradeDiffHighlight(string baseText, string newText, bool chinese)
    {
        var baseLines = baseText.Split('\n');
        var newLines = newText.Split('\n');

        var baseNorm = baseLines.Select(NormalizeLineSkeleton).ToArray();
        var newNorm = newLines.Select(NormalizeLineSkeleton).ToArray();

        var pairs = ComputeLcsPairs(baseNorm, newNorm);
        var result = new string[newLines.Length];

        var bPrev = 0;
        var nPrev = 0;
        foreach (var (bIdx, nIdx) in pairs)
        {
            FillUnmatchedGap(baseLines, bPrev, bIdx, newLines, nPrev, nIdx, chinese, result);
            result[nIdx] = HighlightLineDiff(baseLines[bIdx], newLines[nIdx], chinese);
            bPrev = bIdx + 1;
            nPrev = nIdx + 1;
        }
        FillUnmatchedGap(baseLines, bPrev, baseLines.Length, newLines, nPrev, newLines.Length, chinese, result);

        return string.Join('\n', result);
    }

    private static void FillUnmatchedGap(
        string[] baseLines,
        int bStart,
        int bEnd,
        string[] newLines,
        int nStart,
        int nEnd,
        bool chinese,
        string[] output)
    {
        var unmatchedBase = new List<int>();
        for (var i = bStart; i < bEnd; i++) unmatchedBase.Add(i);

        for (var nj = nStart; nj < nEnd; nj++)
        {
            var bestScore = 0.0;
            var bestPos = -1;
            for (var k = 0; k < unmatchedBase.Count; k++)
            {
                var bi = unmatchedBase[k];
                var score = LineSimilarity(baseLines[bi], newLines[nj]);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestPos = k;
                }
            }

            if (bestPos >= 0 && bestScore >= 0.45)
            {
                var bi = unmatchedBase[bestPos];
                unmatchedBase.RemoveAt(bestPos);
                output[nj] = HighlightLineDiff(baseLines[bi], newLines[nj], chinese);
            }
            else
            {
                output[nj] = WrapAddedLine(newLines[nj]);
            }
        }
    }

    private static string WrapAddedLine(string line) =>
        string.IsNullOrWhiteSpace(line)
            ? line
            : $"[green]{line.Replace("[gold]", "", StringComparison.Ordinal).Replace("[/gold]", "", StringComparison.Ordinal)}[/green]";

    private static string HighlightLineDiff(string baseLine, string newLine, bool chinese)
    {
        if (string.Equals(baseLine, newLine, StringComparison.Ordinal))
            return newLine;

        var baseDigits = DigitsRegex().Matches(baseLine).Select(m => m.Value).ToArray();
        var newDigits = DigitsRegex().Matches(newLine).Select(m => m.Value).ToArray();
        if (string.Equals(NormalizeLineSkeleton(baseLine), NormalizeLineSkeleton(newLine), StringComparison.Ordinal)
            && baseDigits.Length == newDigits.Length
            && baseDigits.Length > 0)
        {
            var idx = 0;
            return DigitsRegex().Replace(newLine, m =>
            {
                var b = baseDigits[idx];
                var n = newDigits[idx];
                idx++;
                return string.Equals(b, n, StringComparison.Ordinal) ? n : $"[green]{n}[/green]";
            });
        }

        var baseTokens = TokenizeDiff(baseLine);
        var newTokens = TokenizeDiff(newLine);
        var bKeys = baseTokens.Select(t => NormalizeDiffToken(t, chinese)).ToArray();
        var nKeys = newTokens.Select(t => NormalizeDiffToken(t, chinese)).ToArray();

        var pairs = ComputeLcsPairs(bKeys, nKeys);
        var matchedNewIndices = pairs.Select(p => p.NewIndex).ToHashSet();

        var sb = new StringBuilder(newLine.Length + 24);
        var inGreen = false;
        for (var i = 0; i < newTokens.Length; i++)
        {
            var tok = newTokens[i];
            var isChanged = !matchedNewIndices.Contains(i) && !string.IsNullOrWhiteSpace(tok);
            if (isChanged && !inGreen)
            {
                sb.Append("[green]");
                inGreen = true;
            }
            else if (!isChanged && inGreen)
            {
                sb.Append("[/green]");
                inGreen = false;
            }
            sb.Append(tok);
        }
        if (inGreen)
            sb.Append("[/green]");

        return sb.ToString();
    }

    private static string NormalizeLineSkeleton(string line)
    {
        var replaced = DigitsRegex().Replace(line, "#");
        return SimpleEnglishPluralRegex().Replace(replaced, "$1");
    }

    private static string[] TokenizeDiff(string line) =>
        DiffTokenRegex().Matches(line).Select(m => m.Value).ToArray();

    private static string NormalizeDiffToken(string tok, bool chinese)
    {
        if (chinese || tok.Length < 4 || !char.IsAsciiLetter(tok[0]))
            return tok;
        return tok.EndsWith("s", StringComparison.OrdinalIgnoreCase) && !tok.EndsWith("ss", StringComparison.OrdinalIgnoreCase)
            ? tok[..^1].ToLowerInvariant()
            : tok.ToLowerInvariant();
    }

    private static List<(int BaseIndex, int NewIndex)> ComputeLcsPairs(string[] a, string[] b)
    {
        var m = a.Length;
        var n = b.Length;
        var dp = new int[m + 1, n + 1];
        for (var i = m - 1; i >= 0; i--)
        {
            for (var j = n - 1; j >= 0; j--)
            {
                dp[i, j] = string.Equals(a[i], b[j], StringComparison.Ordinal)
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var pairs = new List<(int, int)>();
        var x = 0;
        var y = 0;
        while (x < m && y < n)
        {
            if (string.Equals(a[x], b[y], StringComparison.Ordinal))
            {
                pairs.Add((x, y));
                x++;
                y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                x++;
            }
            else
            {
                y++;
            }
        }
        return pairs;
    }

    private static double LineSimilarity(string a, string b)
    {
        var ta = TokenizeDiff(a).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => NormalizeDiffToken(t, false)).ToArray();
        var tb = TokenizeDiff(b).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => NormalizeDiffToken(t, false)).ToArray();
        if (ta.Length == 0 || tb.Length == 0)
            return 0.0;
        var lcs = ComputeLcsPairs(ta, tb).Count;
        return (2.0 * lcs) / (ta.Length + tb.Length);
    }
}
