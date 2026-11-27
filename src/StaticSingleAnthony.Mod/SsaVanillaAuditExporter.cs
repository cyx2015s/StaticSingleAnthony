using System.Text;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using IRCardKeyword = StaticSingleAnthony.IR.CardKeyword;
using StsCardKeyword = MegaCrit.Sts2.Core.Entities.Cards.CardKeyword;

namespace StaticSingleAnthony.Mod;

/// <summary>
/// Optional debug exporter that dumps side-by-side vanilla CardModel (Base + Upgraded)
/// vs. SSA catalog (Base + Upgraded) text, costs, stars, titles, and keywords to user://ssa_vanilla_audit.txt
/// when SSA_DUMP_AUDIT=1 is set in the environment or DumpAuditNow() is invoked.
/// </summary>
public static class SsaVanillaAuditExporter
{
    private static bool _dumped;

    public static void DumpIfRequested()
    {
        if (_dumped) return;
        if (!string.Equals(System.Environment.GetEnvironmentVariable("SSA_DUMP_AUDIT"), "1", StringComparison.Ordinal))
            return;
        _dumped = true;
        DumpAuditNow();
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
                _ => k.ToString()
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
                    var ssaBaseText = (chinese
                        ? SsaRunManager.PrettyPrinter.RenderChinese(ssaBase)
                        : SsaRunManager.PrettyPrinter.RenderEnglish(ssaBase)).Replace("\n", " / ");
                    var ssaUpgText = (chinese
                        ? SsaRunManager.PrettyPrinter.RenderChinese(ssaUpg)
                        : SsaRunManager.PrettyPrinter.RenderEnglish(ssaUpg)).Replace("\n", " / ");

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
}
