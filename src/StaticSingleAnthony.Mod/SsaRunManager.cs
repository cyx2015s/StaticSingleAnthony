using System.Text.RegularExpressions;
using Godot;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using IRCardType = StaticSingleAnthony.IR.CardType;

namespace StaticSingleAnthony.Mod;

internal sealed class RegisteredCharacterHost
{
    public RegisteredCharacterHost(
        SsaCharacterRegistration registration,
        Type ssaPoolType,
        IReadOnlyList<Type> slotTypes)
    {
        Registration = registration;
        SsaPoolType = ssaPoolType;
        SlotTypes = slotTypes;
        SlotCards = [];
    }

    public SsaCharacterRegistration Registration { get; }
    public Type SsaPoolType { get; }
    public IReadOnlyList<Type> SlotTypes { get; }
    public SsaCard[] SlotCards { get; set; }
    public bool IsActiveInRun { get; set; }

    public CardPoolModel PoolModel => ModelDb.GetById<CardPoolModel>(ModelDb.GetId(SsaPoolType));

    public IReadOnlyList<SsaCardModel> CardModels =>
        SlotTypes.Take(SlotCards.Length)
            .Select(t => ModelDb.GetById<CardModel>(ModelDb.GetId(t)))
            .OfType<SsaCardModel>()
            .ToArray();
}

public static class SsaRunManager
{
    public static SsaExtensionRegistry Registry { get; } = SsaExtensionRegistry.CreateWithBuiltIns();
    public static SsaCostModel CostModel { get; } = new(Registry);
    public static SsaPrettyPrinter PrettyPrinter { get; } = new(Registry);
    public static SsaUpgradeRewriter UpgradeRewriter { get; } = new(Registry, CostModel);
    public static IReadOnlyList<SsaCard> VanillaIroncladReference { get; } = IroncladCatalog.BuildAll();

    private static readonly object Sync = new();
    private static readonly Dictionary<string, RegisteredCharacterHost> Hosts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<Type, string> CharacterTypeToId = new();
    private static readonly Dictionary<Type, string> OriginalPoolTypeToId = new();
    private static bool _builtInsRegistered;
    private static bool _defaultsInitialized;

    public static int ActiveSeed { get; private set; }
    public static SynthesisFreedomMode FreedomMode { get; set; } = SynthesisFreedomMode.VanillaCurated;
    public static bool IsAnyRunActive => Hosts.Values.Any(h => h.IsActiveInRun);

    public static void EnsureBuiltInsRegistered()
    {
        lock (Sync)
        {
            if (_builtInsRegistered) return;
            _builtInsRegistered = true;

            RegisterInternal(new SsaCharacterRegistration(
                CharacterPoolProfile.Ironclad,
                typeof(Ironclad),
                typeof(IroncladCardPool),
                "ironclad", "card_frame_red", new Color("D62000"), new Color("802020"),
                typeof(StrikeIronclad), typeof(DefendIronclad), typeof(Inflame),
                ReferenceCards: VanillaIroncladReference,
                CustomCardSlotTypes: SsaCardRegistry.IroncladTypes,
                CustomSsaCardPoolType: typeof(SsaIroncladCardPool),
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_ironcladFilter")));

            RegisterInternal(new SsaCharacterRegistration(
                CharacterPoolProfile.Silent,
                typeof(Silent),
                typeof(SilentCardPool),
                "silent", "card_frame_green", new Color("5EBD00"), new Color("1A6625"),
                typeof(StrikeSilent), typeof(DefendSilent), typeof(Accuracy),
                CustomCardSlotTypes: SsaCardRegistry.SilentTypes,
                CustomSsaCardPoolType: typeof(SsaSilentCardPool),
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_silentFilter")));

            RegisterInternal(new SsaCharacterRegistration(
                CharacterPoolProfile.Defect,
                typeof(Defect),
                typeof(DefectCardPool),
                "defect", "card_frame_blue", new Color("3EB3ED"), new Color("1D5673"),
                typeof(StrikeDefect), typeof(DefendDefect), typeof(MegaCrit.Sts2.Core.Models.Cards.Buffer),
                CustomCardSlotTypes: SsaCardRegistry.DefectTypes,
                CustomSsaCardPoolType: typeof(SsaDefectCardPool),
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_defectFilter")));

            RegisterInternal(new SsaCharacterRegistration(
                CharacterPoolProfile.Necrobinder,
                typeof(Necrobinder),
                typeof(NecrobinderCardPool),
                "necrobinder", "card_frame_pink", new Color("CD4EED"), new Color("803367"),
                typeof(StrikeNecrobinder), typeof(DefendNecrobinder), typeof(Calcify),
                CustomCardSlotTypes: SsaCardRegistry.NecrobinderTypes,
                CustomSsaCardPoolType: typeof(SsaNecrobinderCardPool),
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_necrobinderFilter")));

            RegisterInternal(new SsaCharacterRegistration(
                CharacterPoolProfile.Regent,
                typeof(Regent),
                typeof(RegentCardPool),
                "regent", "card_frame_orange", new Color("E36600"), new Color("803D0E"),
                typeof(StrikeRegent), typeof(DefendRegent), typeof(ChildOfTheStars),
                CustomCardSlotTypes: SsaCardRegistry.RegentTypes,
                CustomSsaCardPoolType: typeof(SsaRegentCardPool),
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_regentFilter")));

            RegisterInternal(new SsaCharacterRegistration(
                CharacterPoolProfile.Fool,
                typeof(Fool),
                typeof(FoolCardPool),
                "fool", "card_frame_yellow", new Color("D62000"), new Color("5a4411"),
                typeof(StrikeFool), typeof(DefendFool), typeof(FoolishShot),
                CustomCardSlotTypes: SsaCardRegistry.FoolTypes,
                CustomSsaCardPoolType: typeof(SsaFoolCardPool),
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_foolFilter")));

            RegisterInternal(new SsaCharacterRegistration(
                CharacterPoolProfile.Colorless,
                CharacterType: null,
                typeof(ColorlessCardPool),
                "colorless", "card_frame_colorless", new Color("A3A3A3FF"), new Color("5C5440"),
                typeof(Alchemize), typeof(Equilibrium), typeof(Automation),
                CustomCardSlotTypes: SsaCardRegistry.ColorlessTypes,
                CustomSsaCardPoolType: typeof(SsaColorlessCardPool),
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_colorlessFilter"),
                IsColorless: true));
        }
    }

    internal static void RegisterExternalCharacter(SsaCharacterRegistration registration)
    {
        EnsureBuiltInsRegistered();
        lock (Sync)
        {
            RegisterInternal(registration);
            _defaultsInitialized = false;
        }
        SsaPoolPatches.PatchCharacterTypeIfInitialized(registration.CharacterType);
    }

    private static void RegisterInternal(SsaCharacterRegistration registration)
    {
        var charId = registration.Profile.CharacterId;
        if (Hosts.ContainsKey(charId))
            throw new InvalidOperationException($"Character '{charId}' is already registered with StaticSingleAnthony.");

        Type poolType;
        IReadOnlyList<Type> slotTypes;
        if (registration.CustomSsaCardPoolType is not null && registration.CustomCardSlotTypes is not null)
        {
            poolType = registration.CustomSsaCardPoolType;
            slotTypes = registration.CustomCardSlotTypes;
        }
        else
        {
            (poolType, slotTypes) = SsaCardRegistry.AllocateExternalBank(charId, registration.Profile.TotalCards);
        }

        var host = new RegisteredCharacterHost(registration, poolType, slotTypes);
        Hosts[charId] = host;
        if (registration.CharacterType is not null)
            CharacterTypeToId[registration.CharacterType] = charId;
        OriginalPoolTypeToId[registration.OriginalCardPoolType] = charId;
    }

    public static void InitializeDefaults()
    {
        EnsureBuiltInsRegistered();
        lock (Sync)
        {
            if (_defaultsInitialized) return;
            _defaultsInitialized = true;
            foreach (var host in Hosts.Values)
            {
                if (host.SlotCards.Length != host.Registration.Profile.TotalCards)
                    GeneratePoolForHost(host, 20261124, activateRun: false);
            }
        }
        InstallAllDescriptions();
    }

    public static void ActivateForRun(int seed, IEnumerable<string> activeCharacterIds)
    {
        EnsureBuiltInsRegistered();
        var activeSet = activeCharacterIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        ActiveSeed = seed;

        var totalGenerated = 0;
        foreach (var (id, host) in Hosts)
        {
            var shouldActivate = activeSet.Contains(id) || (host.Registration.IsColorless && activeSet.Count > 0);
            host.IsActiveInRun = shouldActivate;
            if (shouldActivate)
            {
                GeneratePoolForHost(host, seed, activateRun: true);
                totalGenerated += host.SlotCards.Length;
            }
        }

        InstallAllDescriptions();
        Log.Info($"[StaticSingleAnthony] Activated [{string.Join(", ", activeSet)}] (+colorless) with {totalGenerated} generated SSA cards for seed {seed}.");
    }

    public static void DeactivateAll()
    {
        foreach (var host in Hosts.Values)
            host.IsActiveInRun = false;
    }

    public static SsaCard GetSlot(string characterId, int slot)
    {
        InitializeDefaults();
        if (!Hosts.TryGetValue(characterId, out var host) || host.SlotCards.Length == 0)
            return Hosts["ironclad"].SlotCards[0];
        return (uint)slot < (uint)host.SlotCards.Length ? host.SlotCards[slot] : host.SlotCards[0];
    }

    public static CardPoolModel GetPoolModel(string characterId)
    {
        EnsureBuiltInsRegistered();
        return Hosts.TryGetValue(characterId, out var host)
            ? host.PoolModel
            : ModelDb.CardPool<SsaIroncladCardPool>();
    }

    public static string GetPortraitPath(string characterId, IRCardType type)
    {
        EnsureBuiltInsRegistered();
        var reg = Hosts.TryGetValue(characterId, out var host) ? host.Registration : Hosts["ironclad"].Registration;
        var cardType = type switch
        {
            IRCardType.Attack => reg.PortraitAttackCardType,
            IRCardType.Power => reg.PortraitPowerCardType,
            _ => reg.PortraitSkillCardType
        };
        return ModelDb.GetById<CardModel>(ModelDb.GetId(cardType)).PortraitPath;
    }

    internal static RegisteredCharacterHost? GetHost(string characterId) =>
        Hosts.TryGetValue(characterId, out var host) ? host : null;

    internal static SsaCharacterRegistration? GetRegistration(string characterId) =>
        Hosts.TryGetValue(characterId, out var host) ? host.Registration : null;

    internal static IReadOnlyCollection<RegisteredCharacterHost> AllHosts
    {
        get
        {
            EnsureBuiltInsRegistered();
            return Hosts.Values;
        }
    }

    internal static bool TryGetHostByCharacterType(Type charType, out RegisteredCharacterHost host)
    {
        EnsureBuiltInsRegistered();
        if (CharacterTypeToId.TryGetValue(charType, out var id) && Hosts.TryGetValue(id, out var found))
        {
            host = found;
            return true;
        }
        host = null!;
        return false;
    }

    internal static bool TryGetHostByOriginalPoolType(Type poolType, out RegisteredCharacterHost host)
    {
        EnsureBuiltInsRegistered();
        if (OriginalPoolTypeToId.TryGetValue(poolType, out var id) && Hosts.TryGetValue(id, out var found))
        {
            host = found;
            return true;
        }
        host = null!;
        return false;
    }

    public static string? FindCharacterIdByType(Type charType) =>
        CharacterTypeToId.TryGetValue(charType, out var id) ? id : null;

    public static IReadOnlyList<string> GetRegisteredCharacterIds()
    {
        EnsureBuiltInsRegistered();
        return Hosts.Keys.ToArray();
    }

    public static bool IsPoolActive(string characterId) =>
        Hosts.TryGetValue(characterId, out var host) && host.IsActiveInRun;

    public static IReadOnlyList<SsaCard> GetGeneratedCards(string characterId)
    {
        InitializeDefaults();
        return Hosts.TryGetValue(characterId, out var host) ? host.SlotCards : [];
    }

    private static void GeneratePoolForHost(RegisteredCharacterHost host, int seed, bool activateRun)
    {
        host.IsActiveInRun = activateRun;
        var profile = host.Registration.Profile;
        var freq = (profile.Frequency ?? CharacterFrequencyConfig.Default) with { FreedomMode = FreedomMode };
        var synth = new SsaSynthesizer(Registry, CostModel, seed, profile.CharacterId, freq);
        var report = synth.GenerateCharacterPool(profile with { Frequency = freq }, host.Registration.ReferenceCards, balanced: true);
        var cap = Math.Min(host.SlotTypes.Count, report.Entries.Count);
        var slots = new SsaCard[cap];
        var prefix = profile.CharacterId.Length >= 2 ? profile.CharacterId[..2].ToUpperInvariant() : "EX";

        for (var i = 0; i < cap; i++)
        {
            var entry = report.Entries[i];
            var (zhTitle, enTitle) = SynthesizeTitle(entry.BaseCard, i + 1);
            slots[i] = entry.BaseCard with
            {
                Shell = entry.BaseCard.Shell with
                {
                    Id = $"SSA_{prefix}_{i:D3}",
                    ChineseTitle = zhTitle,
                    EnglishTitle = enTitle
                }
            };
        }

        host.SlotCards = slots;
    }

    internal static void InstallAllDescriptions()
    {
        var cardsTable = LocManager.Instance?.GetTable("cards");
        if (cardsTable is null) return;
        var chinese = LocManager.Instance?.Language is "zhs" or "zht";
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var host in Hosts.Values)
        {
            var len = Math.Min(host.SlotTypes.Count, host.SlotCards.Length);
            for (var i = 0; i < len; i++)
            {
                var modelId = ModelDb.GetId(host.SlotTypes[i]);
                var card = host.SlotCards[i];
                dict[modelId.Entry + ".title"] = chinese ? card.Shell.ChineseTitle : card.Shell.EnglishTitle;
                dict[modelId.Entry + ".description"] = FormatDescription(card, chinese);
            }
        }

        cardsTable.MergeWith(dict);
    }

    internal static string FormatDescription(SsaCard card, bool chinese)
    {
        var raw = chinese
            ? PrettyPrinter.RenderChinese(card, includeBuiltInKeywords: false)
            : PrettyPrinter.RenderEnglish(card, includeBuiltInKeywords: false);
        return chinese
            ? Regex.Replace(raw, @"获得(\d+)点能量", m => $"获得{{energyPrefix:energyIcons({m.Groups[1].Value})}}")
            : Regex.Replace(raw, @"Gain (\d+) Energy", m => $"Gain {{energyPrefix:energyIcons({m.Groups[1].Value})}}");
    }

    private static NCardPoolFilter? GetLibraryFilter(NCardLibrary library, string fieldName) =>
        HarmonyLib.AccessTools.Field(typeof(NCardLibrary), fieldName)?.GetValue(library) as NCardPoolFilter;

    private static (string Zh, string En) SynthesizeTitle(SsaCard card, int index)
    {
        var ops = FlattenOps(card.Body).ToArray();
        var zhTag = ops.OfType<OnEventOp>().Any() ? "响应"
            : ops.OfType<ForEachOp>().Any() ? "燃尽"
            : ops.OfType<IfOp>().Any() ? "抉择"
            : ops.OfType<RatioScaleOp>().Any() ? "倍率"
            : ops.OfType<ChannelOrbOp>().Any() ? "充能"
            : ops.OfType<ModifyCardOp>().Any() ? "淬炼"
            : ops.OfType<ExhaustCardsOp>().Any() ? "余烬"
            : "直击";
        var enTag = ops.OfType<OnEventOp>().Any() ? "Echo"
            : ops.OfType<ForEachOp>().Any() ? "Pyre"
            : ops.OfType<IfOp>().Any() ? "Split"
            : ops.OfType<RatioScaleOp>().Any() ? "Scale"
            : ops.OfType<ChannelOrbOp>().Any() ? "Orb"
            : ops.OfType<ModifyCardOp>().Any() ? "Forge"
            : ops.OfType<ExhaustCardsOp>().Any() ? "Cinder"
            : "Strike";
        var core = card.Shell.Type switch
        {
            IRCardType.Attack => ("斩", "Blade"),
            IRCardType.Skill => ("式", "Form"),
            IRCardType.Power => ("印", "Sigil"),
            _ => ("牌", "Card")
        };
        return ($"SSA·{zhTag}{core.Item1}#{index:D2}", $"SSA {enTag} {core.Item2} #{index:D2}");
    }

    private static IEnumerable<SsaOp> FlattenOps(SsaRegion region)
    {
        foreach (var op in region.Operations)
        {
            yield return op;
            foreach (var (_, child) in op.ChildRegions())
            {
                foreach (var inner in FlattenOps(child))
                    yield return inner;
            }
        }
    }
}
