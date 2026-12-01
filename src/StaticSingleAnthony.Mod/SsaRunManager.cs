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
    public SsaCharacterRegistration Registration { get; }
    public Type SsaPoolType { get; }
    public IReadOnlyList<Type> SlotTypes { get; }
    public SsaCard[] SlotCards { get; set; }
    public SsaCard?[] SavedUpgradedSlotCards { get; set; }
    public bool IsActiveInRun { get; set; }

    public RegisteredCharacterHost(
        SsaCharacterRegistration registration,
        Type ssaPoolType,
        IReadOnlyList<Type> slotTypes)
    {
        Registration = registration;
        SsaPoolType = ssaPoolType;
        SlotTypes = slotTypes;
        SlotCards = [];
        SavedUpgradedSlotCards = [];
    }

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
    public static IReadOnlyList<SsaCard> VanillaIroncladReference => VanillaCatalogRegistry.Ironclad;
    private static readonly Lazy<IReadOnlyList<SsaPortraitSource>> RuntimePortraitSources = new(BuildRuntimePortraitSources);

    private static readonly object Sync = new();
    private static readonly Dictionary<string, RegisteredCharacterHost> Hosts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<Type, string> CharacterTypeToId = new();
    private static readonly Dictionary<Type, string> OriginalPoolTypeToId = new();
    private static readonly Dictionary<ModelId, (string CharacterId, int Slot)> GeneratedModelIdLookup = new();
    private static string? _cachedSnapshotKey;
    private static string? _cachedSnapshotPayload;
    private static string? _restoredSnapshotPayload;
    private static bool _builtInsRegistered;
    private static bool _defaultsInitialized;

    public sealed record RuntimePoolSnapshotState(
        int ActiveSeed,
        SynthesisFreedomMode FreedomMode,
        bool IsHistoryViewActive,
        IReadOnlyDictionary<string, (SsaCard[] BaseCards, SsaCard?[] UpgradedCards, bool IsActive)> HostStates);

    public static int ActiveSeed { get; private set; }
    public static SynthesisFreedomMode FreedomMode { get; set; } = SynthesisFreedomMode.VanillaCurated;
    public static bool IsHistoryViewActive { get; private set; }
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
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_ironcladFilter"),
                ReferenceUpgradePairs: IroncladCatalog.BuildReviewedUpgradePairs(VanillaIroncladReference)));

            RegisterInternal(new SsaCharacterRegistration(
                CharacterPoolProfile.Silent,
                typeof(Silent),
                typeof(SilentCardPool),
                "silent", "card_frame_green", new Color("5EBD00"), new Color("1A6625"),
                typeof(StrikeSilent), typeof(DefendSilent), typeof(Accuracy),
                ReferenceCards: VanillaCatalogRegistry.Silent,
                CustomCardSlotTypes: SsaCardRegistry.SilentTypes,
                CustomSsaCardPoolType: typeof(SsaSilentCardPool),
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_silentFilter")));

            RegisterInternal(new SsaCharacterRegistration(
                CharacterPoolProfile.Defect,
                typeof(Defect),
                typeof(DefectCardPool),
                "defect", "card_frame_blue", new Color("3EB3ED"), new Color("1D5673"),
                typeof(StrikeDefect), typeof(DefendDefect), typeof(MegaCrit.Sts2.Core.Models.Cards.Buffer),
                ReferenceCards: VanillaCatalogRegistry.Defect,
                CustomCardSlotTypes: SsaCardRegistry.DefectTypes,
                CustomSsaCardPoolType: typeof(SsaDefectCardPool),
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_defectFilter")));

            RegisterInternal(new SsaCharacterRegistration(
                CharacterPoolProfile.Necrobinder,
                typeof(Necrobinder),
                typeof(NecrobinderCardPool),
                "necrobinder", "card_frame_pink", new Color("CD4EED"), new Color("803367"),
                typeof(StrikeNecrobinder), typeof(DefendNecrobinder), typeof(Calcify),
                ReferenceCards: VanillaCatalogRegistry.Necrobinder,
                CustomCardSlotTypes: SsaCardRegistry.NecrobinderTypes,
                CustomSsaCardPoolType: typeof(SsaNecrobinderCardPool),
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_necrobinderFilter")));

            RegisterInternal(new SsaCharacterRegistration(
                CharacterPoolProfile.Regent,
                typeof(Regent),
                typeof(RegentCardPool),
                "regent", "card_frame_orange", new Color("E36600"), new Color("803D0E"),
                typeof(StrikeRegent), typeof(DefendRegent), typeof(ChildOfTheStars),
                ReferenceCards: VanillaCatalogRegistry.Regent,
                CustomCardSlotTypes: SsaCardRegistry.RegentTypes,
                CustomSsaCardPoolType: typeof(SsaRegentCardPool),
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_regentFilter")));

            RegisterInternal(new SsaCharacterRegistration(
                CharacterPoolProfile.Fool,
                typeof(Fool),
                typeof(FoolCardPool),
                "fool", "card_frame_yellow", new Color("D62000"), new Color("5a4411"),
                typeof(StrikeFool), typeof(DefendFool), typeof(FoolishShot),
                ReferenceCards: VanillaCatalogRegistry.Fool,
                CustomCardSlotTypes: SsaCardRegistry.FoolTypes,
                CustomSsaCardPoolType: typeof(SsaFoolCardPool),
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_foolFilter")));

            RegisterInternal(new SsaCharacterRegistration(
                CharacterPoolProfile.Colorless,
                CharacterType: null,
                typeof(ColorlessCardPool),
                "colorless", "card_frame_colorless", new Color("A3A3A3FF"), new Color("5C5440"),
                typeof(Alchemize), typeof(Equilibrium), typeof(Automation),
                ReferenceCards: VanillaCatalogRegistry.Colorless,
                CustomCardSlotTypes: SsaCardRegistry.ColorlessTypes,
                CustomSsaCardPoolType: typeof(SsaColorlessCardPool),
                LibraryFilterResolver: lib => GetLibraryFilter(lib, "_colorlessFilter"),
                IsColorless: true));
        }
    }

    internal static SsaRegistrationValidationResult ValidateRegistration(SsaCharacterRegistration registration)
    {
        var issues = new List<SsaRegistrationValidationIssue>();
        var charId = registration.Profile.CharacterId;
        if (string.IsNullOrWhiteSpace(charId))
            issues.Add(new SsaRegistrationValidationIssue("ERROR", "InvalidProfile", "CharacterPoolProfile.CharacterId must not be empty."));
        if (registration.Profile.TotalCards <= 0)
            issues.Add(new SsaRegistrationValidationIssue("ERROR", "InvalidProfile", $"Character '{charId}' must have Profile.TotalCards > 0 (got {registration.Profile.TotalCards})."));
        if (registration.CustomCardSlotTypes is not null && registration.CustomCardSlotTypes.Count < registration.Profile.TotalCards)
            issues.Add(new SsaRegistrationValidationIssue("ERROR", "InsufficientSlots",
                $"Character '{charId}' declares {registration.Profile.TotalCards} cards in Profile.TotalCards, but CustomCardSlotTypes only provides {registration.CustomCardSlotTypes.Count} slot types."));

        var refCheck = Registry.ValidateReferenceCards(
            charId,
            registration.ReferenceCards,
            hasCustomOpRuntime: SsaSts2Executor.HasCustomOpExecutor,
            hasResourceRuntime: SsaSts2Executor.HasResourceRuntime);
        issues.AddRange(refCheck.Issues);
        return new SsaRegistrationValidationResult(issues.Count == 0, issues);
    }

    internal static void RegisterExternalCharacter(SsaCharacterRegistration registration)
    {
        EnsureBuiltInsRegistered();
        var validation = ValidateRegistration(registration);
        if (!validation.IsValid)
            throw new InvalidOperationException(validation.FormatReport(registration.Profile.CharacterId));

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
        for (var i = 0; i < slotTypes.Count; i++)
            GeneratedModelIdLookup[ModelDb.GetId(slotTypes[i])] = (charId, i);
        if (registration.CharacterType is not null)
            CharacterTypeToId[registration.CharacterType] = charId;
        OriginalPoolTypeToId[registration.OriginalCardPoolType] = charId;
    }

    private static void InvalidateSnapshotCache()
    {
        _cachedSnapshotKey = null;
        _cachedSnapshotPayload = null;
        _restoredSnapshotPayload = null;
    }

    public static void InitializeDefaults()
    {
        SsaModSettings.EnsureLoaded();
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

    public static void ActivateForRun(int seed, IEnumerable<string> activeCharacterIds, bool isHistoryView = false)
    {
        EnsureBuiltInsRegistered();
        var activeSet = activeCharacterIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var totalGenerated = 0;
        lock (Sync)
        {
            ActiveSeed = seed;
            IsHistoryViewActive = isHistoryView;
            foreach (var host in Hosts.Values)
            {
                GeneratePoolForHost(host, seed, activateRun: true);
                totalGenerated += host.SlotCards.Length;
            }
            InvalidateSnapshotCache();
        }

        InstallAllDescriptions();
        Log.Info($"[StaticSingleAnthony] Activated all {Hosts.Count} registered pools (primary: [{string.Join(", ", activeSet)}]) with {totalGenerated} generated SSA cards for seed {seed}.");
        SsaVanillaAuditExporter.DumpGeneratedPoolsIfRequested();
    }

    public static void DeactivateAll()
    {
        lock (Sync)
        {
            IsHistoryViewActive = false;
            foreach (var host in Hosts.Values)
                host.IsActiveInRun = false;
            InvalidateSnapshotCache();
        }
    }

    public static bool TryGetSavedUpgrade(string characterId, int slot, out SsaCard? upgraded)
    {
        upgraded = null;
        if (!Hosts.TryGetValue(characterId, out var host)) return false;
        if ((uint)slot >= (uint)host.SavedUpgradedSlotCards.Length) return false;
        upgraded = host.SavedUpgradedSlotCards[slot];
        return upgraded is not null;
    }

    public static bool IsGeneratedCardModelId(ModelId? id) =>
        id is not null && GeneratedModelIdLookup.ContainsKey(id);

    private static string SnapshotCacheKey() =>
        $"{ActiveSeed}|{FreedomMode}|{string.Join(',', Hosts.Values.Where(h => h.IsActiveInRun).Select(h => h.Registration.Profile.CharacterId))}";

    internal static bool IsSnapshotCacheCurrent(string payload)
    {
        lock (Sync)
        {
            return !IsHistoryViewActive && IsAnyRunActive
                && string.Equals(_cachedSnapshotKey, SnapshotCacheKey(), StringComparison.Ordinal)
                && (string.Equals(_cachedSnapshotPayload, payload, StringComparison.Ordinal)
                    || string.Equals(_restoredSnapshotPayload, payload, StringComparison.Ordinal));
        }
    }

    public static SsaPoolSnapshotEnvelope BuildSnapshotEnvelope()
    {
        EnsureBuiltInsRegistered();
        var activeHosts = Hosts.Values.Where(h => h.IsActiveInRun).ToList();
        var activeIds = activeHosts.Select(h => h.Registration.Profile.CharacterId).ToArray();
        var pools = new List<SsaSavedCharacterPool>(activeHosts.Count);
        foreach (var host in activeHosts)
        {
            var slots = new List<SsaSavedCardSlot>(host.SlotCards.Length);
            for (var i = 0; i < host.SlotCards.Length; i++)
            {
                var baseCard = host.SlotCards[i];
                if (baseCard is null) continue;
                var upg = (uint)i < (uint)host.SavedUpgradedSlotCards.Length
                    ? host.SavedUpgradedSlotCards[i]
                    : null;
                slots.Add(new SsaSavedCardSlot(i, baseCard, upg));
            }
            pools.Add(new SsaSavedCharacterPool(host.Registration.Profile.CharacterId, slots));
        }

        return new SsaPoolSnapshotEnvelope(
            SsaPoolSnapshotCodec.CurrentSchemaVersion,
            ActiveSeed,
            FreedomMode.ToString(),
            activeIds,
            pools);
    }

    public static string? ExportSnapshotPayload()
    {
        lock (Sync)
        {
            if (!IsAnyRunActive) return null;
            var cacheKey = SnapshotCacheKey();
            if (string.Equals(_cachedSnapshotKey, cacheKey, StringComparison.Ordinal) && _cachedSnapshotPayload is not null)
                return _cachedSnapshotPayload;

            if (!string.Equals(_cachedSnapshotKey, cacheKey, StringComparison.Ordinal))
                _restoredSnapshotPayload = null;
            _cachedSnapshotPayload = SsaPoolSnapshotCodec.Encode(BuildSnapshotEnvelope());
            _cachedSnapshotKey = cacheKey;
            return _cachedSnapshotPayload;
        }
    }

    public static string? ExportCompactHistoryPayload(IEnumerable<ModelId> deckModelIds)
    {
        if (!IsAnyRunActive) return null;
        var entrySet = deckModelIds.Select(id => id.Entry).ToHashSet(StringComparer.Ordinal);
        var resolvers = new Dictionary<string, Func<int, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var host in Hosts.Values)
        {
            var slotTypes = host.SlotTypes;
            resolvers[host.Registration.Profile.CharacterId] = slot =>
                (uint)slot < (uint)slotTypes.Count ? ModelDb.GetId(slotTypes[slot]).Entry : string.Empty;
        }
        var compact = SsaPoolSnapshotCodec.CompactForHistory(BuildSnapshotEnvelope(), entrySet, resolvers);
        return SsaPoolSnapshotCodec.Encode(compact);
    }

    public static SsaSnapshotRestoreResult RestoreFromSnapshotPayload(
        string? payload,
        int fallbackSeed,
        IEnumerable<string> expectedActiveCharacters,
        bool isHistoryView = false)
    {
        EnsureBuiltInsRegistered();
        if (!SsaPoolSnapshotCodec.TryDecode(payload, out var envelope, out var decodeErr) || envelope is null)
        {
            return new SsaSnapshotRestoreResult(false, 0, string.Empty, 0, 0, decodeErr);
        }

        var restored = 0;
        var rejected = 0;


        lock (Sync)
        {
            if (Enum.TryParse<SynthesisFreedomMode>(envelope.FreedomMode, ignoreCase: true, out var parsedMode))
                FreedomMode = parsedMode;
            ActiveSeed = envelope.Seed != 0 ? envelope.Seed : fallbackSeed;
            IsHistoryViewActive = isHistoryView;
            _defaultsInitialized = true;

            var activeSet = new HashSet<string>(envelope.ActiveCharacters, StringComparer.OrdinalIgnoreCase);
            foreach (var ch in expectedActiveCharacters)
                activeSet.Add(ch);

            foreach (var host in Hosts.Values)
            {
                var shouldActivate = !isHistoryView
                    || activeSet.Contains(host.Registration.Profile.CharacterId)
                    || (host.Registration.IsColorless && activeSet.Count > 0);
                host.IsActiveInRun = shouldActivate;
            }

            var restoredHosts = new HashSet<RegisteredCharacterHost>();
            if (!isHistoryView)
            {
                foreach (var host in Hosts.Values.Where(h => h.IsActiveInRun))
                {
                    host.SlotCards = new SsaCard[host.SlotTypes.Count];
                    host.SavedUpgradedSlotCards = new SsaCard?[host.SlotTypes.Count];
                }
            }

            foreach (var savedPool in envelope.Pools)
            {
                if (!Hosts.TryGetValue(savedPool.CharacterId, out var host))
                {
                    rejected += savedPool.Cards.Count;
                    continue;
                }

                host.IsActiveInRun = true;
                var targetLen = host.SlotTypes.Count;
                if (isHistoryView && restoredHosts.Add(host))
                {
                    host.SlotCards = new SsaCard[targetLen];
                    host.SavedUpgradedSlotCards = new SsaCard?[targetLen];
                }

                foreach (var entry in savedPool.Cards)
                {
                    if ((uint)entry.Slot >= (uint)targetLen)
                    {
                        rejected++;
                        continue;
                    }
                    var vBase = SsaValidator.Validate(entry.BaseCard);
                    if (!vBase.IsValid)
                    {
                        rejected++;
                        Log.Warn($"[StaticSingleAnthony] Rejected invalid saved SSA card {savedPool.CharacterId}#{entry.Slot}: {string.Join("; ", vBase.Errors)}");
                        continue;
                    }

                    SsaCard? validUpg = null;
                    if (entry.UpgradedCard is not null && SsaValidator.Validate(entry.UpgradedCard).IsValid)
                        validUpg = entry.UpgradedCard;

                    host.SlotCards[entry.Slot] = entry.BaseCard;
                    host.SavedUpgradedSlotCards[entry.Slot] = validUpg;
                    restored++;
                }
            }

            if (!isHistoryView)
            {
                foreach (var host in Hosts.Values.Where(h => h.IsActiveInRun))
                {
                    var expectedCount = Math.Min(host.SlotTypes.Count, host.Registration.Profile.TotalCards);
                    if (host.SlotCards.Take(expectedCount).All(card => card is not null))
                        continue;

                    var restoredBase = host.SlotCards;
                    var restoredUpgraded = host.SavedUpgradedSlotCards;
                    GeneratePoolForHost(host, ActiveSeed, activateRun: true);
                    var generatedBase = host.SlotCards;
                    var generatedUpgraded = host.SavedUpgradedSlotCards;
                    var length = Math.Max(generatedBase.Length, Array.FindLastIndex(restoredBase, card => card is not null) + 1);
                    Array.Resize(ref generatedBase, length);
                    Array.Resize(ref generatedUpgraded, length);
                    for (var i = 0; i < Math.Min(restoredBase.Length, length); i++)
                    {
                        if (restoredBase[i] is not { } card)
                            continue;
                        generatedBase[i] = card;
                        generatedUpgraded[i] = restoredUpgraded[i];
                    }
                    host.SlotCards = generatedBase;
                    host.SavedUpgradedSlotCards = generatedUpgraded;
                }
            }

            InvalidateSnapshotCache();
            if (!isHistoryView && (restored > 0 || envelope.Pools.Count == 0))
            {
                // Deduplicate repeated loads of this input, but serialize repaired cards on the next save.
                _cachedSnapshotKey = SnapshotCacheKey();
                _restoredSnapshotPayload = payload;
            }
        }

        InstallAllDescriptions();
        if (!isHistoryView)
            SsaVanillaAuditExporter.DumpGeneratedPoolsIfRequested();

        return new SsaSnapshotRestoreResult(
            Success: restored > 0 || envelope.Pools.Count == 0,
            SavedSchemaVersion: envelope.SchemaVersion,
            SavedModVersion: envelope.ModVersion,
            RestoredCards: restored,
            RejectedCards: rejected);
    }

    internal static RuntimePoolSnapshotState CaptureRuntimeState()
    {
        var dict = new Dictionary<string, (SsaCard[] BaseCards, SsaCard?[] UpgradedCards, bool IsActive)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, host) in Hosts)
            dict[id] = (host.SlotCards.ToArray(), host.SavedUpgradedSlotCards.ToArray(), host.IsActiveInRun);
        return new RuntimePoolSnapshotState(ActiveSeed, FreedomMode, IsHistoryViewActive, dict);
    }

    internal static void RestoreRuntimeState(RuntimePoolSnapshotState state)
    {
        lock (Sync)
        {
            ActiveSeed = state.ActiveSeed;
            FreedomMode = state.FreedomMode;
            IsHistoryViewActive = state.IsHistoryViewActive;
            foreach (var (id, saved) in state.HostStates)
            {
                if (!Hosts.TryGetValue(id, out var host)) continue;
                host.SlotCards = saved.BaseCards.ToArray();
                host.SavedUpgradedSlotCards = saved.UpgradedCards.ToArray();
                host.IsActiveInRun = saved.IsActive;
            }
            InvalidateSnapshotCache();
        }
        InstallAllDescriptions();
    }

    public static SsaCard GetSlot(string characterId, int slot)
    {
        InitializeDefaults();
        SsaCard? resolved = null;
        if (Hosts.TryGetValue(characterId, out var host) && host.SlotCards.Length > 0)
        {
            resolved = (uint)slot < (uint)host.SlotCards.Length ? host.SlotCards[slot] : null;
            resolved ??= host.SlotCards.FirstOrDefault(c => c is not null);
        }
        return resolved ?? Hosts["ironclad"].SlotCards.FirstOrDefault(c => c is not null)!;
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
        var freq = FreedomMode == SynthesisFreedomMode.FreeChaos
            ? CharacterFrequencyConfig.Default with { FreedomMode = FreedomMode, StrictAllowlists = false }
            : (profile.Frequency ?? CharacterFrequencyConfig.Default) with { FreedomMode = FreedomMode };
        var synth = new SsaSynthesizer(Registry, CostModel, seed, profile.CharacterId, freq);
        IReadOnlyList<SsaCard>? effectiveRefs = FreedomMode == SynthesisFreedomMode.FreeChaos
            ? Hosts.Values
                .SelectMany(h => h.Registration.ReferenceCards ?? [])
                .DistinctBy(c => c.Shell.Id)
                .ToArray() switch { { Length: > 0 } allRefs => allRefs, _ => null }
            : host.Registration.ReferenceCards;
        var upgradePairs = FreedomMode == SynthesisFreedomMode.FreeChaos
            ? Hosts.Values.SelectMany(h => h.Registration.ReferenceUpgradePairs ?? []).ToArray()
            : (host.Registration.ReferenceUpgradePairs?.ToArray() ?? []);
        if (upgradePairs.Length > 0)
            synth.WithReferenceUpgradePairs(upgradePairs);
        var report = synth.GenerateCharacterPool(profile with { Frequency = freq }, effectiveRefs, balanced: true);
        var cap = Math.Min(host.SlotTypes.Count, report.Entries.Count);
        var slots = new SsaCard[cap];
        var upgradedSlots = new SsaCard?[cap];
        var prefix = profile.CharacterId.Length >= 2 ? profile.CharacterId[..2].ToUpperInvariant() : "EX";

        var identityRng = new Random(seed ^ StableCharacterHash(profile.CharacterId));
        var baseCards = report.Entries.Take(cap).Select(e => e.BaseCard).ToArray();
        var portraits = SsaPortraitSelector.SelectPoolPortraits(
            profile.CharacterId,
            baseCards,
            identityRng,
            RuntimePortraitSources.Value,
            randomPortraits: SsaModSettings.RandomPortraits);

        var nameReference = VanillaCatalogRegistry.AllEntries
            .Select(e => e.Card)
            .Concat(Hosts.Values.SelectMany(h => h.Registration.ReferenceCards ?? []))
            .DistinctBy(c => c.Shell.Id)
            .ToArray();
        var usedZh = new HashSet<string>(StringComparer.Ordinal);
        var usedEn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < cap; i++)
        {
            var entry = report.Entries[i];
            var portrait = portraits[i];
            var name = SsaCardNameGenerator.Generate(
                entry.BaseCard,
                nameReference,
                identityRng,
                usedZh,
                usedEn,
                Registry);

            slots[i] = entry.BaseCard with
            {
                Shell = entry.BaseCard.Shell with
                {
                    Id = $"SSA_{prefix}_{i:D3}",
                    ChineseTitle = name.Chinese,
                    EnglishTitle = name.English,
                    PortraitPath = portrait.PortraitPath,
                    PortraitSourceId = portrait.PortraitSourceId
                }
            };
            upgradedSlots[i] = entry.UpgradedCard with
            {
                Shell = entry.UpgradedCard.Shell with
                {
                    Id = $"SSA_{prefix}_{i:D3}",
                    ChineseTitle = name.Chinese,
                    EnglishTitle = name.English,
                    PortraitPath = portrait.PortraitPath,
                    PortraitSourceId = portrait.PortraitSourceId
                }
            };
        }

        host.SlotCards = slots;
        host.SavedUpgradedSlotCards = upgradedSlots;
    }

    private static int StableCharacterHash(string characterId)
    {
        unchecked
        {
            var h = 2166136261u;
            foreach (var c in characterId)
                h = (h ^ c) * 16777619u;
            return (int)h;
        }
    }

    private static IReadOnlyList<SsaPortraitSource> BuildRuntimePortraitSources()
    {
        var defaults = SsaPortraitSelector.BuildDefaultSources();
        Dictionary<string, CardModel> byName;
        try
        {
            byName = ModelDb.AllCards
                .Where(c => c is not SsaCardModel)
                .ToDictionary(c => c.GetType().Name, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return defaults;
        }

        var result = new SsaPortraitSource[defaults.Count];
        for (var i = 0; i < defaults.Count; i++)
        {
            var d = defaults[i];
            var path = byName.TryGetValue(d.CardId, out var model) && !string.IsNullOrEmpty(model.PortraitPath)
                ? model.PortraitPath
                : d.DefaultPortraitPath;
            result[i] = d with { DefaultPortraitPath = path };
        }
        return result;
    }

    internal static void InstallAllDescriptions()
    {
        var cardsTable = LocManager.Instance?.GetTable("cards");
        if (cardsTable is null) return;
        var chinese = LocManager.Instance?.Language is "zhs" or "zht";
        SyncFoolMelodyNamesFromLoc(cardsTable, chinese);
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var host in Hosts.Values)
        {
            var len = Math.Min(host.SlotTypes.Count, host.SlotCards.Length);
            for (var i = 0; i < len; i++)
            {
                var card = host.SlotCards[i];
                if (card is null) continue;
                var modelId = ModelDb.GetId(host.SlotTypes[i]);
                dict[modelId.Entry + ".title"] = FormatTitle(card, chinese);
                dict[modelId.Entry + ".description"] = FormatDescription(card, chinese);
            }
        }

        cardsTable.MergeWith(dict);
    }

    private static void SyncFoolMelodyNamesFromLoc(LocTable cardsTable, bool chinese)
    {
        var tipsTable = LocManager.Instance?.GetTable("static_hover_tips");
        var wah = ResolveMelodyLabel(tipsTable, cardsTable, chinese, "WAH_MELODY.title", "WAH_BLAST.title", "哇", "Wah");
        var cho = ResolveMelodyLabel(tipsTable, cardsTable, chinese, "CHO_MELODY.title", "CHO_BARBS.title", "啾", "Cho");
        var ki = ResolveMelodyLabel(tipsTable, cardsTable, chinese, "KI_MELODY.title", "KI_HOP.title", "叽", "Ki");
        ApplyMelodyLabel("wah", wah, chinese);
        ApplyMelodyLabel("cho", cho, chinese);
        ApplyMelodyLabel("ki", ki, chinese);
        ApplyPairMelodyPredicate("wah_or_cho", wah, cho, chinese);
        ApplyPairMelodyPredicate("cho_or_ki", cho, ki, chinese);
        ApplyPairMelodyPredicate("wah_or_ki", wah, ki, chinese);
    }

    private static string ResolveMelodyLabel(
        LocTable? tipsTable,
        LocTable cardsTable,
        bool chinese,
        string hoverTitleKey,
        string sampleCardTitleKey,
        string defaultZh,
        string defaultEn)
    {
        if (cardsTable.HasEntry(sampleCardTitleKey))
        {
            var rawTitle = cardsTable.GetRawText(sampleCardTitleKey).Trim();
            var space = rawTitle.IndexOf(' ');
            if (space > 0)
                return rawTitle[..space].Trim();
        }
        if (tipsTable is not null && tipsTable.HasEntry(hoverTitleKey))
        {
            var rawTip = tipsTable.GetRawText(hoverTitleKey).Trim();
            if (chinese && rawTip.EndsWith("旋律", StringComparison.Ordinal) && rawTip.Length > 2)
                rawTip = rawTip[..^2].Trim();
            else if (!chinese && rawTip.EndsWith(" Melody", StringComparison.OrdinalIgnoreCase) && rawTip.Length > 7)
                rawTip = rawTip[..^7].Trim();
            if (!string.IsNullOrEmpty(rawTip))
                return rawTip;
        }
        return chinese ? defaultZh : defaultEn;
    }

    private static void ApplyMelodyLabel(string melodyId, string label, bool chinese)
    {
        if (Registry.CustomKeywords.TryGetValue(melodyId, out var kw))
        {
            Registry.RegisterCustomKeyword(chinese
                ? kw with { ChineseName = label }
                : kw with { EnglishName = label });
        }
        if (Registry.Predicates.TryGetValue(melodyId, out var pred))
        {
            Registry.RegisterPredicate(chinese
                ? pred with { ChineseAdjective = $"“{label}”" }
                : pred with { EnglishAdjective = label });
        }
        var evId = $"melody_{melodyId}_gained";
        if (Registry.Events.TryGetValue(evId, out var ev))
        {
            Registry.RegisterEvent(chinese
                ? ev with { ChineseClause = $"每当你获得“{label}”旋律时" }
                : ev with { EnglishClause = $"Whenever you gain {label} Melody" });
        }
    }

    private static void ApplyPairMelodyPredicate(string predId, string a, string b, bool chinese)
    {
        if (Registry.Predicates.TryGetValue(predId, out var pred))
        {
            Registry.RegisterPredicate(chinese
                ? pred with { ChineseAdjective = $"“{a}”或“{b}”" }
                : pred with { EnglishAdjective = $"{a} or {b}" });
        }
        if (predId == "cho_or_ki" && Registry.Counters.TryGetValue("deck_cho_or_ki_count", out var ctr))
        {
            Registry.RegisterCounter(chinese
                ? ctr with { ChineseName = $"牌组中有“{a}”或“{b}”的牌数" }
                : ctr with { EnglishName = $"{a} or {b} cards in deck" });
        }
    }

    internal static string FormatTitle(SsaCard card, bool chinese)
    {
        var title = chinese ? card.Shell.ChineseTitle : card.Shell.EnglishTitle;
        if (card.Shell.CustomKeywords.Count == 0)
            return title;

        var titleKeywords = card.Shell.CustomKeywords
            .Select(k => Registry.CustomKeywords.GetValueOrDefault(k))
            .Where(d => d is { ShowInCardTitleInsteadOfBody: true })
            .Cast<CustomKeywordDescriptor>()
            .ToArray();
        if (titleKeywords.Length == 0)
            return title;

        // Strip any baked-in melody prefix (哇/啾/叽 or Wah/Cho/Ki) and prepend live synced labels (supports HaJiMi mods).
        var parts = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var skip = 0;
        while (skip < parts.Length && IsKnownMelodyTitleToken(parts[skip]))
            skip++;
        var rear = skip > 0 && skip < parts.Length
            ? string.Join(' ', parts.Skip(skip))
            : title;
        var prefix = string.Join(' ', titleKeywords.Select(d => chinese ? d.ChineseName : d.EnglishName));
        return $"{prefix} {rear}";
    }

    private static bool IsKnownMelodyTitleToken(string token) =>
        token is "哇" or "啾" or "叽"
        || token.Equals("Wah", StringComparison.OrdinalIgnoreCase)
        || token.Equals("Cho", StringComparison.OrdinalIgnoreCase)
        || token.Equals("Ki", StringComparison.OrdinalIgnoreCase)
        || Registry.CustomKeywords.Values.Any(k => k.ShowInCardTitleInsteadOfBody
            && (string.Equals(token, k.ChineseName, StringComparison.Ordinal)
                || string.Equals(token, k.EnglishName, StringComparison.OrdinalIgnoreCase)));

    internal static string FormatDescription(
        SsaCard card,
        bool chinese,
        SsaCard? baseCardForUpgradeDiff = null,
        bool highlightChanges = false,
        SsaCardPreviewMap? previewMap = null,
        SsaCardPreviewMap? basePreviewMap = null) =>
        SsaCardDescriptionFormatter.FormatForSts2(
            card,
            PrettyPrinter,
            Registry,
            chinese,
            includeBuiltInKeywords: false,
            baseCardForUpgradeDiff: baseCardForUpgradeDiff,
            highlightChanges: highlightChanges,
            formatEnergyIcons: true,
            previewMap: previewMap,
            basePreviewMap: basePreviewMap,
            suppressedCustomKeywords: SsaSts2Executor.GetCustomKeywordsWithNativeFlag());

    private static NCardPoolFilter? GetLibraryFilter(NCardLibrary library, string fieldName) =>
        HarmonyLib.AccessTools.Field(typeof(NCardLibrary), fieldName)?.GetValue(library) as NCardPoolFilter;
}
