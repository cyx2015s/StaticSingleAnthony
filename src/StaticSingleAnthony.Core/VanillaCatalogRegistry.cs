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

    public static IReadOnlyList<VanillaCardEntry> AllEntries => AllEntriesValue;

    public static IReadOnlyList<SsaCard> GetByCharacter(string characterId) =>
        ByCharacter.TryGetValue(characterId, out var list) ? list : [];

    public static bool TryGetByCardId(string cardId, out VanillaCardEntry entry) =>
        ByCardId.TryGetValue(cardId, out entry!);

    public static bool TryGetByModelEntry(string modelEntry, out VanillaCardEntry entry)
    {
        var pascal = ToPascalCase(modelEntry);
        if (ByCardId.TryGetValue(pascal, out entry!)) return true;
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
