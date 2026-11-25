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
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 79.0,
            [SsaPatternKind.RepeatOrRatio] = 16.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.ExhaustForEach] = 3.0,
            [SsaPatternKind.EventTrigger] = 2.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 79.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.EventTrigger] = 8.0,
            [SsaPatternKind.ExhaustForEach] = 8.0,
            [SsaPatternKind.RepeatOrRatio] = 5.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 1.2, ["block"] = 1.1, ["power_buff"] = 1.4, ["power_debuff"] = 1.6,
            ["resource"] = 0.7, ["draw"] = 0.9, ["token"] = 0.14, ["discard"] = 0.0
        },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["strength"] = 3.2, ["vulnerable"] = 3.2, ["vigor"] = 1.6, ["plating"] = 1.5, ["weak"] = 1.1, ["thorns"] = 0.8
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["giant_rock"] = 1.0
        },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["card_exhausted"] = 2.8, ["owner_hp_lost_during_turn"] = 2.4, ["vulnerable_applied"] = 2.0, ["block_gained"] = 1.5
        },
        KeywordWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["exhaust"] = 1.4, ["ethereal"] = 0.6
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
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 82.0,
            [SsaPatternKind.RepeatOrRatio] = 13.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.ExhaustForEach] = 3.0,
            [SsaPatternKind.EventTrigger] = 2.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 82.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.EventTrigger] = 9.0,
            [SsaPatternKind.ExhaustForEach] = 4.0,
            [SsaPatternKind.RepeatOrRatio] = 5.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 0.9, ["block"] = 1.1, ["token"] = 1.6, ["power_buff"] = 1.0,
            ["power_debuff"] = 2.2, ["resource"] = 0.5, ["draw"] = 1.6, ["discard"] = 1.7, ["clone"] = 0.7
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["shiv"] = 4.5 },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["poison"] = 4.0, ["weak"] = 2.0, ["dexterity"] = 1.8, ["draw_next_turn"] = 1.5,
            ["block_next_turn"] = 1.4, ["thorns"] = 1.1, ["intangible"] = 0.7
        },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["card_drawn"] = 2.4, ["card_played"] = 2.2, ["card_exhausted"] = 1.3
        },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["shiv"] = 3.5, ["skill"] = 1.8 },
        KeywordWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["sly"] = 2.2, ["innate"] = 1.4, ["retain"] = 1.2, ["exhaust"] = 1.0
        }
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
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 81.0,
            [SsaPatternKind.RepeatOrRatio] = 14.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.ExhaustForEach] = 3.0,
            [SsaPatternKind.EventTrigger] = 2.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 81.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.EventTrigger] = 8.0,
            [SsaPatternKind.ExhaustForEach] = 5.0,
            [SsaPatternKind.RepeatOrRatio] = 6.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 0.9, ["block"] = 1.0, ["orb"] = 4.2, ["power_buff"] = 1.4,
            ["token"] = 0.9, ["status_draw"] = 0.4, ["resource"] = 1.3, ["draw"] = 1.5, ["discard"] = 0.0
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["fuel"] = 2.8, ["slimed"] = 1.2, ["dazed"] = 1.2, ["burn"] = 1.0, ["void"] = 0.8
        },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["focus"] = 4.2, ["energy_next_turn"] = 1.6, ["plating"] = 1.2, ["artifact"] = 1.1
        },
        ResourceWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["orb_slot"] = 2.2, ["energy"] = 1.4 },
        OrbWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["lightning"] = 1.8, ["frost"] = 1.7, ["dark"] = 1.1, ["plasma"] = 0.7, ["glass"] = 0.8
        },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["turn_start"] = 2.0, ["turn_end"] = 2.2, ["card_played"] = 1.6
        },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["status"] = 2.5, ["power"] = 2.0 }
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
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 81.0,
            [SsaPatternKind.RepeatOrRatio] = 14.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.ExhaustForEach] = 3.0,
            [SsaPatternKind.EventTrigger] = 2.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 80.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.EventTrigger] = 9.0,
            [SsaPatternKind.ExhaustForEach] = 6.0,
            [SsaPatternKind.RepeatOrRatio] = 5.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 0.9, ["block"] = 0.9, ["token"] = 1.8, ["power_debuff"] = 2.4,
            ["power_buff"] = 0.8, ["draw"] = 0.9, ["resource"] = 1.9, ["discard"] = 0.0
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["soul"] = 4.0, ["sweeping_gaze"] = 1.1 },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["doom"] = 4.6, ["weak"] = 1.5, ["vulnerable"] = 1.5, ["energy_next_turn"] = 1.4, ["strength"] = 1.2
        },
        ResourceWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["osty_summon"] = 3.6, ["energy"] = 1.0 },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["card_exhausted"] = 2.2, ["turn_end"] = 1.8 },
        KeywordWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["ethereal"] = 1.8, ["exhaust"] = 1.1 }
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
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 81.0,
            [SsaPatternKind.RepeatOrRatio] = 14.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.ExhaustForEach] = 3.0,
            [SsaPatternKind.EventTrigger] = 2.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 83.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.EventTrigger] = 8.0,
            [SsaPatternKind.ExhaustForEach] = 4.0,
            [SsaPatternKind.RepeatOrRatio] = 5.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 0.9, ["block"] = 0.9, ["token"] = 1.4, ["resource"] = 2.6,
            ["power_buff"] = 1.1, ["draw"] = 1.0, ["sample_pool"] = 0.65, ["discard"] = 0.0
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["sovereign_blade"] = 2.4, ["minion_strike"] = 1.4, ["minion_dive_bomb"] = 1.0,
            ["minion_sacrifice"] = 1.0, ["luminesce"] = 1.0
        },
        ResourceWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["star"] = 3.5, ["forge"] = 3.4 },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["strength"] = 1.6, ["plating"] = 1.6, ["vigor"] = 1.5, ["draw_next_turn"] = 1.6, ["energy_next_turn"] = 1.5
        },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["minion"] = 2.6 },
        KeywordWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["retain"] = 1.8 }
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
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 81.0,
            [SsaPatternKind.RepeatOrRatio] = 14.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.ExhaustForEach] = 3.0,
            [SsaPatternKind.EventTrigger] = 2.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 81.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.EventTrigger] = 9.0,
            [SsaPatternKind.ExhaustForEach] = 5.0,
            [SsaPatternKind.RepeatOrRatio] = 5.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 1.0, ["block"] = 1.0, ["token"] = 1.5, ["resource"] = 2.2,
            ["power_buff"] = 1.8, ["status_draw"] = 0.65, ["draw"] = 1.2, ["discard"] = 0.2
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["joy"] = 2.2, ["the_shot"] = 2.2, ["sadness"] = 3.2
        },
        ResourceWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["arrow_slot"] = 3.6 },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["stretch"] = 3.4, ["aim"] = 3.2, ["energy_next_turn"] = 1.6, ["thorns"] = 1.1
        },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["wah"] = 2.5, ["cho"] = 2.5, ["ki"] = 2.5, ["shoot"] = 2.2
        },
        KeywordWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["retain"] = 1.4 }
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
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 82.0,
            [SsaPatternKind.RepeatOrRatio] = 14.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.ExhaustForEach] = 2.0,
            [SsaPatternKind.EventTrigger] = 2.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 83.0,
            [SsaPatternKind.ResourceIfElse] = 0.0,
            [SsaPatternKind.EventTrigger] = 8.0,
            [SsaPatternKind.ExhaustForEach] = 4.0,
            [SsaPatternKind.RepeatOrRatio] = 5.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 1.0, ["block"] = 1.1, ["sample_pool"] = 2.2, ["draw"] = 1.6,
            ["power_buff"] = 1.3, ["power_debuff"] = 1.0, ["resource"] = 0.6, ["discard"] = 0.0
        },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["strength"] = 1.8, ["dexterity"] = 1.4, ["vigor"] = 1.6, ["plating"] = 1.4,
            ["artifact"] = 1.3, ["block_next_turn"] = 1.4, ["draw_next_turn"] = 1.2
        },
        KeywordWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["innate"] = 1.6, ["retain"] = 1.6, ["exhaust"] = 1.1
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
