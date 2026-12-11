using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Godot;
using MegaCrit.Sts2.Core.Debug;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using IRCardKeyword = StaticSingleAnthony.IR.CardKeyword;
using IRCardType = StaticSingleAnthony.IR.CardType;
using StsCardKeyword = MegaCrit.Sts2.Core.Entities.Cards.CardKeyword;
using StsCardRarity = MegaCrit.Sts2.Core.Entities.Cards.CardRarity;

namespace StaticSingleAnthony.Mod;

/// <summary>
/// Debug exporter that dumps:
/// 1) Side-by-side vanilla CardModel (Base + UpgradeInternal()) vs SSA Catalog (Base + Upgraded)
///    to user://ssa_vanilla_audit.txt (bypassing SSA description rewrite while rendering vanilla text);
/// 2) Live runtime SsaCardModel pools (Base + UpgradeInternal() via real STS2 GetDescriptionForPile / EnergyCost / Keywords)
///    to user://ssa_generated_audit.txt.
/// Triggered when SSA_DUMP_AUDIT=1 is set OR when a `dump_audit.txt` file exists in either the mod directory or user://StaticSingleAnthony/.
/// </summary>
public static class SsaVanillaAuditExporter
{
    private static bool _dumped;

    internal static bool IsAuditRequested()
    {
        if (string.Equals(System.Environment.GetEnvironmentVariable("SSA_DUMP_AUDIT"), "1", StringComparison.Ordinal))
            return true;
        try
        {
            var asmDir = Path.GetDirectoryName(typeof(SsaVanillaAuditExporter).Assembly.Location);
            if (!string.IsNullOrEmpty(asmDir) && File.Exists(Path.Combine(asmDir, "dump_audit.txt")))
                return true;
            if (File.Exists(Path.Combine(OS.GetUserDataDir(), "StaticSingleAnthony", "dump_audit.txt")))
                return true;
        }
        catch
        {
            // Ignore IO/Godot startup checks outside live runtime.
        }
        return false;
    }

    public static void DumpIfRequested()
    {
        if (_dumped || !IsAuditRequested())
            return;
        _dumped = true;
        DumpAuditNow();
        DumpGeneratedPoolsNow();
    }

    public static void DumpGeneratedPoolsIfRequested()
    {
        if (!IsAuditRequested())
            return;
        DumpGeneratedPoolsNow();
    }

    private static string FormatStsKeywords(IEnumerable<StsCardKeyword> kws, IEnumerable<CardTag> tags, bool chinese)
    {
        var items = new List<string>();
        foreach (var k in kws)
        {
            items.Add((k, chinese) switch
            {
                (StsCardKeyword.Innate, true) => "固有",
                (StsCardKeyword.Retain, true) => "保留",
                (StsCardKeyword.Ethereal, true) => "虚无",
                (StsCardKeyword.Exhaust, true) => "消耗",
                (StsCardKeyword.Sly, true) => "奇巧",
                (StsCardKeyword.Unplayable, true) => "不能被打出",
                (StsCardKeyword.Eternal, true) => "永恒",
                _ => SsaSts2Executor.TryFormatStsKeyword(k, chinese, out var customName) ? customName : k.ToString()
            });
        }
        foreach (var t in tags)
        {
            if (t is CardTag.Wah or CardTag.Cho or CardTag.Ki or CardTag.Shoot)
            {
                items.Add((t, chinese) switch
                {
                    (CardTag.Wah, true) => "哇",
                    (CardTag.Cho, true) => "啾",
                    (CardTag.Ki, true) => "叽",
                    (CardTag.Shoot, true) => "发射",
                    _ => t.ToString()
                });
            }
        }
        return items.Count == 0 ? "-" : string.Join(",", items.Order(StringComparer.Ordinal));
    }

    private static string FormatSsaKeywords(SsaCard card, bool chinese)
    {
        var items = new List<string>();
        foreach (var k in card.Shell.Keywords)
        {
            items.Add((k, chinese) switch
            {
                (IRCardKeyword.Innate, true) => "固有",
                (IRCardKeyword.Retain, true) => "保留",
                (IRCardKeyword.Ethereal, true) => "虚无",
                (IRCardKeyword.Exhaust, true) => "消耗",
                (IRCardKeyword.Sly, true) => "奇巧",
                (IRCardKeyword.Unplayable, true) => "不能被打出",
                (IRCardKeyword.Eternal, true) => "永恒",
                _ => k.ToString()
            });
        }
        foreach (var ck in card.Shell.CustomKeywords)
        {
            items.Add(ck switch
            {
                "wah" => chinese ? "哇" : "Wah",
                "cho" => chinese ? "啾" : "Cho",
                "ki" => chinese ? "叽" : "Ki",
                "shoot" => chinese ? "发射" : "Shoot",
                _ when SsaRunManager.Registry.CustomKeywords.TryGetValue(ck, out var ckd) =>
                    chinese ? ckd.ChineseName : ckd.EnglishName,
                _ => ck
            });
        }
        return items.Count == 0 ? "-" : string.Join(",", items.Order(StringComparer.Ordinal));
    }

    public static string? DumpAuditNow()
    {
        try
        {
            var chinese = LocManager.Instance?.Language is "zhs" or "zht";
            var entries = VanillaCatalogRegistry.RewardAndStarterEntries;
            var characters = ModelDb.AllCharacters.Where(c => c.GetType().Assembly == typeof(CharacterModel).Assembly).ToArray();
            var starters = characters.SelectMany(c => c.StartingDeck).Select(c => c.Id).ToHashSet();
            starters.Add(ModelDb.Card<MegaCrit.Sts2.Core.Models.Cards.AscendersBane>().Id);
            var nativeCards = ModelDb.AllCards
                .Where(card => card.GetType().Assembly == typeof(CardModel).Assembly)
                .Where(card => starters.Contains(card.Id) || ((!card.Pool.IsColorless || card.Pool is MegaCrit.Sts2.Core.Models.CardPools.ColorlessCardPool)
                    && card.Rarity is StsCardRarity.Common or StsCardRarity.Uncommon or StsCardRarity.Rare))
                .OrderBy(card => card.Id.Entry, StringComparer.Ordinal)
                .ToArray();
            var matchedIds = new HashSet<string>(StringComparer.Ordinal);
            var sb = new StringBuilder();
            var reviewed = 0;
            var missingUpgrades = 0;
            var nativeOnly = 0;
            var baseShellDiffs = 0;
            var reviewedUpgradeShellDiffs = 0;
            var upgradeLimitDiffs = 0;
            var errors = 0;
            var wasSuppressed = SsaNativeDescriptionController.SuppressRewriteForAudit;
            SsaNativeDescriptionController.SuppressRewriteForAudit = true;
            try
            {
                foreach (var canonical in nativeCards)
                {
                    try
                    {
                        // Resolve the same model entry as the live description patch. This also
                        // picks up newly added native cards even if no one has registered SSA yet.
                        VanillaCatalogRegistry.TryGetByModelEntry(canonical.Id.Entry, out var entry);
                        var ssaBase = entry?.Card;
                        var pool = canonical.Pool.GetType().Name;
                        sb.AppendLine($"## {ssaBase?.Shell.Id ?? canonical.Id.Entry} | {canonical.Title}");
                        sb.AppendLine($"  Native model={canonical.Id.Entry}, pool={pool}, multiplayer={canonical.MultiplayerConstraint}, target={canonical.TargetType}, maxUpgradeLevel={canonical.MaxUpgradeLevel}, library={canonical.ShouldShowInCardLibrary}");
                        var model = canonical.ToMutable();
                        if (entry is not null && entry.MaxUpgradeLevel != canonical.MaxUpgradeLevel)
                        {
                            upgradeLimitDiffs++;
                            sb.AppendLine($"  Upgrade limit mismatch: native={canonical.MaxUpgradeLevel}, SSA={entry.MaxUpgradeLevel}.");
                        }
                        if (ssaBase is null)
                        {
                            nativeOnly++;
                            sb.AppendLine("  No registered SSA base.");
                            WriteNative(model, "Base", chinese, sb);
                        }
                        else
                        {
                            matchedIds.Add(ssaBase.Shell.Id);
                            if (WritePair(model, ssaBase, ssaBase, "Base", chinese, sb))
                                baseShellDiffs++;
                        }

                        if (!model.IsUpgradable)
                        {
                            if (ssaBase is not null && VanillaCatalogRegistry.TryGetReviewedUpgrade(ssaBase, out _))
                            {
                                reviewedUpgradeShellDiffs++;
                                sb.AppendLine("  SSA has a reviewed upgrade for a non-upgradable native card.");
                            }
                            continue;
                        }

                        model.UpgradeInternal();
                        if (ssaBase is not null && VanillaCatalogRegistry.TryGetReviewedUpgrade(ssaBase, out var upgraded))
                        {
                            reviewed++;
                            if (WritePair(model, upgraded, ssaBase, "Upg+", chinese, sb))
                                reviewedUpgradeShellDiffs++;
                        }
                        else
                        {
                            WriteNative(model, "Upg+", chinese, sb);
                            if (ssaBase is not null)
                            {
                                missingUpgrades++;
                                sb.AppendLine("  No registered SSA upgrade.");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        errors++;
                        sb.AppendLine($"  Audit error: {ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
            finally
            {
                SsaNativeDescriptionController.SuppressRewriteForAudit = wasSuppressed;
            }

            var unmatchedEntries = entries.Where(entry => !matchedIds.Contains(entry.Card.Shell.Id)).ToList();
            foreach (var entry in unmatchedEntries)
                sb.AppendLine($"## {entry.Card.Shell.Id} | No native counterpart.");
            var release = ReleaseInfoManager.Instance.ReleaseInfo;
            sb.Insert(0, $"# Native/SSA description audit | Game={release?.Version} ({release?.Commit}) | Language={LocManager.Instance?.Language} | Native={nativeCards.Length} | Catalog={entries.Count} | Native matches={matchedIds.Count} | Native only={nativeOnly} | Catalog only={unmatchedEntries.Count} | Base shell differences={baseShellDiffs} | Reviewed upgrades={reviewed} | Reviewed upgrade shell differences={reviewedUpgradeShellDiffs} | Upgrade limit differences={upgradeLimitDiffs} | Missing reviewed upgrades={missingUpgrades} | Audit errors={errors}\n");

            var outPath = ProjectSettings.GlobalizePath("user://ssa_vanilla_audit.txt");
            File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
            Log.Info($"[StaticSingleAnthony] Wrote vanilla vs SSA audit dump to {outPath}");
            return outPath;
        }
        catch (Exception ex)
        {
            Log.Warn($"[StaticSingleAnthony] Vanilla audit export skipped/failed: {ex.Message}");
            return null;
        }
    }

    private static void WriteNative(CardModel native, string stage, bool chinese, StringBuilder output) =>
        output.AppendLine($"  Vanilla {stage} ({NativeShell(native, chinese)}): {SingleLine(native.GetDescriptionForPile(PileType.None))}");

    private static bool WritePair(CardModel native, SsaCard ssa, SsaCard baseCard, string stage, bool chinese, StringBuilder output)
    {
        var nativeShell = NativeShell(native, chinese);
        var ssaShell = SsaShell(ssa, chinese);
        var nativeText = SingleLine(native.GetDescriptionForPile(PileType.None));
        var ssaText = FormatSsaAuditText(ssa, baseCard, chinese, highlightChanges: stage == "Upg+");
        output.AppendLine($"  Vanilla {stage} ({nativeShell}): {nativeText}");
        output.AppendLine($"  SSA {stage}     ({ssaShell}): {ssaText}");
        // Wording, articles and icon markup can express the same quantity differently.
        // Treat differences as review prompts; only card shells contribute to shell mismatch counts.
        var nativeNumbers = NumericTokens(nativeText);
        var ssaNumbers = NumericTokens(ssaText);
        if (!nativeNumbers.SequenceEqual(ssaNumbers))
            output.AppendLine($"  Review {stage} numeric text: native=[{string.Join(",", nativeNumbers)}], SSA=[{string.Join(",", ssaNumbers)}]");
        var shellDiff = ShellDiffers(native, ssa);
        if (shellDiff)
            output.AppendLine($"  {stage} shell mismatch.");
        return shellDiff;
    }

    private static string[] NumericTokens(string text)
    {
        // The native renderer spells a resource quantity as adjacent sprites.
        var quantities = Regex.Replace(text,
            @"(?:(?<icon>\[img\][^\[]+/(?:[a-z_]+_energy_icon|star_icon)\.png\[/img\]))+",
            match => " " + match.Groups["icon"].Captures.Count.ToString(CultureInfo.InvariantCulture) + " ",
            RegexOptions.CultureInvariant);
        var plain = Regex.Replace(quantities, @"\[img\].*?\[/img\]|\[[^\]]*\]", "", RegexOptions.CultureInvariant);
        return Regex.Matches(plain, @"-?\d+(?:\.\d+)?", RegexOptions.CultureInvariant)
            .Select(match => match.Value).Order(StringComparer.Ordinal).ToArray();
    }

    private static string FormatSsaAuditText(SsaCard card, SsaCard baseCard, bool chinese, bool highlightChanges) =>
        SingleLine(SsaCardDescriptionFormatter.FormatForSts2(card, SsaRunManager.PrettyPrinter, SsaRunManager.Registry, chinese,
            includeBuiltInKeywords: true, baseCardForUpgradeDiff: baseCard, highlightChanges: highlightChanges, formatEnergyIcons: false));

    private static bool ShellDiffers(CardModel native, SsaCard ssa) => NativeShell(native, false) != SsaShell(ssa, false);

    private static string FormatTags(IEnumerable<string> tags) =>
        string.Join(",", tags.Order(StringComparer.OrdinalIgnoreCase));

    private static string NativeShell(CardModel card, bool chinese)
    {
        var energy = card.EnergyCost.CostsX ? "X" : card.EnergyCost.GetWithModifiers(CostModifiers.None).ToString();
        var stars = card.HasStarCostX ? "X" : card.CurrentStarCost.ToString();
        var target = card.TargetType;
        return $"{energy}c, {stars}s, {card.Rarity}, {card.Type}, {target}, kw=[{FormatStsKeywords(card.Keywords, card.Tags, chinese)}], tags=[{FormatTags(card.Tags.Select(tag => tag.ToString()))}]";
    }

    private static string SsaShell(SsaCard card, bool chinese)
    {
        var energy = card.Shell.HasEnergyCostX ? "X" : card.Shell.Cost.ToString();
        var stars = card.Shell.HasStarCostX ? "X" : card.Shell.StarCost.ToString();
        var target = SsaCardModel.ResolveTargetType(card);
        return $"{energy}c, {stars}s, {card.Shell.Rarity}, {card.Shell.Type}, {target}, kw=[{FormatSsaKeywords(card, chinese)}], tags=[{FormatTags(card.Shell.Tags ?? [])}]";
    }

    private static string SingleLine(string text) => text.Replace("\r", "", StringComparison.Ordinal).Replace("\n", " / ", StringComparison.Ordinal);

    public static string? DumpGeneratedPoolsNow()
    {
        try
        {
            SsaRunManager.InitializeDefaults();
            var chinese = LocManager.Instance?.Language is "zhs" or "zht";
            var sb = new StringBuilder();
            sb.AppendLine($"# StaticSingleAnthony Live Generated Card Audit | Seed={SsaRunManager.ActiveSeed} | Mode={SsaRunManager.FreedomMode} | RunActive={SsaRunManager.IsAnyRunActive}");

            foreach (var host in SsaRunManager.AllHosts)
            {
                var charId = host.Registration.Profile.CharacterId;
                var slotCards = host.SlotCards;
                var atk = slotCards.Count(c => c?.Shell.Type == IRCardType.Attack);
                var skl = slotCards.Count(c => c?.Shell.Type == IRCardType.Skill);
                var pwr = slotCards.Count(c => c?.Shell.Type == IRCardType.Power);
                sb.AppendLine();
                sb.AppendLine($"=== {charId} (Total={slotCards.Length}, Atk={atk}, Skl={skl}, Pwr={pwr}, Active={host.IsActiveInRun}) ===");
                var usage = slotCards.OfType<SsaCard>().SelectMany(ExtensionIdsInCard)
                    .GroupBy(id => id, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal);
                sb.AppendLine("  Cards using custom operations, events or resource gains: " + string.Join(", ", usage.Select(group => $"{group.Key}={group.Count()}")));

                var count = Math.Min(host.SlotTypes.Count, slotCards.Length);
                for (var i = 0; i < count; i++)
                {
                    var ssaBase = slotCards[i];
                    if (ssaBase is null) continue;
                    var canonical = ModelDb.GetById<CardModel>(ModelDb.GetId(host.SlotTypes[i]));
                    var mBase = (CardModel)canonical.ToMutable();
                    var mUpg = (CardModel)canonical.ToMutable();
                    mUpg.UpgradeInternal();

                    var baseCost = mBase.EnergyCost.CostsX ? "X" : mBase.EnergyCost.GetWithModifiers(CostModifiers.None).ToString();
                    var upgCost = mUpg.EnergyCost.CostsX ? "X" : mUpg.EnergyCost.GetWithModifiers(CostModifiers.None).ToString();
                    var baseKws = FormatStsKeywords(mBase.CanonicalKeywords, mBase.Tags, chinese);
                    var upgKws = FormatStsKeywords(mUpg.Keywords, mUpg.Tags, chinese);
                    var baseText = mBase.GetDescriptionForPile(PileType.None).Replace("\n", " / ");
                    var upgText = mUpg.GetDescriptionForPile(PileType.None).Replace("\n", " / ");

                    sb.AppendLine($"## {charId}/Slot#{i:D2} [{ssaBase.Shell.Id}] {mBase.Title} -> {mUpg.Title} ({mBase.Rarity}, {mBase.Type}, {mBase.TargetType})");
                    sb.AppendLine($"  Runtime Base ({baseCost}c, {mBase.CanonicalStarCost}s, kw=[{baseKws}]): {baseText}");
                    sb.AppendLine($"  Runtime Upg+ ({upgCost}c, {mUpg.CurrentStarCost}s, kw=[{upgKws}]): {upgText}");
                }
            }

            var outPath = ProjectSettings.GlobalizePath("user://ssa_generated_audit.txt");
            File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
            Log.Info($"[StaticSingleAnthony] Wrote generated SSA CardModel audit dump to {outPath}");
            return outPath;
        }
        catch (Exception ex)
        {
            Log.Warn($"[StaticSingleAnthony] Generated audit export skipped/failed: {ex.Message}");
            return null;
        }
    }

    private static IEnumerable<string> ExtensionIdsInCard(SsaCard card)
    {
        return new[] { card.Prelude, card.Passives, card.Body }.SelectMany(SsaSts2Executor.EnumerateAllOps)
            .Select(op => op switch
            {
                CustomOp custom => "op/" + custom.Opcode,
                OnEventOp trigger => "event/" + trigger.EventId,
                GainResourceOp gain => "gain/" + gain.ResourceId,
                _ => null
            }).OfType<string>().Distinct(StringComparer.Ordinal);
    }

}


[HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
internal static class SsaAuditMainMenuPatch
{
    private static void Postfix() => SsaVanillaAuditExporter.DumpIfRequested();
}
