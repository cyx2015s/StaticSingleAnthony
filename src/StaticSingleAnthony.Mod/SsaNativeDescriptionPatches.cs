using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Mod;

internal static class SsaCardRenderContext
{
    internal readonly record struct Snapshot(
        CardModel? Card,
        Creature? Target,
        PileType PileType,
        CardPreviewMode PreviewMode,
        bool ForceUnpoweredPreview,
        bool IsUpgradePreview)
    {
        internal static Snapshot Empty => new(null, null, PileType.None, CardPreviewMode.Normal, false, false);
    }

    [ThreadStatic] private static Stack<Snapshot>? _visualStack;
    [ThreadStatic] private static Stack<Snapshot>? _descStack;

    internal static Snapshot Current =>
        (_descStack is { Count: > 0 } ? _descStack.Peek()
        : (_visualStack is { Count: > 0 } ? _visualStack.Peek() : Snapshot.Empty));

    internal static void PushVisual(CardModel? card, Creature? target, PileType pileType, CardPreviewMode previewMode, bool forceUnpowered)
    {
        _visualStack ??= new Stack<Snapshot>();
        _visualStack.Push(new Snapshot(card, target, pileType, previewMode, forceUnpowered, previewMode == CardPreviewMode.Upgrade));
    }

    internal static void PopVisual()
    {
        if (_visualStack is { Count: > 0 })
            _visualStack.Pop();
    }

    internal static void PushDescription(CardModel card, PileType pileType, Creature? target, bool isUpgradePreview)
    {
        _descStack ??= new Stack<Snapshot>();
        var vis = _visualStack is { Count: > 0 } && _visualStack.Peek().Card == card
            ? _visualStack.Peek()
            : (Snapshot?)null;
        _descStack.Push(new Snapshot(
            card,
            target ?? vis?.Target ?? (card.IsMutable ? card.CurrentTarget : null),
            pileType != PileType.None ? pileType : (vis?.PileType ?? PileType.None),
            vis?.PreviewMode ?? (isUpgradePreview ? CardPreviewMode.Upgrade : CardPreviewMode.Normal),
            vis?.ForceUnpoweredPreview ?? false,
            isUpgradePreview));
    }

    internal static void PopDescription()
    {
        if (_descStack is { Count: > 0 })
            _descStack.Pop();
    }
}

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

    private readonly record struct TemplateKey(string CardId, int Level, bool Preview, bool Chinese);

    private static readonly ConditionalWeakTable<LocTable, OriginalEntries> Originals = new();
    private static readonly Dictionary<TemplateKey, string> RenderedCache = new();
    private static readonly Dictionary<(string Id, int Level), Dictionary<string, decimal>> BaselineValues = new();
    private static readonly object Sync = new();
    [ThreadStatic] private static int _upgradePreviewDepth;

    internal static bool SuppressRewriteForAudit { get; set; }
    internal static bool IsUpgradePreview => _upgradePreviewDepth > 0;
    internal static void EnterUpgradePreview() => _upgradePreviewDepth++;
    internal static void ExitUpgradePreview() => _upgradePreviewDepth = Math.Max(0, _upgradePreviewDepth - 1);

    internal static Action? Prepare(CardModel card)
    {
        if (card is SsaCardModel || LocManager.Instance is null
            || !VanillaCatalogRegistry.TryGetByModelEntry(card.Id.Entry, out var entry))
            return null;

        var table = LocManager.Instance.GetTable("cards");
        var key = card.Id.Entry + ".description";
        var previous = table.GetRawText(key);
        var originals = Originals.GetValue(table, static _ => new OriginalEntries());
        string original;
        lock (originals)
        {
            if (!originals.Values.TryGetValue(key, out original!))
                originals.Values[key] = original = previous;
        }

        var preview = IsUpgradePreview;
        // STS2 normally passes an already-upgraded mutable copy to the preview renderer.
        var level = preview && card.MaxUpgradeLevel > 0 ? Math.Max(1, card.CurrentUpgradeLevel) : card.CurrentUpgradeLevel;
        var language = LocManager.Instance.Language;
        var chinese = language is "zhs" or "zht";
        var template = original;
        if (!SuppressRewriteForAudit && SsaModSettings.RewriteVanillaCardDescriptions && (chinese || language == "eng")
            && VanillaCatalogRegistry.TryGetAtUpgradeLevel(entry.Card, level, out var ssaCard))
        {
            var cacheKey = new TemplateKey(entry.CardId, level, preview, chinese);
            lock (Sync)
            {
                try
                {
                    if (!NeedsNativeValues(card, original))
                    {
                        if (RenderedCache.TryGetValue(cacheKey, out var cached))
                            template = cached;
                        else
                        {
                            var prior = preview && level > 0 && VanillaCatalogRegistry.TryGetAtUpgradeLevel(entry.Card, level - 1, out var previousLevel)
                                ? previousLevel : null;
                            template = SsaRunManager.FormatDescription(ssaCard, chinese,
                                baseCardForUpgradeDiff: prior, highlightChanges: prior is not null);
                            if (level <= 1) RenderedCache[cacheKey] = template;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn($"[StaticSingleAnthony] Failed to render SSA rewrite for {entry.CardId}: {ex.Message}");
                }
            }
        }

        if (previous == template)
            return null;

        table.MergeWith(new Dictionary<string, string>(StringComparer.Ordinal) { [key] = template });
        return () => table.MergeWith(new Dictionary<string, string>(StringComparer.Ordinal) { [key] = previous });
    }

    private static bool NeedsNativeValues(CardModel card, string template)
    {
        if (!card.IsMutable || card.RunState is null) return false;
        // Targeting, combat-only clauses and native previews depend on the instance and the current board.
        if (card.CombatState is not null && (template.Contains("{InCombat", StringComparison.Ordinal)
            || template.Contains("{OnTable", StringComparison.Ordinal) || template.Contains("{IsTargeting", StringComparison.Ordinal)
            || template.Contains("{IsOstyAlive", StringComparison.Ordinal))) return true;
        if (card.DynamicVars.Values.Any(value => value.PreviewValue != value.BaseValue || value.EnchantedValue != value.BaseValue))
            return true;
        if (card.DynamicVars.Count == 0 || card.CurrentUpgradeLevel > 1) return false;
        var key = (card.Id.Entry, card.CurrentUpgradeLevel);
        if (!BaselineValues.TryGetValue(key, out var baseline))
        {
            var model = card.CanonicalInstance;
            if (card.IsUpgraded)
            {
                model = model.ToMutable();
                model.UpgradeInternal();
            }
            BaselineValues[key] = baseline = model.DynamicVars.ToDictionary(item => item.Key, item => item.Value.BaseValue);
        }
        return card.DynamicVars.Any(item => !baseline.TryGetValue(item.Key, out var expected) || item.Value.BaseValue != expected);
    }

}

[HarmonyPatch(typeof(NCard), nameof(NCard.UpdateVisuals))]
internal static class SsaNCardUpdateVisualsPatch
{
    private static readonly FieldInfo? PreviewTargetField = AccessTools.Field(typeof(NCard), "_previewTarget");
    private static readonly FieldInfo? ForceUnpoweredField = AccessTools.Field(typeof(NCard), "_forceUnpoweredPreview");

    private static void Prefix(NCard __instance, PileType pileType, CardPreviewMode previewMode)
    {
        var model = __instance.Model;
        var previewTarget = PreviewTargetField?.GetValue(__instance) as Creature;
        var forceUnpowered = ForceUnpoweredField?.GetValue(__instance) is true;
        SsaCardRenderContext.PushVisual(model, previewTarget ?? (model is { IsMutable: true } ? model.CurrentTarget : null), pileType, previewMode, forceUnpowered);
    }

    private static void Finalizer()
    {
        SsaCardRenderContext.PopVisual();
    }
}

[HarmonyPatch]
internal static class SsaNativePrivateDescriptionPatch
{
    private const int DescriptionPreviewTypeUpgrade = 1;

    private static MethodBase TargetMethod() => AccessTools.GetDeclaredMethods(typeof(CardModel))
        .Single(m => m.Name == "GetDescriptionForPile" && m.IsPrivate && m.GetParameters().Length == 3);

    private static void Prefix(CardModel __instance, PileType pileType, object previewType, Creature? target, out Action? __state)
    {
        var isUpgrade = Convert.ToInt32(previewType) == DescriptionPreviewTypeUpgrade;
        if (isUpgrade)
            SsaNativeDescriptionController.EnterUpgradePreview();
        SsaCardRenderContext.PushDescription(__instance, pileType, target, isUpgrade);
        __state = SsaNativeDescriptionController.Prepare(__instance);
    }

    private static void Finalizer(object previewType, Action? __state)
    {
        try
        {
            __state?.Invoke();
        }
        finally
        {
            SsaCardRenderContext.PopDescription();
            if (Convert.ToInt32(previewType) == DescriptionPreviewTypeUpgrade)
                SsaNativeDescriptionController.ExitUpgradePreview();
        }
    }
}
