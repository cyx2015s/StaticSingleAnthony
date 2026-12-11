using System.Text.Json.Serialization;

namespace StaticSingleAnthony.IR;

/// <summary>
/// Orthogonal value types carried by SSA registers.
/// </summary>
public enum SsaType
{
    Int,
    Bool,
    Actor,
    EnemyGroup,
    CardRef,
    CardBag
}

public enum CardType
{
    Attack,
    Skill,
    Power,
    Curse,
    Status
}

public enum TargetMode
{
    SingleEnemy,
    Other, // Infer from effects for synthesized cards and older snapshots.
    Self,
    AllEnemies,
    RandomEnemy,
    AnyAlly,
    AllAllies,
    None
}

public enum CardRarity
{
    Basic,
    Common,
    Uncommon,
    Rare,
    Ancient,
    Curse,
    Status
}

public enum CardKeyword
{
    Innate,
    Retain,
    Ethereal,
    Exhaust,
    Unplayable,
    Sly,
    Eternal
}

public enum ZoneId
{
    Hand,
    Draw,
    Discard,
    Exhaust,
    Play,
    AllCombatPiles,
    OutsideHand,
    OutsideExhaust
}

public enum DamageProps
{
    Powered,
    Unpowered,
    Unblockable
}

public enum CompareOp
{
    GreaterThan,
    GreaterOrEqual,
    Equal,
    LessOrEqual,
    LessThan
}

public enum EventLifetime
{
    Immediate,
    ThisTurn,
    UntilEnemyTurnEnd,
    Combat,
    WhileInZone
}

public enum DamageSide
{
    Outgoing,
    Incoming
}

public enum TurnActionKind
{
    CardDraw,
    CardPlay
}

public enum CombatStatKind
{
    Damage,
    Block
}

public enum SelectionMode
{
    Exact,
    UpTo,
    All
}

public enum ZoneEdge
{
    Any,
    Top,
    Bottom
}

public enum CardModKind
{
    CostDelta,
    SetCost,
    DamageDelta,
    BlockDelta,
    AddEthereal,
    AddRetain,
    AddSly,
    AddReplay,
    MakeFree
}

public enum CardModLifetime
{
    ThisTurn,
    Combat,
    UntilPlayed
}

public enum PlayFlag
{
    IsAutoPlay,
    IsReplay,
    IsTriggered
}

public enum BoolOpKind
{
    And,
    Or,
    Not
}

public enum PrePlayCostKind
{
    FixedGate,
    SpendAllX
}

/// <summary>
/// Algebraic stacking semantics of a Power / OnEventOp listener:
/// AdditiveGroup merges multiple applications on (Z, +) (e.g. Strength, Poison, Doom, Focus);
/// InstancedStateful keeps each application isolated with its own mutable StateSlots (e.g. RollingBoulder, TheBomb, Panache).
/// </summary>
public enum PowerAlgebraKind
{
    AdditiveGroup,
    InstancedStateful
}

/// <summary>
/// Typed mutable state variable declared on a Power / OnEventOp instance (readable via ReadStateOp, writable via WriteStateOp).
/// </summary>
public sealed record PowerStateSlot(
    string Name,
    SsaType Type,
    IntExpr? InitialInt = null,
    bool ExposedAsAmount = false,
    bool ResetAtTurnEnd = false);

/// <summary>
/// General-purpose, mod-extensible pre-play secondary cost commitment (e.g. optional Kicker, Ninjutsu N, Ninjutsu X).
/// Resolves during play-commit before OnPlay effects run, binding Bool/Int SSA values into the play frame.
/// </summary>
public sealed record PrePlayCostSpec(
    string Id,
    string ResourceId,
    PrePlayCostKind Kind,
    int FixedAmount = 0,
    string? BoundActivatedVar = null,
    string? BoundAmountVar = null,
    bool BypassOnAutoPlay = true,
    bool BypassOnReplay = true,
    bool InheritBoundValuesOnReplay = true,
    bool Optional = true);

/// <summary>
/// A strongly typed SSA value bound exactly once inside a card or nested region.
/// </summary>
public sealed record SsaValue(string Name, SsaType Type);

/// <summary>
/// Represents an integer operand: either a literal constant, an X-cost parameter, or an SSA Int value.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$expr")]
[JsonDerivedType(typeof(Const), "const")]
[JsonDerivedType(typeof(XParam), "x")]
[JsonDerivedType(typeof(Var), "var")]
public abstract record IntExpr
{
    public sealed record Const(int Value, bool Upgradable = true) : IntExpr;
    public sealed record XParam(string ResourceId) : IntExpr;
    public sealed record Var(SsaValue Value) : IntExpr;
}

/// <summary>
/// Represents an actor/target operand: Player, SingleSelectedEnemy, RandomEnemy, AllEnemies, or an SSA Actor/EnemyGroup value.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$tgt")]
[JsonDerivedType(typeof(PlayerSelf), "player")]
[JsonDerivedType(typeof(SelectedEnemy), "selected_enemy")]
[JsonDerivedType(typeof(RandomEnemy), "random_enemy")]
[JsonDerivedType(typeof(AllEnemies), "all_enemies")]
[JsonDerivedType(typeof(BoundActor), "bound_actor")]
[JsonDerivedType(typeof(BoundCard), "bound_card")]
[JsonDerivedType(typeof(LowestHpEnemy), "lowest_hp_enemy")]
[JsonDerivedType(typeof(AllOtherEnemies), "all_other_enemies")]
public abstract record TargetExpr
{
    public sealed record PlayerSelf : TargetExpr;
    public sealed record SelectedEnemy(SsaValue EnemyVar) : TargetExpr;
    public sealed record RandomEnemy : TargetExpr;
    public sealed record LowestHpEnemy : TargetExpr;
    public sealed record AllEnemies(SsaValue GroupVar) : TargetExpr;
    public sealed record AllOtherEnemies(SsaValue ExcludedEnemyVar) : TargetExpr;
    public sealed record BoundActor(SsaValue ActorVar) : TargetExpr;
    public sealed record BoundCard(SsaValue CardVar) : TargetExpr;
}

public sealed record CardShell(
    string Id,
    string ChineseTitle,
    string EnglishTitle,
    int Cost,
    CardType Type,
    TargetMode Target,
    CardRarity Rarity,
    IReadOnlyList<CardKeyword> Keywords,
    IReadOnlyList<string> CustomKeywords,
    int StarCost = -1,
    bool HasStarCostX = false,
    bool HasEnergyCostX = false,
    IReadOnlyList<PrePlayCostSpec>? PrePlayCosts = null,
    string? PortraitPath = null,
    string? PortraitSourceId = null)
{
    public IReadOnlyList<string>? Tags { get; init; }

    /// <summary>Native reference with effects outside the generated single-player combat model.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExcludeFromSynthesis { get; init; }
}
