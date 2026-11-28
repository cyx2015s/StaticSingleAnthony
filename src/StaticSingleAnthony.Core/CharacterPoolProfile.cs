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

public sealed record ShellSpec(
    CardRarity Rarity,
    CardType Type,
    int Cost,
    int StarCost = -1,
    bool HasEnergyCostX = false,
    bool HasStarCostX = false);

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
        StrictAllowlists = true,
        CorpusBlendWeight = 0.0,
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 71.0,
            [SsaPatternKind.RepeatOrRatio] = 15.0,
            [SsaPatternKind.ResourceIfElse] = 5.0,
            [SsaPatternKind.ExhaustForEach] = 4.0,
            [SsaPatternKind.EventTrigger] = 5.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 71.0,
            [SsaPatternKind.ResourceIfElse] = 5.0,
            [SsaPatternKind.EventTrigger] = 8.0,
            [SsaPatternKind.ExhaustForEach] = 7.0,
            [SsaPatternKind.RepeatOrRatio] = 9.0
        },
        PowerPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.EventTrigger] = 72.0,
            [SsaPatternKind.Direct] = 28.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 1.2, ["block"] = 1.1, ["power_buff"] = 1.3, ["power_debuff"] = 1.5,
            ["resource"] = 0.8, ["draw"] = 0.9, ["token"] = 0.0, ["discard"] = 0.0, ["clone"] = 0.4
        },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["strength"] = 3.2, ["vulnerable"] = 3.2, ["plating"] = 0.9, ["weak"] = 0.5,
            ["strength_this_turn"] = 0.5, ["strength_gain"] = 0.35
        },
        ResourceWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["hp"] = 2.4, ["energy"] = 2.0, ["max_hp"] = 0.4
        },
        CounterWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["cards_exhausted_this_turn"] = 3.0, ["hp_loss_events_combat"] = 2.4, ["hp_loss_events_this_turn"] = 1.8,
            ["cards_with_strike_tag_or_name"] = 2.0, ["attacks_played_this_turn"] = 0.4
        },
        RuleWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["retain_block_between_turns"] = 1.5, ["corruption_skills_free"] = 1.2,
            ["damage_mult_rule"] = 1.2, ["turn_card_mult_rule"] = 1.0
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["giant_rock"] = 1.0
        },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["card_exhausted"] = 2.8, ["owner_hp_lost_during_turn"] = 2.4, ["vulnerable_applied"] = 2.0,
            ["block_gained"] = 1.5, ["turn_start"] = 1.8, ["turn_end"] = 0.8, ["card_played"] = 1.4,
            ["attack_received"] = 0.8, ["card_drawn"] = 0.4
        },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["attack"] = 2.0, ["skill"] = 1.4, ["non_attack"] = 1.2, ["gains_block"] = 1.0, ["strike"] = 1.8
        },
        KeywordWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["exhaust"] = 1.5, ["innate"] = 0.25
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
        StrictAllowlists = true,
        CorpusBlendWeight = 0.0,
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 76.0,
            [SsaPatternKind.RepeatOrRatio] = 13.0,
            [SsaPatternKind.ResourceIfElse] = 5.0,
            [SsaPatternKind.ExhaustForEach] = 0.0,
            [SsaPatternKind.EventTrigger] = 6.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 76.0,
            [SsaPatternKind.ResourceIfElse] = 5.0,
            [SsaPatternKind.EventTrigger] = 9.0,
            [SsaPatternKind.ExhaustForEach] = 0.0,
            [SsaPatternKind.RepeatOrRatio] = 10.0
        },
        PowerPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.EventTrigger] = 75.0,
            [SsaPatternKind.Direct] = 25.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 0.9, ["block"] = 1.1, ["token"] = 1.6, ["power_buff"] = 1.0,
            ["power_debuff"] = 2.2, ["resource"] = 0.5, ["draw"] = 1.6, ["discard"] = 1.7, ["clone"] = 0.6
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["shiv"] = 4.5 },
        ResourceWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["energy"] = 1.5 },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["poison"] = 4.0, ["weak"] = 2.0, ["vulnerable"] = 0.4, ["dexterity"] = 1.8, ["dexterity_this_turn"] = 1.1, ["draw_next_turn"] = 1.5,
            ["block_next_turn"] = 1.4, ["energy_next_turn"] = 1.2, ["thorns"] = 1.0, ["intangible"] = 0.6
        },
        CounterWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["cards_discarded_this_turn"] = 3.2, ["skills_played_this_turn"] = 2.5, ["attacks_played_this_turn"] = 2.0,
            ["cards_played_this_turn"] = 1.8, ["cards_drawn_this_combat"] = 1.4
        },
        RuleWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["keep_block_next_turn"] = 2.0, ["damage_mult_rule"] = 1.0,
            ["silent_poison_extra_triggers"] = 1.1, ["silent_shiv_bonus_damage"] = 1.2,
            ["silent_shivs_hit_all"] = 0.8, ["silent_well_laid_plans"] = 0.7,
            ["silent_replay_next_skills"] = 0.9, ["silent_double_block_this_turn"] = 0.8,
            ["silent_double_attack_next_turn"] = 0.8, ["silent_played_skills_gain_sly"] = 0.7
        },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["card_drawn"] = 2.2, ["card_drawn_during_turn"] = 1.4, ["card_played"] = 2.0, ["card_discarded"] = 2.5,
            ["attack_unblocked_damage"] = 1.6, ["turn_start"] = 1.8, ["turn_end"] = 0.5
        },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["shiv"] = 3.5, ["skill"] = 2.2, ["attack"] = 1.6 },
        KeywordWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["sly"] = 2.2, ["innate"] = 1.4, ["retain"] = 1.2, ["exhaust"] = 1.0
        }
    });

    public static CharacterPoolProfile Defect { get; } = new("defect",
    [
        new(CardRarity.Common,   AttackCount: 12, SkillCount: 8,  PowerCount: 0),
        new(CardRarity.Uncommon, AttackCount: 8,  SkillCount: 17, PowerCount: 10),
        new(CardRarity.Rare,     AttackCount: 8,  SkillCount: 8,  PowerCount: 9),
        new(CardRarity.Ancient,  AttackCount: 0,  SkillCount: 1,  PowerCount: 1)
    ],
    new CharacterFrequencyConfig
    {
        StrictAllowlists = true,
        CorpusBlendWeight = 0.0,
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 77.0,
            [SsaPatternKind.RepeatOrRatio] = 12.0,
            [SsaPatternKind.ResourceIfElse] = 5.0,
            [SsaPatternKind.ExhaustForEach] = 0.0,
            [SsaPatternKind.EventTrigger] = 6.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 74.0,
            [SsaPatternKind.ResourceIfElse] = 6.0,
            [SsaPatternKind.EventTrigger] = 9.0,
            [SsaPatternKind.ExhaustForEach] = 0.0,
            [SsaPatternKind.RepeatOrRatio] = 11.0
        },
        PowerPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.EventTrigger] = 75.0,
            [SsaPatternKind.Direct] = 25.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 0.9, ["block"] = 1.0, ["orb"] = 5.4, ["power_buff"] = 1.6, ["power_debuff"] = 0.35,
            ["token"] = 0.0, ["status_draw"] = 0.3, ["resource"] = 1.5, ["draw"] = 2.0, ["discard"] = 0.0
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["fuel"] = 3.2, ["slimed"] = 0.45, ["dazed"] = 0.45, ["burn"] = 0.35, ["void"] = 0.30, ["wound"] = 0.30
        },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["focus"] = 5.0, ["focus_this_turn"] = 2.2, ["energy_next_turn"] = 1.8, ["weak"] = 0.4, ["vulnerable"] = 0.4
        },
        CounterWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["energy_spent_this_turn"] = 2.6, ["cards_played_this_turn"] = 1.8,
            ["lightning_channeled_combat"] = 1.5, ["frost_channeled_combat"] = 1.5,
            ["dark_channeled_combat"] = 1.1, ["plasma_channeled_combat"] = 0.9, ["glass_channeled_combat"] = 1.2,
            ["enemies_count"] = 1.4
        },
        RuleWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["defect_buffer"] = 1.1, ["defect_signal_boost"] = 0.9
        },
        ResourceWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["orb_slot"] = 2.8, ["energy"] = 1.6 },
        OrbWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["lightning"] = 1.8, ["frost"] = 1.7, ["dark"] = 1.1, ["plasma"] = 0.7, ["glass"] = 0.8
        },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["turn_start"] = 2.0, ["turn_end"] = 2.2, ["card_played"] = 1.6, ["card_generated"] = 0.8,
            ["lightning_evoked"] = 1.5, ["status_generated"] = 1.5, ["status_drawn_first"] = 1.2
        },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["status"] = 1.6, ["power"] = 2.6, ["attack"] = 1.2, ["skill"] = 1.0, ["zero_cost"] = 1.4
        },
        KeywordWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["exhaust"] = 1.0, ["innate"] = 0.7, ["retain"] = 0.5
        }
    });

    public static CharacterPoolProfile Necrobinder { get; } = new("necrobinder",
    [
        new(CardRarity.Common,   AttackCount: 12, SkillCount: 8,  PowerCount: 0),
        new(CardRarity.Uncommon, AttackCount: 12, SkillCount: 14, PowerCount: 9),
        new(CardRarity.Rare,     AttackCount: 8,  SkillCount: 9,  PowerCount: 8),
        new(CardRarity.Ancient,  AttackCount: 1,  SkillCount: 0,  PowerCount: 1)
    ],
    new CharacterFrequencyConfig
    {
        StrictAllowlists = true,
        CorpusBlendWeight = 0.0,
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 76.0,
            [SsaPatternKind.RepeatOrRatio] = 13.0,
            [SsaPatternKind.ResourceIfElse] = 5.0,
            [SsaPatternKind.ExhaustForEach] = 0.0,
            [SsaPatternKind.EventTrigger] = 6.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 76.0,
            [SsaPatternKind.ResourceIfElse] = 5.0,
            [SsaPatternKind.EventTrigger] = 9.0,
            [SsaPatternKind.ExhaustForEach] = 0.0,
            [SsaPatternKind.RepeatOrRatio] = 10.0
        },
        PowerPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.EventTrigger] = 75.0,
            [SsaPatternKind.Direct] = 25.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 0.9, ["block"] = 0.9, ["token"] = 1.8, ["power_debuff"] = 2.4,
            ["power_buff"] = 0.8, ["draw"] = 0.9, ["resource"] = 1.9, ["discard"] = 0.0, ["clone"] = 0.3
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["soul"] = 4.2, ["sweeping_gaze"] = 1.0 },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["doom"] = 4.6, ["weak"] = 1.5, ["vulnerable"] = 1.5, ["energy_next_turn"] = 1.4
        },
        CounterWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["ethereal_cards_played_combat"] = 3.2, ["cards_played_this_turn"] = 1.0, ["cards_drawn_this_turn"] = 0.8
        },
        RuleWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["turn_card_mult_rule"] = 1.2, ["necro_calcify"] = 1.6
        },
        ResourceWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["osty_summon"] = 3.6, ["energy"] = 0.8 },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["turn_start"] = 1.8, ["turn_end"] = 1.8, ["card_played"] = 1.4, ["card_drawn"] = 0.8,
            ["attack_unblocked_damage"] = 0.7, ["soul_played"] = 1.1, ["osty_loses_hp"] = 0.9,
            ["doom_applied"] = 1.1, ["debuff_applied"] = 1.0, ["ethereal_drawn"] = 0.9,
            ["ethereal_played"] = 0.9, ["creature_dies"] = 0.8
        },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["ethereal"] = 2.6, ["attack"] = 1.4, ["skill"] = 1.2, ["non_attack"] = 1.0,
            ["soul"] = 1.1, ["cost_at_least_2"] = 0.8
        },
        KeywordWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["ethereal"] = 2.8, ["retain"] = 1.3, ["exhaust"] = 1.0, ["innate"] = 0.4
        }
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
        StrictAllowlists = true,
        CorpusBlendWeight = 0.0,
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 77.0,
            [SsaPatternKind.RepeatOrRatio] = 14.0,
            [SsaPatternKind.ResourceIfElse] = 4.0,
            [SsaPatternKind.ExhaustForEach] = 0.0,
            [SsaPatternKind.EventTrigger] = 5.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 79.0,
            [SsaPatternKind.ResourceIfElse] = 5.0,
            [SsaPatternKind.EventTrigger] = 8.0,
            [SsaPatternKind.ExhaustForEach] = 0.0,
            [SsaPatternKind.RepeatOrRatio] = 8.0
        },
        PowerPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.EventTrigger] = 78.0,
            [SsaPatternKind.Direct] = 22.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 0.9, ["block"] = 0.9, ["token"] = 0.8, ["status_draw"] = 0.6, ["resource"] = 3.2,
            ["power_buff"] = 1.1, ["power_debuff"] = 0.8, ["draw"] = 1.0, ["sample_pool"] = 0.8, ["discard"] = 0.0
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["sovereign_blade"] = 2.0, ["minion_strike"] = 1.4, ["minion_dive_bomb"] = 1.0,
            ["minion_sacrifice"] = 1.0, ["debris"] = 2.0
        },
        ResourceWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["star"] = 4.2, ["forge"] = 3.2, ["energy"] = 1.0 },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["strength"] = 1.5, ["plating"] = 1.6, ["vigor"] = 1.5, ["draw_next_turn"] = 1.5, ["energy_next_turn"] = 1.4,
            ["block_next_turn"] = 1.2, ["star_next_turn"] = 1.8, ["weak"] = 0.8, ["vulnerable"] = 0.8
        },
        CounterWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["stars_gained_this_turn"] = 2.8, ["energy_spent_this_turn"] = 1.6, ["cards_played_this_turn"] = 1.4, ["skills_played_this_turn"] = 1.2,
            ["cards_generated_combat"] = 1.2, ["star_cost_cards_owned"] = 1.0
        },
        RuleWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["regent_sovereign_blade_all"] = 1.3, ["regent_sovereign_blade_block"] = 1.2, ["regent_sovereign_blade_replay"] = 1.1
        },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["turn_start"] = 2.0, ["turn_end"] = 1.6, ["card_played"] = 1.8, ["card_generated"] = 1.2, ["star_gained"] = 2.2, ["star_spent"] = 2.2,
            ["attack_damages_enemy"] = 1.0, ["energy_spent"] = 1.1
        },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["minion"] = 2.6, ["status"] = 1.5, ["skill"] = 1.4, ["attack"] = 1.2
        },
        KeywordWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["retain"] = 1.8, ["exhaust"] = 0.8, ["ethereal"] = 0.4, ["innate"] = 0.4
        }
    });

    public static CharacterPoolProfile Fool { get; } = new("fool",
    [
        new(CardRarity.Common,   AttackCount: 12, SkillCount: 8,  PowerCount: 0),
        new(CardRarity.Uncommon, AttackCount: 14, SkillCount: 13, PowerCount: 8),
        new(CardRarity.Rare,     AttackCount: 7,  SkillCount: 9,  PowerCount: 9),
        new(CardRarity.Ancient,  AttackCount: 1,  SkillCount: 0,  PowerCount: 1)
    ],
    new CharacterFrequencyConfig
    {
        StrictAllowlists = true,
        CorpusBlendWeight = 0.0,
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 77.0,
            [SsaPatternKind.RepeatOrRatio] = 14.0,
            [SsaPatternKind.ResourceIfElse] = 4.0,
            [SsaPatternKind.ExhaustForEach] = 0.0,
            [SsaPatternKind.EventTrigger] = 5.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 77.0,
            [SsaPatternKind.ResourceIfElse] = 5.0,
            [SsaPatternKind.EventTrigger] = 9.0,
            [SsaPatternKind.ExhaustForEach] = 0.0,
            [SsaPatternKind.RepeatOrRatio] = 9.0
        },
        PowerPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.EventTrigger] = 70.0,
            [SsaPatternKind.Direct] = 30.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 1.2, ["block"] = 1.2, ["token"] = 1.8, ["resource"] = 1.1,
            ["power_buff"] = 1.8, ["power_debuff"] = 0.8, ["status_draw"] = 0.65, ["draw"] = 1.2, ["discard"] = 0.0
        },
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["joy"] = 2.2, ["the_shot"] = 2.2, ["sadness"] = 3.2
        },
        ResourceWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["arrow_slot"] = 0.45, ["energy"] = 1.0 },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["stretch"] = 3.4, ["aim"] = 3.2, ["energy_next_turn"] = 1.6, ["vulnerable"] = 0.8, ["weak"] = 0.8
        },
        CounterWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["melodies_played_this_turn"] = 3.6,
            ["melody_wah_played_this_turn"] = 2.5, ["melody_cho_played_this_turn"] = 2.5, ["melody_ki_played_this_turn"] = 2.5,
            ["attacks_played_this_turn"] = 1.5
        },
        RuleWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage_mult_rule"] = 1.2
        },
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["turn_start"] = 1.8, ["turn_end"] = 1.4, ["card_played"] = 1.8, ["card_generated"] = 1.0,
            ["first_arrow_dislodged"] = 1.6, ["enemy_impaled"] = 1.4
        },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["wah"] = 2.5, ["cho"] = 2.5, ["ki"] = 2.5, ["shoot"] = 2.2, ["status"] = 1.2, ["attack"] = 1.0, ["skill"] = 1.0
        },
        KeywordWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["retain"] = 1.4, ["wah"] = 1.35, ["cho"] = 1.35, ["ki"] = 1.35, ["exhaust"] = 0.8, ["innate"] = 0.4
        }
    });

    public static CharacterPoolProfile Colorless { get; } = new("colorless",
    [
        new(CardRarity.Common,   AttackCount: 0,  SkillCount: 0,  PowerCount: 0),
        new(CardRarity.Uncommon, AttackCount: 10, SkillCount: 16, PowerCount: 6),
        new(CardRarity.Rare,     AttackCount: 5,  SkillCount: 10, PowerCount: 6),
        new(CardRarity.Ancient,  AttackCount: 0,  SkillCount: 0,  PowerCount: 0)
    ],
    new CharacterFrequencyConfig
    {
        StrictAllowlists = true,
        CorpusBlendWeight = 0.0,
        AttackPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 82.0,
            [SsaPatternKind.RepeatOrRatio] = 12.0,
            [SsaPatternKind.ResourceIfElse] = 3.0,
            [SsaPatternKind.ExhaustForEach] = 0.0,
            [SsaPatternKind.EventTrigger] = 3.0
        },
        SkillPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 85.0,
            [SsaPatternKind.ResourceIfElse] = 4.0,
            [SsaPatternKind.EventTrigger] = 6.0,
            [SsaPatternKind.ExhaustForEach] = 0.0,
            [SsaPatternKind.RepeatOrRatio] = 5.0
        },
        PowerPatternWeights = new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.EventTrigger] = 82.0,
            [SsaPatternKind.Direct] = 18.0
        },
        ActionFamilyWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 1.0, ["block"] = 1.1, ["sample_pool"] = 2.2, ["draw"] = 1.6,
            ["power_buff"] = 1.3, ["power_debuff"] = 1.0, ["resource"] = 0.6, ["discard"] = 0.0
        },
        PowerWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["strength"] = 1.8, ["dexterity"] = 1.5, ["vigor"] = 1.4, ["plating"] = 1.5,
            ["block_next_turn"] = 1.4, ["weak"] = 1.0, ["vulnerable"] = 1.0
        },
        ResourceWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["energy"] = 1.2, ["gold"] = 0.4
        },
        CounterWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["cards_played_this_turn"] = 1.8, ["attacks_played_this_turn"] = 1.0, ["skills_played_this_turn"] = 1.0,
            ["cards_played_combat"] = 1.4
        },
        RuleWeights = new Dictionary<string, double>(StringComparer.Ordinal),
        EventWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["turn_start"] = 2.4, ["turn_end"] = 1.4, ["card_played"] = 1.8, ["card_drawn"] = 1.2,
            ["draw_pile_shuffled"] = 0.9
        },
        PredicateWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["attack"] = 1.5, ["skill"] = 1.5, ["non_attack"] = 1.0, ["gains_block"] = 1.0,
            ["rare"] = 0.6, ["attack_or_skill"] = 1.0
        },
        IdiomWeights = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["cur_pwr_stateful_boulder"] = 5.0, ["cur_pwr_prep_time"] = 2.0, ["cur_atk_fatal_reward"] = 2.0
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

    public IReadOnlyList<(CardRarity Rarity, CardType Type, int Cost)> BuildShellPlan(int seed) =>
        BuildDetailedShellPlan(seed).Select(s => (s.Rarity, s.Type, s.Cost)).ToArray();

    public IReadOnlyList<ShellSpec> BuildDetailedShellPlan(
        int seed,
        SynthesisFreedomMode freedomMode = SynthesisFreedomMode.VanillaCurated)
    {
        var charHash = 2166136261u;
        foreach (var ch in CharacterId)
            charHash = (charHash ^ ch) * 16777619u;
        var rng = new Random(seed ^ unchecked((int)charHash));
        var plan = new List<ShellSpec>(TotalCards);
        var isRegent = string.Equals(CharacterId, "regent", StringComparison.OrdinalIgnoreCase);
        var allowStars = isRegent || freedomMode == SynthesisFreedomMode.FreeChaos;

        foreach (var q in Quotas)
        {
            var a = q.AttackCount;
            var s = q.SkillCount;
            var p = q.PowerCount;
            var index = 0;

            while (a > 0 || s > 0 || p > 0)
            {
                if (a > 0) { plan.Add(BuildSpec(q.Rarity, CardType.Attack, index++, rng, isRegent, allowStars)); a--; }
                if (s > 0) { plan.Add(BuildSpec(q.Rarity, CardType.Skill,  index++, rng, isRegent, allowStars)); s--; }
                if (p > 0) { plan.Add(BuildSpec(q.Rarity, CardType.Power,  index++, rng, isRegent, allowStars)); p--; }
            }
        }

        return plan;
    }

    private static ShellSpec BuildSpec(
        CardRarity rarity,
        CardType type,
        int index,
        Random rng,
        bool isRegent,
        bool allowStars)
    {
        if (type != CardType.Power && rarity is CardRarity.Uncommon or CardRarity.Rare && rng.Next(100) < 3)
        {
            if (allowStars && rng.Next(2) == 0)
                return new ShellSpec(rarity, type, Cost: 0, StarCost: -1, HasStarCostX: true);
            return new ShellSpec(rarity, type, Cost: 0, StarCost: -1, HasEnergyCostX: true);
        }

        var cost = SampleCost(rarity, type, index, rng);
        if (!allowStars || (rarity == CardRarity.Common && index < 2))
            return new ShellSpec(rarity, type, cost);

        // Vanilla Regent assigns Star costs to ~30-35% of Attacks/Skills and occasional Powers;
        // FreeChaos shares Star costs across all characters at ~12-16% so Energy and Stars coexist cleanly.
        var starProb = isRegent
            ? (type == CardType.Power ? 0.14 : rarity >= CardRarity.Rare ? 0.36 : 0.30)
            : (type == CardType.Power ? 0.08 : rarity >= CardRarity.Rare ? 0.18 : 0.14);
        if (rng.NextDouble() < starProb)
        {
            var starCost = rarity switch
            {
                CardRarity.Common => rng.Next(1, 4),
                CardRarity.Uncommon => rng.Next(1, 5),
                CardRarity.Rare => rng.Next(2, 7),
                CardRarity.Ancient => rng.Next(2, 5),
                _ => 2
            };
            var energyWithStar = (rarity >= CardRarity.Rare && rng.Next(3) == 0)
                ? rng.Next(1, 3)
                : (rng.Next(4) == 0 ? 1 : 0);
            return new ShellSpec(rarity, type, energyWithStar, StarCost: starCost);
        }
        return new ShellSpec(rarity, type, cost);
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
