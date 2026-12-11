using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record VanillaCardEntry(string CharacterId, string CardId, SsaCard Card)
{
    public int MaxUpgradeLevel { get; init; } = 1;
    public bool IsSynthesisReference => !Card.Shell.ExcludeFromSynthesis;
}

/// <summary>
/// Unified registry of all lowered vanilla STS2 reference catalogs across characters + Colorless.
/// Used for synthesis reference calibration, semantic card-name/portrait matching, and optional
/// visual-only vanilla description rewriting.
/// </summary>
public static class VanillaCatalogRegistry
{
    private sealed record Pool(string Id, IReadOnlyList<SsaCard> Cards, IReadOnlyList<SsaCard> Upgrades);

    private static Pool DefinePool(string id, Func<bool, IReadOnlyList<SsaCard>> build) =>
        new(id, build(false), build(true));

    private static readonly Pool[] Pools =
    [
        DefinePool("ironclad", IroncladCatalog.BuildAll),
        DefinePool("silent", SilentCatalog.BuildAll),
        DefinePool("defect", DefectCatalog.BuildAll),
        DefinePool("necrobinder", NecrobinderCatalog.BuildAll),
        DefinePool("regent", RegentCatalog.BuildAll),
        DefinePool("fool", FoolCatalog.BuildAll),
        DefinePool("colorless", ColorlessCatalog.BuildAll)
    ];

    private static readonly Dictionary<string, Pool> ByCharacter =
        Pools.ToDictionary(pool => pool.Id, StringComparer.OrdinalIgnoreCase);
    public static IReadOnlyList<VanillaCardEntry> SynthesisEntries { get; } =
        Pools.SelectMany(pool => pool.Cards.Select(card =>
            new VanillaCardEntry(pool.Id, card.Shell.Id.Split('/')[^1], card))).ToArray();
    /// <summary>All vanilla cards shown in the character and colorless sections of the card library.</summary>
    public static IReadOnlyList<VanillaCardEntry> AllEntries { get; } =
        [.. SynthesisEntries, .. SupplementalVanillaCatalog.Entries];

    /// <summary>The regular rewards and character starters within the card library.</summary>
    public static IReadOnlyList<VanillaCardEntry> RewardAndStarterEntries { get; } =
        AllEntries.Where(entry => entry.Card.Shell.Rarity is CardRarity.Basic or CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare).ToArray();

    private static readonly Dictionary<string, VanillaCardEntry> ByCardId =
        AllEntries.ToDictionary(entry => entry.CardId, StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, VanillaCardEntry> ByShellId =
        AllEntries.ToDictionary(entry => entry.Card.Shell.Id, StringComparer.Ordinal);
    private static readonly Dictionary<string, SsaCard> ReviewedUpgrades =
        Pools.SelectMany(pool => pool.Upgrades).ToDictionary(card => card.Shell.Id, StringComparer.Ordinal);

    public static IReadOnlyList<SsaCard> Ironclad => ByCharacter["ironclad"].Cards;
    public static IReadOnlyList<SsaCard> Silent => ByCharacter["silent"].Cards;
    public static IReadOnlyList<SsaCard> Defect => ByCharacter["defect"].Cards;
    public static IReadOnlyList<SsaCard> Necrobinder => ByCharacter["necrobinder"].Cards;
    public static IReadOnlyList<SsaCard> Regent => ByCharacter["regent"].Cards;
    public static IReadOnlyList<SsaCard> Fool => ByCharacter["fool"].Cards;
    public static IReadOnlyList<SsaCard> Colorless => ByCharacter["colorless"].Cards;

    public static bool TryGetReviewedUpgrade(SsaCard baseCard, out SsaCard upgraded) =>
        TryGetAtUpgradeLevel(baseCard, 1, out upgraded);

    public static bool TryGetAtUpgradeLevel(SsaCard baseCard, int level, out SsaCard card)
    {
        if (level == 0 && ByShellId.TryGetValue(baseCard.Shell.Id, out var entry))
        {
            card = entry.Card;
            return true;
        }
        if (level == 1)
            return ReviewedUpgrades.TryGetValue(baseCard.Shell.Id, out card!) || SupplementalVanillaCatalog.TryGetFirstUpgrade(baseCard.Shell.Id, out card!);
        card = null!;
        return false;
    }

    public static IReadOnlyList<SsaCard> GetByCharacter(string characterId) =>
        ByCharacter.TryGetValue(characterId, out var pool) ? pool.Cards : [];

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
}
