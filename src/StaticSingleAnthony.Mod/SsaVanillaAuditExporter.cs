using System.Text;
using Godot;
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
            var entries = VanillaCatalogRegistry.AllEntries;
            var byClassName = ModelDb.AllCards
                .Where(card => card.GetType().Assembly == typeof(CardModel).Assembly)
                .ToDictionary(card => card.GetType().Name, StringComparer.Ordinal);
            var sb = new StringBuilder();
            var matched = 0;
            var reviewed = 0;
            var baseShellDiffs = 0;
            var reviewedUpgradeShellDiffs = 0;
            var candidates = 0;
            var candidateShellDiffs = 0;
            var errors = 0;
            var wasSuppressed = SsaNativeDescriptionController.SuppressRewriteForAudit;
            SsaNativeDescriptionController.SuppressRewriteForAudit = true;
            try
            {
                foreach (var entry in entries)
                {
                    var ssaBase = entry.Card;
                    var clsName = entry.CardId switch { "VoidCard" => "Void", "EchoFormCard" => "EchoForm", _ => entry.CardId };
                    sb.AppendLine($"## {ssaBase.Shell.Id} | {ssaBase.Shell.ChineseTitle} ({ssaBase.Shell.EnglishTitle})");
                    if (!byClassName.TryGetValue(clsName, out var canonical))
                    {
                        sb.AppendLine("  Missing native counterpart.");
                        continue;
                    }
                    matched++;
                    try
                    {
                        var vBase = (CardModel)canonical.ToMutable();
                        var vUpg = (CardModel)canonical.ToMutable();
                        vUpg.UpgradeInternal();
                        var baseDiff = WritePair(vBase, ssaBase, ssaBase, "Base", chinese, sb);
                        if (baseDiff)
                            baseShellDiffs++;
                        if (VanillaCatalogRegistry.TryGetReviewedUpgrade(ssaBase, out var ssaUpgrade))
                        {
                            reviewed++;
                            if (WritePair(vUpg, ssaUpgrade, ssaBase, "Upg+", chinese, sb))
                                reviewedUpgradeShellDiffs++;
                        }
                        else
                        {
                            sb.AppendLine($"  Vanilla Upg+ ({NativeShell(vUpg, chinese)}): {SingleLine(vUpg.GetDescriptionForPile(PileType.None))}");
                            var candidate = SsaRunManager.UpgradeRewriter.GenerateCandidates(ssaBase).FirstOrDefault();
                            if (candidate is null)
                            {
                                sb.AppendLine("  No reviewed SSA upgrade and no synthesis candidate.");
                                continue;
                            }
                            candidates++;
                            var candidateText = FormatSsaAuditText(candidate.UpgradedCard, ssaBase, chinese, highlightChanges: true);
                            sb.AppendLine($"  SSA candidate ({SsaShell(candidate.UpgradedCard, chinese)}): {candidateText}");
                            if (ShellDiffers(vUpg, candidate.UpgradedCard))
                            {
                                candidateShellDiffs++;
                                sb.AppendLine("  Candidate shell mismatch.");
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

            sb.Insert(0, $"# Native/SSA description audit | Language={LocManager.Instance?.Language} | Catalog={entries.Count} | Native matches={matched} | Base shell differences={baseShellDiffs} | Reviewed upgrades={reviewed} | Reviewed upgrade shell differences={reviewedUpgradeShellDiffs} | Unreviewed synthesis candidates={candidates} | Candidate shell differences={candidateShellDiffs} | Audit errors={errors}\n");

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

    private static bool WritePair(CardModel native, SsaCard ssa, SsaCard baseCard, string stage, bool chinese, StringBuilder output)
    {
        var nativeShell = NativeShell(native, chinese);
        var ssaShell = SsaShell(ssa, chinese);
        var nativeText = SingleLine(native.GetDescriptionForPile(PileType.None));
        var ssaText = FormatSsaAuditText(ssa, baseCard, chinese, highlightChanges: stage == "Upg+");
        output.AppendLine($"  Vanilla {stage} ({nativeShell}): {nativeText}");
        output.AppendLine($"  SSA {stage}     ({ssaShell}): {ssaText}");
        var shellDiff = ShellDiffers(native, ssa);
        if (shellDiff)
            output.AppendLine($"  {stage} shell mismatch.");
        return shellDiff;
    }

    private static string FormatSsaAuditText(SsaCard card, SsaCard baseCard, bool chinese, bool highlightChanges) =>
        SingleLine(SsaCardDescriptionFormatter.FormatForSts2(card, SsaRunManager.PrettyPrinter, SsaRunManager.Registry, chinese,
            baseCardForUpgradeDiff: baseCard, highlightChanges: highlightChanges, formatEnergyIcons: false));

    private static bool ShellDiffers(CardModel native, SsaCard ssa) => NativeShell(native, false) != SsaShell(ssa, false);

    private static string NativeShell(CardModel card, bool chinese)
    {
        var energy = card.EnergyCost.CostsX ? "X" : card.EnergyCost.GetWithModifiers(CostModifiers.None).ToString();
        var stars = card.HasStarCostX ? "X" : card.CurrentStarCost.ToString();
        var target = card.TargetType == TargetType.AnyEnemy ? "selected enemy" : "no selected enemy";
        return $"{energy}c, {stars}s, {card.Rarity}, {card.Type}, {target}, kw=[{FormatStsKeywords(card.Keywords, card.Tags, chinese)}]";
    }

    private static string SsaShell(SsaCard card, bool chinese)
    {
        var energy = card.Shell.HasEnergyCostX ? "X" : card.Shell.Cost.ToString();
        var stars = card.Shell.HasStarCostX ? "X" : card.Shell.StarCost.ToString();
        var target = card.Shell.Target == TargetMode.SingleEnemy || SsaSts2Executor.UsesSelectedEnemy(card.Body) ? "selected enemy" : "no selected enemy";
        return $"{energy}c, {stars}s, {card.Shell.Rarity}, {card.Shell.Type}, {target}, kw=[{FormatSsaKeywords(card, chinese)}]";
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
                var shootCnt = slotCards.Count(c => c is not null && HasOpcode(c, "shoot_arrow"));
                var dislodgeCnt = slotCards.Count(c => c is not null && (HasOpcode(c, "dislodge_arrows") || HasEvent(c, "first_arrow_dislodged")));
                var arrowSlotCnt = slotCards.Count(c => c is not null && HasResource(c, "arrow_slot"));

                sb.AppendLine();
                sb.AppendLine($"=== {charId} (Total={slotCards.Length}, Atk={atk}, Skl={skl}, Pwr={pwr}, Active={host.IsActiveInRun}) ===");
                if (string.Equals(charId, "fool", StringComparison.OrdinalIgnoreCase))
                    sb.AppendLine($"  [Fool Summary] shoot_arrow={shootCnt}, dislodge/first_dislodged={dislodgeCnt}, arrow_slot={arrowSlotCnt}");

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

    private static bool HasOpcode(SsaCard card, string opcode)
    {
        static bool Walk(SsaRegion region, string opName) => region.Operations.Any(op =>
            (op is CustomOp cu && string.Equals(cu.Opcode, opName, StringComparison.Ordinal))
            || op.ChildRegions().Any(r => Walk(r.Region, opName)));
        return Walk(card.Body, opcode) || Walk(card.Passives, opcode);
    }

    private static bool HasEvent(SsaCard card, string eventId)
    {
        static bool Walk(SsaRegion region, string evName) => region.Operations.Any(op =>
            (op is OnEventOp ev && string.Equals(ev.EventId, evName, StringComparison.Ordinal))
            || op.ChildRegions().Any(r => Walk(r.Region, evName)));
        return Walk(card.Body, eventId) || Walk(card.Passives, eventId);
    }

    private static bool HasResource(SsaCard card, string resId)
    {
        static bool Walk(SsaRegion region, string rName) => region.Operations.Any(op =>
            (op is GainResourceOp gr && string.Equals(gr.ResourceId, rName, StringComparison.Ordinal))
            || op.ChildRegions().Any(r => Walk(r.Region, rName)));
        return Walk(card.Body, resId) || Walk(card.Passives, resId);
    }
}


[HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
internal static class SsaAuditMainMenuPatch
{
    private static void Postfix() => SsaVanillaAuditExporter.DumpIfRequested();
}
