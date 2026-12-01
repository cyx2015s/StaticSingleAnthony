using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record VanillaCardEntry(string CharacterId, string CardId, SsaCard Card);

/// <summary>
/// Unified registry of all lowered vanilla STS2 reference catalogs across characters + Colorless.
/// Used for synthesis reference calibration, semantic card-name/portrait matching, and optional
/// visual-only vanilla description rewriting.
/// </summary>
public static class VanillaCatalogRegistry
{
    public static IReadOnlyList<SsaCard> Ironclad { get; } = IroncladCatalog.BuildAll();
    public static IReadOnlyList<SsaCard> Silent { get; } = SilentCatalog.BuildAll();
    public static IReadOnlyList<SsaCard> Defect { get; } = DefectCatalog.BuildAll();
    public static IReadOnlyList<SsaCard> Necrobinder { get; } = NecrobinderCatalog.BuildAll();
    public static IReadOnlyList<SsaCard> Regent { get; } = RegentCatalog.BuildAll();
    public static IReadOnlyList<SsaCard> Fool { get; } = FoolCatalog.BuildAll();
    public static IReadOnlyList<SsaCard> Colorless { get; } = ColorlessCatalog.BuildAll();

    private static readonly IReadOnlyList<VanillaCardEntry> AllEntriesValue = BuildAllEntries();
    private static readonly Dictionary<string, IReadOnlyList<SsaCard>> ByCharacter = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ironclad"] = Ironclad,
        ["silent"] = Silent,
        ["defect"] = Defect,
        ["necrobinder"] = Necrobinder,
        ["regent"] = Regent,
        ["fool"] = Fool,
        ["colorless"] = Colorless
    };

    private static readonly Dictionary<string, VanillaCardEntry> ByCardId = BuildByCardId();

    private static readonly IReadOnlyDictionary<string, SsaCard> ReviewedUpgrades = BuildReviewedUpgrades();

    public static bool TryGetReviewedUpgrade(SsaCard baseCard, out SsaCard upgraded) =>
        ReviewedUpgrades.TryGetValue(baseCard.Shell.Id, out upgraded!);

    public static IReadOnlyList<VanillaCardEntry> AllEntries => AllEntriesValue;

    public static IReadOnlyList<SsaCard> GetByCharacter(string characterId) =>
        ByCharacter.TryGetValue(characterId, out var list) ? list : [];

    public static bool TryGetByCardId(string cardId, out VanillaCardEntry entry) =>
        ByCardId.TryGetValue(cardId, out entry!);

    public static bool TryGetByModelEntry(string modelEntry, out VanillaCardEntry entry)
    {
        var pascal = ToPascalCase(modelEntry);
        if (ByCardId.TryGetValue(pascal, out entry!) || ByCardId.TryGetValue(pascal + "Card", out entry!)) return true;
        entry = null!;
        return false;
    }

    internal static string ToSnakeCase(string pascalName)
    {
        if (string.IsNullOrEmpty(pascalName)) return "";
        var chars = new List<char>(pascalName.Length + 6);
        for (var i = 0; i < pascalName.Length; i++)
        {
            var ch = pascalName[i];
            if (char.IsUpper(ch) && i > 0)
            {
                var prevLower = char.IsLower(pascalName[i - 1]);
                var nextLower = i + 1 < pascalName.Length && char.IsLower(pascalName[i + 1]);
                if (prevLower || (char.IsUpper(pascalName[i - 1]) && nextLower))
                    chars.Add('_');
            }
            chars.Add(char.ToLowerInvariant(ch));
        }
        return new string(chars.ToArray());
    }

    internal static string ToPascalCase(string modelEntry)
    {
        if (string.IsNullOrEmpty(modelEntry)) return "";
        if (!modelEntry.Contains('_'))
            return char.ToUpperInvariant(modelEntry[0]) + modelEntry[1..];
        var parts = modelEntry.Split('_', StringSplitOptions.RemoveEmptyEntries);
        return string.Concat(parts.Select(p =>
            char.ToUpperInvariant(p[0]) + (p.Length > 1 ? p[1..].ToLowerInvariant() : "")));
    }

    private static IReadOnlyDictionary<string, SsaCard> BuildReviewedUpgrades()
    {
        var reviewed = IroncladCatalog.BuildReviewedUpgradePairs(Ironclad)
            .ToDictionary(pair => pair.Base.Shell.Id, pair => pair.Upgraded, StringComparer.Ordinal);
        foreach (var entry in AllEntriesValue)
        {
            var card = entry.Card;
            var id = card.Shell.Id;
            if (reviewed.ContainsKey(id))
                continue;

            if (card.Shell.Rarity == CardRarity.Basic
                && card.Body.Operations is [DealDamageOp { Amount: IntExpr.Const { Value: 6 } } strike]
                && entry.CardId.StartsWith("Strike", StringComparison.Ordinal))
            {
                reviewed.Add(id, RewriteBody(card, _ => strike with { Amount = new IntExpr.Const(9) }));
                continue;
            }
            if (card.Shell.Rarity == CardRarity.Basic
                && card.Body.Operations is [GainBlockOp { Amount: IntExpr.Const { Value: 5 } } defend]
                && entry.CardId.StartsWith("Defend", StringComparison.Ordinal))
            {
                reviewed.Add(id, RewriteBody(card, _ => defend with { Amount = new IntExpr.Const(8) }));
                continue;
            }

            var upgraded = id switch
            {
                "Ironclad/Havoc" or "Defect/Zap" or "Defect/Dualcast" or "Colorless/Automation"
                    or "Ironclad/InfernalBlade" or "Defect/WhiteNoise" or "Fool/BlotOutTheSky"
                    when SsaPrelude.TryRewriteFixedEnergyCost(card, _ => 0, out var free) => free,
                "Silent/BulletTime" when SsaPrelude.TryRewriteFixedEnergyCost(card, _ => 2, out var cheaper) => cheaper,
                "Ironclad/Unrelenting" or "Silent/Pounce" or "Defect/Synthesis" => WithDamage(card, 20),
                "Defect/AdaptiveStrike" => WithDamage(card, 23),
                "Defect/MomentumStrike" => WithDamage(card, 15),
                "Necrobinder/Veilpiercer" => WithDamage(card, 13),
                "Necrobinder/Flatten" => RewriteBody(card, op => op is CustomOp damage
                    ? damage with { IntArgs = new Dictionary<string, IntExpr>(damage.IntArgs) { ["amount"] = new IntExpr.Const(16) } }
                    : op),
                "Regent/VoidForm" => card with
                {
                    Shell = card.Shell with { Keywords = card.Shell.Keywords.Where(k => k != CardKeyword.Ethereal).ToArray() }
                },
                "Colorless/Splash" => RewriteBody(card, op => op is SamplePoolOp sample ? sample with { Upgraded = true } : op),
                "Ironclad/BloodWall" => RewriteBody(card, op =>
                    op is GainBlockOp block ? block with { Amount = new IntExpr.Const(20) } : op),
                "Ironclad/OneTwoPunch" => RewriteBody(card, op =>
                    op is ApplyRuleOp rule ? rule with { Amount = new IntExpr.Const(2) } : op),
                "Ironclad/Pillage" or "Regent/MakeItSo" => RewriteBody(card, op =>
                    op is DealDamageOp damage ? damage with { Amount = new IntExpr.Const(9) } : op),
                "Ironclad/PerfectedStrike" or "Fool/WahSymphony" => RewriteBody(card, op =>
                    op is RatioScaleOp scale ? scale with { Multiplier = id == "Ironclad/PerfectedStrike" ? 3 : 6 } : op),
                "Ironclad/Cinder" => RewriteBody(card, op =>
                    op is DealDamageOp damage ? damage with { Amount = new IntExpr.Const(24) } : op),
                "Silent/Neutralize" => RewriteBody(card, op => op switch
                {
                    DealDamageOp damage => damage with { Amount = new IntExpr.Const(4) },
                    ModifyPowerOp weak => weak with { Amount = new IntExpr.Const(2) },
                    _ => op
                }),
                "Silent/Survivor" => RewriteBody(card, op =>
                    op is GainBlockOp block ? block with { Amount = new IntExpr.Const(11) } : op),
                "Fool/WahChoKi" => RewriteBody(card, op => op switch
                {
                    DealDamageOp damage => damage with { Amount = new IntExpr.Const(10) },
                    GainBlockOp block => block with { Amount = new IntExpr.Const(10) },
                    DrawCardsOp draw => draw with { Count = new IntExpr.Const(2) },
                    _ => op
                }),
                "Colorless/DarkShackles" => RewriteBody(card, op =>
                    op is ModifyPowerOp power ? power with { Amount = new IntExpr.Const(15) } : op),
                "Colorless/DramaticEntrance" => RewriteBody(card, op =>
                    op is DealDamageOp damage ? damage with { Amount = new IntExpr.Const(15) } : op),
                "Colorless/Panache" => RewriteBody(card, op => op is OnEventOp ev
                    ? ev with
                    {
                        Body = RewriteRegion(ev.Body, child => child is IfOp trigger
                            ? trigger with { Then = RewriteRegion(trigger.Then, payoff =>
                                payoff is DealDamageOp damage ? damage with { Amount = new IntExpr.Const(14) } : payoff) }
                            : child)
                    }
                    : op),
                "Colorless/Discovery" => card with
                {
                    Shell = card.Shell with { Keywords = card.Shell.Keywords.Where(k => k != CardKeyword.Exhaust).ToArray() }
                },
                _ => null
            };
            if (upgraded is not null)
                reviewed.Add(id, upgraded);
        }
        return reviewed;

        static SsaCard WithDamage(SsaCard card, int amount) =>
            RewriteBody(card, op => op is DealDamageOp damage ? damage with { Amount = new IntExpr.Const(amount) } : op);

        static SsaCard RewriteBody(SsaCard card, Func<SsaOp, SsaOp> rewrite) =>
            card with { Body = RewriteRegion(card.Body, rewrite) };

        static SsaRegion RewriteRegion(SsaRegion region, Func<SsaOp, SsaOp> rewrite) =>
            region with { Operations = region.Operations.Select(rewrite).ToArray() };
    }

    private static IReadOnlyList<VanillaCardEntry> BuildAllEntries()
    {
        var list = new List<VanillaCardEntry>(481);
        void AddPool(string charId, IReadOnlyList<SsaCard> cards)
        {
            foreach (var c in cards)
            {
                var id = c.Shell.Id.Contains('/') ? c.Shell.Id.Split('/')[1] : c.Shell.Id;
                list.Add(new VanillaCardEntry(charId, id, c));
            }
        }
        AddPool("ironclad", Ironclad);
        AddPool("silent", Silent);
        AddPool("defect", Defect);
        AddPool("necrobinder", Necrobinder);
        AddPool("regent", Regent);
        AddPool("fool", Fool);
        AddPool("colorless", Colorless);
        return list;
    }

    private static Dictionary<string, VanillaCardEntry> BuildByCardId()
    {
        var dict = new Dictionary<string, VanillaCardEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in AllEntriesValue)
            dict.TryAdd(e.CardId, e);
        return dict;
    }
}
