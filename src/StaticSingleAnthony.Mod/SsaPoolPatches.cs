using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace StaticSingleAnthony.Mod;

/// <summary>
/// Universal Harmony patches wiring StaticSingleAnthony into STS2 for ALL registered characters
/// (all 6 built-in characters + Colorless + any third-party mod characters via SsaCharacterModApi).
/// </summary>
internal static class SsaPoolPatches
{
    private static Harmony? _harmony;
    private static readonly HashSet<Type> PatchedCharacterTypes = new();
    private static readonly HashSet<MethodInfo> PatchedCardPoolGetters = new();
    private static bool _isInitializingModelDb;

    internal static void InstallDynamicCharacterPatches(Harmony harmony)
    {
        _harmony = harmony;
        foreach (var host in SsaRunManager.AllHosts)
            PatchCharacterTypeIfInitialized(host.Registration.CharacterType);
    }

    internal static void PatchCharacterTypeIfInitialized(Type? characterType)
    {
        if (_harmony is null || characterType is null || !PatchedCharacterTypes.Add(characterType))
            return;

        // Inherited RitsuLib ModCharacterTemplate<...> subclasses don't override get_CardPool();
        // Harmony requires patching the declaring implementation method rather than the subclass view.
        var cardPoolGetter = AccessTools.PropertyGetter(characterType, nameof(CharacterModel.CardPool));
        var declaredGetter = cardPoolGetter?.DeclaringType is { } declaringType
            ? (AccessTools.DeclaredPropertyGetter(declaringType, nameof(CharacterModel.CardPool)) ?? cardPoolGetter)
            : cardPoolGetter;
        if (declaredGetter is not null && PatchedCardPoolGetters.Add(declaredGetter))
        {
            _harmony.Patch(declaredGetter,
                postfix: new HarmonyMethod(typeof(SsaPoolPatches), nameof(DynamicCharacterCardPoolPostfix)));
        }
        Log.Info($"[StaticSingleAnthony] Wired character pool hooks for '{characterType.Name}'.");
    }

    private static readonly Lazy<HashSet<ModelId>> StarterDeckCardIds = new(() =>
        ModelDb.AllCharacters
            .SelectMany(ch => ch.StartingDeck)
            .Select(c => c.Id)
            .ToHashSet());

    private static bool IsStarterOrBasicCard(CardModel c) =>
        c is not SsaCardModel
        && (c.Rarity == CardRarity.Basic || StarterDeckCardIds.Value.Contains(c.Id));

    private static bool ShouldShowSsaInLibrary =>
        SsaModSettings.EnableRandomCards || SsaRunManager.IsAnyRunActive;

    private static bool ShouldRoutePoolsToSsa =>
        !_isInitializingModelDb
        && !SsaVanillaAuditExporter.IsReadingVanilla
        && SsaRunManager.IsAnyRunActive
        && !SsaRunManager.IsHistoryViewActive
        && SsaHistoryViewContext.Depth == 0
        && SsaLibraryContext.Depth == 0;

    private static void DynamicCharacterCardPoolPostfix(CharacterModel __instance, ref CardPoolModel __result)
    {
        if (!ShouldRoutePoolsToSsa)
            return;
        if (!SsaRunManager.TryGetHostByCharacterType(__instance.GetType(), out var host) || !host.IsActiveInRun)
            return;
        __result = host.PoolModel;
    }

    [HarmonyPatch(typeof(ModelDb), nameof(ModelDb.InitIds))]
    internal static class ModelDbInitIdsPatch
    {
        private static readonly FieldInfo? AllCardPoolsField = AccessTools.Field(typeof(ModelDb), "_allCardPools");
        private static readonly FieldInfo? AllCardsField = AccessTools.Field(typeof(ModelDb), "_allCards");

        [HarmonyPrefix]
        public static void Prefix() => _isInitializingModelDb = true;

        [HarmonyPostfix]
        public static void Postfix()
        {
            try
            {
                SsaRunManager.EnsureBuiltInsRegistered();
                SsaRunManager.DeactivateAll();

                // Prime every original pool BEFORE swapping so ModelDb.AllCharacterCardPools/AllCardIds cache cleanly.
                foreach (var host in SsaRunManager.AllHosts)
                {
                    var origPool = ModelDb.GetById<CardPoolModel>(ModelDb.GetId(host.Registration.OriginalCardPoolType));
                    _ = origPool.AllCardIds;
                }

                SsaRunManager.InitializeDefaults();

                var pools = ModelDb.AllCardPools.ToList();
                var merged = ModelDb.AllCards.ToList();
                var seenIds = merged.Select(c => c.Id).ToHashSet();

                foreach (var host in SsaRunManager.AllHosts)
                {
                    if (host.SlotCards.Length == 0) continue;
                    var ssaPool = host.PoolModel;
                    if (!pools.Contains(ssaPool))
                        pools.Add(ssaPool);
                    _ = ssaPool.AllCardIds;

                    foreach (var t in host.SlotTypes.Take(host.SlotCards.Length))
                    {
                        var card = ModelDb.GetById<CardModel>(ModelDb.GetId(t));
                        if (seenIds.Add(card.Id))
                            merged.Add(card);
                    }
                }

                AllCardPoolsField?.SetValue(null, pools);
                AllCardsField?.SetValue(null, merged);
                _ = ModelDb.Modifier<SsaPoolSnapshotModifier>().Id;
                SsaRunManager.InstallAllDescriptions();
            }
            finally
            {
                _isInitializingModelDb = false;
            }
        }
    }

    [HarmonyPatch(typeof(CardPoolModel), nameof(CardPoolModel.AllCards), MethodType.Getter)]
    internal static class CardPoolModelAllCardsPatch
    {
        [HarmonyPostfix]
        public static void Postfix(CardPoolModel __instance, ref IEnumerable<CardModel> __result)
        {
            if (!ShouldRoutePoolsToSsa || __instance is SsaManagedCardPoolModel)
                return;
            if (SsaRunManager.TryGetHostByOriginalPoolType(__instance.GetType(), out var host) && host.IsActiveInRun)
                __result = host.PoolModel.AllCards;
        }
    }

    [HarmonyPatch(typeof(CardPoolModel), nameof(CardPoolModel.AllCardIds), MethodType.Getter)]
    internal static class CardPoolModelAllCardIdsPatch
    {
        [HarmonyPostfix]
        public static void Postfix(CardPoolModel __instance, ref IEnumerable<ModelId> __result)
        {
            if (!ShouldRoutePoolsToSsa || __instance is SsaManagedCardPoolModel)
                return;
            if (SsaRunManager.TryGetHostByOriginalPoolType(__instance.GetType(), out var host) && host.IsActiveInRun)
                __result = host.PoolModel.AllCardIds;
        }
    }

    [HarmonyPatch(typeof(ModelDb), nameof(ModelDb.AllCharacterCardPools), MethodType.Getter)]
    internal static class ModelDbAllCharacterCardPoolsPatch
    {
        [HarmonyPostfix]
        public static void Postfix(ref IEnumerable<CardPoolModel> __result)
        {
            if (!ShouldRoutePoolsToSsa)
                return;
            __result = __result
                .Select(p => p is not SsaManagedCardPoolModel
                    && SsaRunManager.TryGetHostByOriginalPoolType(p.GetType(), out var host)
                    && host.IsActiveInRun
                        ? host.PoolModel
                        : p)
                .Distinct()
                .ToArray();
        }
    }

    [HarmonyPatch(typeof(ModelDb), nameof(ModelDb.AllCardPools), MethodType.Getter)]
    internal static class ModelDbAllCardPoolsPatch
    {
        [HarmonyPostfix]
        public static void Postfix(ref IEnumerable<CardPoolModel> __result)
        {
            if (_isInitializingModelDb || SsaVanillaAuditExporter.IsReadingVanilla || SsaHistoryViewContext.Depth > 0 || SsaRunManager.IsHistoryViewActive)
                return;

            if ((SsaLibraryContext.Depth > 0 && ShouldShowSsaInLibrary) || SsaRunManager.IsAnyRunActive)
            {
                __result = __result
                    .Where(p => p is SsaManagedCardPoolModel || !SsaRunManager.TryGetHostByOriginalPoolType(p.GetType(), out _))
                    .ToArray();
            }
            else
            {
                __result = __result
                    .Where(p => p is not SsaManagedCardPoolModel)
                    .ToArray();
            }
        }
    }

    [HarmonyPatch(typeof(ModelDb), nameof(ModelDb.AllCards), MethodType.Getter)]
    internal static class ModelDbAllCardsPatch
    {
        [HarmonyPostfix]
        public static void Postfix(ref IEnumerable<CardModel> __result)
        {
            if (_isInitializingModelDb || SsaVanillaAuditExporter.IsReadingVanilla || SsaHistoryViewContext.Depth > 0 || SsaRunManager.IsHistoryViewActive)
                return;

            if (SsaLibraryContext.Depth > 0 && ShouldShowSsaInLibrary)
            {
                __result = __result
                    .Where(c => c is SsaCardModel
                        || IsStarterOrBasicCard(c)
                        || !SsaRunManager.TryGetHostByOriginalPoolType(c.Pool.GetType(), out _))
                    .ToArray();
            }
            else if (SsaRunManager.IsAnyRunActive)
            {
                __result = __result
                    .Where(c => c is SsaCardModel || !SsaRunManager.TryGetHostByOriginalPoolType(c.Pool.GetType(), out _))
                    .ToArray();
            }
            else
            {
                __result = __result
                    .Where(c => c is not SsaCardModel)
                    .ToArray();
            }
        }
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpNewSingleplayer))]
    internal static class RunManagerSingleplayerSetUpPatch
    {
        [HarmonyPrefix]
        public static void Prefix(RunState state) => ActivateForRunState(state);
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpNewMultiplayer))]
    internal static class RunManagerMultiplayerSetUpPatch
    {
        [HarmonyPrefix]
        public static void Prefix(RunState state) => ActivateForRunState(state);
    }

    private static void ActivateForRunState(RunState state)
    {
        SsaRunManager.EnsureBuiltInsRegistered();
        if (!SsaModSettings.EnableRandomCards)
        {
            SsaRunManager.DeactivateAll();
            return;
        }
        var activeIds = state.Players
            .Select(p => SsaRunManager.FindCharacterIdByType(p.Character.GetType()))
            .Where(id => id is not null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (activeIds.Length > 0)
        {
            var seed = SsaSnapshotPersistence.FoldRunSeed(state.Rng.Seed);
            SsaRunManager.ActivateForRun(seed, activeIds);
        }
        else
        {
            SsaRunManager.DeactivateAll();
        }
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.CleanUp))]
    internal static class RunManagerCleanUpPatch
    {
        [HarmonyPostfix]
        public static void Postfix() => SsaRunManager.DeactivateAll();
    }

    internal static class SsaSnapshotPersistence
    {
        private const string SnapshotPropertyName = nameof(SsaPoolSnapshotModifier.PoolSnapshot);

        internal static void AttachToSave(SerializableRun save)
        {
            var payload = SsaRunManager.ExportSnapshotPayload();
            if (string.IsNullOrWhiteSpace(payload)) return;

            var modId = ModelDb.Modifier<SsaPoolSnapshotModifier>().Id;
            save.Modifiers.RemoveAll(m => m.Id == modId);
            save.Modifiers.Add(new SerializableModifier
            {
                Id = modId,
                Props = new SavedProperties
                {
                    strings = [new SavedProperties.SavedProperty<string>(SnapshotPropertyName, payload)]
                }
            });
        }

        internal static string? ReadFromModifiers(IReadOnlyList<SerializableModifier> modifiers)
        {
            var modId = ModelDb.Modifier<SsaPoolSnapshotModifier>().Id;
            for (var i = modifiers.Count - 1; i >= 0; i--)
            {
                var m = modifiers[i];
                if (m.Id != modId) continue;
                var val = m.Props?.strings?.FirstOrDefault(p => p.name == SnapshotPropertyName).value;
                if (!string.IsNullOrWhiteSpace(val)) return val;
            }
            return null;
        }

        internal static string[] ResolveCharacterIds(IEnumerable<ModelId?> charModelIds)
        {
            var list = new List<string>();
            foreach (var mid in charModelIds)
            {
                if (mid is null) continue;
                var ch = ModelDb.AllCharacters.FirstOrDefault(c => c.Id == mid);
                if (ch is not null && SsaRunManager.FindCharacterIdByType(ch.GetType()) is { } id)
                    list.Add(id);
            }
            return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal static int FoldRunSeed(ulong seed)
        {
            var folded = unchecked((int)(seed ^ (seed >> 32)));
            return folded == 0 ? 20261124 : folded;
        }

        internal static int DeterministicSeedFromString(string? seedText) =>
            FoldRunSeed(new RunRngSet(seedText ?? string.Empty).Seed);

        internal static void PrepareSavedRun(SerializableRun save, string source)
        {
            SsaRunManager.EnsureBuiltInsRegistered();
            var activeIds = ResolveCharacterIds(save.Players.Select(p => p.CharacterId));
            var snapshot = ReadFromModifiers(save.Modifiers);
            var hasGeneratedDeckCards = save.Players
                .SelectMany(p => p.Deck)
                .Any(c => SsaRunManager.IsGeneratedCardModelId(c.Id));

            if (string.IsNullOrWhiteSpace(snapshot) && !hasGeneratedDeckCards)
            {
                SsaRunManager.DeactivateAll();
                return;
            }

            if (!string.IsNullOrWhiteSpace(snapshot))
            {
                if (SsaRunManager.IsSnapshotCacheCurrent(snapshot))
                    return;

                var seedFallback = DeterministicSeedFromString(save.SerializableRng.Seed);
                var result = SsaRunManager.RestoreFromSnapshotPayload(snapshot, seedFallback, activeIds);
                if (result.Success)
                {
                    Log.Info($"[StaticSingleAnthony] Restored SSA snapshot ({source}): schema=v{result.SavedSchemaVersion}, cards={result.RestoredCards}, rejected={result.RejectedCards}.");
                    return;
                }
                Log.Warn($"[StaticSingleAnthony] SSA snapshot decode fallback ({source}): {result.Error}");
            }

            if (activeIds.Length > 0 && SsaModSettings.EnableRandomCards)
            {
                var seed = DeterministicSeedFromString(save.SerializableRng.Seed);
                SsaRunManager.ActivateForRun(seed, activeIds);
                Log.Info($"[StaticSingleAnthony] Activated fallback SSA pool from seed {seed} ({source}, pre-snapshot save).");
            }
            else
            {
                SsaRunManager.DeactivateAll();
            }
        }
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.ToSave))]
    internal static class RunManagerToSavePatch
    {
        [HarmonyPostfix]
        public static void Postfix(ref SerializableRun __result) =>
            SsaSnapshotPersistence.AttachToSave(__result);
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.CanonicalizeSave))]
    internal static class RunManagerCanonicalizeSavePatch
    {
        [HarmonyPostfix]
        public static void Postfix(SerializableRun save, SerializableRun __result)
        {
            if (!RunManager.Instance.IsInProgress)
            {
                SsaSnapshotPersistence.AttachToSave(__result);
                return;
            }

            // FromSerializable strips the carrier. A detached save must keep its own snapshot.
            var id = ModelDb.Modifier<SsaPoolSnapshotModifier>().Id;
            var carrier = save.Modifiers.LastOrDefault(modifier => modifier.Id == id);
            if (carrier != null)
                __result.Modifiers.Add(carrier);
        }
    }

    [HarmonyPatch(typeof(RunState), nameof(RunState.FromSerializable))]
    internal static class RunStateFromSerializablePatch
    {
        [HarmonyPrefix]
        public static void Prefix(SerializableRun save)
        {
            // Saved-run setup requires an empty RunManager. During play this is a detached
            // copy, e.g. FullMapPreview cloning a merchant player, and shares the live pool.
            if (!RunManager.Instance.IsInProgress)
                SsaSnapshotPersistence.PrepareSavedRun(save, "RunState.FromSerializable");
        }

        [HarmonyPostfix]
        public static void Postfix(RunState __result)
        {
            foreach (var card in __result.Players.SelectMany(p => p.Deck.Cards).OfType<SsaCardModel>())
                card.ResetCachedShellProperties();

            var filtered = __result.Modifiers.Where(m => m is not SsaPoolSnapshotModifier).ToArray();
            if (filtered.Length != __result.Modifiers.Count)
                AccessTools.Property(typeof(RunState), nameof(RunState.Modifiers))?.SetValue(__result, filtered);
        }
    }

    [HarmonyPatch]
    internal static class MultiplayerLoadLobbySnapshotPatch
    {
        private static IEnumerable<MethodBase> TargetMethods() =>
            typeof(LoadRunLobby).GetConstructors();

        private static void Postfix(LoadRunLobby __instance) =>
            SsaSnapshotPersistence.PrepareSavedRun(__instance.Run, "LoadRunLobby");
    }

    [HarmonyPatch(typeof(ClientRejoinResponseMessage), nameof(ClientRejoinResponseMessage.Deserialize))]
    internal static class MultiplayerRejoinSnapshotPatch
    {
        private static void Postfix(ref ClientRejoinResponseMessage __instance) =>
            SsaSnapshotPersistence.PrepareSavedRun(__instance.serializableRun, "ClientRejoinResponseMessage");
    }

    [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SaveRunHistory))]
    internal static class SaveRunHistoryCompactPatch
    {
        [HarmonyPrefix]
        public static void Prefix(RunHistory history)
        {
            if (!SsaRunManager.IsAnyRunActive) return;
            var usedIds = new HashSet<ModelId>();
            foreach (var c in history.Players.SelectMany(p => p.Deck))
            {
                if (c.Id is not null)
                    usedIds.Add(c.Id);
            }
            foreach (var mp in history.MapPointHistory.SelectMany(act => act).SelectMany(m => m.PlayerStats))
            {
                foreach (var c in mp.CardsGained)
                    if (c.Id is not null) usedIds.Add(c.Id);
                foreach (var ch in mp.CardChoices)
                    if (ch.Card.Id is not null) usedIds.Add(ch.Card.Id);
                foreach (var c in mp.CardsRemoved)
                    if (c.Id is not null) usedIds.Add(c.Id);
                foreach (var tr in mp.CardsTransformed)
                {
                    if (tr.OriginalCard.Id is not null) usedIds.Add(tr.OriginalCard.Id);
                    if (tr.FinalCard.Id is not null) usedIds.Add(tr.FinalCard.Id);
                }
                foreach (var enc in mp.CardsEnchanted)
                    if (enc.Card.Id is not null) usedIds.Add(enc.Card.Id);
                foreach (var id in mp.UpgradedCards) usedIds.Add(id);
                foreach (var id in mp.DowngradedCards) usedIds.Add(id);
                foreach (var id in mp.BoughtColorless) usedIds.Add(id);
                foreach (var id in mp.CompletedQuests) usedIds.Add(id);
            }

            var compact = SsaRunManager.ExportCompactHistoryPayload(usedIds);
            if (string.IsNullOrWhiteSpace(compact)) return;

            var modId = ModelDb.Modifier<SsaPoolSnapshotModifier>().Id;
            history.Modifiers.RemoveAll(m => m.Id == modId);
            history.Modifiers.Add(new SerializableModifier
            {
                Id = modId,
                Props = new SavedProperties
                {
                    strings = [new SavedProperties.SavedProperty<string>(nameof(SsaPoolSnapshotModifier.PoolSnapshot), compact)]
                }
            });
        }
    }

    internal static class SsaHistoryViewContext
    {
        [ThreadStatic] internal static int Depth;
        internal static SsaRunManager.RuntimePoolSnapshotState? SavedState;
    }

    internal static class SsaLibraryContext
    {
        [ThreadStatic] internal static int Depth;
    }

    [HarmonyPatch(typeof(NRunHistory), "DisplayRun")]
    internal static class RunHistoryDisplayPatch
    {
        [HarmonyPrefix]
        public static void Prefix(RunHistory history)
        {
            SsaHistoryViewContext.Depth++;
            SsaHistoryViewContext.SavedState ??= SsaRunManager.CaptureRuntimeState();
            var payload = SsaSnapshotPersistence.ReadFromModifiers(history.Modifiers);
            var chars = SsaSnapshotPersistence.ResolveCharacterIds(history.Players.Select(p => p.Character));
            var fallbackSeed = SsaSnapshotPersistence.DeterministicSeedFromString(history.Seed);

            if (string.IsNullOrWhiteSpace(payload))
            {
                if (RunHistoryContainsSsaCard(history) && chars.Length > 0)
                    SsaRunManager.ActivateForRun(fallbackSeed, chars, isHistoryView: true);
                else
                    SsaRunManager.DeactivateAll();
                return;
            }

            _ = SsaRunManager.RestoreFromSnapshotPayload(payload, fallbackSeed, chars, isHistoryView: true);
        }

        private static bool RunHistoryContainsSsaCard(RunHistory history)
        {
            if (history.Players.SelectMany(p => p.Deck).Any(c => SsaRunManager.IsGeneratedCardModelId(c.Id)))
                return true;
            foreach (var mp in history.MapPointHistory.SelectMany(act => act).SelectMany(m => m.PlayerStats))
            {
                if (mp.CardsGained.Any(c => SsaRunManager.IsGeneratedCardModelId(c.Id))
                    || mp.CardChoices.Any(ch => SsaRunManager.IsGeneratedCardModelId(ch.Card.Id))
                    || mp.CardsRemoved.Any(c => SsaRunManager.IsGeneratedCardModelId(c.Id))
                    || mp.CardsTransformed.Any(tr => SsaRunManager.IsGeneratedCardModelId(tr.OriginalCard.Id) || SsaRunManager.IsGeneratedCardModelId(tr.FinalCard.Id))
                    || mp.CardsEnchanted.Any(enc => SsaRunManager.IsGeneratedCardModelId(enc.Card.Id))
                    || mp.UpgradedCards.Any(SsaRunManager.IsGeneratedCardModelId)
                    || mp.DowngradedCards.Any(SsaRunManager.IsGeneratedCardModelId)
                    || mp.BoughtColorless.Any(SsaRunManager.IsGeneratedCardModelId)
                    || mp.CompletedQuests.Any(SsaRunManager.IsGeneratedCardModelId))
                {
                    return true;
                }
            }
            return false;
        }

        [HarmonyFinalizer]
        public static Exception? Finalizer(Exception? __exception)
        {
            SsaHistoryViewContext.Depth = Math.Max(0, SsaHistoryViewContext.Depth - 1);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(NRunHistory), "OnSubmenuHidden")]
    internal static class RunHistoryHidePatch
    {
        [HarmonyPostfix]
        public static void Postfix()
        {
            if (SsaHistoryViewContext.SavedState is { } saved)
                SsaRunManager.RestoreRuntimeState(saved);
            SsaHistoryViewContext.SavedState = null;
        }
    }

    [HarmonyPatch(typeof(NDeckHistory), nameof(NDeckHistory.LoadDeck))]
    internal static class DeckHistoryScopePatch
    {
        private static void Prefix() => SsaHistoryViewContext.Depth++;

        private static Exception? Finalizer(Exception? __exception)
        {
            SsaHistoryViewContext.Depth = Math.Max(0, SsaHistoryViewContext.Depth - 1);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(SaveUtil), nameof(SaveUtil.CardOrDeprecated))]
    internal static class HistoryCardOrDeprecatedPatch
    {
        private static bool Prefix(ModelId id, ref CardModel __result)
        {
            if (SsaHistoryViewContext.Depth <= 0 || !SsaRunManager.IsGeneratedCardModelId(id))
                return true;
            // If active slot holds the card, let ModelDb resolve it; otherwise keep safe.
            return true;
        }
    }

    [HarmonyPatch(typeof(CardCreationOptions), nameof(CardCreationOptions.GetPossibleCards))]
    internal static class CardCreationOptionsPossibleCardsPatch
    {
        private static readonly FieldInfo? CardPoolsField = AccessTools.Field(typeof(CardCreationOptions), "_cardPools");

        [HarmonyPrefix]
        public static void Prefix(CardCreationOptions __instance)
        {
            if (!SsaRunManager.IsAnyRunActive) return;
            if (CardPoolsField?.GetValue(__instance) is not List<CardPoolModel> pools) return;

            for (var i = 0; i < pools.Count; i++)
            {
                if (SsaRunManager.TryGetHostByOriginalPoolType(pools[i].GetType(), out var host) && host.IsActiveInRun)
                    pools[i] = host.PoolModel;
            }
        }
    }

    [HarmonyPatch(typeof(NCardLibrary), "_Ready")]
    internal static class CardLibraryPoolFilterPatch
    {
        private static readonly FieldInfo? PoolFiltersField = AccessTools.Field(typeof(NCardLibrary), "_poolFilters");
        private static readonly FieldInfo? CharacterFiltersField = AccessTools.Field(typeof(NCardLibrary), "_cardPoolFilters");

        [HarmonyPrefix]
        public static void Prefix() => SsaLibraryContext.Depth++;

        [HarmonyPostfix]
        public static void Postfix(NCardLibrary __instance) => BindCharacterFilters(__instance);

        internal static void BindCharacterFilters(NCardLibrary library)
        {
            if (PoolFiltersField?.GetValue(library) is not Dictionary<NCardPoolFilter, Func<CardModel, bool>> filters)
                return;
            var characterFilters = CharacterFiltersField?.GetValue(library) as Dictionary<CharacterModel, NCardPoolFilter>;
            foreach (var host in SsaRunManager.AllHosts)
            {
                var registration = host.Registration;
                var filter = registration.LibraryFilterResolver?.Invoke(library);
                if (filter is null && registration.CharacterType is { } type
                    && ModelDb.GetByIdOrNull<CharacterModel>(ModelDb.GetId(type)) is { } character
                    && characterFilters is not null)
                    characterFilters.TryGetValue(character, out filter);

                if (filter is null || !filters.ContainsKey(filter))
                    continue;

                var characterId = registration.Profile.CharacterId;
                var originalPoolType = registration.OriginalCardPoolType;
                filters[filter] = card => card is SsaCardModel generated
                    ? ShouldShowSsaInLibrary && generated.CharacterId == characterId
                    : card.Pool.GetType() == originalPoolType
                        && (!ShouldShowSsaInLibrary || IsStarterOrBasicCard(card));
            }
        }

        [HarmonyFinalizer]
        public static Exception? Finalizer(Exception? __exception)
        {
            SsaLibraryContext.Depth = Math.Max(0, SsaLibraryContext.Depth - 1);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(NCardLibrary), nameof(NCardLibrary.OnSubmenuOpened))]
    internal static class CardLibraryOpenPatch
    {
        [HarmonyPrefix]
        public static void Prefix()
        {
            SsaLibraryContext.Depth++;
            if (ShouldShowSsaInLibrary && !SsaRunManager.IsAnyRunActive)
            {
                SsaRunManager.InitializeDefaults();
                SsaRunManager.InstallAllDescriptions();
            }
        }

        [HarmonyFinalizer]
        public static Exception? Finalizer(Exception? __exception)
        {
            SsaLibraryContext.Depth = Math.Max(0, SsaLibraryContext.Depth - 1);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(NCardLibrary), "UpdateFilter")]
    internal static class CardLibraryUpdateFilterPatch
    {
        [HarmonyPrefix]
        public static void Prefix(NCardLibrary __instance)
        {
            SsaLibraryContext.Depth++;
            // External character mods may install filters after _Ready.
            CardLibraryPoolFilterPatch.BindCharacterFilters(__instance);
        }

        [HarmonyFinalizer]
        public static Exception? Finalizer(Exception? __exception)
        {
            SsaLibraryContext.Depth = Math.Max(0, SsaLibraryContext.Depth - 1);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(NCardLibraryGrid), nameof(NCardLibraryGrid._Ready))]
    internal static class CardLibraryGridReadyPatch
    {
        private static readonly FieldInfo? AllCardsField = AccessTools.Field(typeof(NCardLibraryGrid), "_allCards");

        [HarmonyPrefix]
        public static void Prefix()
        {
            SsaLibraryContext.Depth++;
            if (ShouldShowSsaInLibrary && !SsaRunManager.IsAnyRunActive)
                SsaRunManager.InitializeDefaults();
        }

        [HarmonyPostfix]
        public static void Postfix(NCardLibraryGrid __instance)
        {
            if (!ShouldShowSsaInLibrary)
                return;
            if (AllCardsField?.GetValue(__instance) is List<CardModel> cards)
            {
                cards.RemoveAll(c => c is not SsaCardModel
                    && !IsStarterOrBasicCard(c)
                    && SsaRunManager.TryGetHostByOriginalPoolType(c.Pool.GetType(), out _));

                var present = cards.Select(card => card.Id).ToHashSet();
                foreach (var host in SsaRunManager.AllHosts)
                {
                    foreach (var generated in host.CardModels)
                        if (present.Add(generated.Id))
                            cards.Add(generated);

                    if (host.Registration.CharacterType is { } type
                        && ModelDb.GetByIdOrNull<CharacterModel>(ModelDb.GetId(type)) is { } character)
                    {
                        foreach (var starter in character.StartingDeck)
                            if (present.Add(starter.Id))
                                cards.Add(starter);
                    }
                }
            }
        }

        [HarmonyFinalizer]
        public static Exception? Finalizer(Exception? __exception)
        {
            SsaLibraryContext.Depth = Math.Max(0, SsaLibraryContext.Depth - 1);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(NCardLibraryGrid), nameof(NCardLibraryGrid.RefreshVisibility))]
    internal static class CardLibraryVisibilityPatch
    {
        private static readonly FieldInfo? UnlockedCardsField = AccessTools.Field(typeof(NCardLibraryGrid), "_unlockedCards");
        private static readonly FieldInfo? SeenCardsField = AccessTools.Field(typeof(NCardLibraryGrid), "_seenCards");

        [HarmonyPrefix]
        public static void Prefix() => SsaLibraryContext.Depth++;

        [HarmonyPostfix]
        public static void Postfix(NCardLibraryGrid __instance)
        {
            if (!ShouldShowSsaInLibrary)
                return;
            var visibleIds = ModelDb.AllCards
                .Where(c => c is SsaCardModel || IsStarterOrBasicCard(c))
                .Select(c => c.Id)
                .ToList();
            if (visibleIds.Count == 0) return;

            if (UnlockedCardsField?.GetValue(__instance) is HashSet<ModelId> unlocked)
            {
                foreach (var id in visibleIds) unlocked.Add(id);
            }
            if (SeenCardsField?.GetValue(__instance) is HashSet<ModelId> seen)
            {
                foreach (var id in visibleIds) seen.Add(id);
            }
        }

        [HarmonyFinalizer]
        public static Exception? Finalizer(Exception? __exception)
        {
            SsaLibraryContext.Depth = Math.Max(0, SsaLibraryContext.Depth - 1);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(NCardLibrary), "ShowCardDetail")]
    internal static class CardLibraryShowDetailPatch
    {
        private static readonly FieldInfo? GridField = AccessTools.Field(typeof(NCardLibrary), "_grid");
        private static readonly FieldInfo? LastHoveredField = AccessTools.Field(typeof(NCardLibrary), "_lastHoveredControl");
        private static readonly FieldInfo? ViewUpgradesField = AccessTools.Field(typeof(NCardLibrary), "_viewUpgrades");

        [HarmonyPrefix]
        public static bool Prefix(NCardLibrary __instance, NCardHolder holder)
        {
            if (!ShouldShowSsaInLibrary || holder?.CardModel is not SsaCardModel)
                return true;

            var discovered = SaveManager.Instance.Progress.DiscoveredCards;
            if (discovered.Contains(holder.CardModel.Id))
                return true;

            if (GridField?.GetValue(__instance) is not NCardLibraryGrid grid)
                return true;

            var list = grid.VisibleCards
                .Where(c => c is SsaCardModel || discovered.Contains(c.Id))
                .ToList();
            var idx = list.IndexOf(holder.CardModel);
            if (idx < 0)
                return true;

            LastHoveredField?.SetValue(__instance, holder);
            var viewUpgrades = (ViewUpgradesField?.GetValue(__instance) as NLibraryStatTickbox)?.IsTicked ?? false;
            NGame.Instance?.GetInspectCardScreen().Open(list, idx, viewUpgrades);
            return false;
        }
    }

    [HarmonyPatch(typeof(PowerModel), nameof(PowerModel.PackedIconPath), MethodType.Getter)]
    internal static class PowerPackedIconPathPatch
    {
        [HarmonyPostfix]
        public static void Postfix(PowerModel __instance, ref string __result)
        {
            if (__instance is SsaEventPower sep)
                __result = sep.ResolveIconTemplate().PackedIconPath;
        }
    }

    [HarmonyPatch(typeof(PowerModel), nameof(PowerModel.IconPath), MethodType.Getter)]
    internal static class PowerIconPathPatch
    {
        [HarmonyPostfix]
        public static void Postfix(PowerModel __instance, ref string __result)
        {
            if (__instance is SsaEventPower sep)
                __result = sep.ResolveIconTemplate().IconPath;
        }
    }

    [HarmonyPatch(typeof(PowerModel), nameof(PowerModel.ResolvedBigIconPath), MethodType.Getter)]
    internal static class PowerResolvedBigIconPathPatch
    {
        [HarmonyPostfix]
        public static void Postfix(PowerModel __instance, ref string __result)
        {
            if (__instance is SsaEventPower sep)
                __result = sep.ResolveIconTemplate().ResolvedBigIconPath;
        }
    }

    [HarmonyPatch(typeof(NPower), "Reload")]
    internal static class NPowerReloadPatch
    {
        private static readonly FieldInfo? ModelField = AccessTools.Field(typeof(NPower), "_model");
        private static readonly FieldInfo? IconField = AccessTools.Field(typeof(NPower), "_icon");
        private static readonly FieldInfo? FlashField = AccessTools.Field(typeof(NPower), "_powerFlash");

        [HarmonyPostfix]
        public static void Postfix(NPower __instance)
        {
            if (ModelField?.GetValue(__instance) is SsaEventPower sep)
            {
                var template = sep.ResolveIconTemplate();
                if (IconField?.GetValue(__instance) is TextureRect icon)
                    icon.Texture = template.Icon;
                if (FlashField?.GetValue(__instance) is CpuParticles2D flash)
                    flash.Texture = template.BigIcon;
            }
        }
    }
}
