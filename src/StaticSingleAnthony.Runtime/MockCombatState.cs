using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Runtime;

public enum PlayMode
{
    Normal,
    AutoPlay,
    Replay
}

public sealed class MockCardInstance
{
    private static int _nextId = 1;
    public int InstanceId { get; } = _nextId++;
    public SsaCard Definition { get; set; }
    public SsaCard? TurnOverrideDefinition { get; set; }
    public SsaCard CurrentCardDefinition => TurnOverrideDefinition ?? Definition;
    public ZoneId CurrentZone { get; set; }
    public bool Upgraded { get; set; }
    public int BaseReplayCount { get; set; }
    public int RunBonusAim { get; internal set; }
    internal List<MockEnergyCostModifier> EnergyCostModifiers { get; } = [];
    internal bool FreeStarsThisTurn { get; set; }
    internal bool FreeStarsThisCombat { get; set; }
    internal int EnergySpentOnActivePlay { get; set; }

    public MockCardInstance(SsaCard definition, ZoneId zone = ZoneId.Hand)
    {
        Definition = definition;
        CurrentZone = zone;
    }

    public override string ToString() => $"{CurrentCardDefinition.Shell.ChineseTitle}#{InstanceId}({CurrentZone})";
}

internal sealed record MockEnergyCostModifier(int Amount, bool Absolute, CardModLifetime Lifetime, bool ExpiresOnPlay = false);

public sealed class MockActor(string name, int hp, int maxHp)
{
    public string Name { get; } = name;
    public int Hp { get; set; } = hp;
    public int MaxHp { get; set; } = maxHp;
    public int Block { get; set; }
    public int EmbeddedArrows { get; set; }
    public Dictionary<string, int> Powers { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Dictionary<string, object?>> PowerExtraState { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> SameCardDoubleDamage { get; } = new(StringComparer.Ordinal);
    public bool IsInvincible { get; set; }
    public bool IntendsToAttack { get; set; } = true;
    public int AttackHitsReceivedThisTurn { get; set; }
    public int AttackHitsFromOtherPlayersThisTurn { get; set; }
    public bool IsAlive => Hp > 0;

    public int ApplyHpDamage(int rawAmount)
    {
        var applied = Math.Min(Hp, Math.Max(0, rawAmount));
        Hp = IsInvincible ? Math.Max(1, Hp - applied) : Math.Max(0, Hp - applied);
        return applied;
    }

    public void SetPowerExtra(string powerId, string key, object? value)
    {
        if (!PowerExtraState.TryGetValue(powerId, out var dict))
        {
            dict = new Dictionary<string, object?>(StringComparer.Ordinal);
            PowerExtraState[powerId] = dict;
        }
        dict[key] = value;
    }

    public object? GetPowerExtra(string powerId, string key) =>
        PowerExtraState.TryGetValue(powerId, out var dict) && dict.TryGetValue(key, out var value)
            ? value
            : null;
}

public sealed class MockPlayer
{
    public MockActor Actor { get; } = new("Player", 80, 80);
    private MockActor? _osty;

    // Existing simulations may seed current HP directly through Resources["osty_summon"].
    internal MockActor? Osty
    {
        get
        {
            var hp = GetResource("osty_summon");
            if (hp <= 0)
            {
                _osty = null;
                return null;
            }
            _osty ??= new MockActor("Osty", hp, hp);
            _osty.Hp = hp;
            _osty.MaxHp = Math.Max(_osty.MaxHp, hp);
            return _osty;
        }
    }

    internal void SetOstyHp(int hp, int maxHp)
    {
        Resources["osty_summon"] = hp;
        if (Osty is { } osty)
            osty.MaxHp = maxHp;
    }
    public Dictionary<string, int> Resources { get; } = new(StringComparer.Ordinal)
    {
        ["energy"] = 3,
        ["star"] = 0,
        ["gold"] = 100,
        ["arrow_slot"] = 1,
        ["arrow"] = 1,
        ["forge"] = 0
    };
    public List<string> Orbs { get; } = [];
    public List<MockCardInstance> Hand { get; } = [];
    internal List<MockCardInstance> ActivePlays { get; } = [];
    public List<MockCardInstance> Draw { get; } = [];
    public List<MockCardInstance> Discard { get; } = [];
    public List<MockCardInstance> Exhaust { get; } = [];

    public List<MockCardInstance> GetZone(ZoneId zone) => zone switch
    {
        ZoneId.Hand => Hand,
        ZoneId.Draw => Draw,
        ZoneId.Discard => Discard,
        ZoneId.Exhaust => Exhaust,
        ZoneId.AllCombatPiles => [.. Draw, .. Hand, .. Discard],
        ZoneId.OutsideHand => [.. Draw, .. Discard, .. Exhaust, .. ActivePlays.Where(c => c.CurrentZone == ZoneId.Play).Distinct()],
        ZoneId.OutsideExhaust => [.. Hand, .. Draw, .. Discard, .. ActivePlays.Where(c => c.CurrentZone == ZoneId.Play).Distinct()],
        _ => throw new ArgumentOutOfRangeException(nameof(zone))
    };

    public Dictionary<string, Func<MockPlayer, int>> ResourceGetters { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Action<MockPlayer, int>> ResourceAdders { get; } = new(StringComparer.Ordinal);

    public int GetResource(string id)
    {
        if (ResourceGetters.TryGetValue(id, out var getter))
            return getter(this);
        return id switch
        {
            "hp" => Actor.Hp,
            "max_hp" => Actor.MaxHp,
            _ => Resources.GetValueOrDefault(id, 0)
        };
    }

    public void AddResource(string id, int delta)
    {
        if (ResourceAdders.TryGetValue(id, out var adder))
        {
            adder(this, delta);
            return;
        }
        switch (id)
        {
            case "osty_summon":
                var osty = Osty;
                SetOstyHp(Math.Max(0, (osty?.Hp ?? 0) + delta), (osty?.MaxHp ?? 0) + Math.Max(0, delta));
                break;
            case "hp":
                Actor.Hp = Math.Clamp(Actor.Hp + delta, 0, Actor.MaxHp);
                break;
            case "max_hp":
                Actor.MaxHp = Math.Max(1, Actor.MaxHp + delta);
                Actor.Hp = Math.Clamp(Actor.Hp + (delta > 0 ? delta : 0), 0, Actor.MaxHp);
                break;
            case "arrow_slot":
                Resources["arrow_slot"] = Math.Max(0, GetResource("arrow_slot") + delta);
                if (delta > 0)
                    Resources["arrow"] = Math.Min(GetResource("arrow_slot"), GetResource("arrow") + delta);
                else
                    Resources["arrow"] = Math.Min(GetResource("arrow_slot"), GetResource("arrow"));
                break;
            case "arrow":
                Resources["arrow"] = Math.Clamp(GetResource("arrow") + delta, 0, Math.Max(0, GetResource("arrow_slot")));
                break;
            default:
                Resources[id] = Math.Max(0, GetResource(id) + delta);
                break;
        }
    }
}

public interface IResourceXModifier
{
    int ModifyX(string resourceId, int baseValue, MockPlayer player, MockCardInstance card);
}

public interface IPostPlayLifecycleHook
{
    void OnAfterCardPlayed(MockCombatState state, MockCardInstance card, PlayMode mode);
}

public sealed record PrePlayCommitSnapshot(
    IReadOnlyDictionary<string, bool> BoolBindings,
    IReadOnlyDictionary<string, int> IntBindings);

public sealed record SsaRuntimeFrame(
    Dictionary<string, object?> Values,
    PlayMode Mode,
    int PlayId);

public sealed class ArmedEventListener(
    string eventId,
    EventLifetime lifetime,
    SsaRegion body,
    Dictionary<string, object?> capturedValues,
    MockCardInstance sourceCard,
    int armedByPlayId,
    bool excludeArmingPlay,
    ZoneId? requiredSelfZone = null,
    PowerAlgebraKind algebra = PowerAlgebraKind.InstancedStateful,
    string groupKey = "")
{
    public string EventId { get; } = eventId;
    public EventLifetime Lifetime { get; } = lifetime;
    public SsaRegion Body { get; } = body;
    public Dictionary<string, object?> CapturedValues { get; } = capturedValues;
    public MockCardInstance SourceCard { get; } = sourceCard;
    public int ArmedByPlayId { get; } = armedByPlayId;
    public bool ExcludeArmingPlay { get; } = excludeArmingPlay;
    public ZoneId? RequiredSelfZone { get; } = requiredSelfZone;
    public ZoneId? ExcludedSelfZone { get; init; }
    public PowerAlgebraKind Algebra { get; } = algebra;
    public string GroupKey { get; } = groupKey;
    public OnEventOp? Definition { get; init; }
    public Dictionary<string, int> InstanceState { get; } = new(StringComparer.Ordinal);
    public IReadOnlyList<string> TurnEndResetSlots { get; init; } = [];
    public Dictionary<string, int> InitialState { get; } = new(StringComparer.Ordinal);
}

public sealed class ActiveCardCostRule(
    string predicateId,
    int newCost,
    EventLifetime lifetime,
    int? remainingCount,
    bool handOrPlayOnly = false)
{
    public bool HandOrPlayOnly { get; } = handOrPlayOnly;
    public string PredicateId { get; } = predicateId;
    public int NewCost { get; } = newCost;
    public EventLifetime Lifetime { get; } = lifetime;
    public int? RemainingCount { get; set; } = remainingCount;
}

public sealed record ActiveDamageMultiplierRule(
    DamageSide Side,
    string ActorConditionId,
    int PercentDelta,
    EventLifetime Lifetime);

public sealed record ActiveTurnCardMultiplierRule(
    CombatStatKind Stat,
    string PredicateId,
    int PercentDelta,
    int MaxCardsPerTurn,
    EventLifetime Lifetime);

/// <summary>
/// Minimal pure-C# combat simulator verifying SSA execution, closure continuations,
/// Prelude preconditions, Passives, Replay/AutoPlay, and third-party hooks without sts2.dll.
/// </summary>
public sealed class MockCombatState
{
    public MockPlayer Player { get; } = new();
    public List<MockActor> Enemies { get; } = [];
    public List<ArmedEventListener> Listeners { get; } = [];
    internal List<MockCardInstance> PlayingCards => Player.ActivePlays;
    public HashSet<int> ArmedPassiveInstanceIds { get; } = [];
    public HashSet<string> ActiveRules { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> RuleAmounts { get; } = new(StringComparer.Ordinal);
    internal int VoidFormPlaysRemaining { get; set; }
    internal bool EndTurnRequested { get; set; }
    public bool PlayerTurnEnded { get; internal set; }
    public List<ActiveCardCostRule> CardCostRules { get; } = [];
    public List<ActiveDamageMultiplierRule> DamageMultiplierRules { get; } = [];
    internal Dictionary<MockCardInstance, int> NextShotKillAimBonuses { get; } = [];
    public List<ActiveTurnCardMultiplierRule> TurnCardMultiplierRules { get; } = [];
    public int? TurnDrawLimitRemaining { get; set; }
    public int? TurnPlayLimitRemaining { get; set; }
    public int? CombatDrawLimitPerTurn { get; set; }
    public int? CombatPlayLimitPerTurn { get; set; }
    public List<string> EventLog { get; } = [];
    public Dictionary<string, Func<MockCardInstance, bool>> PredicateEvaluators { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Func<MockCombatState, TargetExpr, MockCardInstance?, int>> StatQueries { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Func<MockActor, int>> ActorStatQueries { get; } = new(StringComparer.Ordinal)
    {
        ["chosen_ally_block"] = actor => actor.Block,
        ["other_player_hits_on_target_this_turn"] = actor => actor.AttackHitsFromOtherPlayersThisTurn
    };
    public Dictionary<string, Func<MockCombatState, int>> CounterQueries { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Func<MockCombatState, string, int, IReadOnlyList<MockCardInstance>>> PoolSamplers { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Func<MockCardInstance, bool>> EventDetectors { get; } = new(StringComparer.Ordinal);
    public List<IResourceXModifier> ResourceXModifiers { get; } = [];
    public List<IPostPlayLifecycleHook> PostPlayHooks { get; } = [];
    public Func<List<MockCardInstance>, int, IReadOnlyList<MockCardInstance>>? SelectionPolicy { get; set; }
    public int TurnNumber { get; private set; } = 1;
    public int NextPlayId { get; internal set; } = 1;
    public int CardsExhaustedThisTurn { get; internal set; }
    public int CardsExhaustedThisCombat { get; private set; }

    internal void RecordCardExhausted()
    {
        CardsExhaustedThisTurn++;
        CardsExhaustedThisCombat++;
    }
    public int EtherealCardsPlayedCombat { get; internal set; }
    public int CompletedPlaysThisTurn { get; internal set; }
    public int CardsPlayedThisTurn { get; internal set; }
    public int AttacksPlayedThisTurn { get; internal set; }
    public int SkillsPlayedThisTurn { get; internal set; }
    public int EnergySpentThisTurn { get; internal set; }
    public int StarsGainedThisTurn { get; internal set; }
    public int OstyAttacksThisTurn { get; internal set; }
    public int CardsDiscardedThisTurn { get; internal set; }
    public int HpLossEventsThisTurn { get; internal set; }
    public int HpLossEventsCombat { get; internal set; }
    public int MelodyWahPlayedThisTurn { get; internal set; }
    public int MelodyChoPlayedThisTurn { get; internal set; }
    public int MelodyKiPlayedThisTurn { get; internal set; }
    internal HashSet<string> HeldMelodies { get; } = new(StringComparer.Ordinal);
    public int CardsDrawnThisCombat { get; internal set; }
    public int ExtraCardsDrawnThisTurn { get; internal set; }
    public int CardsDrawnThisTurn { get; internal set; }
    public int CardsPlayedCombat { get; internal set; }
    public int CardsGeneratedCombat { get; internal set; }
    public int SadnessGeneratedCombat { get; internal set; }
    public bool FirstArrowDislodgedThisTurn { get; internal set; }
    public int LightningChanneledCombat { get; internal set; }
    public Dictionary<string, int> OrbsChanneledCombat { get; } = new(StringComparer.Ordinal);
    public bool DoomAppliedThisTurn { get; internal set; }
    public bool StatusDrawnThisTurn { get; internal set; }
    public Dictionary<string, int> SameCardDamageBoostByCardId { get; } = new(StringComparer.Ordinal);
    public int DoubleDamageNextTurnArmingTurn { get; set; } = -1;
    public List<MockCardInstance> PlayedCardsThisTurn { get; } = [];
    internal HashSet<int> BlockGrantingPlaysThisTurn { get; } = [];
    public Random CombatRng { get; } = new(42);

    public IEnumerable<MockCardInstance> AllDeckZones() =>
        Player.Hand.Concat(Player.Draw).Concat(Player.Discard);

    public int GetCounter(string counterId)
    {
        if (CounterQueries.TryGetValue(counterId, out var fn))
            return fn(this);
        return counterId switch
        {
        "cards_exhausted_this_turn" => CardsExhaustedThisTurn,
        "ethereal_cards_played_combat" => EtherealCardsPlayedCombat,
        "cards_played_this_turn" => CardsPlayedThisTurn,
        "attacks_played_this_turn" => AttacksPlayedThisTurn,
        "skills_played_this_turn" => SkillsPlayedThisTurn,
        "energy_spent_this_turn" => EnergySpentThisTurn,
        "stars_gained_this_turn" => StarsGainedThisTurn,
        "cards_discarded_this_turn" => CardsDiscardedThisTurn,
        "hp_loss_events_this_turn" => HpLossEventsThisTurn,
        "hp_loss_events_combat" => HpLossEventsCombat,
        "melody_wah_played_this_turn" => MelodyWahPlayedThisTurn,
        "melody_cho_played_this_turn" => MelodyChoPlayedThisTurn,
        "melody_ki_played_this_turn" => MelodyKiPlayedThisTurn,
        "melodies_played_this_turn" =>
            (MelodyWahPlayedThisTurn > 0 ? 1 : 0)
            + (MelodyChoPlayedThisTurn > 0 ? 1 : 0)
            + (MelodyKiPlayedThisTurn > 0 ? 1 : 0),
        "cards_with_strike_tag_or_name" => AllDeckZones().Concat(Player.Exhaust).Concat(PlayingCards).Distinct().Count(IsStrikeCard),
        "cards_drawn_this_combat" => CardsDrawnThisCombat,
        "held_melodies" => HeldMelodies.Count,
        "extra_cards_drawn_this_turn" => ExtraCardsDrawnThisTurn,
        "cards_drawn_this_turn" => CardsDrawnThisTurn,
        "cards_played_combat" => CardsPlayedCombat,
        "cards_generated_combat" => CardsGeneratedCombat,
        "star_cost_cards_owned" => AllDeckZones().Count(c =>
            c.CurrentCardDefinition.Shell.StarCost > 0 || c.CurrentCardDefinition.Shell.HasStarCostX),
        "lightning_channeled_combat" => Math.Max(LightningChanneledCombat, OrbsChanneledCombat.GetValueOrDefault("lightning")),
        string cid when cid.EndsWith("_channeled_combat", StringComparison.Ordinal) =>
            OrbsChanneledCombat.GetValueOrDefault(cid[..^"_channeled_combat".Length]),
        "enemies_count" => Enemies.Count(e => e.IsAlive),
        "sadness_generated_combat" => SadnessGeneratedCombat,
        "deck_cho_or_ki_count" => AllDeckZones().Concat(Player.Exhaust).Concat(PlayingCards).Distinct()
            .Count(c => c.CurrentCardDefinition.Shell.CustomKeywords.Any(keyword => keyword is "cho" or "ki")),
        "osty_attacks_this_turn" or "osty_creature_attacks_this_turn" => OstyAttacksThisTurn,
        "osty_attack_cards_owned" => AllDeckZones().Count(c => IsOstyAttackCard(c.CurrentCardDefinition)),
        "other_osty_attack_cards_owned" => Math.Max(0, AllDeckZones().Count(c => IsOstyAttackCard(c.CurrentCardDefinition)) - 1),
        _ => 0
        };
    }

    private static bool IsStrikeCard(MockCardInstance c) =>
        c.CurrentCardDefinition.Shell.Tags?.Contains("Strike", StringComparer.OrdinalIgnoreCase) ?? (
        c.CurrentCardDefinition.Shell.Id.Contains("Strike", StringComparison.OrdinalIgnoreCase)
        || c.CurrentCardDefinition.Shell.EnglishTitle.Contains("Strike", StringComparison.OrdinalIgnoreCase)
        || c.CurrentCardDefinition.Shell.ChineseTitle.Contains("打击", StringComparison.Ordinal));

    private static bool HasKeywordTag(MockCardInstance c, string tag) =>
        c.CurrentCardDefinition.Shell.Tags?.Contains(tag, StringComparer.OrdinalIgnoreCase) == true ||
        c.CurrentCardDefinition.Shell.Id.Contains(tag, StringComparison.OrdinalIgnoreCase)
        || c.CurrentCardDefinition.Shell.CustomKeywords.Any(k => string.Equals(k, tag, StringComparison.OrdinalIgnoreCase));

    private static bool HasGainBlockOp(SsaRegion region) =>
        region.Operations.Any(op => op is GainBlockOp || op.ChildRegions().Any(r => HasGainBlockOp(r.Region)));

    private static bool IsOstyAttackCard(SsaCard card) =>
        card.Shell.Type == CardType.Attack && HasOstyAttackOp(card.Body);

    private static bool HasOstyAttackOp(SsaRegion region) =>
        region.Operations.Any(op =>
            (op is CustomOp { Namespace: "sts2", Opcode: "vanilla_op" or "vanilla_dmg_op" } vop
                && vop.SymbolArgs.GetValueOrDefault("id") is "osty_damage" or "osty_damage_bonus_hp" or "osty_damage_bonus_max_hp" or "osty_all_damage")
            || op.ChildRegions().Any(r => HasOstyAttackOp(r.Region)));

    public MockCombatState()
    {
        CounterQueries["party_cards_exhausted_this_combat"] = state => state.CardsExhaustedThisCombat;
        StatQueries["other_card_energy_this_turn"] = (state, _, card) => state.EnergySpentThisTurn - (card?.EnergySpentOnActivePlay ?? 0);
        StatQueries["osty_alive"] = (state, _, _) => state.Player.Osty is null ? 0 : 1;
        StatQueries["osty_hp"] = (state, _, _) => state.Player.Osty?.Hp ?? 0;
        StatQueries["osty_max_hp"] = (state, _, _) => state.Player.Osty?.MaxHp ?? 0;
        CounterQueries["completed_plays_this_turn"] = state => state.CompletedPlaysThisTurn;
        PredicateEvaluators["any"] = _ => true;
        PredicateEvaluators["attack"] = c => c.CurrentCardDefinition.Shell.Type == CardType.Attack;
        PredicateEvaluators["skill"] = c => c.CurrentCardDefinition.Shell.Type == CardType.Skill;
        PredicateEvaluators["power"] = c => c.CurrentCardDefinition.Shell.Type == CardType.Power;
        PredicateEvaluators["non_ethereal"] = c => !c.CurrentCardDefinition.Shell.Keywords.Contains(CardKeyword.Ethereal);
        PredicateEvaluators["non_attack"] = c => c.CurrentCardDefinition.Shell.Type != CardType.Attack;
        PredicateEvaluators["gains_block"] = c => HasGainBlockOp(c.CurrentCardDefinition.Body);
        PredicateEvaluators["strike"] = IsStrikeCard;
        PredicateEvaluators["shiv"] = c => HasKeywordTag(c, "shiv");
        PredicateEvaluators["minion"] = c => HasKeywordTag(c, "minion");
        PredicateEvaluators["wah"] = c => HasKeywordTag(c, "wah");
        PredicateEvaluators["cho"] = c => HasKeywordTag(c, "cho");
        PredicateEvaluators["ki"] = c => HasKeywordTag(c, "ki");
        PredicateEvaluators["wah_or_ki"] = c => HasKeywordTag(c, "wah") || HasKeywordTag(c, "ki");
        PredicateEvaluators["wah_or_cho"] = c => HasKeywordTag(c, "wah") || HasKeywordTag(c, "cho");
        PredicateEvaluators["cho_or_ki"] = c => HasKeywordTag(c, "cho") || HasKeywordTag(c, "ki");
        PredicateEvaluators["melody"] = c => HasKeywordTag(c, "wah") || HasKeywordTag(c, "cho") || HasKeywordTag(c, "ki");
        PredicateEvaluators["no_replay"] = c => c.BaseReplayCount == 0;
        PredicateEvaluators["sadness"] = c => string.Equals(c.CurrentCardDefinition.Shell.Id, "tok_sadness", StringComparison.Ordinal);
        PredicateEvaluators["shoot"] = c => HasKeywordTag(c, "shoot") || string.Equals(c.CurrentCardDefinition.Shell.Id, "tok_the_shot", StringComparison.Ordinal);
        PredicateEvaluators["status"] = c => SsaExtensionRegistry.IsStatusCard(c.CurrentCardDefinition);
        PredicateEvaluators["curse"] = c => SsaExtensionRegistry.IsCurseCard(c.CurrentCardDefinition);
        PredicateEvaluators["ethereal"] = c => c.CurrentCardDefinition.Shell.Keywords.Contains(CardKeyword.Ethereal);
        PredicateEvaluators["soul"] = c =>
            string.Equals(c.CurrentCardDefinition.Shell.Id, "tok_soul", StringComparison.Ordinal)
            || HasKeywordTag(c, "soul");
        PredicateEvaluators["zero_cost"] = c =>
            c.CurrentCardDefinition.Shell.Cost == 0 && !c.CurrentCardDefinition.Shell.HasEnergyCostX;
        PredicateEvaluators["zero_cost_attack"] = c =>
            c.CurrentCardDefinition.Shell.Type == CardType.Attack
            && c.CurrentCardDefinition.Shell.Cost == 0
            && !c.CurrentCardDefinition.Shell.HasEnergyCostX;
        PredicateEvaluators["non_zero_cost"] = c =>
            c.CurrentCardDefinition.Shell.Cost != 0 || c.CurrentCardDefinition.Shell.HasEnergyCostX;
        PredicateEvaluators["rare"] = c => c.CurrentCardDefinition.Shell.Rarity == CardRarity.Rare;
        PredicateEvaluators["colorless"] = c => HasKeywordTag(c, "colorless");
        PredicateEvaluators["attack_or_skill"] = c => c.CurrentCardDefinition.Shell.Type is CardType.Attack or CardType.Skill;
        PredicateEvaluators["cost_at_least_2"] = c => c.CurrentCardDefinition.Shell.Cost >= 2;

        EventDetectors["card_played"] = _ => true;
    }

    public void MoveCard(MockCardInstance card, ZoneId destination, ZoneEdge? destinationPosition = null)
    {
        if (card.CurrentZone != ZoneId.Play)
            Player.GetZone(card.CurrentZone).Remove(card);
        card.CurrentZone = destination;
        if (destination != ZoneId.Play)
        {
            var zone = Player.GetZone(destination);
            if (destinationPosition == ZoneEdge.Top)
                zone.Insert(0, card);
            else
                zone.Add(card);
        }
    }

    public void AdvanceTurnCounter() => TurnNumber++;
}
