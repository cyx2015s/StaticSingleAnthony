using Godot;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;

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
    bool IsColorless = false);

/// <summary>
/// Public mod-integration host API so third-party character mods can register characters,
/// custom resources, tokens, powers, snippets, and per-character frequency configs in one place.
/// </summary>
public static class SsaCharacterModApi
{
    public const int ApiVersion = 1;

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
        Func<NCardLibrary, NCardPoolFilter?>? libraryFilterResolver = null)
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
            LibraryFilterResolver: libraryFilterResolver);

        SsaRunManager.RegisterExternalCharacter(reg);
    }

    public static IReadOnlyList<string> GetRegisteredCharacterIds() => SsaRunManager.GetRegisteredCharacterIds();

    public static bool IsPoolActive(string characterId) => SsaRunManager.IsPoolActive(characterId);

    public static IReadOnlyList<SsaCard> GetGeneratedCards(string characterId) => SsaRunManager.GetGeneratedCards(characterId);
}
