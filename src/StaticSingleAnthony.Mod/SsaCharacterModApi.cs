using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using StsCardKeyword = MegaCrit.Sts2.Core.Entities.Cards.CardKeyword;

namespace StaticSingleAnthony.Mod;

/// <summary>
/// Unified character registration descriptor for built-in STS2 characters, Colorless,
/// and third-party mod characters. Registering here lets StaticSingleAnthony.Mod completely
/// take over pool generation, run lifecycle, rewards, starting decks, energy icons, and compendium
/// filtering without the third-party mod writing any Harmony patches or slot classes.
/// </summary>
public sealed record SsaCharacterRegistration(
    CharacterPoolProfile Profile,
    Type? CharacterType,
    Type OriginalCardPoolType,
    string EnergyColorName,
    string CardFrameMaterialPath,
    Color DeckEntryCardColor,
    Color EnergyOutlineColor,
    Type PortraitAttackCardType,
    Type PortraitSkillCardType,
    Type PortraitPowerCardType,
    Func<CharacterModel, IReadOnlyList<SsaCardModel>, IEnumerable<CardModel>>? StartingDeckBuilder = null,
    IReadOnlyList<SsaCard>? ReferenceCards = null,
    IReadOnlyList<Type>? CustomCardSlotTypes = null,
    Type? CustomSsaCardPoolType = null,
    Func<NCardLibrary, NCardPoolFilter?>? LibraryFilterResolver = null,
    bool IsColorless = false,
    IReadOnlyList<(SsaCard Base, SsaCard Upgraded)>? ReferenceUpgradePairs = null);

/// <summary>
/// Public mod-integration host API so third-party character mods can register characters,
/// custom resources, tokens, powers, snippets, and per-character frequency configs in one place.
/// </summary>
/// <summary>Runtime delegates backing a custom resource in live STS2 combat.</summary>
public sealed record SsaResourceRuntime(
    Func<Player, int> Query,
    Func<PlayerChoiceContext, Player, int, CardModel?, Task> GainAsync,
    Func<PlayerChoiceContext, Player, int, CardModel?, CardPlay?, Task<int>> SpendAsync,
    Func<CardModel, IHoverTip?>? HoverTipFactory = null);

/// <summary>Runtime factory delegates backing a derived token, status, curse, or minion card in live STS2 combat.</summary>
public sealed record SsaTokenRuntime(
    Func<CardModel> CanonicalCard,
    Func<Player, ICombatState, CardModel>? CreateInstance = null,
    Func<bool, IHoverTip>? HoverTipFactory = null);

/// <summary>Runtime delegates backing a custom power in live STS2 combat.</summary>
public sealed record SsaPowerRuntime(
    Func<PlayerChoiceContext, Creature, int, Creature, SsaCardModel, Task> ApplyAsync,
    Func<Creature, int> QueryAmount,
    Func<int?, IHoverTip>? HoverTipFactory = null);

/// <summary>Runtime delegates backing a custom card enchantment in live STS2 combat.</summary>
public sealed record SsaEnchantRuntime(
    Action<CardModel, decimal> Apply,
    Func<int, IEnumerable<IHoverTip>>? HoverTipsFactory = null);

/// <summary>Runtime delegates backing a custom orb in live STS2 combat.</summary>
public sealed record SsaOrbRuntime(
    Func<PlayerChoiceContext, Player, Task> ChannelAsync,
    Func<Player, bool>? HasOrb = null,
    Func<IHoverTip>? HoverTipFactory = null)
{
    /// <summary>Matches an individual orb for type-specific passive effects and queries.</summary>
    public Func<OrbModel, bool>? MatchesOrb { get; init; }
    public bool AcceptsPassiveTarget { get; init; }

    internal static SsaOrbRuntime ForModel<TOrb>() where TOrb : OrbModel =>
        new((context, owner) => OrbCmd.Channel<TOrb>(context, owner),
            owner => owner.PlayerCombatState?.OrbQueue.Orbs.Any(orb => orb is TOrb) == true,
            () => MegaCrit.Sts2.Core.HoverTips.HoverTipFactory.FromOrb<TOrb>())
        { MatchesOrb = orb => orb is TOrb };
}

/// <summary>Runtime STS2 mapping for a custom keyword tag, keyword flag, hover tip, and card predicate.</summary>
public sealed record SsaCustomKeywordRuntime(
    CardTag? Tag = null,
    StsCardKeyword? Keyword = null,
    Func<IHoverTip>? HoverTipFactory = null,
    Func<CardModel, bool>? PredicateMatcher = null);

/// <summary>Runtime STS2 configuration and callback for a global combat rule (<see cref="ApplyRuleOp"/>).</summary>
public sealed record SsaRuleRuntime(
    EventLifetime Lifetime = EventLifetime.Combat,
    Func<PlayerChoiceContext, Player, int, SsaCardModel, Task>? ApplyAsync = null,
    Func<Creature, bool>? ShouldClearBlock = null,
    Func<IEnumerable<IHoverTip>>? HoverTipsFactory = null);

public static class SsaCharacterModApi
{
    public const int ApiVersion = 1;

    /// <summary>
    /// Verifies that an external character adapter was compiled against the running host API version.
    /// Call this at the top of your adapter's initialization so ABI mismatches report a clear rebuild hint.
    /// </summary>
    public static void EnsureApiVersion(int expectedApiVersion, string adapterName)
    {
        if (expectedApiVersion != ApiVersion)
        {
            throw new InvalidOperationException(
                $"Adapter '{adapterName}' targets StaticSingleAnthony API v{expectedApiVersion}, " +
                $"but host is running API v{ApiVersion}. Please rebuild '{adapterName}' against the matching host DLL.");
        }
    }

    public static SsaExtensionRegistry ExtensionRegistry => SsaRunManager.Registry;

    /// <summary>
    /// Registers a first-class compound SSA statement (Cost, ZH/EN text, scaling, upgrades)
    /// together with its live STS2 async executor so third-party mods never need to over-lower
    /// atomic compound mechanics into fine-grained primitive ops.
    /// </summary>
    public static void RegisterCustomOp(
        string ns,
        string opcode,
        ICustomOpHandler handler,
        Func<CustomOp, CustomOpSts2Context, Task>? sts2Executor = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(ns);
        ArgumentException.ThrowIfNullOrEmpty(opcode);
        ArgumentNullException.ThrowIfNull(handler);
        SsaRunManager.Registry.RegisterCustomOp(ns, opcode, handler);
        if (sts2Executor is not null)
            SsaSts2Executor.RegisterCustomOpExecutor(ns, opcode, sts2Executor);
    }

    /// <summary>
    /// Registers a first-class compound SSA statement together with both its live STS2 async executor
    /// and its card hover-tip factory.
    /// </summary>
    public static void RegisterCustomOp(
        string ns,
        string opcode,
        ICustomOpHandler handler,
        Func<CustomOp, CustomOpSts2Context, Task>? sts2Executor,
        Func<CustomOp, IEnumerable<IHoverTip>>? sts2HoverTipFactory)
    {
        RegisterCustomOp(ns, opcode, handler, sts2Executor);
        if (sts2HoverTipFactory is not null)
            SsaSts2Executor.RegisterCustomOpHoverTipFactory(ns, opcode, sts2HoverTipFactory);
    }

    /// <summary>Registers live STS2 runtime callbacks for a resource id (and optional Core descriptor).</summary>
    public static void RegisterResourceRuntime(
        string resourceId,
        SsaResourceRuntime runtime,
        ResourceDescriptor? descriptor = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(resourceId);
        ArgumentNullException.ThrowIfNull(runtime);
        if (descriptor is not null)
            SsaRunManager.Registry.RegisterResource(descriptor);
        SsaSts2Executor.RegisterResourceRuntime(resourceId, runtime);
    }

    /// <summary>Registers a canonical card factory for a derived token, status, curse, or minion id.</summary>
    public static void RegisterTokenFactory(
        string tokenId,
        Func<CardModel> canonicalCard,
        TokenDescriptor? descriptor = null,
        Func<bool, IHoverTip>? hoverTipFactory = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(tokenId);
        ArgumentNullException.ThrowIfNull(canonicalCard);
        RegisterTokenRuntime(tokenId, new SsaTokenRuntime(canonicalCard, null, hoverTipFactory), descriptor);
    }

    /// <summary>Registers full token instantiation and hover-tip delegates for a token id.</summary>
    public static void RegisterTokenRuntime(
        string tokenId,
        SsaTokenRuntime runtime,
        TokenDescriptor? descriptor = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(tokenId);
        ArgumentNullException.ThrowIfNull(runtime);
        if (descriptor is not null)
            SsaRunManager.Registry.RegisterToken(descriptor);
        SsaSts2Executor.RegisterTokenRuntime(tokenId, runtime);
    }

    /// <summary>Convenience helper binding a strongly-typed <see cref="CardModel"/> token/status/curse.</summary>
    public static void RegisterToken<TCard>(
        string tokenId,
        TokenDescriptor? descriptor = null,
        Func<bool, IHoverTip>? hoverTipFactory = null) where TCard : CardModel =>
        RegisterTokenFactory(tokenId, () => ModelDb.Card<TCard>(), descriptor, hoverTipFactory);

    /// <summary>Registers live STS2 runtime callbacks for a power id (and optional Core descriptor).</summary>
    public static void RegisterPowerRuntime(
        string powerId,
        SsaPowerRuntime runtime,
        PowerDescriptor? descriptor = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(powerId);
        ArgumentNullException.ThrowIfNull(runtime);
        if (descriptor is not null)
            SsaRunManager.Registry.RegisterPower(descriptor);
        SsaSts2Executor.RegisterPowerRuntime(powerId, runtime);
    }

    /// <summary>Convenience helper binding a standard <see cref="PowerModel"/> by id.</summary>
    public static void RegisterPower<TPower>(
        string powerId,
        PowerDescriptor? descriptor = null) where TPower : PowerModel =>
        RegisterPowerRuntime(
            powerId,
            new SsaPowerRuntime(
                (choiceContext, target, amount, applier, sourceCard) =>
                    PowerCmd.Apply<TPower>(choiceContext, target, amount, applier, sourceCard),
                actor => actor.GetPowerAmount<TPower>(),
                amt => HoverTipFactory.FromPower<TPower>(amt)),
            descriptor);

    /// <summary>Registers live STS2 enchantment callbacks for an enchant id (and optional Core descriptor).</summary>
    public static void RegisterEnchantRuntime(
        string enchantId,
        SsaEnchantRuntime runtime,
        EnchantDescriptor? descriptor = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(enchantId);
        ArgumentNullException.ThrowIfNull(runtime);
        if (descriptor is not null)
            SsaRunManager.Registry.RegisterEnchant(descriptor);
        SsaSts2Executor.RegisterEnchantRuntime(enchantId, runtime);
    }

    /// <summary>Convenience helper binding a standard <see cref="EnchantmentModel"/> by id.</summary>
    public static void RegisterEnchant<TEnchant>(
        string enchantId,
        EnchantDescriptor? descriptor = null) where TEnchant : EnchantmentModel =>
        RegisterEnchantRuntime(
            enchantId,
            new SsaEnchantRuntime(
                (card, amount) => CardCmd.Enchant<TEnchant>(card, amount),
                amount => HoverTipFactory.FromEnchantment<TEnchant>(amount)),
            descriptor);

    /// <summary>Registers live STS2 orb callbacks for an orb id (and optional Core descriptor).</summary>
    public static void RegisterOrbRuntime(
        string orbId,
        SsaOrbRuntime runtime,
        OrbDescriptor? descriptor = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(orbId);
        ArgumentNullException.ThrowIfNull(runtime);
        if (descriptor is not null)
            SsaRunManager.Registry.RegisterOrb(descriptor);
        SsaSts2Executor.RegisterOrbRuntime(orbId, runtime);
    }

    /// <summary>Convenience helper binding a standard <see cref="OrbModel"/> by id.</summary>
    public static void RegisterOrb<TOrb>(
        string orbId,
        OrbDescriptor? descriptor = null) where TOrb : OrbModel =>
        RegisterOrbRuntime(orbId, SsaOrbRuntime.ForModel<TOrb>(), descriptor);

    /// <summary>Registers a live STS2 card predicate matcher (and optional hover-tip factory) for a predicate id.</summary>
    public static void RegisterPredicateMatcher(
        string predicateId,
        Func<CardModel, bool> matcher,
        CardPredicateDescriptor? descriptor = null,
        Func<IEnumerable<IHoverTip>>? hoverTipsFactory = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(predicateId);
        ArgumentNullException.ThrowIfNull(matcher);
        if (descriptor is not null)
            SsaRunManager.Registry.RegisterPredicate(descriptor);
        SsaSts2Executor.RegisterPredicateMatcher(predicateId, matcher, hoverTipsFactory);
    }

    /// <summary>Registers STS2 tag/keyword/hover-tip mapping for a custom keyword id.</summary>
    public static void RegisterCustomKeywordMapper(
        string keywordId,
        SsaCustomKeywordRuntime runtime,
        CustomKeywordDescriptor? descriptor = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(keywordId);
        ArgumentNullException.ThrowIfNull(runtime);
        if (descriptor is not null)
            SsaRunManager.Registry.RegisterCustomKeyword(descriptor);
        SsaSts2Executor.RegisterCustomKeywordRuntime(keywordId, runtime);
    }

    /// <summary>Registers a live combat counter query delegate (and optional hover-tip factory) for a counter id.</summary>
    public static void RegisterCounterQuery(
        string counterId,
        Func<Player, ICombatState, int> query,
        CounterDescriptor? descriptor = null,
        Func<IEnumerable<IHoverTip>>? hoverTipsFactory = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(counterId);
        ArgumentNullException.ThrowIfNull(query);
        if (descriptor is not null)
            SsaRunManager.Registry.RegisterCounter(descriptor);
        SsaSts2Executor.RegisterCounterQuery(counterId, query, hoverTipsFactory);
    }

    /// <summary>Registers a live actor condition predicate used by <see cref="SsaEventPower"/> triggers.</summary>
    public static void RegisterActorConditionMatcher(
        string conditionId,
        Func<Creature, bool> matcher)
    {
        ArgumentException.ThrowIfNullOrEmpty(conditionId);
        ArgumentNullException.ThrowIfNull(matcher);
        SsaSts2Executor.RegisterActorConditionMatcher(conditionId, matcher);
    }

    /// <summary>Registers an open <see cref="ISnippetHandler"/> macro for SSA synthesis, lowering, and STS2 execution.</summary>
    public static void RegisterSnippet(ISnippetHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        SsaRunManager.Registry.RegisterSnippet(handler);
    }

    /// <summary>Registers a live X-value modifier for a resource id (in addition to STS2 Hook.ModifyXValue).</summary>
    public static void RegisterResourceXModifier(
        string resourceId,
        Func<Player, ICombatState, CardModel, int, int> modifier)
    {
        ArgumentException.ThrowIfNullOrEmpty(resourceId);
        ArgumentNullException.ThrowIfNull(modifier);
        SsaSts2Executor.RegisterResourceXModifier(resourceId, modifier);
    }

    /// <summary>Registers a live combat/actor/card stat query delegate for a <see cref="QueryStatOp"/> id.</summary>
    public static void RegisterStatQuery(
        string statId,
        Func<Player, ICombatState, Creature?, CardModel?, int> query,
        StatDescriptor? descriptor = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(statId);
        ArgumentNullException.ThrowIfNull(query);
        if (descriptor is not null)
            SsaRunManager.Registry.RegisterStat(descriptor);
        SsaSts2Executor.RegisterStatQuery(statId, query);
    }

    /// <summary>Registers a live card pool candidate provider for a <see cref="SamplePoolOp"/> pool id.</summary>
    public static void RegisterCardPoolProvider(
        string poolId,
        Func<Player, IReadOnlyList<CardModel>> provider,
        PoolDescriptor? descriptor = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(poolId);
        ArgumentNullException.ThrowIfNull(provider);
        if (descriptor is not null)
            SsaRunManager.Registry.RegisterPool(descriptor);
        SsaSts2Executor.RegisterCardPoolProvider(poolId, provider);
    }

    /// <summary>Registers a live runtime handler and lifetime policy for an <see cref="ApplyRuleOp"/> rule id.</summary>
    public static void RegisterRuleRuntime(
        string ruleId,
        SsaRuleRuntime runtime,
        RuleDescriptor? descriptor = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(ruleId);
        ArgumentNullException.ThrowIfNull(runtime);
        if (descriptor is not null)
            SsaRunManager.Registry.RegisterRule(descriptor);
        SsaSts2Executor.RegisterRuleRuntime(ruleId, runtime);
    }


    /// <summary>Registers a final admission filter for generated base cards and upgrades.</summary>
    public static void RegisterSynthesisCandidateFilter(string id, Func<SsaSynthesisCandidateContext, bool> filter) =>
        SsaRunManager.Registry.RegisterSynthesisCandidateFilter(id, filter);

    /// <summary>
    /// Registers a custom M1 pool-coherence tag extractor so the WFC-like synthesizer understands
    /// which semantic tags third-party CustomOps or mechanics provide or require.
    /// </summary>
    public static void RegisterCoherenceExtractor(CoherenceTagExtractor extractor)
    {
        ArgumentNullException.ThrowIfNull(extractor);
        SsaRunManager.Registry.RegisterCoherenceExtractor(extractor);
    }

    /// <summary>
    /// Registers a custom Pass-3 coherence enabler builder for a third-party semantic tag when
    /// a generated pool demands that tag without an existing supplier.
    /// </summary>
    public static void RegisterCoherenceEnabler(string tag, CoherenceEnablerBuilder builder)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        ArgumentNullException.ThrowIfNull(builder);
        SsaRunManager.Registry.RegisterCoherenceEnabler(tag, builder);
    }

    /// <summary>Dispatches a custom combat event to active <see cref="SsaEventPower"/> listeners and passive hand/pile triggers.</summary>
    public static Task EmitCombatEventAsync(
        Player owner,
        string eventId,
        PlayerChoiceContext? choiceContext = null,
        CardModel? eventCard = null,
        Creature? eventActor = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrEmpty(eventId);
        return SsaSts2Executor.EmitCombatEventAsync(owner, eventId, choiceContext, eventCard, eventActor);
    }

    /// <summary>
    /// Registers an external mod character (plus its rarity quotas & frequency config)
    /// for automatic takeover by StaticSingleAnthony.Mod. Must be called before ModelDb.InitIds completes
    /// (typically inside the mod's [ModInitializer]).
    /// </summary>
    public static void RegisterCharacter(
        CharacterPoolProfile profile,
        Type characterType,
        Type originalCardPoolType,
        string energyColorName,
        string cardFrameMaterialPath = "card_frame_red",
        Color? deckEntryCardColor = null,
        Color? energyOutlineColor = null,
        Type? portraitAttackCardType = null,
        Type? portraitSkillCardType = null,
        Type? portraitPowerCardType = null,
        Func<CharacterModel, IReadOnlyList<SsaCardModel>, IEnumerable<CardModel>>? startingDeckBuilder = null,
        IReadOnlyList<SsaCard>? referenceCards = null,
        IReadOnlyList<Type>? customCardSlotTypes = null,
        Type? customSsaCardPoolType = null,
        Func<NCardLibrary, NCardPoolFilter?>? libraryFilterResolver = null,
        IReadOnlyList<(SsaCard Base, SsaCard Upgraded)>? referenceUpgradePairs = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(characterType);
        ArgumentNullException.ThrowIfNull(originalCardPoolType);
        if (!typeof(CharacterModel).IsAssignableFrom(characterType))
            throw new ArgumentException($"'{characterType.FullName}' must inherit CharacterModel.", nameof(characterType));
        if (!typeof(CardPoolModel).IsAssignableFrom(originalCardPoolType))
            throw new ArgumentException($"'{originalCardPoolType.FullName}' must inherit CardPoolModel.", nameof(originalCardPoolType));

        var reg = new SsaCharacterRegistration(
            Profile: profile,
            CharacterType: characterType,
            OriginalCardPoolType: originalCardPoolType,
            EnergyColorName: energyColorName,
            CardFrameMaterialPath: cardFrameMaterialPath,
            DeckEntryCardColor: deckEntryCardColor ?? new Color("B08D57"),
            EnergyOutlineColor: energyOutlineColor ?? new Color("5C5440"),
            PortraitAttackCardType: portraitAttackCardType ?? typeof(StrikeIronclad),
            PortraitSkillCardType: portraitSkillCardType ?? typeof(DefendIronclad),
            PortraitPowerCardType: portraitPowerCardType ?? typeof(Inflame),
            StartingDeckBuilder: startingDeckBuilder,
            ReferenceCards: referenceCards,
            CustomCardSlotTypes: customCardSlotTypes,
            CustomSsaCardPoolType: customSsaCardPoolType,
            LibraryFilterResolver: libraryFilterResolver,
            ReferenceUpgradePairs: referenceUpgradePairs);

        SsaRunManager.RegisterExternalCharacter(reg);
    }

    /// <summary>
    /// Registers an external mod character using an explicit <see cref="SsaCharacterRegistration"/> options record
    /// and optional API version check (binary-stable overload for future registration extensions).
    /// </summary>
    public static void RegisterCharacter(SsaCharacterRegistration registration, int? expectedApiVersion = null)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (expectedApiVersion is { } expected)
            EnsureApiVersion(expected, registration.Profile.CharacterId);
        SsaRunManager.RegisterExternalCharacter(registration);
    }

    /// <summary>
    /// Validates a character registration's profile quotas, custom slot count, reference cards,
    /// and live runtime bindings without mutating host state.
    /// </summary>
    public static SsaRegistrationValidationResult ValidateCharacterRegistration(SsaCharacterRegistration registration) =>
        SsaRunManager.ValidateRegistration(registration);

    public static IReadOnlyList<string> GetRegisteredCharacterIds() => SsaRunManager.GetRegisteredCharacterIds();

    public static bool IsPoolActive(string characterId) => SsaRunManager.IsPoolActive(characterId);

    public static IReadOnlyList<SsaCard> GetGeneratedCards(string characterId) => SsaRunManager.GetGeneratedCards(characterId);
}
