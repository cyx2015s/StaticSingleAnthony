using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Corpus-driven 3-axis SSA neighbor model learned directly from any catalog of SSA cards
/// (vanilla STS2 catalogs or 3rd-party mod catalogs) with temperature-controlled sampling.
/// Axes:
///   1. Def -> Use typed dataflow transitions: (ProducerKey, OutputType) -> ConsumerKey
///   2. Container -> Child control-flow transitions: ContainerKey -> ChildClauseKey
///   3. Clause -> Clause co-occurrence bigrams: (CardType, ClauseA) -> ClauseB
/// </summary>
public sealed class SsaCorpusModel
{
    public Dictionary<string, Dictionary<string, int>> DefUseTransitions { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Dictionary<string, int>> ContainerChildTransitions { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Dictionary<string, int>> ClauseBigrams { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> ClauseFrequencies { get; } = new(StringComparer.Ordinal);
    public int TrainedCardCount { get; private set; }

    public static SsaCorpusModel LearnFrom(IEnumerable<SsaCard> cards)
    {
        var model = new SsaCorpusModel();
        foreach (var card in cards)
            model.Ingest(card);
        return model;
    }

    public void Ingest(SsaCard card)
    {
        TrainedCardCount++;
        var cardTypePrefix = card.Shell.Type.ToString();
        IngestRegion(card.Body, cardTypePrefix, containerKey: null);
        if (card.Passives.Operations.Count > 0)
            IngestRegion(card.Passives, cardTypePrefix, containerKey: "Passives");
    }

    private void IngestRegion(SsaRegion region, string cardTypePrefix, string? containerKey)
    {
        var producers = new Dictionary<string, (string Key, SsaType Type)>(StringComparer.Ordinal);
        var clauseKeys = new List<string>();

        foreach (var op in region.Operations)
        {
            var key = OpSemanticKey(op);
            ClauseFrequencies[key] = ClauseFrequencies.GetValueOrDefault(key) + 1;
            clauseKeys.Add(key);

            if (containerKey is not null)
                Increment(ContainerChildTransitions, containerKey, key);

            // Axis 1: record Def -> Use edges for every SSA value consumed by this op
            foreach (var usedName in GetConsumedVarNames(op))
            {
                if (producers.TryGetValue(usedName, out var prod))
                    Increment(DefUseTransitions, $"{prod.Key}:{prod.Type}", key);
            }

            if (TryGetProducedValue(op, out var produced))
                producers[produced.Name] = (key, produced.Type);

            // Axis 2: recurse into child control-flow regions
            foreach (var child in op.ChildRegions())
                IngestRegion(child.Region, cardTypePrefix, containerKey: $"{key}:{child.Name}");
        }

        // Axis 3: clause-to-clause sequential bigrams within this region
        for (var i = 0; i + 1 < clauseKeys.Count; i++)
            Increment(ClauseBigrams, $"{cardTypePrefix}:{clauseKeys[i]}", clauseKeys[i + 1]);
    }

    /// <summary>
    /// Samples a next key from a learned frequency dictionary with Softmax-style temperature scaling:
    /// P_T(k) proportional to count(k)^(1 / T).
    /// Low T (~0.5) concentrates on vanilla corpus favorites; high T (~1.5) flattens for FreeChaos diversity.
    /// </summary>
    public static string? SampleWithTemperature(
        IReadOnlyDictionary<string, int> counts,
        Random rng,
        double temperature = 1.0,
        Func<string, double>? extraWeightMultiplier = null)
    {
        if (counts.Count == 0) return null;
        var invT = 1.0 / Math.Clamp(temperature, 0.25, 3.0);
        var weighted = new List<(string Key, double Weight)>(counts.Count);
        var total = 0.0;
        foreach (var (k, cnt) in counts)
        {
            if (cnt <= 0) continue;
            var w = Math.Pow(cnt, invT);
            if (extraWeightMultiplier is not null)
                w *= Math.Max(0.0, extraWeightMultiplier(k));
            if (w <= 0.0) continue;
            weighted.Add((k, w));
            total += w;
        }
        if (weighted.Count == 0 || total <= 0.0) return null;

        var roll = rng.NextDouble() * total;
        var acc = 0.0;
        foreach (var (k, w) in weighted)
        {
            acc += w;
            if (roll <= acc) return k;
        }
        return weighted[^1].Key;
    }

    public double TransitionProbability(
        IReadOnlyDictionary<string, Dictionary<string, int>> table,
        string sourceKey,
        string targetKey,
        double temperature = 1.0)
    {
        if (!table.TryGetValue(sourceKey, out var row) || !row.TryGetValue(targetKey, out var cnt) || cnt <= 0)
            return 0.0;
        var invT = 1.0 / Math.Clamp(temperature, 0.25, 3.0);
        var sum = 0.0;
        foreach (var v in row.Values)
            if (v > 0) sum += Math.Pow(v, invT);
        return sum <= 0.0 ? 0.0 : Math.Pow(cnt, invT) / sum;
    }

    public static string OpSemanticKey(SsaOp op) => op switch
    {
        DealDamageOp => "DealDamage",
        GainBlockOp => "GainBlock",
        DrawCardsOp or DrawUntilOp => "DrawCards",
        DiscardCardsOp => "DiscardCards",
        ExhaustCardsOp => "ExhaustCards",
        ChannelOrbOp ch => $"ChannelOrb:{ch.OrbId}",
        EvokeOrbOp => "EvokeOrb",
        TriggerOrbPassiveOp => "TriggerOrbPassive",
        ModifyPowerOp mp => $"ModifyPower:{mp.PowerId}",
        GainResourceOp gr => $"GainResource:{gr.ResourceId}",
        SpendResourceOp sr => $"SpendResource:{sr.ResourceId}",
        InstantiateTokenOp tk => $"Token:{tk.TokenId}",
        SamplePoolOp sp => $"SamplePool:{sp.PoolId}",
        FilterZoneOp fz => $"FilterZone:{fz.Zone}:{fz.PredicateId}",
        SelectCardsOp sc => $"SelectCards:{sc.Zone}:{sc.PredicateId}",
        SampleZoneOp sz => $"SampleZone:{sz.Zone}:{sz.PredicateId}",
        MoveCardsOp mv => $"MoveCards:{mv.Destination}",
        UpgradeCardsOp => "UpgradeCards",
        TransformCardsOp => "TransformCards",
        CloneCardOp => "CloneCard",
        ModifyCardOp mc => $"ModifyCard:{mc.Kind}",
        AutoPlayFromDrawOp => "AutoPlayFromDraw",
        AutoPlayOp => "AutoPlay",
        ReplayCardOp => "ReplayCard",
        ConditionalCostModOp => "ConditionalCostMod",
        QueryCounterOp qc => $"QueryCounter:{qc.CounterId}",
        QueryStatOp qs => $"QueryStat:{qs.StatId}",
        QueryResourceOp qr => $"QueryResource:{qr.ResourceId}",
        RatioScaleOp => "RatioScale",
        CompareIntOp => "CompareInt",
        OnEventOp ev => $"OnEvent:{ev.EventId}:{ev.Lifetime}",
        IfOp => "If",
        ForEachOp => "ForEach",
        RepeatOp => "Repeat",
        CustomOp cu => cu.SymbolArgs.TryGetValue("id", out var subId) && !string.IsNullOrEmpty(subId) ? $"Custom:{cu.Namespace}:{cu.Opcode}:{subId}" : $"Custom:{cu.Namespace}:{cu.Opcode}",
        _ => op.GetType().Name
    };

    private static bool TryGetProducedValue(SsaOp op, out SsaValue val)
    {
        switch (op)
        {
            case QueryStatOp q: val = q.Result; return true;
            case QueryResourceOp q: val = q.Result; return true;
            case QueryPowerOp q: val = q.Result; return true;
            case QueryCounterOp q: val = q.Result; return true;
            case HasOrbOp h: val = h.Result; return true;
            case CompareIntOp c: val = c.Result; return true;
            case AddIntOp a: val = a.Result; return true;
            case SubIntOp s: val = s.Result; return true;
            case RatioScaleOp r: val = r.Result; return true;
            case FilterZoneOp f: val = f.Result; return true;
            case SelectCardsOp s: val = s.Result; return true;
            case SampleZoneOp s: val = s.Result; return true;
            case PeekZoneOp p: val = p.Result; return true;
            case SamplePoolOp s: val = s.Result; return true;
            case SelectFromBagOp s: val = s.Result; return true;
            case InstantiateTokenOp t: val = t.Result; return true;
            case CloneCardOp c: val = c.Result; return true;
            case CountBagOp c: val = c.Result; return true;
            case CheckCardOp c: val = c.Result; return true;
            case ExhaustCardsOp { ExhaustedResult: { } er }: val = er; return true;
            case DiscardCardsOp { DiscardedResult: { } dr }: val = dr; return true;
            case IfOp { Result: { } ir }: val = ir; return true;
            default:
                val = default!;
                return false;
        }
    }

    private static IEnumerable<string> GetConsumedVarNames(SsaOp op)
    {
        static IEnumerable<string> FromInt(IntExpr e) =>
            e is IntExpr.Var v ? [v.Value.Name] : Array.Empty<string>();

        return op switch
        {
            DealDamageOp d => FromInt(d.Amount).Concat(FromInt(d.Hits)),
            GainBlockOp b => FromInt(b.Amount),
            DrawCardsOp dr => FromInt(dr.Count),
            ChannelOrbOp ch => FromInt(ch.Count),
            ModifyPowerOp mp => FromInt(mp.Amount),
            GainResourceOp gr => FromInt(gr.Amount),
            SpendResourceOp sr => FromInt(sr.Amount),
            RatioScaleOp rs => [rs.Input.Name],
            CompareIntOp ci => FromInt(ci.Left).Concat(FromInt(ci.Right)),
            AddIntOp ai => FromInt(ai.Left).Concat(FromInt(ai.Right)),
            SubIntOp si => FromInt(si.Left).Concat(FromInt(si.Right)),
            ExhaustCardsOp ex => [ex.Cards.Name],
            DiscardCardsOp di => [di.Cards.Name],
            MoveCardsOp mv => [mv.Cards.Name],
            UpgradeCardsOp up => [up.Cards.Name],
            TransformCardsOp tr => [tr.Cards.Name],
            CloneCardOp cl => new[] { cl.SourceCardOrBag.Name }.Concat(FromInt(cl.Copies)),
            ModifyCardOp mc => new[] { mc.CardOrBag.Name }.Concat(FromInt(mc.Amount)),
            AutoPlayFromDrawOp fromDraw => FromInt(fromDraw.Count),
            AutoPlayOp au => [au.CardOrBag.Name],
            ReplayCardOp rp => new[] { rp.CardOrBag.Name }.Concat(FromInt(rp.ExtraTimes)),
            CountBagOp cb => [cb.Bag.Name],
            SelectFromBagOp sfb => [sfb.SourceBag.Name],
            CheckCardOp chk => [chk.Card.Name],
            IfOp ifOp => [ifOp.Condition.Name],
            ForEachOp fe => [fe.Items.Name],
            RepeatOp rep => FromInt(rep.Times),
            ConditionalCostModOp ccm => new[] { ccm.Condition.Name }.Concat(FromInt(ccm.Amount)),
            InstantiateTokenOp tk => FromInt(tk.Count),
            _ => Array.Empty<string>()
        };
    }

    private static void Increment(Dictionary<string, Dictionary<string, int>> table, string src, string dst)
    {
        if (!table.TryGetValue(src, out var row))
        {
            row = new Dictionary<string, int>(StringComparer.Ordinal);
            table[src] = row;
        }
        row[dst] = row.GetValueOrDefault(dst) + 1;
    }
}
