using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public readonly record struct RarityTypeQuota(
    CardRarity Rarity,
    int AttackCount,
    int SkillCount,
    int PowerCount)
{
    public int Total => AttackCount + SkillCount + PowerCount;
}

/// <summary>
/// Vanilla STS2 singleplayer non-Basic card pool quotas and archetype frequency presets
/// extracted directly from sts2.dll (plus open registration for third-party character mods).
/// </summary>
public sealed record CharacterPoolProfile(
    string CharacterId,
    IReadOnlyList<RarityTypeQuota> Quotas,
    CharacterFrequencyConfig? Frequency = null)
{
    public int TotalCards => Quotas.Sum(q => q.Total);

    public static CharacterPoolProfile Ironclad { get; } = new("ironclad",
    [
        new(CardRarity.Common,   AttackCount: 13, SkillCount: 7,  PowerCount: 0),
        new(CardRarity.Uncommon, AttackCount: 14, SkillCount: 12, PowerCount: 9),
        new(CardRarity.Rare,     AttackCount: 7,  SkillCount: 9,  PowerCount: 9),
        new(CardRarity.Ancient,  AttackCount: 1,  SkillCount: 0,  PowerCount: 1)
    ],
    new CharacterFrequencyConfig
    {
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 74.0,
            [SsaPatternKind.ResourceIfElse] = 10.0,
            [SsaPatternKind.EventTrigger] = 8.0,
            [SsaPatternKind.ExhaustForEach] = 5.0,
            [SsaPatternKind.RepeatOrRatio] = 3.0
        },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["strength"] = 2.8, ["vulnerable"] = 2.6, ["plating"] = 1.6, ["weak"] = 1.2
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["giant_rock"] = 2.2
        },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["card_exhausted"] = 2.6, ["owner_hp_lost_during_turn"] = 2.4, ["vulnerable_applied"] = 2.0, ["block_gained"] = 1.6
        }
    });

    public static CharacterPoolProfile Silent { get; } = new("silent",
    [
        new(CardRarity.Common,   AttackCount: 9,  SkillCount: 11, PowerCount: 0),
        new(CardRarity.Uncommon, AttackCount: 11, SkillCount: 17, PowerCount: 7),
        new(CardRarity.Rare,     AttackCount: 4,  SkillCount: 12, PowerCount: 9),
        new(CardRarity.Ancient,  AttackCount: 1,  SkillCount: 0,  PowerCount: 1)
    ],
    new CharacterFrequencyConfig
    {
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 76.0,
            [SsaPatternKind.ResourceIfElse] = 9.0,
            [SsaPatternKind.EventTrigger] = 8.0,
            [SsaPatternKind.ExhaustForEach] = 4.0,
            [SsaPatternKind.RepeatOrRatio] = 3.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 0.9, ["block"] = 1.1, ["token"] = 2.2, ["power_buff"] = 0.8,
            ["power_debuff"] = 1.8, ["resource"] = 0.7, ["draw"] = 1.5, ["clone"] = 0.7
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["shiv"] = 4.0 },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["poison"] = 3.8, ["dexterity"] = 2.0, ["weak"] = 1.8, ["intangible"] = 0.7
        },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["card_drawn"] = 2.2, ["card_played"] = 2.0, ["card_exhausted"] = 1.6
        },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["shiv"] = 3.5, ["skill"] = 1.8 }
    });

    public static CharacterPoolProfile Defect { get; } = new("defect",
    [
        new(CardRarity.Common,   AttackCount: 13, SkillCount: 8,  PowerCount: 0),
        new(CardRarity.Uncommon, AttackCount: 8,  SkillCount: 17, PowerCount: 10),
        new(CardRarity.Rare,     AttackCount: 8,  SkillCount: 7,  PowerCount: 9),
        new(CardRarity.Ancient,  AttackCount: 0,  SkillCount: 1,  PowerCount: 1)
    ],
    new CharacterFrequencyConfig
    {
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 74.0,
            [SsaPatternKind.ResourceIfElse] = 10.0,
            [SsaPatternKind.EventTrigger] = 8.0,
            [SsaPatternKind.ExhaustForEach] = 4.0,
            [SsaPatternKind.RepeatOrRatio] = 4.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 0.9, ["block"] = 1.0, ["orb"] = 3.4, ["power_buff"] = 1.2,
            ["token"] = 1.2, ["status_draw"] = 1.5, ["resource"] = 1.0, ["draw"] = 1.1
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["fuel"] = 2.6 },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["focus"] = 4.0, ["plating"] = 1.3 },
        OrbWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["lightning"] = 1.4, ["frost"] = 1.4, ["dark"] = 0.9, ["plasma"] = 0.6
        },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["turn_start"] = 2.0, ["turn_end"] = 2.2, ["card_played"] = 1.6
        },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["status"] = 2.8, ["power"] = 2.0 }
    });

    public static CharacterPoolProfile Necrobinder { get; } = new("necrobinder",
    [
        new(CardRarity.Common,   AttackCount: 12, SkillCount: 8,  PowerCount: 0),
        new(CardRarity.Uncommon, AttackCount: 12, SkillCount: 14, PowerCount: 9),
        new(CardRarity.Rare,     AttackCount: 7,  SkillCount: 9,  PowerCount: 8),
        new(CardRarity.Ancient,  AttackCount: 1,  SkillCount: 0,  PowerCount: 1)
    ],
    new CharacterFrequencyConfig
    {
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 73.0,
            [SsaPatternKind.ResourceIfElse] = 10.0,
            [SsaPatternKind.EventTrigger] = 9.0,
            [SsaPatternKind.ExhaustForEach] = 5.0,
            [SsaPatternKind.RepeatOrRatio] = 3.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 0.9, ["block"] = 1.0, ["token"] = 2.2, ["power_debuff"] = 2.1,
            ["power_buff"] = 0.7, ["draw"] = 1.0, ["resource"] = 0.7
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["soul"] = 3.0, ["sweeping_gaze"] = 2.6 },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["doom"] = 4.2, ["vulnerable"] = 1.5, ["weak"] = 1.4 },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["card_exhausted"] = 2.2, ["turn_end"] = 1.8 }
    });

    public static CharacterPoolProfile Regent { get; } = new("regent",
    [
        new(CardRarity.Common,   AttackCount: 9,  SkillCount: 11, PowerCount: 0),
        new(CardRarity.Uncommon, AttackCount: 11, SkillCount: 16, PowerCount: 8),
        new(CardRarity.Rare,     AttackCount: 9,  SkillCount: 7,  PowerCount: 9),
        new(CardRarity.Ancient,  AttackCount: 1,  SkillCount: 0,  PowerCount: 1)
    ],
    new CharacterFrequencyConfig
    {
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 74.0,
            [SsaPatternKind.ResourceIfElse] = 12.0,
            [SsaPatternKind.EventTrigger] = 7.0,
            [SsaPatternKind.ExhaustForEach] = 3.0,
            [SsaPatternKind.RepeatOrRatio] = 4.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 0.9, ["block"] = 1.0, ["token"] = 2.0, ["resource"] = 2.2,
            ["power_buff"] = 0.9, ["draw"] = 0.9
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["minion_strike"] = 2.4, ["minion_dive_bomb"] = 1.8, ["minion_sacrifice"] = 1.6,
            ["sovereign_blade"] = 1.8, ["luminesce"] = 1.6
        },
        ResourceWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["star"] = 3.2, ["forge"] = 3.0 },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["plating"] = 2.2, ["strength"] = 1.4 },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["minion"] = 3.2 }
    });

    public static CharacterPoolProfile Fool { get; } = new("fool",
    [
        new(CardRarity.Common,   AttackCount: 13, SkillCount: 8,  PowerCount: 0),
        new(CardRarity.Uncommon, AttackCount: 14, SkillCount: 13, PowerCount: 8),
        new(CardRarity.Rare,     AttackCount: 7,  SkillCount: 7,  PowerCount: 9),
        new(CardRarity.Ancient,  AttackCount: 1,  SkillCount: 0,  PowerCount: 1)
    ],
    new CharacterFrequencyConfig
    {
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 73.0,
            [SsaPatternKind.ResourceIfElse] = 10.0,
            [SsaPatternKind.EventTrigger] = 9.0,
            [SsaPatternKind.ExhaustForEach] = 4.0,
            [SsaPatternKind.RepeatOrRatio] = 4.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 1.0, ["block"] = 1.0, ["token"] = 2.0, ["resource"] = 1.6,
            ["status_draw"] = 1.5, ["draw"] = 1.2, ["power_buff"] = 0.7
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["joy"] = 3.0, ["the_shot"] = 2.2 },
        ResourceWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["arrow_slot"] = 3.0 },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["wah"] = 2.5, ["cho"] = 2.5, ["ki"] = 2.5, ["shoot"] = 2.2
        }
    });

    public static CharacterPoolProfile Colorless { get; } = new("colorless",
    [
        new(CardRarity.Common,   AttackCount: 0,  SkillCount: 0,  PowerCount: 0),
        new(CardRarity.Uncommon, AttackCount: 10, SkillCount: 16, PowerCount: 6),
        new(CardRarity.Rare,     AttackCount: 6,  SkillCount: 10, PowerCount: 6),
        new(CardRarity.Ancient,  AttackCount: 0,  SkillCount: 0,  PowerCount: 0)
    ],
    new CharacterFrequencyConfig
    {
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 76.0,
            [SsaPatternKind.ResourceIfElse] = 10.0,
            [SsaPatternKind.EventTrigger] = 7.0,
            [SsaPatternKind.ExhaustForEach] = 3.0,
            [SsaPatternKind.RepeatOrRatio] = 4.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 0.9, ["block"] = 1.0, ["sample_pool"] = 2.2, ["draw"] = 1.5,
            ["power_buff"] = 1.1, ["power_debuff"] = 1.0, ["resource"] = 0.9
        }
    });

    public static IReadOnlyList<CharacterPoolProfile> AllPlayableCharacters { get; } =
    [
        Ironclad, Silent, Defect, Necrobinder, Regent, Fool
    ];

    public static IReadOnlyList<CharacterPoolProfile> AllBuiltIns { get; } =
    [
        Ironclad, Silent, Defect, Necrobinder, Regent, Fool, Colorless
    ];

    public static CharacterPoolProfile ForCharacter(string characterId) =>
        AllBuiltIns.FirstOrDefault(p => string.Equals(p.CharacterId, characterId, StringComparison.OrdinalIgnoreCase))
        ?? throw new KeyNotFoundException($"Unknown character pool profile '{characterId}'.");

    public IReadOnlyList<(CardRarity Rarity, CardType Type, int Cost)> BuildShellPlan(int seed)
    {
        var rng = new Random(seed ^ StringComparer.Ordinal.GetHashCode(CharacterId));
        var plan = new List<(CardRarity Rarity, CardType Type, int Cost)>(TotalCards);

        foreach (var q in Quotas)
        {
            var a = q.AttackCount;
            var s = q.SkillCount;
            var p = q.PowerCount;
            var index = 0;

            // Round-robin interleave Attacks, Skills, Powers within each rarity tier
            while (a > 0 || s > 0 || p > 0)
            {
                if (a > 0) { plan.Add((q.Rarity, CardType.Attack, SampleCost(q.Rarity, CardType.Attack, index++, rng))); a--; }
                if (s > 0) { plan.Add((q.Rarity, CardType.Skill,  SampleCost(q.Rarity, CardType.Skill,  index++, rng))); s--; }
                if (p > 0) { plan.Add((q.Rarity, CardType.Power,  SampleCost(q.Rarity, CardType.Power,  index++, rng))); p--; }
            }
        }

        return plan;
    }

    private static int SampleCost(CardRarity rarity, CardType type, int index, Random rng) => (rarity, type) switch
    {
        // Keep starter slots 0..3 low-cost (0-1) so starting hands are always smoothly playable.
        (CardRarity.Common, _) when index < 4 => index % 2,
        (CardRarity.Common, _) => rng.Next(10) < 3 ? 0 : (rng.Next(10) < 8 ? 1 : 2),
        (CardRarity.Uncommon, CardType.Power) => rng.Next(10) < 6 ? 1 : 2,
        (CardRarity.Uncommon, _) => rng.Next(10) < 2 ? 0 : (rng.Next(10) < 7 ? 1 : 2),
        (CardRarity.Rare, CardType.Power) => rng.Next(10) < 4 ? 1 : (rng.Next(10) < 8 ? 2 : 3),
        (CardRarity.Rare, _) => rng.Next(10) < 2 ? 0 : (rng.Next(10) < 6 ? 1 : (rng.Next(10) < 9 ? 2 : 3)),
        (CardRarity.Ancient, _) => 1 + (index % 2),
        _ => 1
    };
}
