using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public enum SsaPatternKind
{
    Direct,
    EventTrigger,
    ResourceIfElse,
    ExhaustForEach,
    RepeatOrRatio
}

public sealed record SsaCorpusEntry(
    string Id,
    CardRarity Rarity,
    CardType Type,
    SsaPatternKind Pattern,
    IReadOnlyList<string> ReferencedTokens,
    IReadOnlyList<string> ReferencedEvents,
    IReadOnlyList<string> ReferencedPredicates);

/// <summary>
/// PCFG-style occurrence prior + Empirical Bayes smoothing + closed-loop squared acceptance feedback.
/// Critically decouples structural pattern selection from parametric slot selection (Tokens/Events/Predicates),
/// so registering 100 external tokens never drowns core mechanics or requires splitting template families.
/// </summary>
public sealed class SsaFrequencyTracker
{
    private readonly Dictionary<(CardRarity Rarity, CardType Type, SsaPatternKind Pattern), int> _sourceCellCounts = new();
    private readonly Dictionary<(CardRarity Rarity, CardType Type), int> _sourceCellTotals = new();
    private readonly Dictionary<(CardType Type, SsaPatternKind Pattern), int> _sourceTypePatterns = new();
    private readonly Dictionary<CardType, int> _sourceTypeTotals = new();

    private readonly Dictionary<(CardRarity Rarity, CardType Type), int> _observedCellTotals = new();
    private readonly Dictionary<(CardRarity Rarity, CardType Type, SsaPatternKind Pattern), int> _observedCellPatterns = new();

    private readonly Dictionary<string, int> _tokenSourceCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _tokenObservedCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _eventSourceCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _eventObservedCounts = new(StringComparer.Ordinal);
    private readonly CharacterFrequencyConfig _config;
    private readonly string? _characterId;

    public CharacterFrequencyConfig Config => _config;
    public string? CharacterId => _characterId;

    public SsaFrequencyTracker(
        IReadOnlyList<SsaCorpusEntry> corpus,
        SsaExtensionRegistry registry,
        string? characterId = null,
        CharacterFrequencyConfig? frequencyConfig = null)
    {
        _characterId = characterId;
        _config = frequencyConfig ?? CharacterFrequencyConfig.Default;
        foreach (var entry in corpus)
        {
            var key = (entry.Rarity, entry.Type, entry.Pattern);
            _sourceCellCounts[key] = _sourceCellCounts.GetValueOrDefault(key) + 1;
            var cellKey = (entry.Rarity, entry.Type);
            _sourceCellTotals[cellKey] = _sourceCellTotals.GetValueOrDefault(cellKey) + 1;
            _sourceTypePatterns[(entry.Type, entry.Pattern)] = _sourceTypePatterns.GetValueOrDefault((entry.Type, entry.Pattern)) + 1;
            _sourceTypeTotals[entry.Type] = _sourceTypeTotals.GetValueOrDefault(entry.Type) + 1;

            foreach (var tk in entry.ReferencedTokens)
                _tokenSourceCounts[tk] = _tokenSourceCounts.GetValueOrDefault(tk) + 1;
            foreach (var ev in entry.ReferencedEvents)
                _eventSourceCounts[ev] = _eventSourceCounts.GetValueOrDefault(ev) + 1;
        }

        // Ensure every character-allowed parametric token & event keeps a positive floor even if absent from seed recipes.
        var scopeCharId = _config.FreedomMode == SynthesisFreedomMode.FreeChaos ? null : characterId;
        foreach (var tk in registry.GetAllowedTokens(scopeCharId, randomSlotOnly: true).Select(t => t.Id))
            _tokenSourceCounts.TryAdd(tk, 1);
        foreach (var ev in registry.GetAllowedEvents(scopeCharId).Select(e => e.Id))
            _eventSourceCounts.TryAdd(ev, 1);
    }

    public double PatternWeight(CardRarity rarity, CardType type, SsaPatternKind pattern)
    {
        var configured = _config.GetPatternWeight(type, pattern);
        if (type == CardType.Power && pattern is not (SsaPatternKind.EventTrigger or SsaPatternKind.Direct))
            return 0.0;

        var configuredSum = Math.Max(1e-6, Enum.GetValues<SsaPatternKind>().Sum(p => _config.GetPatternWeight(type, p)));
        var configRate = Math.Max(0.0, configured) / configuredSum;

        var cellTotal = _sourceCellTotals.GetValueOrDefault((rarity, type));
        var cellCount = _sourceCellCounts.GetValueOrDefault((rarity, type, pattern));
        var typeCount = _sourceTypePatterns.GetValueOrDefault((type, pattern));
        var typeTotal = _sourceTypeTotals.GetValueOrDefault(type);
        var corpusRate = (cellCount * 3.0 + typeCount + 0.25) / (cellTotal * 3.0 + typeTotal + 1.25);

        var blend = type == CardType.Power ? 0.0 : Math.Clamp(_config.CorpusBlendWeight, 0.0, 1.0);
        var targetRate = (1.0 - blend) * configRate + blend * corpusRate;
        if (configRate <= 0.0) return 0.0;
        var baseWeight = targetRate * 1000.0;

        // Closed-loop squared feedback across the entire CardType (not just narrow Rarity x Type cells)
        // so Skill EventTrigger stays closely aligned with vanilla (~8%).
        var obsTotal = _observedCellTotals.Where(kv => kv.Key.Type == type).Sum(kv => kv.Value);
        if (obsTotal < 2) return Math.Max(0.5, baseWeight);

        var obsCount = _observedCellPatterns.Where(kv => kv.Key.Type == type && kv.Key.Pattern == pattern).Sum(kv => kv.Value);
        var obsRate = (obsCount + 0.25) / (obsTotal + 1.0);
        if (obsTotal >= 6 && obsCount >= 3 && obsRate >= targetRate * 2.0)
            return 0.01;
        var ratio = Math.Clamp(targetRate / Math.Max(0.02, obsRate), 0.01, 3.0);
        return Math.Max(0.01, baseWeight * ratio * ratio * (obsRate > targetRate * 1.3 ? ratio : 1.0));
    }

    public double ActionWeight(string family)
    {
        var w = Math.Max(0.0, _config.GetActionWeight(family));
        if (w > 0.0 || _config.FreedomMode != SynthesisFreedomMode.FreeChaos)
            return w;
        return Math.Max(0.0, CharacterFrequencyConfig.Default.GetActionWeight(family));
    }

    public double TokenSlotWeight(string tokenId)
    {
        var mult = _config.GetMultiplier(_config.TokenWeights, tokenId);
        if (mult <= 0.0) return 0.0;
        var src = _tokenSourceCounts.GetValueOrDefault(tokenId, 1);
        var obs = _tokenObservedCounts.GetValueOrDefault(tokenId, 0);
        var totalObs = Math.Max(1, _tokenObservedCounts.Values.Sum());
        var targetRate = (src + 0.5) / Math.Max(1.0, _tokenSourceCounts.Values.Sum() + _tokenSourceCounts.Count * 0.5);
        var obsRate = (obs + 0.5) / (totalObs + _tokenSourceCounts.Count * 0.5);
        var feedback = Math.Clamp(targetRate / obsRate, 0.4, 2.5);
        return Math.Max(1.0, src * 100.0 * mult * feedback);
    }

    public double EventSlotWeight(string eventId)
    {
        var mult = _config.GetMultiplier(_config.EventWeights, eventId);
        if (mult <= 0.0) return 0.0;
        var src = _eventSourceCounts.GetValueOrDefault(eventId, 1);
        var obs = _eventObservedCounts.GetValueOrDefault(eventId, 0);
        return Math.Max(1.0, src * 100.0 * mult / (1.0 + obs * 0.25));
    }

    public double PowerSlotWeight(PowerDescriptor pd)
    {
        if (!pd.AllowInSynthesis) return 0.0;
        var baseW = pd.AllowedCharacters is { Count: > 0 } ? 3.5 : 1.0;
        return baseW * _config.GetMultiplier(_config.PowerWeights, pd.Id);
    }

    public double ResourceSlotWeight(ResourceDescriptor rd)
    {
        var baseW = rd.AllowedCharacters is { Count: > 0 } ? 3.0 : 1.0;
        return baseW * _config.GetMultiplier(_config.ResourceWeights, rd.Id);
    }

    public double OrbSlotWeight(OrbDescriptor od) =>
        _config.GetMultiplier(_config.OrbWeights, od.Id);

    public double PredicateSlotWeight(CardPredicateDescriptor pred)
    {
        if (!pred.AllowInSynthesis) return 0.0;
        var baseW = pred.AllowedCharacters is { Count: > 0 } ? 3.0 : 1.0;
        return baseW * _config.GetMultiplier(_config.PredicateWeights, pred.Id);
    }

    public SynthesisFreedomMode FreedomMode => _config.FreedomMode;

    public bool StrictAllowlists => _config.StrictAllowlists;

    public double KeywordWeight(string keywordId) =>
        _config.GetMultiplier(_config.KeywordWeights, keywordId);

    public double CounterSlotWeight(CounterDescriptor counter)
    {
        if (!counter.AllowInSynthesis) return 0.0;
        var baseW = counter.AllowedCharacters is { Count: > 0 } ? 2.5 : 1.0;
        return baseW * _config.GetMultiplier(_config.CounterWeights, counter.Id);
    }

    public double RuleSlotWeight(string ruleId, double defaultWeight = 1.0) =>
        _config.GetMultiplier(
            _config.RuleWeights,
            ruleId,
            (_config.StrictAllowlists && _config.FreedomMode != SynthesisFreedomMode.FreeChaos) ? 0.0 : defaultWeight);

    public double IdiomWeight(string idiomId, double defaultWeight = 1.0) =>
        _config.GetMultiplier(_config.IdiomWeights, idiomId, defaultWeight);

    public void Observe(SsaCard card, SsaPatternKind pattern)
    {
        var cell = (card.Shell.Rarity, card.Shell.Type);
        _observedCellTotals[cell] = _observedCellTotals.GetValueOrDefault(cell) + 1;
        var pk = (card.Shell.Rarity, card.Shell.Type, pattern);
        _observedCellPatterns[pk] = _observedCellPatterns.GetValueOrDefault(pk) + 1;

        ObserveRegion(card.Body);
    }

    private void ObserveRegion(SsaRegion region)
    {
        foreach (var op in region.Operations)
        {
            if (op is InstantiateTokenOp tk)
                _tokenObservedCounts[tk.TokenId] = _tokenObservedCounts.GetValueOrDefault(tk.TokenId) + 1;
            else if (op is OnEventOp ev)
                _eventObservedCounts[ev.EventId] = _eventObservedCounts.GetValueOrDefault(ev.EventId) + 1;

            foreach (var (_, child) in op.ChildRegions())
                ObserveRegion(child);
        }
    }

    public static SsaFrequencyTracker FromSsaCards(
        IEnumerable<SsaCard> cards,
        SsaExtensionRegistry registry,
        IEnumerable<SsaCorpusEntry>? extraCorpus = null,
        string? characterId = null,
        CharacterFrequencyConfig? frequencyConfig = null)
    {
        var entries = new List<SsaCorpusEntry>();
        foreach (var card in cards)
        {
            var tokens = new HashSet<string>(StringComparer.Ordinal);
            var events = new HashSet<string>(StringComparer.Ordinal);
            var preds = new HashSet<string>(StringComparer.Ordinal);
            var pattern = ClassifyCardPattern(card, tokens, events, preds);
            entries.Add(new SsaCorpusEntry(card.Shell.Id, card.Shell.Rarity, card.Shell.Type, pattern,
                tokens.ToArray(), events.ToArray(), preds.ToArray()));
        }
        if (extraCorpus is not null) entries.AddRange(extraCorpus);
        return new SsaFrequencyTracker(entries, registry, characterId, frequencyConfig);
    }

    private static SsaPatternKind ClassifyCardPattern(
        SsaCard card,
        HashSet<string> tokens,
        HashSet<string> events,
        HashSet<string> preds)
    {
        var hasEvent = false;
        var hasForEachExhaust = false;
        var hasIf = false;
        var hasRatioOrRepeat = SsaPrelude.HasEnergyCostX(card.Prelude);

        void Walk(SsaRegion region)
        {
            foreach (var op in region.Operations)
            {
                switch (op)
                {
                    case InstantiateTokenOp tk: tokens.Add(tk.TokenId); break;
                    case TransformCardsOp tc: tokens.Add(tc.TokenId); break;
                    case OnEventOp ev:
                        hasEvent = true;
                        events.Add(ev.EventId);
                        break;
                    case FilterZoneOp fz: preds.Add(fz.PredicateId); break;
                    case CheckCardOp chk: preds.Add(chk.PredicateId); break;
                    case SelectCardsOp sc: preds.Add(sc.PredicateId); break;
                    case SampleZoneOp sz: preds.Add(sz.PredicateId); break;
                    case ForEachOp: hasForEachExhaust = true; break;
                    case IfOp: hasIf = true; break;
                    case RatioScaleOp or RepeatOp: hasRatioOrRepeat = true; break;
                }
                foreach (var (_, child) in op.ChildRegions())
                    Walk(child);
            }
        }

        Walk(card.Passives);
        Walk(card.Body);

        if (card.Shell.Type == CardType.Power || hasEvent) return SsaPatternKind.EventTrigger;
        if (hasForEachExhaust) return SsaPatternKind.ExhaustForEach;
        if (hasRatioOrRepeat) return SsaPatternKind.RepeatOrRatio;
        if (hasIf) return SsaPatternKind.ResourceIfElse;
        return SsaPatternKind.Direct;
    }

    public static IReadOnlyList<SsaCorpusEntry> BuildDefaultSeedCorpus() =>
    [
        new("Ironclad/Bash", CardRarity.Basic, CardType.Attack, SsaPatternKind.Direct, [], [], []),
        new("Ironclad/BodySlam", CardRarity.Common, CardType.Attack, SsaPatternKind.Direct, [], [], []),
        new("Ironclad/Anger", CardRarity.Common, CardType.Attack, SsaPatternKind.Direct, [], [], []),
        new("Silent/Acrobatics", CardRarity.Uncommon, CardType.Skill, SsaPatternKind.Direct, [], [], []),
        new("Silent/CorrosiveWave", CardRarity.Rare, CardType.Skill, SsaPatternKind.EventTrigger, [], ["card_drawn"], []),
        new("Ironclad/Rage", CardRarity.Uncommon, CardType.Skill, SsaPatternKind.EventTrigger, [], ["card_played"], ["attack"]),
        new("Defect/Hailstorm", CardRarity.Uncommon, CardType.Power, SsaPatternKind.EventTrigger, [], ["turn_end"], []),
        new("Ironclad/Juggling", CardRarity.Uncommon, CardType.Power, SsaPatternKind.EventTrigger, [], ["card_played"], ["attack"]),
        new("Defect/Tempest", CardRarity.Uncommon, CardType.Skill, SsaPatternKind.RepeatOrRatio, [], [], []),
        new("Silent/BladeDance", CardRarity.Common, CardType.Skill, SsaPatternKind.Direct, ["shiv"], [], []),
        new("LexNinja/Comet", CardRarity.Uncommon, CardType.Skill, SsaPatternKind.ResourceIfElse, [], [], []),
        new("LexNinja/PastGone", CardRarity.Rare, CardType.Skill, SsaPatternKind.ExhaustForEach, [], [], ["any"]),
        new("LexNinja/LanBladeCutting", CardRarity.Uncommon, CardType.Power, SsaPatternKind.EventTrigger, ["lan_blade"], ["card_played"], ["blade_school"]),
        new("LexNinja/HeavenCross", CardRarity.Rare, CardType.Skill, SsaPatternKind.EventTrigger, [], ["card_played"], []),
    ];
}
