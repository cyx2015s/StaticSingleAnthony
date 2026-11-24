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
    private readonly Dictionary<SsaPatternKind, int> _sourceGlobalPatterns = new();
    private readonly int _totalCorpusCards;

    private readonly Dictionary<(CardRarity Rarity, CardType Type), int> _observedCellTotals = new();
    private readonly Dictionary<(CardRarity Rarity, CardType Type, SsaPatternKind Pattern), int> _observedCellPatterns = new();

    private readonly Dictionary<string, int> _tokenSourceCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _tokenObservedCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _eventSourceCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _eventObservedCounts = new(StringComparer.Ordinal);

    public SsaFrequencyTracker(IReadOnlyList<SsaCorpusEntry> corpus, SsaExtensionRegistry registry)
    {
        _totalCorpusCards = Math.Max(1, corpus.Count);
        foreach (var entry in corpus)
        {
            var key = (entry.Rarity, entry.Type, entry.Pattern);
            _sourceCellCounts[key] = _sourceCellCounts.GetValueOrDefault(key) + 1;
            var cellKey = (entry.Rarity, entry.Type);
            _sourceCellTotals[cellKey] = _sourceCellTotals.GetValueOrDefault(cellKey) + 1;
            _sourceGlobalPatterns[entry.Pattern] = _sourceGlobalPatterns.GetValueOrDefault(entry.Pattern) + 1;

            foreach (var tk in entry.ReferencedTokens)
                _tokenSourceCounts[tk] = _tokenSourceCounts.GetValueOrDefault(tk) + 1;
            foreach (var ev in entry.ReferencedEvents)
                _eventSourceCounts[ev] = _eventSourceCounts.GetValueOrDefault(ev) + 1;
        }

        // Ensure every registered parametric token & event keeps a positive floor even if absent from seed recipes.
        foreach (var tk in registry.Tokens.Keys)
            _tokenSourceCounts.TryAdd(tk, 1);
        foreach (var ev in registry.Events.Keys)
            _eventSourceCounts.TryAdd(ev, 1);
    }

    public double PatternWeight(CardRarity rarity, CardType type, SsaPatternKind pattern)
    {
        // Power cards always anchor on persistent EventTrigger
        if (type == CardType.Power)
            return pattern == SsaPatternKind.EventTrigger ? 1000.0 : 0.0;

        var cellTotal = _sourceCellTotals.GetValueOrDefault((rarity, type));
        var cellCount = _sourceCellCounts.GetValueOrDefault((rarity, type, pattern));
        var globalCount = _sourceGlobalPatterns.GetValueOrDefault(pattern);

        // Empirical Bayes smoothed target rate (never zero for legal non-Power patterns)
        var targetRate = (cellCount * 4.0 + globalCount + 0.5) / (cellTotal * 4.0 + _totalCorpusCards + 2.5);
        var baseWeight = targetRate * 1000.0;

        // Closed-loop squared feedback on finalized pool observations to cancel legality rejection bias
        var obsTotal = _observedCellTotals.GetValueOrDefault((rarity, type));
        if (obsTotal < 3) return Math.Max(1.0, baseWeight);

        var obsCount = _observedCellPatterns.GetValueOrDefault((rarity, type, pattern));
        var obsRate = (obsCount + 0.25) / (obsTotal + 1.0);
        var ratio = Math.Clamp(targetRate / Math.Max(0.02, obsRate), 0.25, 4.0);
        return Math.Max(1.0, baseWeight * ratio * ratio);
    }

    public double TokenSlotWeight(string tokenId)
    {
        var src = _tokenSourceCounts.GetValueOrDefault(tokenId, 1);
        var obs = _tokenObservedCounts.GetValueOrDefault(tokenId, 0);
        var totalObs = Math.Max(1, _tokenObservedCounts.Values.Sum());
        var targetRate = (src + 0.5) / Math.Max(1.0, _tokenSourceCounts.Values.Sum() + _tokenSourceCounts.Count * 0.5);
        var obsRate = (obs + 0.5) / (totalObs + _tokenSourceCounts.Count * 0.5);
        var feedback = Math.Clamp(targetRate / obsRate, 0.4, 2.5);
        return Math.Max(1.0, src * 100.0 * feedback);
    }

    public double EventSlotWeight(string eventId)
    {
        var src = _eventSourceCounts.GetValueOrDefault(eventId, 1);
        var obs = _eventObservedCounts.GetValueOrDefault(eventId, 0);
        return Math.Max(1.0, src * 100.0 / (1.0 + obs * 0.25));
    }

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
        IEnumerable<SsaCorpusEntry>? extraCorpus = null)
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
        return new SsaFrequencyTracker(entries, registry);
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
        new("Ironclad/Rage", CardRarity.Uncommon, CardType.Skill, SsaPatternKind.EventTrigger, [], ["attack_played"], []),
        new("Defect/Hailstorm", CardRarity.Uncommon, CardType.Power, SsaPatternKind.EventTrigger, [], ["turn_end"], []),
        new("Ironclad/Juggling", CardRarity.Uncommon, CardType.Power, SsaPatternKind.EventTrigger, [], ["attack_played"], []),
        new("Defect/Tempest", CardRarity.Uncommon, CardType.Skill, SsaPatternKind.RepeatOrRatio, [], [], []),
        new("Silent/BladeDance", CardRarity.Common, CardType.Skill, SsaPatternKind.Direct, ["shiv"], [], []),
        new("LexNinja/Comet", CardRarity.Uncommon, CardType.Skill, SsaPatternKind.ResourceIfElse, [], [], []),
        new("LexNinja/PastGone", CardRarity.Rare, CardType.Skill, SsaPatternKind.ExhaustForEach, [], [], ["any"]),
        new("LexNinja/LanBladeCutting", CardRarity.Uncommon, CardType.Power, SsaPatternKind.EventTrigger, ["lan_blade"], ["blade_played"], ["blade_school"]),
        new("LexNinja/HeavenCross", CardRarity.Rare, CardType.Skill, SsaPatternKind.EventTrigger, [], ["ninjutsu_played"], []),
    ];
}
