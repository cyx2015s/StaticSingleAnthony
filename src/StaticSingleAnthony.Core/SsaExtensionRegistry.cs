using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public enum DerivedCardCategory
{
    CombatToken,
    Minion,
    Status,
    Curse
}

/// <summary>
/// Declarative resource descriptor.
/// ABI stability rule: do NOT append parameters to the primary constructor; add future optional
/// traits as <c>{ get; init; }</c> properties so pre-compiled mod DLLs keep binary compatibility.
/// </summary>
public sealed record ResourceDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    int ValuePerPoint,
    double ExpectedPoolAmount,
    bool IsSpendableCost = false,
    bool AllowRandomGain = true,
    bool AllowRandomThreshold = true,
    IReadOnlyList<string>? AllowedCharacters = null,
    string? GainChineseTemplate = null,
    string? GainEnglishTemplate = null,
    string? SpendChineseTemplate = null,
    string? SpendEnglishTemplate = null,
    int MinRandomGain = 1,
    int MaxRandomGain = 1,
    bool AutoHighlightName = true)
{
    public bool IsPersistentSlot { get; init; }
    public int MinScaledAmount { get; init; } = 1;
    public int MaxScaledAmount { get; init; } = 4;
    public string? CoherenceProvideTag { get; init; }
    public string? CoherenceRequireTag { get; init; }
}

/// <summary>Per-group wording for a numeric query. {0} is the size of each group.</summary>
public sealed record CountScalingText(string Chinese, string EnglishSingle, string EnglishMultiple);

public sealed record CounterDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    double ExpectedValue,
    IReadOnlyList<string>? AllowedCharacters = null,
    bool AllowInSynthesis = true)
{
    public CountScalingText? Scaling { get; init; }
    public (string Chinese, string English)? PositiveCondition { get; init; }
}

public sealed record StatDescriptor(
    string Id,
    string ChineseText,
    string EnglishText,
    double ExpectedValue = 8.0,
    IReadOnlyList<string>? AllowedCharacters = null,
    bool AllowInSynthesis = true)
{
    public CountScalingText? Scaling { get; init; }
    public (string Chinese, string English)? PositiveCondition { get; init; }
    public (string Chinese, string English)? ZeroCondition { get; init; }
}

public sealed record PoolDescriptor(
    string Id,
    string ChineseAdjective,
    string EnglishAdjective,
    IReadOnlyList<string>? AllowedCharacters = null,
    bool AllowInSynthesis = true)
{
    public string? EnglishSourcePhrase { get; init; }
}

public sealed record TokenDescriptor(
    string Id,
    string ChineseName,
    string EnglishSingular,
    string EnglishPlural,
    int BaseValue,
    int UpgradedValue,
    bool CanBeEnchanted = true,
    bool IsAttack = false,
    bool CanTargetEnemy = false,
    bool AllowInRandomTokenSlot = true,
    DerivedCardCategory Category = DerivedCardCategory.CombatToken,
    IReadOnlyList<string>? AllowedCharacters = null);

public sealed record EnchantDescriptor(
    string Id,
    string ChinesePrefix,
    string EnglishPrefix,
    double ValueMultiplier);

public sealed record PowerDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    int ValuePerStack,
    bool IsDebuff = false,
    bool DiminishingDuration = false,
    string ChineseUnit = "层",
    IReadOnlyList<string>? AllowedCharacters = null,
    PowerAlgebraKind Algebra = PowerAlgebraKind.AdditiveGroup,
    IReadOnlyList<string>? ExtraStateKeys = null,
    double ExpectedQueryAmount = 2.0,
    string? SelfGainChineseTemplate = null,
    string? SelfGainEnglishTemplate = null,
    string? PluralSelfGainEnglishTemplate = null,
    bool AllowInSynthesis = true,
    bool AutoHighlightName = true)
{
    /// <summary>Whether the granted effect keeps contributing throughout combat.</summary>
    public bool IsPersistent { get; init; } = true;
    internal bool IsOngoingBuff => IsPersistent && !DiminishingDuration && !IsDebuff;

    /// <summary>Applying a negative amount of this counter counts as a debuff.</summary>
    public bool NegativeApplicationIsDebuff { get; init; }
    /// <summary>Power lost once at the start of the owner's side, equal to the current stack count.</summary>
    public string? OwnerTurnStartPowerLoss { get; init; }
    /// <summary>Resource granted per stack before each owner card play, including replays.</summary>
    public string? BeforeCardPlayResourceGain { get; init; }

    /// <summary>Allow slot mutation to replace an observed grant of this power.</summary>
    public bool AllowAsSlotMutationSource { get; init; } = true;
    /// <summary>Allow slot mutation to choose this power as a replacement grant.</summary>
    public bool AllowAsSlotMutationTarget { get; init; } = true;

    /// <summary>Maximum constant stack grant the generator may create for this power.</summary>
    public int? MaxGeneratedStacks { get; init; }
}

public sealed record OrbDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    int ChannelValue,
    IReadOnlyList<string>? AllowedCharacters = null)
{
    /// <summary>Enable in simulations when the live game's random orb pool includes this orb.</summary>
    public bool InRandomOrbPool { get; init; }
}

public sealed record CardPredicateDescriptor(
    string Id,
    string ChineseAdjective,
    string EnglishAdjective,
    double ExpectedZoneFraction,
    IReadOnlyList<string>? AllowedCharacters = null,
    Func<SsaCard, bool>? CardMatcher = null,
    bool AllowInSynthesis = true)
{
    /// <summary>Complete noun phrases for predicates whose modifier follows the word "card".</summary>
    public (string Singular, string Plural)? EnglishCardPhrase { get; init; }
}

public sealed record EventDescriptor(
    string Id,
    string ChineseClause,
    string EnglishClause,
    IReadOnlyList<SsaValue> PayloadParameters,
    double ExpectedTriggersPerCombat,
    double ExpectedTriggersThisTurn,
    bool SupportsPlayerChoice = true,
    bool ImplicitTargetIsEventActor = false,
    bool AllowInRandomEventSlot = true,
    IReadOnlyList<string>? AllowedCharacters = null);

public sealed record RuleDescriptor(
    string Id,
    string ChineseTemplate,
    string EnglishTemplate,
    int BaseValue,
    int ValuePerStack = 0,
    IReadOnlyList<string>? AllowedCharacters = null,
    bool AllowInSynthesis = true,
    int MinRandomAmount = 0,
    int MaxRandomAmount = 0)
{
    /// <summary>Whether this rule contributes a sustained effect to a generated Power.</summary>
    public bool IsPersistent { get; init; } = true;
    public (string Chinese, string English)? SingularText { get; init; }
}

public sealed record CustomKeywordDescriptor(
    string Id,
    string ChineseName,
    string EnglishName,
    int MinEnergyCost = 0,
    double EfficiencyAdjustment = 0,
    IReadOnlyList<string>? AllowedCharacters = null,
    bool ShowInCardTitleInsteadOfBody = false);

public enum SnippetRole
{
    Statement,
    GuardWrapper,
    PreludeGate
}

public sealed record SnippetUpgrade(
    string RewriteKind,
    string Description,
    CallSnippetOp Rewritten);

public interface ISnippetHandler
{
    string Namespace { get; }
    string Opcode { get; }
    SnippetRole Role { get; }
    bool CanLower { get; }
    IReadOnlyList<string>? AllowedCharacters => null;
    IReadOnlyList<SsaOp> LowerToSsa(CallSnippetOp op, Func<string, SsaType, SsaValue> freshVar, SsaExtensionRegistry registry);
    double EvaluateCost(CallSnippetOp op, SsaExtensionRegistry registry, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt);
    IEnumerable<SnippetUpgrade> GenerateUpgrades(CallSnippetOp op);
    CallSnippetOp? TryScaleForBudget(CallSnippetOp op, double factor);
    CallSnippetOp CreateSynthesized(Random rng, SsaRegion? wrappedRegion);
    string RenderChinese(CallSnippetOp op, SsaExtensionRegistry registry, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion);
    string RenderEnglish(CallSnippetOp op, SsaExtensionRegistry registry, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion);
}

/// <summary>
/// Declarative expected integer domain for an <see cref="ICustomOpHandler"/> <c>IntArgs</c> entry.
/// Enables third-party mods to inform temperature-scaled slot mutation, bidirectional budget reconciliation,
/// and proportional multi-tier upgrades without hardcoded host special cases.
/// </summary>
public sealed record CustomIntArgSpec(
    string ArgName,
    int Min,
    int Max,
    double ExpectedTypical = 2.0,
    bool IsCostLike = false,
    int[]? AllowedValues = null,
    int Step = 1,
    Func<CustomOp, bool>? AppliesTo = null,
    IReadOnlyList<(int Value, double Weight)>? PreferredValues = null,
    double InterpolationRate = 0.35,
    IReadOnlyList<int>? UpgradeDeltas = null)
{
    /// <summary>When false, temperature-driven slot mutation will not randomize this integer argument.</summary>
    public bool Mutable { get; init; } = true;

    /// <summary>Allows the host to change this argument while fitting a generated card to its budget.</summary>
    public bool AllowBudgetScaling { get; init; } = true;

    /// <summary>Allows automatic numeric upgrades, including those learned from the corpus.</summary>
    public bool AllowAutomaticUpgrade { get; init; } = true;

    /// <summary>Allows the valuation graph to explore repeated steps along this parameter in one upgrade.</summary>
    public bool AllowMultiStepUpgrade { get; init; } = true;

    internal static CustomOp ConstrainRewrite(CustomOp original, CustomOp rewritten, ICustomOpHandler handler)
    {
        Dictionary<string, IntExpr>? args = null;
        foreach (var spec in handler.GetIntArgSpecs(rewritten) ?? handler.IntArgSpecs)
        {
            if (spec.AppliesTo is not null && !spec.AppliesTo(rewritten))
                continue;
            if (rewritten.IntArgs.GetValueOrDefault(spec.ArgName) is not IntExpr.Const value
                || Equals(original.IntArgs.GetValueOrDefault(spec.ArgName), value))
                continue;
            var snapped = spec.SnapValue(value.Value);
            if (snapped == value.Value) continue;
            args ??= new Dictionary<string, IntExpr>(rewritten.IntArgs, StringComparer.Ordinal);
            args[spec.ArgName] = value with { Value = snapped };
        }
        return args is null ? rewritten : rewritten with { IntArgs = args };
    }

    public int[] ResolveDomain()
    {
        var step = Math.Max(1, Step);
        if (AllowedValues is { Length: > 0 })
        {
            var filtered = AllowedValues.Where(v => v >= Min && v <= Max).Distinct().OrderBy(v => v).ToArray();
            if (filtered.Length > 0) return filtered;
        }
        var lo = Math.Min(Min, Max);
        var hi = Math.Max(Min, Max);
        var list = new List<int>();
        for (var v = lo; v <= hi; v += step)
            list.Add(v);
        if (list.Count == 0) list.Add(lo);
        return list.ToArray();
    }

    public int SnapValue(int raw)
    {
        var domain = ResolveDomain();
        var best = domain[0];
        var bestDist = Math.Abs(raw - best);
        for (var i = 1; i < domain.Length; i++)
        {
            var d = Math.Abs(raw - domain[i]);
            if (d < bestDist) { best = domain[i]; bestDist = d; }
        }
        return best;
    }
}

/// <summary>
/// Declares whether a CustomOp child region may be replaced via corpus cross-breeding
/// or have its internal slots mutated during synthesis.
/// </summary>
public sealed record CustomRegionSpec(
    string RegionKey,
    bool Replaceable = true,
    bool AllowSlotMutation = true);

public interface ICustomOpHandler
{
    bool AllowInSynthesis => true;
    IReadOnlyList<string>? AllowedCharacters => null;
    IReadOnlyList<string>? GetAllowedCharacters(CustomOp op) => AllowedCharacters;
    bool ProducesImmediateDamage => false;
    bool ProducesImmediateDamageFor(CustomOp op) => ProducesImmediateDamage;
    (string Zh, string En)? DescribeResult(CustomOp op) => null;

    double? EstimateBoolResultProbability(CustomOp op) => null;

    /// <summary>
    /// Optional forward expected-value propagation for <see cref="CustomOp.Result"/>:
    /// returns expected cardinality for <see cref="SsaType.CardBag"/> (e.g., Scry(n) -> 0.45 * n),
    /// expected integer mean for <see cref="SsaType.Int"/>, or probability for <see cref="SsaType.Bool"/>.
    /// Automatically couples upstream CustomOp parameters to downstream dataflow consumers in <see cref="SsaValuationGraph"/>.
    /// </summary>
    double? EstimateResultExpectation(CustomOp op, Func<IntExpr, double> evalInt) => null;
    double HomeClauseWeight(CustomOp op) => 1.0;
    bool TargetsSingleEnemy(CustomOp op) => false;
    IReadOnlyList<CustomIntArgSpec> IntArgSpecs => [];
    IReadOnlyList<CustomIntArgSpec>? GetIntArgSpecs(CustomOp op) => IntArgSpecs;
    void CollectCoherenceTags(CustomOp op, ISet<string> provides, ISet<string> requires) { }
    bool PreserveWhole => false;
    IReadOnlyList<CustomRegionSpec>? GetRegionSpecs(CustomOp op) => null;
    double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt);
    string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion);
    string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion);
    CustomOp? TryScaleForBudget(CustomOp op, double factor, Func<SsaRegion, double, SsaRegion> scaleRegion) => null;
    IEnumerable<(string RewriteKind, string Description, CustomOp Rewritten)> GenerateUpgrades(
        CustomOp op,
        Func<SsaRegion, IEnumerable<(string RewriteKind, string Description, SsaRegion Rewritten)>> upgradeRegion) => [];
}

/// <summary>
/// Built-in compound SSA statement for Fool arrow-gated attacks ("发射1支箭矢造成A点伤害（B次），并……"):
/// requires and shoots an available Arrow; if no Arrow is available, neither damage nor follow-up triggers.
/// Avoids over-lowering an atomic card-text idiom into separate TrySpendResource + IfOp boilerplate.
/// </summary>
public sealed class ShootArrowCustomOpHandler : ICustomOpHandler
{
    public static readonly IReadOnlyList<string> FoolOnly = ["fool"];
    public IReadOnlyList<string>? AllowedCharacters => FoolOnly;
    public bool ProducesImmediateDamage => true;
    public double? EstimateResultExpectation(CustomOp op, Func<IntExpr, double> evalInt)
    {
        var dmg = op.IntArgs.TryGetValue("damage", out var d) ? evalInt(d) : 0.0;
        var hits = op.IntArgs.TryGetValue("hits", out var h) ? Math.Max(1.0, evalInt(h)) : 1.0;
        return dmg * hits;
    }
    public void CollectCoherenceTags(CustomOp op, ISet<string> provides, ISet<string> requires) => requires.Add("mechanic:arrow");
    public bool TargetsSingleEnemy(CustomOp op) =>
        op.TargetArgs is null
        || !op.TargetArgs.TryGetValue("target", out var tgt)
        || tgt is TargetExpr.SelectedEnemy or TargetExpr.BoundActor;

    public static CustomOp Create(
        TargetExpr target,
        int damage,
        int hits = 1,
        int arrows = 1,
        SsaRegion? followUp = null,
        SsaValue? dealtResult = null) =>
        Create(target, damage, new IntExpr.Const(hits, Upgradable: false), arrows, followUp, dealtResult);

    public static CustomOp Create(
        TargetExpr target,
        int damage,
        IntExpr hits,
        int arrows = 1,
        SsaRegion? followUp = null,
        SsaValue? dealtResult = null)
    {
        var regions = followUp is { Operations.Count: > 0 }
            ? new Dictionary<string, SsaRegion>(StringComparer.Ordinal) { ["follow_up"] = followUp }
            : null;
        return new CustomOp(
            "sts2",
            "shoot_arrow",
            new Dictionary<string, IntExpr>(StringComparer.Ordinal)
            {
                ["arrows"] = new IntExpr.Const(arrows, Upgradable: false),
                ["damage"] = new IntExpr.Const(damage, Upgradable: true),
                ["hits"] = hits
            },
            new Dictionary<string, SsaValue>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal),
            Result: dealtResult,
            Regions: regions,
            TargetArgs: new Dictionary<string, TargetExpr>(StringComparer.Ordinal) { ["target"] = target });
    }

    public double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt)
    {
        var arrows = op.IntArgs.TryGetValue("arrows", out var aExpr) ? Math.Max(1.0, evalInt(aExpr)) : 1.0;
        var dmg = op.IntArgs.TryGetValue("damage", out var dExpr) ? evalInt(dExpr) : 0.0;
        var hits = op.IntArgs.TryGetValue("hits", out var hExpr) ? Math.Max(1.0, evalInt(hExpr)) : 1.0;
        var isAoe = op.TargetArgs is not null && op.TargetArgs.TryGetValue("target", out var t) && t is TargetExpr.AllEnemies;
        var tgtMult = isAoe ? 1.55 : 1.0;
        var followUpVal = op.Regions is not null && op.Regions.TryGetValue("follow_up", out var fu) ? evalRegion(fu) : 0.0;

        // Shooting fails when no Arrow is available (~0.78 probability given 1+ arrow slots and 3-hit return);
        // shooting temporarily occupies an arrow slot while applying Impaled utility (-220 net per arrow).
        const double shootSuccessProb = 0.78;
        var dmgVal = dmg * hits * tgtMult * 100.0;
        return shootSuccessProb * (dmgVal + followUpVal) - arrows * 220.0;
    }

    public string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion)
    {
        var arrows = op.IntArgs.TryGetValue("arrows", out var aExpr) ? fmtInt(aExpr) : "1";
        var dmg = op.IntArgs.TryGetValue("damage", out var dExpr) ? fmtInt(dExpr) : "0";
        var hitsStr = op.IntArgs.TryGetValue("hits", out var hExpr) && hExpr is not IntExpr.Const { Value: 1 }
            ? $"（{fmtInt(hExpr)}次）"
            : "";
        var tgtPrefix = op.TargetArgs is not null && op.TargetArgs.TryGetValue("target", out var t) && t is TargetExpr.AllEnemies
            ? "对所有敌人"
            : "";
        var main = $"发射{arrows}支箭矢{tgtPrefix}造成{dmg}点伤害{hitsStr}";
        if (op.Regions is not null && op.Regions.TryGetValue("follow_up", out var fu) && fu.Operations.Count > 0)
        {
            var fuText = renderRegion(fu).TrimStart();
            return $"{main}，并{fuText}";
        }
        return main + "。";
    }

    public string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion)
    {
        var arrows = op.IntArgs.TryGetValue("arrows", out var aExpr) ? fmtInt(aExpr) : "1";
        var dmg = op.IntArgs.TryGetValue("damage", out var dExpr) ? fmtInt(dExpr) : "0";
        var hitsStr = op.IntArgs.TryGetValue("hits", out var hExpr) && hExpr is not IntExpr.Const { Value: 1 }
            ? $" {fmtInt(hExpr)} times"
            : "";
        var tgtStr = op.TargetArgs is not null && op.TargetArgs.TryGetValue("target", out var t) && t is TargetExpr.AllEnemies
            ? "ALL enemies"
            : "an enemy";
        var arrowNoun = arrows == "1" ? "Arrow" : "Arrows";
        var main = $"Shoot {arrows} {arrowNoun} to deal {dmg} damage{hitsStr} to {tgtStr}";
        if (op.Regions is not null && op.Regions.TryGetValue("follow_up", out var fu) && fu.Operations.Count > 0)
        {
            var fuText = renderRegion(fu).Trim();
            if (fuText.Length > 0) fuText = char.ToLowerInvariant(fuText[0]) + fuText[1..];
            return $"{main}, and {fuText}";
        }
        return main + ".";
    }

    public CustomOp? TryScaleForBudget(CustomOp op, double factor, Func<SsaRegion, double, SsaRegion> scaleRegion)
    {
        var nextInt = new Dictionary<string, IntExpr>(op.IntArgs, StringComparer.Ordinal);
        var changed = false;
        if (nextInt.TryGetValue("damage", out var dExpr) && dExpr is IntExpr.Const { Upgradable: true } dc)
        {
            var scaled = Math.Clamp((int)Math.Round(dc.Value * factor, MidpointRounding.AwayFromZero), 2, 45);
            if (scaled != dc.Value)
            {
                nextInt["damage"] = dc with { Value = scaled };
                changed = true;
            }
        }
        Dictionary<string, SsaRegion>? nextRegions = null;
        if (op.Regions is not null && op.Regions.TryGetValue("follow_up", out var fu))
        {
            var scaledFu = scaleRegion(fu, factor);
            nextRegions = new Dictionary<string, SsaRegion>(op.Regions, StringComparer.Ordinal) { ["follow_up"] = scaledFu };
            changed = true;
        }
        return changed ? op with { IntArgs = nextInt, Regions = nextRegions ?? op.Regions } : null;
    }

    public IEnumerable<(string RewriteKind, string Description, CustomOp Rewritten)> GenerateUpgrades(
        CustomOp op,
        Func<SsaRegion, IEnumerable<(string RewriteKind, string Description, SsaRegion Rewritten)>> upgradeRegion)
    {
        if (op.IntArgs.TryGetValue("damage", out var dExpr) && dExpr is IntExpr.Const { Upgradable: true, Value: > 0 } dc)
        {
            var delta = Math.Max(2, (int)Math.Ceiling(dc.Value * 0.35));
            var nextInt = new Dictionary<string, IntExpr>(op.IntArgs, StringComparer.Ordinal)
            {
                ["damage"] = dc with { Value = dc.Value + delta }
            };
            yield return ("BoostShootDamage", $"Shoot damage {dc.Value} -> {dc.Value + delta}", op with { IntArgs = nextInt });
        }
        if (op.IntArgs.TryGetValue("hits", out var hExpr) && hExpr is IntExpr.Const { Upgradable: false, Value: >= 2 and < 5 } hc)
        {
            var nextInt = new Dictionary<string, IntExpr>(op.IntArgs, StringComparer.Ordinal)
            {
                ["hits"] = hc with { Value = hc.Value + 1 }
            };
            yield return ("BoostShootHits", $"Shoot hits {hc.Value} -> {hc.Value + 1}", op with { IntArgs = nextInt });
        }
        if (op.Regions is not null && op.Regions.TryGetValue("follow_up", out var fu))
        {
            foreach (var (rk, desc, rewFu) in upgradeRegion(fu))
            {
                var nextRegions = new Dictionary<string, SsaRegion>(op.Regions, StringComparer.Ordinal) { ["follow_up"] = rewFu };
                yield return (rk, desc, op with { Regions = nextRegions });
            }
        }
    }
}

/// <summary>
/// Built-in compound SSA statement for Fool Wrest-style arrow retrieval ("拔出目标身上的所有箭矢；……"):
/// if the target enemy has embedded Arrows from the player, dislodges all of them back to the player
/// and executes follow_up.
/// </summary>
public sealed class DislodgeArrowsCustomOpHandler : ICustomOpHandler
{
    public IReadOnlyList<string>? AllowedCharacters => ShootArrowCustomOpHandler.FoolOnly;
    public bool TargetsSingleEnemy(CustomOp op) =>
        op.TargetArgs is not null
        && op.TargetArgs.TryGetValue("target", out var tgt)
        && tgt is TargetExpr.SelectedEnemy or TargetExpr.BoundActor;

    public static CustomOp Create(TargetExpr target, SsaRegion? followUp = null)
    {
        var regions = followUp is { Operations.Count: > 0 }
            ? new Dictionary<string, SsaRegion>(StringComparer.Ordinal) { ["follow_up"] = followUp }
            : null;
        return new CustomOp(
            "sts2",
            "dislodge_arrows",
            new Dictionary<string, IntExpr>(StringComparer.Ordinal),
            new Dictionary<string, SsaValue>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal),
            Result: null,
            Regions: regions,
            TargetArgs: new Dictionary<string, TargetExpr>(StringComparer.Ordinal) { ["target"] = target });
    }

    public double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt)
    {
        var fuVal = op.Regions is not null && op.Regions.TryGetValue("follow_up", out var fu) ? evalRegion(fu) : 0.0;
        // Succeeds when an enemy currently has Impaled arrows (~0.55 availability), freeing those arrows (+320 value) + follow-up.
        return 0.55 * (320.0 + fuVal);
    }

    public string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion)
    {
        if (op.Regions is not null && op.Regions.TryGetValue("follow_up", out var fu) && fu.Operations.Count > 0)
            return $"让目标身上的所有箭矢松脱；如果成功，则{renderRegion(fu).TrimStart()}";
        return "让目标身上的所有箭矢松脱。";
    }

    public string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion)
    {
        if (op.Regions is not null && op.Regions.TryGetValue("follow_up", out var fu) && fu.Operations.Count > 0)
        {
            var fuText = renderRegion(fu).Trim();
            if (fuText.Length > 0) fuText = char.ToLowerInvariant(fuText[0]) + fuText[1..];
            return $"Dislodge all Arrows from an enemy; if any were dislodged, {fuText}";
        }
        return "Dislodge all Arrows from an enemy.";
    }

    public CustomOp? TryScaleForBudget(CustomOp op, double factor, Func<SsaRegion, double, SsaRegion> scaleRegion)
    {
        if (op.Regions is null || !op.Regions.TryGetValue("follow_up", out var fu))
            return null;
        return op with
        {
            Regions = new Dictionary<string, SsaRegion>(op.Regions, StringComparer.Ordinal) { ["follow_up"] = scaleRegion(fu, factor) }
        };
    }
}

/// <summary>
/// Unified, open registry shared by built-in STS2 primitives and third-party Mod extensions (e.g. LexNinja).
/// No closed internal switches: adding a Token, Resource, Event, Predicate or CustomOp works identically for all consumers.
/// </summary>
/// <summary>
/// Custom M1 pool-coherence tag extractor invoked for every SsaOp during static card analysis.
/// Third-party mods can declare which semantic tags their CustomOps or mechanics provide/require.
/// </summary>
public delegate void CoherenceTagExtractor(SsaOp op, ISet<string> provides, ISet<string> requires);

/// <summary>
/// Custom Pass-3 coherence enabler builder invoked when <paramref name="orphanTag"/> has demand &gt; 0
/// and supply == 0 in a generated pool. Return a non-empty op list to synthesize a budget-reconciled enabler Skill.
/// </summary>
public delegate IReadOnlyList<SsaOp>? CoherenceEnablerBuilder(string orphanTag, int cost, TargetExpr player, Func<string, string> fresh);

/// <summary>A proposed base card or upgrade after the host's normal synthesis checks.</summary>
public sealed record SsaSynthesisCandidateContext(
    string? CharacterId,
    SynthesisFreedomMode FreedomMode,
    SsaCard Candidate,
    SsaCard? BaseCard)
{
    public bool IsUpgrade => BaseCard is not null;
}

public sealed class SsaExtensionRegistry
{
    public Dictionary<string, ResourceDescriptor> Resources { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, TokenDescriptor> Tokens { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, EnchantDescriptor> Enchants { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, PowerDescriptor> Powers { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, OrbDescriptor> Orbs { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, CardPredicateDescriptor> Predicates { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, EventDescriptor> Events { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, RuleDescriptor> Rules { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, CustomKeywordDescriptor> CustomKeywords { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, CounterDescriptor> Counters { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, StatDescriptor> Stats { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, PoolDescriptor> Pools { get; } = new(StringComparer.Ordinal);
    public List<CoherenceTagExtractor> CoherenceExtractors { get; } = [];
    public Dictionary<string, CoherenceEnablerBuilder> CoherenceEnablers { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, ISnippetHandler> Snippets { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, ICustomOpHandler> CustomOps { get; } = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<SsaCard>> _referenceCatalogs = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<SsaCard>? _allReferenceCards;

    /// <summary>Installs or replaces a character's synthesis corpus. Existing generation runs keep their snapshot.</summary>
    public void RegisterReferenceCatalog(string characterId, IEnumerable<SsaCard> cards)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterId);
        ArgumentNullException.ThrowIfNull(cards);
        var snapshot = Array.AsReadOnly(cards.Where(card => !card.Shell.ExcludeFromSynthesis).DistinctBy(card => card.Shell.Id, StringComparer.Ordinal).ToArray());
        lock (_referenceCatalogs)
        {
            _referenceCatalogs[characterId] = snapshot;
            _allReferenceCards = null;
        }
    }

    public bool TryGetReferenceCatalog(string characterId, out IReadOnlyList<SsaCard> cards)
    {
        lock (_referenceCatalogs)
            return _referenceCatalogs.TryGetValue(characterId, out cards!);
    }

    public IReadOnlyList<SsaCard> AllReferenceCards
    {
        get
        {
            lock (_referenceCatalogs)
                return _allReferenceCards ??= Array.AsReadOnly(_referenceCatalogs.Values.SelectMany(cards => cards)
                    .DistinctBy(card => card.Shell.Id, StringComparer.Ordinal).ToArray());
        }
    }

    public static SsaExtensionRegistry CreateWithBuiltIns()
    {
        var reg = new SsaExtensionRegistry();

        // Resources
        reg.RegisterResource(new("energy", "能量", "Energy", ValuePerPoint: 650, ExpectedPoolAmount: 3.0, IsSpendableCost: true));
        reg.RegisterResource(new("star", "蓝星", "Star", ValuePerPoint: 420, ExpectedPoolAmount: 3.0, IsSpendableCost: true, AllowedCharacters: ["regent"],
            MinRandomGain: 1, MaxRandomGain: 2) { MaxScaledAmount = 6, CoherenceProvideTag = "resource:star" });
        reg.RegisterResource(new("forge", "锻造", "Forge", ValuePerPoint: 165, ExpectedPoolAmount: 10.0, AllowRandomGain: true, AllowRandomThreshold: false, AllowedCharacters: ["regent"],
            GainChineseTemplate: "铸造{0}。", GainEnglishTemplate: "Forge {0}.", MinRandomGain: 4, MaxRandomGain: 8) { MaxScaledAmount = 16, CoherenceProvideTag = "resource:forge" });
        reg.RegisterResource(new("arrow_slot", "箭矢槽位", "Arrow Slot", ValuePerPoint: 1200, ExpectedPoolAmount: 1.0, AllowRandomGain: true, AllowRandomThreshold: false, AllowedCharacters: ["fool"])
            { IsPersistentSlot = true, MaxScaledAmount = 2, CoherenceProvideTag = "mechanic:arrow" });
        reg.RegisterResource(new("arrow", "箭矢", "Arrow", ValuePerPoint: 450, ExpectedPoolAmount: 1.5, AllowRandomGain: false, AllowRandomThreshold: false, AllowedCharacters: ["fool"]));
        reg.RegisterResource(new("orb_slot", "充能球栏位", "Orb Slot", ValuePerPoint: 580, ExpectedPoolAmount: 3.0, AllowRandomGain: true, AllowRandomThreshold: false, AllowedCharacters: ["defect"],
            GainChineseTemplate: "获得{0}个充能球栏位。", GainEnglishTemplate: "Gain {0} Orb {slot}.", MinRandomGain: 1, MaxRandomGain: 2)
            { IsPersistentSlot = true, MaxScaledAmount = 4, CoherenceRequireTag = "orb:any" });
        reg.RegisterResource(new("osty_summon", "奥斯提", "Osty", ValuePerPoint: 150, ExpectedPoolAmount: 5.0, AllowRandomGain: true, AllowRandomThreshold: false, AllowedCharacters: ["necrobinder"],
            GainChineseTemplate: "召唤{0}点奥斯提。", GainEnglishTemplate: "Summon {0} Osty.", MinRandomGain: 4, MaxRandomGain: 7, AutoHighlightName: false)
            { MaxScaledAmount = 20, CoherenceProvideTag = "mechanic:osty" });
        reg.RegisterResource(new("gold", "金币", "Gold", ValuePerPoint: 50, ExpectedPoolAmount: 150.0, AllowRandomGain: false, AllowRandomThreshold: false, AllowedCharacters: ["colorless"]));
        reg.RegisterResource(new("hp", "生命", "HP", ValuePerPoint: 220, ExpectedPoolAmount: 65.0, AllowRandomGain: false, AllowRandomThreshold: false));
        reg.RegisterResource(new("max_hp", "最大生命", "Max HP", ValuePerPoint: 450, ExpectedPoolAmount: 80.0, AllowRandomGain: false, AllowRandomThreshold: false));

        // Stats (unified actor/deck/combat stats for QueryStatOp)
        reg.RegisterStat(new("block", "当前格挡", "your current Block", ExpectedValue: 10.0));
        reg.RegisterStat(new("base_damage", "那张牌的基础伤害", "that card's base damage", ExpectedValue: 8.0));
        reg.RegisterStat(new("hand_space", "手牌空余数量", "your Hand space", ExpectedValue: 5.0)
        {
            Scaling = new("手牌每有{0}个空位", "for each empty space in your Hand", "for every {0} empty spaces in your Hand")
        });
        reg.RegisterStat(new("orb_count", "充能球数量", "your Orb count", ExpectedValue: 2.2, AllowedCharacters: ["defect"])
        {
            Scaling = new("你每有{0}个充能球", "for each Orb you have", "for every {0} Orbs you have")
        });
        reg.RegisterStat(new("unique_orb_count", "不同种类充能球数量", "unique Orbs you have", ExpectedValue: 1.6, AllowedCharacters: ["defect"])
        {
            Scaling = new("你每有{0}种充能球", "for each unique Orb you have", "for every {0} unique Orbs you have")
        });
        reg.RegisterStat(new("hp", "当前生命", "your current HP", ExpectedValue: 65.0));
        reg.RegisterStat(new("max_hp", "最大生命", "your Max HP", ExpectedValue: 80.0));
        reg.RegisterStat(new("missing_hp", "已损失生命", "your missing HP", ExpectedValue: 15.0));

        // Pools (for SamplePoolOp)
        reg.RegisterPool(new("colorless_pool", "无色", "Colorless"));
        reg.RegisterPool(new("current_character_pool", "", ""));

        // Counters (unified combat/turn counters for QueryCounterOp)
        reg.RegisterCounter(new("cards_exhausted_this_turn", "本回合消耗牌数", "cards Exhausted this turn", ExpectedValue: 0.7, AllowedCharacters: ["ironclad"])
        {
            Scaling = new("本回合每[gold]消耗[/gold]{0}张牌", "for each card [gold]Exhausted[/gold] this turn", "for every {0} cards [gold]Exhausted[/gold] this turn")
        });
        reg.RegisterCounter(new("ethereal_cards_played_combat", "本场战斗打出的虚无牌数", "Ethereal cards played this combat", ExpectedValue: 2.2, AllowedCharacters: ["necrobinder"])
        {
            Scaling = new("本场战斗每打出{0}张[gold]虚无[/gold]牌", "for each [gold]Ethereal[/gold] card played this combat", "for every {0} [gold]Ethereal[/gold] cards played this combat")
        });
        reg.RegisterCounter(new("hp_loss_events_this_turn", "本回合失去生命次数", "times you lost HP this turn", ExpectedValue: 0.45, AllowedCharacters: ["ironclad"])
        {
            Scaling = new("本回合每失去{0}次生命", "for each time you lost HP this turn", "for every {0} times you lost HP this turn"),
            PositiveCondition = ("你本回合失去过生命", "you have lost HP this turn")
        });
        reg.RegisterCounter(new("hp_loss_events_combat", "本场战斗失去生命次数", "times you lost HP this combat", ExpectedValue: 2.2, AllowedCharacters: ["ironclad"])
        {
            Scaling = new("本场战斗每失去{0}次生命", "for each time you lost HP this combat", "for every {0} times you lost HP this combat")
        });
        reg.RegisterCounter(new("cards_with_strike_tag_or_name", "牌组中“打击”牌数量", "cards containing Strike", ExpectedValue: 4.5, AllowedCharacters: ["ironclad"])
        {
            Scaling = new("本场战斗中你每有{0}张“打击”牌", "for each Strike card you have in combat", "for every {0} Strike cards you have in combat")
        });
        reg.RegisterCounter(new("cards_played_this_turn", "本回合已打出牌数", "cards played this turn", ExpectedValue: 2.5)
        {
            Scaling = new("本回合每打出{0}张牌", "for each card played this turn", "for every {0} cards played this turn")
        });
        reg.RegisterCounter(new("attacks_played_this_turn", "本回合已打出攻击牌数", "Attacks played this turn", ExpectedValue: 1.55)
        {
            Scaling = new("本回合每打出{0}张攻击牌", "for each Attack played this turn", "for every {0} Attacks played this turn")
        });
        reg.RegisterCounter(new("skills_played_this_turn", "本回合已打出技能牌数", "Skills played this turn", ExpectedValue: 1.4)
        {
            Scaling = new("本回合每打出{0}张技能牌", "for each Skill played this turn", "for every {0} Skills played this turn")
        });
        reg.RegisterCounter(new("energy_spent_this_turn", "本回合已花费能量", "Energy spent this turn", ExpectedValue: 2.0)
        {
            Scaling = new("本回合每花费{0}点[gold]能量[/gold]", "for each [gold]Energy[/gold] spent this turn", "for every {0} [gold]Energy[/gold] spent this turn")
        });
        reg.RegisterCounter(new("stars_gained_this_turn", "本回合已获得蓝星数", "Stars gained this turn", ExpectedValue: 2.0, AllowedCharacters: ["regent"])
        {
            Scaling = new("本回合每获得{0}点[gold]蓝星[/gold]", "for each [gold]Star[/gold] gained this turn", "for every {0} [gold]Stars[/gold] gained this turn")
        });
        reg.RegisterCounter(new("cards_discarded_this_turn", "本回合已丢弃牌数", "cards Discarded this turn", ExpectedValue: 0.7, AllowedCharacters: ["silent"])
        {
            Scaling = new("本回合每丢弃{0}张牌", "for each card Discarded this turn", "for every {0} cards Discarded this turn")
        });
        reg.RegisterCounter(new("melodies_played_this_turn", "本回合已演奏旋律种数", "melodies played this turn", ExpectedValue: 1.4, AllowedCharacters: ["fool"])
        {
            Scaling = new("本回合每演奏{0}种[gold]旋律[/gold]", "for each [gold]melody[/gold] played this turn", "for every {0} [gold]melodies[/gold] played this turn")
        });
        reg.RegisterCounter(new("melody_wah_played_this_turn", "本回合已打出“哇”牌数", "Wah cards played this turn", ExpectedValue: 0.6, AllowedCharacters: ["fool"]));
        reg.RegisterCounter(new("melody_cho_played_this_turn", "本回合已打出“啾”牌数", "Cho cards played this turn", ExpectedValue: 0.6, AllowedCharacters: ["fool"]));
        reg.RegisterCounter(new("melody_ki_played_this_turn", "本回合已打出“叽”牌数", "Ki cards played this turn", ExpectedValue: 0.6, AllowedCharacters: ["fool"]));

        // Built-in Derived Cards: CombatTokens, Minions, and Statuses (uniformly open to third-party mods via TokenDescriptor)
        reg.RegisterToken(new("giant_rock", "巨石", "Giant Rock", "Giant Rocks", BaseValue: 700, UpgradedValue: 950,
            IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["ironclad"]));
        reg.RegisterToken(new("shiv", "小刀", "Shiv", "Shivs", BaseValue: 540, UpgradedValue: 740,
            IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["silent"]));
        reg.RegisterToken(new("soul", "灵魂", "Soul", "Souls", BaseValue: 810, UpgradedValue: 1050,
            CanBeEnchanted: false, AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["necrobinder"]));
        reg.RegisterToken(new("sweeping_gaze", "扫荡凝视", "Sweeping Gaze", "Sweeping Gazes", BaseValue: 760, UpgradedValue: 1010,
            IsAttack: true, CanTargetEnemy: false, AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["necrobinder"]));
        reg.RegisterToken(new("fuel", "燃料", "Fuel", "Fuels", BaseValue: 650, UpgradedValue: 900,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["defect"]));
        reg.RegisterToken(new("luminesce", "流明", "Luminesce", "Luminesces", BaseValue: 920, UpgradedValue: 1180,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["regent"]));
        reg.RegisterToken(new("sovereign_blade", "君王之剑", "Sovereign Blade", "Sovereign Blades", BaseValue: 900, UpgradedValue: 1150,
            IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["regent"]));
        reg.RegisterToken(new("joy", "喜悦", "Joy", "Joys", BaseValue: 820, UpgradedValue: 1050,
            CanBeEnchanted: false, AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["fool"]));
        reg.RegisterToken(new("the_shot", "全力射击", "The Shot", "The Shots", BaseValue: 860, UpgradedValue: 1100,
            IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: true, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["fool"]));

        // Regent Minion cards (CardTag.Minion)
        reg.RegisterToken(new("minion_strike", "仆从打击", "Minion Strike", "Minion Strikes", BaseValue: 750, UpgradedValue: 900,
            IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Minion, AllowedCharacters: ["regent"]));
        reg.RegisterToken(new("minion_dive_bomb", "仆从俯冲轰炸", "Minion Dive Bomb", "Minion Dive Bombs", BaseValue: 760, UpgradedValue: 880,
            IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Minion, AllowedCharacters: ["regent"]));
        reg.RegisterToken(new("minion_sacrifice", "仆从捐躯", "Minion Sacrifice", "Minion Sacrifices", BaseValue: 550, UpgradedValue: 720,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Minion, AllowedCharacters: ["regent"]));

        // Status cards (StatusCardPool, Defect Status archetype, Regent Debris, Fool Sadness)
        reg.RegisterToken(new("wound", "伤口", "Wound", "Wounds", BaseValue: -350, UpgradedValue: -350,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["defect"]));
        reg.RegisterToken(new("burn", "灼伤", "Burn", "Burns", BaseValue: -360, UpgradedValue: -360,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["defect"]));
        reg.RegisterToken(new("dazed", "晕眩", "Dazed", "Dazed", BaseValue: -280, UpgradedValue: -280,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["defect"]));
        reg.RegisterToken(new("void", "虚空", "Void", "Voids", BaseValue: -420, UpgradedValue: -420,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["defect"]));
        reg.RegisterToken(new("slimed", "黏液", "Slimed", "Slimeds", BaseValue: -380, UpgradedValue: -380,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["defect"]));
        reg.RegisterToken(new("debris", "碎片", "Debris", "Debris", BaseValue: -350, UpgradedValue: -350,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["regent"]));
        reg.RegisterToken(new("sadness", "悲伤", "Sadness", "Sadnesses", BaseValue: -300, UpgradedValue: -300,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["fool"]));

        // Curse cards (shared curse pool — enabled as downsides / FillHand Easter egg in FreeChaos mode)
        reg.RegisterToken(new("curse_clumsy", "笨拙", "Clumsy", "Clumsies", BaseValue: -380, UpgradedValue: -380,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Curse));
        reg.RegisterToken(new("curse_decay", "腐朽", "Decay", "Decays", BaseValue: -480, UpgradedValue: -480,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Curse));
        reg.RegisterToken(new("curse_doubt", "疑虑", "Doubt", "Doubts", BaseValue: -460, UpgradedValue: -460,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Curse));
        reg.RegisterToken(new("curse_injury", "受伤", "Injury", "Injuries", BaseValue: -340, UpgradedValue: -340,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Curse));
        reg.RegisterToken(new("curse_regret", "悔恨", "Regret", "Regrets", BaseValue: -520, UpgradedValue: -520,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Curse));
        reg.RegisterToken(new("curse_shame", "羞耻", "Shame", "Shames", BaseValue: -460, UpgradedValue: -460,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Curse));
        reg.RegisterToken(new("curse_writhe", "苦恼", "Writhe", "Writhes", BaseValue: -420, UpgradedValue: -420,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Curse));
        reg.RegisterToken(new("curse_bad_luck", "霉运", "Bad Luck", "Bad Lucks", BaseValue: -500, UpgradedValue: -500,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Curse));
        reg.RegisterToken(new("curse_debt", "债务", "Debt", "Debts", BaseValue: -480, UpgradedValue: -480,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Curse));
        reg.RegisterToken(new("curse_normality", "凡庸", "Normality", "Normalities", BaseValue: -540, UpgradedValue: -540,
            CanBeEnchanted: false, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Curse));

        // Watcher (deferred character token)
        reg.RegisterToken(new("miracle", "奇迹", "Miracle", "Miracles", BaseValue: 680, UpgradedValue: 680,
            AllowInRandomTokenSlot: false, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["watcher"]));

        reg.RegisterEnchant(new("sharp", "锋利", "Sharp", 1.35));
        reg.RegisterEnchant(new("glam", "华丽", "Glam", 2.50));
        reg.RegisterEnchant(new("sown", "播撒", "Sown", 2.20));

        // Built-in Powers (explicitly distinguishing AdditiveGroup vs InstancedStateful)
        reg.RegisterPower(new("strength", "力量", "Strength", ValuePerStack: 525, ChineseUnit: "点", Algebra: PowerAlgebraKind.AdditiveGroup, ExpectedQueryAmount: 2.5) { NegativeApplicationIsDebuff = true });
        reg.RegisterPower(new("strength_this_turn", "本回合力量", "Strength this turn", ValuePerStack: 210, ChineseUnit: "点", Algebra: PowerAlgebraKind.AdditiveGroup, AutoHighlightName: false)
            { IsPersistent = false, AllowAsSlotMutationTarget = false });
        reg.RegisterPower(new("strength_gain", "获得力量", "Strength Gain", ValuePerStack: 525, ChineseUnit: "点", Algebra: PowerAlgebraKind.AdditiveGroup, AutoHighlightName: false)
            { IsPersistent = false, AllowAsSlotMutationTarget = false });
        reg.RegisterPower(new("strength_loss_this_turn", "失去力量", "Strength loss this turn", ValuePerStack: 180, IsDebuff: true, ChineseUnit: "点", Algebra: PowerAlgebraKind.AdditiveGroup, AutoHighlightName: false)
            { IsPersistent = false, AllowAsSlotMutationSource = false, AllowAsSlotMutationTarget = false });
        reg.RegisterPower(new("vigor", "活力", "Vigor", ValuePerStack: 185, ChineseUnit: "点", AllowedCharacters: ["regent", "colorless"], Algebra: PowerAlgebraKind.AdditiveGroup) { IsPersistent = false });
        reg.RegisterPower(new("dexterity", "敏捷", "Dexterity", ValuePerStack: 525, ChineseUnit: "点", Algebra: PowerAlgebraKind.AdditiveGroup) { NegativeApplicationIsDebuff = true });
        reg.RegisterPower(new("thorns", "荆棘", "Thorns", ValuePerStack: 420, ChineseUnit: "点", AllowedCharacters: ["silent"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("focus", "集中", "Focus", ValuePerStack: 620, ChineseUnit: "点", AllowedCharacters: ["defect"], Algebra: PowerAlgebraKind.AdditiveGroup) { NegativeApplicationIsDebuff = true });
        reg.RegisterPower(new("focus_this_turn", "本回合集中", "Focus this turn", ValuePerStack: 260, ChineseUnit: "点", AllowedCharacters: ["defect"], Algebra: PowerAlgebraKind.AdditiveGroup, AutoHighlightName: false) { IsPersistent = false });
        reg.RegisterPower(new("plating", "覆甲", "Plating", ValuePerStack: 320, ChineseUnit: "层", AllowedCharacters: ["ironclad", "regent", "colorless"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("intangible", "无实体", "Intangible", ValuePerStack: 1050, ChineseUnit: "层", AllowedCharacters: ["silent"], Algebra: PowerAlgebraKind.AdditiveGroup) { IsPersistent = false });
        reg.RegisterPower(new("energy_next_turn", "下回合能量", "Energy next turn", ValuePerStack: 480, ChineseUnit: "点", AllowedCharacters: ["silent", "defect", "necrobinder", "regent", "fool"], Algebra: PowerAlgebraKind.AdditiveGroup,
            SelfGainChineseTemplate: "下回合获得{0}点能量。", SelfGainEnglishTemplate: "Gain {0} Energy next turn.", AutoHighlightName: false) { IsPersistent = false });
        reg.RegisterPower(new("draw_next_turn", "下回合抽牌", "Draw Next Turn", ValuePerStack: 380, ChineseUnit: "张", AllowedCharacters: ["silent", "regent"], Algebra: PowerAlgebraKind.AdditiveGroup,
            SelfGainChineseTemplate: "下回合多抽{0}张牌。", SelfGainEnglishTemplate: "Draw {0} additional card next turn.", PluralSelfGainEnglishTemplate: "Draw {0} additional cards next turn.", AutoHighlightName: false) { IsPersistent = false });
        reg.RegisterPower(new("block_next_turn", "下回合格挡", "Block Next Turn", ValuePerStack: 170, ChineseUnit: "点", AllowedCharacters: ["silent", "regent", "colorless"], Algebra: PowerAlgebraKind.AdditiveGroup,
            SelfGainChineseTemplate: "下回合获得{0}点格挡。", SelfGainEnglishTemplate: "Next turn, gain {0} Block.", AutoHighlightName: false) { IsPersistent = false });
        reg.RegisterPower(new("star_next_turn", "下回合蓝星", "Stars next turn", ValuePerStack: 280, ChineseUnit: "点", AllowedCharacters: ["regent"], Algebra: PowerAlgebraKind.AdditiveGroup, AutoHighlightName: false) { IsPersistent = false });
        reg.RegisterPower(new("stretch", "拉伸", "Stretch", ValuePerStack: 120, ChineseUnit: "点", AllowedCharacters: ["fool"], Algebra: PowerAlgebraKind.AdditiveGroup) { IsPersistent = false });
        reg.RegisterPower(new("aim", "瞄准", "Aim", ValuePerStack: 140, ChineseUnit: "点", AllowedCharacters: ["fool"], Algebra: PowerAlgebraKind.AdditiveGroup) { IsPersistent = false });
        reg.RegisterPower(new("poison", "中毒", "Poison", ValuePerStack: 200, IsDebuff: true, AllowedCharacters: ["silent"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("doom", "灾厄", "Doom", ValuePerStack: 72, IsDebuff: true, ChineseUnit: "层", AllowedCharacters: ["necrobinder"], Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("impaled", "扎穿", "Impaled", ValuePerStack: 180, IsDebuff: true, ChineseUnit: "层", AllowedCharacters: ["fool"], Algebra: PowerAlgebraKind.InstancedStateful)
            { AllowAsSlotMutationSource = false, AllowAsSlotMutationTarget = false });
        reg.RegisterPower(new("vulnerable", "易伤", "Vulnerable", ValuePerStack: 550, IsDebuff: true, DiminishingDuration: true, Algebra: PowerAlgebraKind.AdditiveGroup));
        reg.RegisterPower(new("weak", "虚弱", "Weak", ValuePerStack: 470, IsDebuff: true, DiminishingDuration: true, Algebra: PowerAlgebraKind.AdditiveGroup));

        // Built-in Orbs (Defect)
        reg.RegisterOrb(new("lightning", "闪电", "Lightning", ChannelValue: 500, AllowedCharacters: ["defect"]) { InRandomOrbPool = true });
        reg.RegisterOrb(new("frost", "冰霜", "Frost", ChannelValue: 520, AllowedCharacters: ["defect"]) { InRandomOrbPool = true });
        reg.RegisterOrb(new("dark", "黑暗", "Dark", ChannelValue: 600, AllowedCharacters: ["defect"]) { InRandomOrbPool = true });
        reg.RegisterOrb(new("plasma", "等离子", "Plasma", ChannelValue: 900, AllowedCharacters: ["defect"]) { InRandomOrbPool = true });
        reg.RegisterOrb(new("glass", "玻璃", "Glass", ChannelValue: 540, AllowedCharacters: ["defect"]) { InRandomOrbPool = true });

        // Built-in Predicates (first-class fn(SsaCard) -> bool matchers, extensible without abusing CardTag)
        reg.RegisterPredicate(new("any", "", "", 1.0, CardMatcher: _ => true));
        reg.RegisterPredicate(new("attack", "攻击", "Attack", 0.45, CardMatcher: c => c.Shell.Type == CardType.Attack));
        reg.RegisterPredicate(new("skill", "技能", "Skill", 0.40, CardMatcher: c => c.Shell.Type == CardType.Skill));
        reg.RegisterPredicate(new("power", "能力", "Power", 0.15, CardMatcher: c => c.Shell.Type == CardType.Power));
        reg.RegisterPredicate(new("non_attack", "非攻击", "non-Attack", 0.55, CardMatcher: c => c.Shell.Type != CardType.Attack));
        reg.RegisterPredicate(new("gains_block", "提供格挡的", "Block", 0.40, CardMatcher: c => HasRegionOp<GainBlockOp>(c.Body)));
        reg.RegisterPredicate(new("strike", "名称含“打击”的", "containing \"Strike\"", 0.25, AllowedCharacters: ["ironclad"],
            CardMatcher: c => c.Shell.Id.Contains("Strike", StringComparison.OrdinalIgnoreCase)
                || c.Shell.EnglishTitle.Contains("Strike", StringComparison.OrdinalIgnoreCase)
                || c.Shell.ChineseTitle.Contains("打击", StringComparison.Ordinal))
        {
            EnglishCardPhrase = ("card with [gold]Strike[/gold] in its name", "cards with [gold]Strike[/gold] in their names")
        });
        reg.RegisterPredicate(new("shiv", "小刀", "Shiv", 0.25, AllowedCharacters: ["silent"],
            CardMatcher: c => MatchesTagOrId(c, "shiv")));
        reg.RegisterPredicate(new("status", "状态", "Status", 0.20, AllowedCharacters: ["defect", "regent", "fool"],
            CardMatcher: IsStatusCard));
        reg.RegisterPredicate(new("curse", "诅咒", "Curse", 0.10, AllowedCharacters: [],
            CardMatcher: IsCurseCard));
        reg.RegisterPredicate(new("ethereal", "虚无", "Ethereal", 0.35, AllowedCharacters: ["necrobinder"],
            CardMatcher: c => c.Shell.Keywords.Contains(CardKeyword.Ethereal)));
        reg.RegisterPredicate(new("minion", "仆从", "Minion", 0.25, AllowedCharacters: ["regent"],
            CardMatcher: c => MatchesTagOrId(c, "minion")));
        reg.RegisterPredicate(new("wah", "“哇”", "Wah", 0.22, AllowedCharacters: ["fool"],
            CardMatcher: c => MatchesTagOrId(c, "wah")));
        reg.RegisterPredicate(new("cho", "“啾”", "Cho", 0.22, AllowedCharacters: ["fool"],
            CardMatcher: c => MatchesTagOrId(c, "cho")));
        reg.RegisterPredicate(new("ki", "“叽”", "Ki", 0.22, AllowedCharacters: ["fool"],
            CardMatcher: c => MatchesTagOrId(c, "ki")));
        reg.RegisterPredicate(new("shoot", "发射", "Shoot", 0.25, AllowedCharacters: ["fool"],
            CardMatcher: c => MatchesTagOrId(c, "shoot") || string.Equals(c.Shell.Id, "tok_the_shot", StringComparison.Ordinal)));

        // Built-in Fool melody tags as character-scoped CustomKeywords (shown in card title rather than body text)
        reg.RegisterCustomKeyword(new("wah", "哇", "Wah", AllowedCharacters: ["fool"], ShowInCardTitleInsteadOfBody: true));
        reg.RegisterCustomKeyword(new("cho", "啾", "Cho", AllowedCharacters: ["fool"], ShowInCardTitleInsteadOfBody: true));
        reg.RegisterCustomKeyword(new("ki", "叽", "Ki", AllowedCharacters: ["fool"], ShowInCardTitleInsteadOfBody: true));

        // Built-in Events (explicitly declaring payload SSA variables and cadence)
        reg.RegisterEvent(new("before_turn_start", "在你的回合开始前", "Before your turn starts",
            [], 3.0, 1.0, AllowInRandomEventSlot: false));
        reg.RegisterPredicate(new("upgradable", "可升级", "upgradable", 0.8, AllowInSynthesis: false));
        reg.RegisterEvent(new("turn_start", "在你的回合开始时", "At the start of your turn",
            [], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 0.0));
        reg.RegisterEvent(new("turn_end", "在你的回合结束时", "At the end of your turn",
            [], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0));
        reg.RegisterEvent(new("card_drawn", "每当你抽到一张牌时", "Whenever you draw a card",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 14.4, ExpectedTriggersThisTurn: 4.8));
        reg.RegisterEvent(new("card_played", "每当你打出一张牌时", "Whenever you play a card",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 9.6, ExpectedTriggersThisTurn: 3.2));
        reg.RegisterEvent(new("card_generated", "每当你生成一张牌时", "Whenever you create a card",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0, SupportsPlayerChoice: false));
        reg.RegisterEvent(new("attack_received", "每当你受到一次攻击时", "Whenever you are attacked",
            [new("%ev_actor", SsaType.Actor)], ExpectedTriggersPerCombat: 3.5, ExpectedTriggersThisTurn: 1.2, ImplicitTargetIsEventActor: true));
        reg.RegisterEvent(new("card_exhausted", "每当有一张牌被消耗时", "Whenever a card is Exhausted",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0, AllowedCharacters: ["ironclad"]));
        reg.RegisterEvent(new("card_discarded", "每当有一张牌被丢弃时", "Whenever a card is Discarded",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 2.6, ExpectedTriggersThisTurn: 0.9, AllowedCharacters: ["silent"]));
        reg.RegisterEvent(new("owner_hp_lost_during_turn", "每当你在回合内失去生命时", "Whenever you lose HP during your turn",
            [], ExpectedTriggersPerCombat: 2.2, ExpectedTriggersThisTurn: 0.7, AllowedCharacters: ["ironclad"]));
        reg.RegisterEvent(new("block_gained", "每当你获得格挡时", "Whenever you gain Block",
            [], ExpectedTriggersPerCombat: 4.5, ExpectedTriggersThisTurn: 1.5));
        reg.RegisterEvent(new("vulnerable_applied", "每当你施加易伤时", "Whenever you apply Vulnerable",
            [], ExpectedTriggersPerCombat: 2.0, ExpectedTriggersThisTurn: 0.6, AllowedCharacters: ["ironclad"]));
        reg.RegisterEvent(new("star_gained", "每当你获得蓝星时", "Whenever you gain Stars",
            [], ExpectedTriggersPerCombat: 4.0, ExpectedTriggersThisTurn: 1.5, AllowedCharacters: ["regent"]));
        reg.RegisterEvent(new("star_spent", "每当你消耗蓝星时", "Whenever you spend Stars",
            [], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.2, AllowedCharacters: ["regent"]));
        reg.RegisterEvent(new("self_drawn", "抽到这张牌时", "When you draw this card",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 1.35, ExpectedTriggersThisTurn: 0.0, AllowInRandomEventSlot: false));
        reg.RegisterEvent(new("self_discarded", "这张牌被丢弃时", "When this card is Discarded",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 1.1, ExpectedTriggersThisTurn: 0.4, AllowInRandomEventSlot: false, AllowedCharacters: ["silent"]));
        reg.RegisterEvent(new("self_exhausted", "这张牌被消耗时", "When this card is Exhausted",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 0.9, ExpectedTriggersThisTurn: 0.3, AllowInRandomEventSlot: false));
        reg.RegisterEvent(new("fatal", "斩杀时", "If Fatal",
            [], ExpectedTriggersPerCombat: 0.55, ExpectedTriggersThisTurn: 0.55, AllowInRandomEventSlot: false));

        // Built-in Rules (only truly special-case global flags that cannot be decomposed further)
        reg.RegisterRule(new("keep_block_next_turn",
            "你的下一回合开始时格挡不会消失。",
            "Block is not removed at the start of your next turn.",
            BaseValue: 450) { IsPersistent = false });
        reg.RegisterRule(new("retain_block_between_turns",
            "格挡不再在你的回合开始时消失。",
            "Block is no longer removed at the start of your turn.",
            BaseValue: 2800));

        // Built-in compound SSA statements (not forced to lower when atomic)
        reg.RegisterCustomOp("sts2", "shoot_arrow", new ShootArrowCustomOpHandler());
        reg.RegisterCustomOp("sts2", "dislodge_arrows", new DislodgeArrowsCustomOpHandler());

        VanillaExtensionDefinitions.Register(reg);
        SupplementalVanillaCatalog.Register(reg);
        foreach (var catalog in VanillaCatalogRegistry.SynthesisEntries.GroupBy(entry => entry.CharacterId))
            reg.RegisterReferenceCatalog(catalog.Key, catalog.Select(entry => entry.Card));

        return reg;
    }

    public IEnumerable<KeyValuePair<string, ICustomOpHandler>> GetAllowedCustomOps(string? characterId) =>
        CustomOps.Where(kv => kv.Value.AllowInSynthesis && IsAllowedForCharacter(kv.Value.AllowedCharacters, characterId));

    private readonly Dictionary<string, Func<SsaSynthesisCandidateContext, bool>> _synthesisCandidateFilters =
        new(StringComparer.Ordinal);

    /// <summary>
    /// Registers a deterministic, read-only admission rule. All rules must accept the candidate.
    /// Use a namespaced ID and return true for candidates outside the rule's scope.
    /// </summary>
    public void RegisterSynthesisCandidateFilter(string id, Func<SsaSynthesisCandidateContext, bool> filter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(filter);
        _synthesisCandidateFilters[id] = filter;
    }

    internal bool AcceptsSynthesisCandidate(string? characterId, SynthesisFreedomMode mode, SsaCard candidate, SsaCard? baseCard = null)
    {
        if (_synthesisCandidateFilters.Count == 0) return true;
        var context = new SsaSynthesisCandidateContext(characterId, mode, candidate, baseCard);
        return _synthesisCandidateFilters.Values.All(filter => filter(context));
    }

    public void RegisterResource(ResourceDescriptor d) => Resources[d.Id] = d;
    public void RegisterToken(TokenDescriptor d) => Tokens[d.Id] = d;
    public void RegisterEnchant(EnchantDescriptor d) => Enchants[d.Id] = d;
    public void RegisterPower(PowerDescriptor d) => Powers[d.Id] = d;
    public void RegisterOrb(OrbDescriptor d) => Orbs[d.Id] = d;
    public void RegisterPredicate(CardPredicateDescriptor d) => Predicates[d.Id] = d;
    public void RegisterEvent(EventDescriptor d) => Events[d.Id] = d;
    public void RegisterRule(RuleDescriptor d) => Rules[d.Id] = d;
    public void RegisterCustomKeyword(CustomKeywordDescriptor d) => CustomKeywords[d.Id] = d;
    public void RegisterCounter(CounterDescriptor d) => Counters[d.Id] = d;
    public void RegisterStat(StatDescriptor d) => Stats[d.Id] = d;
    public void RegisterPool(PoolDescriptor d) => Pools[d.Id] = d;

    public void RegisterCoherenceExtractor(CoherenceTagExtractor extractor)
    {
        ArgumentNullException.ThrowIfNull(extractor);
        CoherenceExtractors.Add(extractor);
    }

    public void RegisterCoherenceEnabler(string tag, CoherenceEnablerBuilder builder)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        ArgumentNullException.ThrowIfNull(builder);
        CoherenceEnablers[tag] = builder;
    }
    public void RegisterSnippet(ISnippetHandler handler) =>
        Snippets[$"{handler.Namespace}:{handler.Opcode}"] = handler;
    public void RegisterCustomOp(string ns, string opcode, ICustomOpHandler handler) =>
        CustomOps[$"{ns}:{opcode}"] = handler;

    public static bool IsAllowedForCharacter(IReadOnlyList<string>? allowedCharacters, string? characterId) =>
        string.IsNullOrEmpty(characterId)
        || allowedCharacters is null
        || allowedCharacters.Count == 0
        || allowedCharacters.Contains(characterId, StringComparer.OrdinalIgnoreCase);

    public IEnumerable<TokenDescriptor> GetAllowedTokens(string? characterId, DerivedCardCategory? category = null, bool randomSlotOnly = false) =>
        Tokens.Values.Where(t => IsAllowedForCharacter(t.AllowedCharacters, characterId)
            && (category is null || t.Category == category)
            && (!randomSlotOnly || t.AllowInRandomTokenSlot));

    public IEnumerable<ResourceDescriptor> GetAllowedResources(string? characterId) =>
        Resources.Values.Where(r => IsAllowedForCharacter(r.AllowedCharacters, characterId));

    public IEnumerable<PowerDescriptor> GetAllowedPowers(string? characterId) =>
        Powers.Values.Where(p => p.AllowInSynthesis && IsAllowedForCharacter(p.AllowedCharacters, characterId));

    public IEnumerable<OrbDescriptor> GetAllowedOrbs(string? characterId) =>
        Orbs.Values.Where(o => IsAllowedForCharacter(o.AllowedCharacters, characterId));

    public IEnumerable<CardPredicateDescriptor> GetAllowedPredicates(string? characterId) =>
        Predicates.Values.Where(p => IsAllowedForCharacter(p.AllowedCharacters, characterId));

    private static bool HasRegionOp<TOp>(SsaRegion region) where TOp : SsaOp =>
        region.Operations.Any(op => op is TOp || op.ChildRegions().Any(r => HasRegionOp<TOp>(r.Region)));

    private static bool MatchesTagOrId(SsaCard card, string keyword) =>
        card.Shell.Id.Contains(keyword, StringComparison.OrdinalIgnoreCase)
        || card.Shell.CustomKeywords.Any(k => string.Equals(k, keyword, StringComparison.OrdinalIgnoreCase));

    public static bool IsCurseCard(SsaCard card) => card.Shell.Type == CardType.Curse
        || card.Shell.Id.StartsWith("tok_curse_", StringComparison.Ordinal)
        || card.Shell.CustomKeywords.Contains("curse", StringComparer.OrdinalIgnoreCase);

    public static bool IsStatusCard(SsaCard card) => card.Shell.Type == CardType.Status
        || !IsCurseCard(card) && (card.Shell.Id is "tok_wound" or "tok_burn" or "tok_dazed" or "tok_void" or "tok_slimed" or "tok_debris" or "tok_sadness"
            || card.Shell.CustomKeywords.Contains("status", StringComparer.OrdinalIgnoreCase));

    public IEnumerable<EventDescriptor> GetAllowedEvents(string? characterId) =>
        Events.Values.Where(e => IsAllowedForCharacter(e.AllowedCharacters, characterId));

    public IEnumerable<RuleDescriptor> GetAllowedRules(string? characterId) =>
        Rules.Values.Where(r => IsAllowedForCharacter(r.AllowedCharacters, characterId));

    public IEnumerable<CounterDescriptor> GetAllowedCounters(string? characterId) =>
        Counters.Values.Where(c => IsAllowedForCharacter(c.AllowedCharacters, characterId));

    public IEnumerable<CustomKeywordDescriptor> GetAllowedCustomKeywords(string? characterId) =>
        CustomKeywords.Values.Where(k => IsAllowedForCharacter(k.AllowedCharacters, characterId));

    public IEnumerable<ISnippetHandler> GetAllowedSnippets(string? characterId) =>
        Snippets.Values.Where(s => IsAllowedForCharacter(s.AllowedCharacters, characterId));

    private static readonly HashSet<string> BuiltInCoreResourceIds = new(StringComparer.Ordinal)
    {
        "energy", "star", "hp", "max_hp", "gold", "forge", "osty_summon", "orb_slot", "arrow", "arrow_slot"
    };

    /// <summary>
    /// Validates that every reference card in a character registration is structurally valid SSA
    /// and that every referenced CustomOp, Resource, Power, Token, and Orb has its descriptor
    /// (and optional live runtime binding) registered before pool takeover begins.
    /// </summary>
    public SsaRegistrationValidationResult ValidateReferenceCards(
        string characterId,
        IReadOnlyList<SsaCard>? referenceCards,
        Func<string, bool>? hasCustomOpRuntime = null,
        Func<string, bool>? hasResourceRuntime = null)
    {
        var issues = new List<SsaRegistrationValidationIssue>();
        if (referenceCards is null || referenceCards.Count == 0)
            return new SsaRegistrationValidationResult(true, issues);

        var reportedMissing = new HashSet<string>(StringComparer.Ordinal);
        void AddUnique(string key, string category, string message)
        {
            if (reportedMissing.Add($"{category}:{key}"))
                issues.Add(new SsaRegistrationValidationIssue("ERROR", category, message));
        }

        void WalkRegion(SsaRegion region, string cardId)
        {
            foreach (var op in region.Operations)
            {
                switch (op)
                {
                    case CustomOp cu:
                    {
                        var key = $"{cu.Namespace}:{cu.Opcode}";
                        if (!CustomOps.ContainsKey(key))
                            AddUnique(key, "MissingDescriptor", $"CustomOp '{key}' (used in '{cardId}') has no ICustomOpHandler registered in SsaExtensionRegistry.");
                        else if (hasCustomOpRuntime is not null && !hasCustomOpRuntime(key))
                            AddUnique(key, "MissingRuntime", $"CustomOp '{key}' (used in '{cardId}') is missing a live STS2 runtime executor binding.");
                        break;
                    }
                    case GainResourceOp gr:
                        CheckResource(gr.ResourceId, cardId);
                        break;
                    case SpendResourceOp sr:
                        CheckResource(sr.ResourceId, cardId);
                        break;
                    case TrySpendResourceOp tsr:
                        CheckResource(tsr.ResourceId, cardId);
                        break;
                    case QueryResourceOp qr:
                        CheckResource(qr.ResourceId, cardId);
                        break;
                    case ModifyPowerOp mp when !Powers.ContainsKey(mp.PowerId):
                        AddUnique(mp.PowerId, "MissingDescriptor", $"Power '{mp.PowerId}' (used in '{cardId}') has no PowerDescriptor registered.");
                        break;
                    case QueryPowerOp qp when !Powers.ContainsKey(qp.PowerId):
                        AddUnique(qp.PowerId, "MissingDescriptor", $"Power '{qp.PowerId}' (used in '{cardId}') has no PowerDescriptor registered.");
                        break;
                    case InstantiateTokenOp tk when !Tokens.ContainsKey(tk.TokenId):
                        AddUnique(tk.TokenId, "MissingDescriptor", $"Token '{tk.TokenId}' (used in '{cardId}') has no TokenDescriptor registered.");
                        break;
                    case ChannelOrbOp ch when ch.OrbId != "random" && !Orbs.ContainsKey(ch.OrbId):
                        AddUnique(ch.OrbId, "MissingDescriptor", $"Orb '{ch.OrbId}' (used in '{cardId}') has no OrbDescriptor registered.");
                        break;
                }
                foreach (var child in op.ChildRegions())
                    WalkRegion(child.Region, cardId);
            }
        }

        void CheckResource(string resId, string cardId)
        {
            if (!Resources.ContainsKey(resId))
                AddUnique(resId, "MissingDescriptor", $"Resource '{resId}' (used in '{cardId}') has no ResourceDescriptor registered.");
            else if (hasResourceRuntime is not null && !BuiltInCoreResourceIds.Contains(resId) && !hasResourceRuntime(resId))
                AddUnique(resId, "MissingRuntime", $"Resource '{resId}' (used in '{cardId}') is missing a live SsaResourceRuntime binding.");
        }

        foreach (var card in referenceCards)
        {
            var val = SsaValidator.Validate(card);
            if (!val.IsValid)
            {
                var firstErr = val.Errors.FirstOrDefault() ?? "Invalid SSA IR";
                issues.Add(new SsaRegistrationValidationIssue("ERROR", "InvalidReferenceCard",
                    $"Reference card '{card.Shell.Id}' failed SSA validation: {firstErr}"));
            }
            WalkRegion(card.Prelude, card.Shell.Id);
            WalkRegion(card.Body, card.Shell.Id);
            WalkRegion(card.Passives, card.Shell.Id);
        }

        return new SsaRegistrationValidationResult(issues.Count == 0, issues);
    }
}

public sealed record SsaRegistrationValidationIssue(string Severity, string Category, string Message);

public sealed record SsaRegistrationValidationResult(bool IsValid, IReadOnlyList<SsaRegistrationValidationIssue> Issues)
{
    public string FormatReport(string characterId)
    {
        if (Issues.Count == 0)
            return $"Character '{characterId}' passed registration validation.";
        var lines = Issues.Select(i => $"  - [{i.Severity}/{i.Category}] {i.Message}");
        return $"Character '{characterId}' failed registration validation ({Issues.Count} issue(s)):\n{string.Join("\n", lines)}";
    }
}

