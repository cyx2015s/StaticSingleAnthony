using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Mod;

public static class SsaRunManager
{
    public static SsaExtensionRegistry Registry { get; } = SsaExtensionRegistry.CreateWithBuiltIns();
    public static SsaCostModel CostModel { get; } = new(Registry);
    public static SsaPrettyPrinter PrettyPrinter { get; } = new(Registry);
    public static SsaUpgradeRewriter UpgradeRewriter { get; } = new(Registry, CostModel);
    public static IReadOnlyList<SsaCard> VanillaIroncladReference { get; } = IroncladCatalog.BuildAll();

    private static SsaCard[] _slotCards = [];
    public static bool IsIroncladRunActive { get; private set; }
    public static int ActiveSeed { get; private set; }

    public static void InitializeDefaults()
    {
        if (_slotCards.Length == SsaCardRegistry.SlotCount) return;
        GeneratePoolForSeed(20261124, activateRun: false);
    }

    public static void ActivateForRun(int seed)
    {
        GeneratePoolForSeed(seed, activateRun: true);
        Log.Info($"[StaticSingleAnthony] Generated {SsaCardRegistry.SlotCount} SSA Ironclad cards for run seed {seed}.");
    }

    public static void SetActive(bool active) => IsIroncladRunActive = active;

    public static SsaCard GetSlot(int slot)
    {
        InitializeDefaults();
        return (uint)slot < (uint)_slotCards.Length ? _slotCards[slot] : _slotCards[0];
    }

    private static void GeneratePoolForSeed(int seed, bool activateRun)
    {
        ActiveSeed = seed;
        IsIroncladRunActive = activateRun;
        var synth = new SsaSynthesizer(Registry, CostModel, seed);
        var plan = Build60CardIroncladShellPlan();
        var report = synth.GeneratePoolFromCards(plan, VanillaIroncladReference, balanced: true);
        var slots = new SsaCard[SsaCardRegistry.SlotCount];

        for (var i = 0; i < SsaCardRegistry.SlotCount; i++)
        {
            var entry = report.Entries[i];
            var (zhTitle, enTitle) = SynthesizeTitle(entry.BaseCard, i + 1);
            var titledBase = entry.BaseCard with
            {
                Shell = entry.BaseCard.Shell with
                {
                    Id = $"SSA_IC_{i:D3}",
                    ChineseTitle = zhTitle,
                    EnglishTitle = enTitle
                }
            };
            slots[i] = titledBase;
        }

        _slotCards = slots;
        InstallAllDescriptions();
    }

    internal static void InstallAllDescriptions()
    {
        var cardsTable = LocManager.Instance?.GetTable("cards");
        if (cardsTable is null) return;
        var types = SsaCardRegistry.IroncladTypes;
        var chinese = LocManager.Instance?.Language is "zhs" or "zht";
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < types.Count && i < _slotCards.Length; i++)
        {
            var modelId = ModelDb.GetId(types[i]);
            var card = _slotCards[i];
            dict[modelId.Entry + ".title"] = chinese ? card.Shell.ChineseTitle : card.Shell.EnglishTitle;
            dict[modelId.Entry + ".description"] = FormatDescription(card, chinese);
        }
        cardsTable.MergeWith(dict);
    }

    internal static string FormatDescription(SsaCard card, bool chinese)
    {
        var raw = chinese ? PrettyPrinter.RenderChinese(card) : PrettyPrinter.RenderEnglish(card);
        raw = chinese
            ? System.Text.RegularExpressions.Regex.Replace(raw, @"获得(\d+)点能量",
                m => $"获得{{energyPrefix:energyIcons({m.Groups[1].Value})}}")
            : System.Text.RegularExpressions.Regex.Replace(raw, @"Gain (\d+) Energy",
                m => $"Gain {{energyPrefix:energyIcons({m.Groups[1].Value})}}");
        return raw;
    }

    private static List<(CardRarity Rarity, CardType Type, int Cost)> Build60CardIroncladShellPlan()
    {
        var plan = new List<(CardRarity, CardType, int)>(SsaCardRegistry.SlotCount);
        for (var i = 0; i < SsaCardRegistry.SlotCount; i++)
        {
            var rarity = i switch
            {
                < 24 => CardRarity.Common,
                < 46 => CardRarity.Uncommon,
                < 58 => CardRarity.Rare,
                _ => CardRarity.Ancient
            };
            var type = (i % 5) switch
            {
                0 or 1 => CardType.Attack,
                2 or 3 => CardType.Skill,
                _ => CardType.Power
            };
            var cost = rarity == CardRarity.Common ? (i % 2) : (1 + (i % 2));
            plan.Add((rarity, type, cost));
        }
        return plan;
    }

    private static (string Zh, string En) SynthesizeTitle(SsaCard card, int index)
    {
        var ops = FlattenOps(card.Body).ToArray();
        var zhTag = ops.OfType<OnEventOp>().Any() ? "响应"
            : ops.OfType<ForEachOp>().Any() ? "燃尽"
            : ops.OfType<IfOp>().Any() ? "抉择"
            : ops.OfType<RatioScaleOp>().Any() ? "倍率"
            : ops.OfType<ModifyCardOp>().Any() ? "淬炼"
            : ops.OfType<ExhaustCardsOp>().Any() ? "余烬"
            : "直击";
        var enTag = ops.OfType<OnEventOp>().Any() ? "Echo"
            : ops.OfType<ForEachOp>().Any() ? "Pyre"
            : ops.OfType<IfOp>().Any() ? "Split"
            : ops.OfType<RatioScaleOp>().Any() ? "Scale"
            : ops.OfType<ModifyCardOp>().Any() ? "Forge"
            : ops.OfType<ExhaustCardsOp>().Any() ? "Cinder"
            : "Strike";
        var core = card.Shell.Type switch
        {
            CardType.Attack => ("斩", "Blade"),
            CardType.Skill => ("式", "Form"),
            CardType.Power => ("印", "Sigil"),
            _ => ("牌", "Card")
        };
        return ($"SSA·{zhTag}{core.Item1}#{index:D2}", $"SSA {enTag} {core.Item2} #{index:D2}");
    }

    private static IEnumerable<SsaOp> FlattenOps(SsaRegion region)
    {
        foreach (var op in region.Operations)
        {
            yield return op;
            foreach (var (_, child) in op.ChildRegions())
            {
                foreach (var inner in FlattenOps(child))
                    yield return inner;
            }
        }
    }
}
