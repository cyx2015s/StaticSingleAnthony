using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public enum SynthesisFreedomMode
{
    VanillaCurated,
    FreeChaos
}

/// <summary>
/// Declarative per-character generation frequency configuration.
/// Used identically by built-in STS2 characters and third-party mod characters
/// to align generated CardType × Pattern distributions and mechanic slot weights with vanilla archetypes.
/// </summary>
public sealed record CharacterFrequencyConfig
{
    public static CharacterFrequencyConfig Default { get; } = new();

    public SynthesisFreedomMode FreedomMode { get; init; } = SynthesisFreedomMode.VanillaCurated;

    /// <summary>
    /// Softmax sampling temperature for corpus-driven clause synthesis (0 = auto: 0.65 VanillaCurated, 1.45 FreeChaos).
    /// </summary>
    public double SamplingTemperature { get; init; } = 0.0;

    /// <summary>
    /// When true, replaces handwritten recipes/weights with pure corpus-extracted SSA clause-graph synthesis.
    /// </summary>
    public bool UseCorpusClauseSynthesis { get; init; } = false;

    public IReadOnlyDictionary<SsaPatternKind, double> AttackPatternWeights { get; init; } =
        new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 70.0,
            [SsaPatternKind.RepeatOrRatio] = 15.0,
            [SsaPatternKind.ResourceIfElse] = 6.0,
            [SsaPatternKind.ExhaustForEach] = 3.0,
            [SsaPatternKind.EventTrigger] = 6.0
        };

    public IReadOnlyDictionary<SsaPatternKind, double> SkillPatternWeights { get; init; } =
        new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.Direct] = 71.0,
            [SsaPatternKind.ResourceIfElse] = 6.0,
            [SsaPatternKind.EventTrigger] = 8.0,
            [SsaPatternKind.ExhaustForEach] = 5.0,
            [SsaPatternKind.RepeatOrRatio] = 10.0
        };

    public IReadOnlyDictionary<SsaPatternKind, double> PowerPatternWeights { get; init; } =
        new Dictionary<SsaPatternKind, double>
        {
            [SsaPatternKind.EventTrigger] = 90.0,
            [SsaPatternKind.Direct] = 10.0
        };

    public IReadOnlyDictionary<string, double> ActionFamilyWeights { get; init; } =
        new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["damage"] = 1.0,
            ["block"] = 1.1,
            ["token"] = 1.0,
            ["power_buff"] = 0.75,
            ["power_debuff"] = 0.75,
            ["resource"] = 0.8,
            ["orb"] = 1.0,
            ["status_draw"] = 0.65,
            ["draw"] = 0.85,
            ["discard"] = 0.0,
            ["sample_pool"] = 0.8,
            ["clone"] = 0.55
        };

    public IReadOnlyDictionary<string, double> TokenWeights { get; init; } =
        new Dictionary<string, double>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, double> PowerWeights { get; init; } =
        new Dictionary<string, double>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, double> ResourceWeights { get; init; } =
        new Dictionary<string, double>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, double> OrbWeights { get; init; } =
        new Dictionary<string, double>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, double> EventWeights { get; init; } =
        new Dictionary<string, double>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, double> PredicateWeights { get; init; } =
        new Dictionary<string, double>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, double> KeywordWeights { get; init; } =
        new Dictionary<string, double>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, double> CounterWeights { get; init; } =
        new Dictionary<string, double>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, double> RuleWeights { get; init; } =
        new Dictionary<string, double>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, double> IdiomWeights { get; init; } =
        new Dictionary<string, double>(StringComparer.Ordinal);

    /// <summary>
    /// Controls how much an optional reference corpus overrides configured Attack/Skill pattern weights (0..1).
    /// Keeping this modest (0.10) ensures explicit per-character configs stay faithful even with sparse seed corpora.
    /// </summary>
    public double CorpusBlendWeight { get; init; } = 0.10;

    /// <summary>
    /// When true (Standard vanilla profiles), omitted Powers/Events/Counters/Rules/Predicates/Resources/Keywords/Tokens/Orbs
    /// default to 0.0 instead of 1.0 so unmentioned global primitives cannot silently leak across characters.
    /// </summary>
    public bool StrictAllowlists { get; init; } = false;

    /// <summary>
    /// Optional capability overrides so third-party characters can explicitly opt in/out of
    /// mechanics without relying on character-id allowlists inside <see cref="SsaSynthesizer"/>.
    /// Null preserves the default built-in/FreeChaos policy.
    /// </summary>
    public bool? AllowFatal { get; init; }
    public bool? AllowEnchantTokens { get; init; }
    public bool? AllowOrbActions { get; init; }
    public bool? AllowAttackSignatureRiders { get; init; }
    public bool? AllowSkillKeywordMods { get; init; }

    public bool SupportsFatal(string? characterId) =>
        AllowFatal ?? (FreedomMode == SynthesisFreedomMode.FreeChaos || characterId is "ironclad" or "defect" or "colorless");

    public bool SupportsEnchantTokens(string? characterId) =>
        AllowEnchantTokens ?? (FreedomMode == SynthesisFreedomMode.FreeChaos || characterId is "fool" or "regent");

    public bool SupportsOrbActions(string? characterId) =>
        AllowOrbActions ?? (FreedomMode == SynthesisFreedomMode.FreeChaos || string.Equals(characterId, "defect", StringComparison.OrdinalIgnoreCase));

    public bool SupportsAttackSignatureRiders(string? characterId) =>
        AllowAttackSignatureRiders ?? (FreedomMode == SynthesisFreedomMode.FreeChaos || characterId is "ironclad" or "defect");

    public bool SupportsSkillKeywordMods(string? characterId) =>
        AllowSkillKeywordMods ?? (FreedomMode == SynthesisFreedomMode.FreeChaos || characterId is "silent" or "necrobinder" or "colorless" or "fool");

    public double UnlistedSlotFallback => StrictAllowlists ? 0.0 : 1.0;

    public double GetPatternWeight(CardType type, SsaPatternKind pattern)
    {
        var map = type switch
        {
            CardType.Attack => AttackPatternWeights,
            CardType.Power => PowerPatternWeights,
            _ => SkillPatternWeights
        };
        return map.GetValueOrDefault(pattern, 0.0);
    }

    public double GetActionWeight(string family) =>
        ActionFamilyWeights.GetValueOrDefault(family, UnlistedSlotFallback);

    public double GetMultiplier(IReadOnlyDictionary<string, double> map, string id, double? fallback = null) =>
        map.TryGetValue(id, out var w) ? Math.Max(0.0, w) : (fallback ?? UnlistedSlotFallback);
}
