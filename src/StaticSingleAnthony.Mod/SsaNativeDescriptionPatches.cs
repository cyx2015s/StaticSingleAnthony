using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Mod;

/// <summary>
/// Visual-only patch that rewrites vanilla cards' LocTable descriptions using StaticSingleAnthony SSA IR
/// when `SsaModSettings.RewriteVanillaCardDescriptions` is enabled. Never alters vanilla CardModel execution,
/// upgrades, saves, or multiplayer determinism.
/// </summary>
internal static class SsaNativeDescriptionController
{
    private sealed class OriginalEntries
    {
        internal readonly Dictionary<string, string> Values = new(StringComparer.Ordinal);
    }

    private readonly record struct TemplateKey(string CardId, bool Upgraded, bool Preview, bool Chinese);

    private static readonly ConditionalWeakTable<LocTable, OriginalEntries> Originals = new();
    private static readonly Dictionary<TemplateKey, string> RenderedCache = new();
    private static readonly Dictionary<string, SsaCard> UpgradedCardCache = new(StringComparer.Ordinal);
    private static readonly object Sync = new();
    [ThreadStatic] private static int _upgradePreviewDepth;

    internal static bool SuppressRewriteForAudit { get; set; }
    internal static bool IsUpgradePreview => _upgradePreviewDepth > 0;
    internal static void EnterUpgradePreview() => _upgradePreviewDepth++;
    internal static void ExitUpgradePreview() => _upgradePreviewDepth = Math.Max(0, _upgradePreviewDepth - 1);

    internal static void Prepare(CardModel card)
    {
        if (card is SsaCardModel || LocManager.Instance is null)
            return;

        if (!SuppressRewriteForAudit)
            SsaVanillaAuditExporter.DumpIfRequested();

        if (!VanillaCatalogRegistry.TryGetByModelEntry(card.Id.Entry, out var entry))
            return;

        var table = LocManager.Instance.GetTable("cards");
        var key = card.Id.Entry + ".description";
        var originals = Originals.GetValue(table, static _ => new OriginalEntries());
        string? rawOriginal;
        lock (originals)
        {
            if (!originals.Values.TryGetValue(key, out rawOriginal))
            {
                rawOriginal = table.GetRawText(key);
                originals.Values[key] = rawOriginal;
            }
        }

        if (SuppressRewriteForAudit || !SsaModSettings.RewriteVanillaCardDescriptions)
        {
            if (table.GetRawText(key) != rawOriginal)
                table.MergeWith(new Dictionary<string, string>(StringComparer.Ordinal) { [key] = rawOriginal });
            return;
        }

        var chinese = LocManager.Instance.Language is "zhs" or "zht";
        var preview = IsUpgradePreview;
        var upgraded = preview || card.IsUpgraded;
        var cacheKey = new TemplateKey(entry.CardId, upgraded, preview, chinese);
        string template;
        lock (Sync)
        {
            if (!RenderedCache.TryGetValue(cacheKey, out template!))
            {
                try
                {
                    var ssaCard = upgraded ? GetOrUpgrade(entry.CardId, entry.Card) : entry.Card;
                    template = SsaRunManager.FormatDescription(
                        ssaCard,
                        chinese,
                        baseCardForUpgradeDiff: upgraded ? entry.Card : null,
                        highlightChanges: preview && upgraded);
                    RenderedCache[cacheKey] = template;
                }
                catch (Exception ex)
                {
                    Log.Warn($"[StaticSingleAnthony] Failed to render SSA rewrite for {entry.CardId}: {ex.Message}");
                    return;
                }
            }
        }

        if (table.GetRawText(key) != template)
            table.MergeWith(new Dictionary<string, string>(StringComparer.Ordinal) { [key] = template });
    }

    private static SsaCard GetOrUpgrade(string cardId, SsaCard baseCard)
    {
        if (UpgradedCardCache.TryGetValue(cardId, out var cached))
            return cached;
        var upgraded = SsaRunManager.UpgradeRewriter.GenerateCandidates(baseCard).FirstOrDefault()?.UpgradedCard
            ?? baseCard;
        UpgradedCardCache[cardId] = upgraded;
        return upgraded;
    }
}

[HarmonyPatch]
internal static class SsaNativePrivateDescriptionPatch
{
    private const int DescriptionPreviewTypeUpgrade = 1;

    private static MethodBase TargetMethod() => AccessTools.GetDeclaredMethods(typeof(CardModel))
        .Single(m => m.Name == "GetDescriptionForPile" && m.IsPrivate && m.GetParameters().Length == 3);

    private static void Prefix(CardModel __instance, object previewType)
    {
        if (Convert.ToInt32(previewType) == DescriptionPreviewTypeUpgrade)
            SsaNativeDescriptionController.EnterUpgradePreview();
        SsaNativeDescriptionController.Prepare(__instance);
    }

    private static void Finalizer(object previewType)
    {
        if (Convert.ToInt32(previewType) == DescriptionPreviewTypeUpgrade)
            SsaNativeDescriptionController.ExitUpgradePreview();
    }
}
