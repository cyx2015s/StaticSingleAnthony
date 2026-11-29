using System.Text;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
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
        return items.Count == 0 ? "-" : string.Join(",", items);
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
            if (SsaRunManager.Registry.CustomKeywords.TryGetValue(ck, out var ckd))
                items.Add(chinese ? ckd.ChineseName : ckd.EnglishName);
            else if (string.Equals(ck, "shoot", StringComparison.OrdinalIgnoreCase))
                items.Add(chinese ? "发射" : "Shoot");
            else
                items.Add(ck);
        }
        return items.Count == 0 ? "-" : string.Join(",", items);
    }

    public static string? DumpAuditNow()
    {
        try
        {
            var chinese = LocManager.Instance?.Language is "zhs" or "zht";
            var pools = new (string Pool, IReadOnlyList<SsaCard> Cards)[]
            {
                ("Ironclad", VanillaCatalogRegistry.Ironclad),
                ("Silent", VanillaCatalogRegistry.Silent),
                ("Defect", VanillaCatalogRegistry.Defect),
                ("Necrobinder", VanillaCatalogRegistry.Necrobinder),
                ("Regent", VanillaCatalogRegistry.Regent),
                ("Fool", VanillaCatalogRegistry.Fool),
                ("Colorless", VanillaCatalogRegistry.Colorless)
            };

            var byClassName = ModelDb.AllCards
                .GroupBy(c => c.GetType().Name, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            var sb = new StringBuilder();
            SsaNativeDescriptionController.SuppressRewriteForAudit = true;
            try
            {
                foreach (var (poolName, cards) in pools)
                {
                    foreach (var ssaBase in cards)
                    {
                        var rawId = ssaBase.Shell.Id.Split('/')[^1];
                        var clsName = rawId switch
                        {
                            "VoidCard" => "Void",
                            "EchoFormCard" => "EchoForm",
                            _ => rawId
                        };

                        var ssaUpg = SsaRunManager.UpgradeRewriter.GenerateCandidates(ssaBase).FirstOrDefault()?.UpgradedCard ?? ssaBase;
                        var ssaBaseCost = ssaBase.Shell.HasEnergyCostX ? "X" : ssaBase.Shell.Cost.ToString();
                        var ssaUpgCost = ssaUpg.Shell.HasEnergyCostX ? "X" : ssaUpg.Shell.Cost.ToString();
                        var ssaBaseKws = FormatSsaKeywords(ssaBase, chinese);
                        var ssaUpgKws = FormatSsaKeywords(ssaUpg, chinese);
                        var ssaBaseText = SsaRunManager.FormatDescription(ssaBase, chinese).Replace("\n", " / ");
                        var ssaUpgText = SsaRunManager.FormatDescription(ssaUpg, chinese, baseCardForUpgradeDiff: ssaBase, highlightChanges: true).Replace("\n", " / ");

                        sb.AppendLine($"## {poolName}/{clsName} | {ssaBase.Shell.ChineseTitle} ({ssaBase.Shell.EnglishTitle})");
                        if (byClassName.TryGetValue(clsName, out var canonical))
                        {
                            var vBase = (CardModel)canonical.ToMutable();
                            var vUpg = (CardModel)canonical.ToMutable();
                            vUpg.UpgradeInternal();

                            var vBaseCost = vBase.EnergyCost.CostsX ? "X" : vBase.EnergyCost.GetWithModifiers(CostModifiers.None).ToString();
                            var vUpgCost = vUpg.EnergyCost.CostsX ? "X" : vUpg.EnergyCost.GetWithModifiers(CostModifiers.None).ToString();
                            var vBaseKws = FormatStsKeywords(vBase.CanonicalKeywords, vBase.Tags, chinese);
                            var vUpgKws = FormatStsKeywords(vUpg.Keywords, vUpg.Tags, chinese);
                            var vBaseText = vBase.GetDescriptionForPile(PileType.None).Replace("\n", " / ");
                            var vUpgText = vUpg.GetDescriptionForPile(PileType.None).Replace("\n", " / ");
                            sb.AppendLine($"  Vanilla Base ({vBaseCost}c, {vBase.CanonicalStarCost}s, {vBase.Rarity}, {vBase.Type}, kw=[{vBaseKws}]): {vBaseText}");
                            sb.AppendLine($"  SSA Base     ({ssaBaseCost}c, {ssaBase.Shell.StarCost}s, {ssaBase.Shell.Rarity}, {ssaBase.Shell.Type}, kw=[{ssaBaseKws}]): {ssaBaseText}");
                            sb.AppendLine($"  Vanilla Upg+ ({vUpgCost}c, {vUpg.CurrentStarCost}s, kw=[{vUpgKws}]): {vUpgText}");
                            sb.AppendLine($"  SSA Upg+     ({ssaUpgCost}c, {ssaUpg.Shell.StarCost}s, kw=[{ssaUpgKws}]): {ssaUpgText}");
                        }
                        else
                        {
                            sb.AppendLine($"  SSA Base ({ssaBaseCost}c, kw=[{ssaBaseKws}]): {ssaBaseText}");
                            sb.AppendLine($"  SSA Upg+ ({ssaUpgCost}c, kw=[{ssaUpgKws}]): {ssaUpgText}");
                        }
                    }
                }
            }
            finally
            {
                SsaNativeDescriptionController.SuppressRewriteForAudit = false;
            }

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
