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

        var cardPoolGetter = AccessTools.PropertyGetter(characterType, nameof(CharacterModel.CardPool));
        var startingDeckGetter = AccessTools.PropertyGetter(characterType, nameof(CharacterModel.StartingDeck));
        if (cardPoolGetter is not null)
        {
            _harmony.Patch(cardPoolGetter,
                postfix: new HarmonyMethod(typeof(SsaPoolPatches), nameof(DynamicCharacterCardPoolPostfix)));
        }
        if (startingDeckGetter is not null)
        {
            _harmony.Patch(startingDeckGetter,
                postfix: new HarmonyMethod(typeof(SsaPoolPatches), nameof(DynamicCharacterStartingDeckPostfix)));
        }
        Log.Info($"[StaticSingleAnthony] Wired character pool/deck hooks for '{characterType.Name}'.");
    }

    private static void DynamicCharacterCardPoolPostfix(CharacterModel __instance, ref CardPoolModel __result)
    {
        if (!SsaRunManager.TryGetHostByCharacterType(__instance.GetType(), out var host) || !host.IsActiveInRun)
            return;
        __result = host.PoolModel;
    }

    private static void DynamicCharacterStartingDeckPostfix(CharacterModel __instance, ref IEnumerable<CardModel> __result)
    {
        if (!SsaRunManager.TryGetHostByCharacterType(__instance.GetType(), out var host))
            return;

        SsaRunManager.InitializeDefaults();
        if (host.Registration.StartingDeckBuilder is { } customBuilder)
        {
            __result = customBuilder(__instance, host.CardModels);
            return;
        }

        var original = __result?.ToList() ?? [];
        var strikes = original.Where(c => c.Tags.Contains(CardTag.Strike)).Take(3).ToList();
        var defends = original.Where(c => c.Tags.Contains(CardTag.Defend)).Take(3).ToList();
        var deck = new List<CardModel>(10);
        deck.AddRange(strikes);
        deck.AddRange(defends);

        var ssaCards = host.CardModels;
        foreach (var idx in new[] { 0, 2, 1, 3 })
        {
            if (idx < ssaCards.Count)
                deck.Add(ssaCards[idx]);
        }

        __result = deck;
    }

    [HarmonyPatch(typeof(ModelDb), nameof(ModelDb.InitIds))]
    internal static class ModelDbInitIdsPatch
    {
        private static readonly FieldInfo? AllCardPoolsField = AccessTools.Field(typeof(ModelDb), "_allCardPools");
        private static readonly FieldInfo? AllCardsField = AccessTools.Field(typeof(ModelDb), "_allCards");

        [HarmonyPostfix]
        public static void Postfix()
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
        var activeIds = state.Players
            .Select(p => SsaRunManager.FindCharacterIdByType(p.Character.GetType()))
            .Where(id => id is not null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (activeIds.Length > 0)
        {
            var seed = unchecked((int)(state.Rng.Seed ^ (state.Rng.Seed >> 32)));
            if (seed == 0) seed = 20261124;
            SsaRunManager.ActivateForRun(seed, activeIds);
            foreach (var card in state.Players.SelectMany(p => p.Deck.Cards).OfType<SsaCardModel>())
                card.ResetCachedShellProperties();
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

        internal static int DeterministicSeedFromString(string? seedText)
        {
            if (int.TryParse(seedText, out var parsed) && parsed != 0)
                return parsed;
            unchecked
            {
                uint hash = 2166136261u;
                foreach (var ch in seedText ?? string.Empty)
                {
                    hash ^= ch;
                    hash *= 16777619u;
                }
                var val = (int)hash;
                return val == 0 ? 20261124 : val;
            }
        }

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

            if (activeIds.Length > 0)
            {
                var seed = DeterministicSeedFromString(save.SerializableRng.Seed);
                SsaRunManager.ActivateForRun(seed, activeIds);
                Log.Info($"[StaticSingleAnthony] Activated fallback SSA pool from seed {seed} ({source}, pre-snapshot save).");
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
        public static void Postfix(ref SerializableRun __result) =>
            SsaSnapshotPersistence.AttachToSave(__result);
    }

    [HarmonyPatch(typeof(RunState), nameof(RunState.FromSerializable))]
    internal static class RunStateFromSerializablePatch
    {
        [HarmonyPrefix]
        public static void Prefix(SerializableRun save) =>
            SsaSnapshotPersistence.PrepareSavedRun(save, "RunState.FromSerializable");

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
            var deckIds = history.Players
                .SelectMany(p => p.Deck)
                .Select(c => c.Id)
                .Where(id => id is not null)
                .Cast<ModelId>()
                .Distinct()
                .ToArray();
            var compact = SsaRunManager.ExportCompactHistoryPayload(deckIds);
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

    [HarmonyPatch(typeof(NRunHistory), "DisplayRun")]
    internal static class RunHistoryDisplayPatch
    {
        [HarmonyPrefix]
        public static void Prefix(RunHistory history)
        {
            SsaHistoryViewContext.SavedState ??= SsaRunManager.CaptureRuntimeState();
            var payload = SsaSnapshotPersistence.ReadFromModifiers(history.Modifiers);
            if (string.IsNullOrWhiteSpace(payload)) return;

            var chars = SsaSnapshotPersistence.ResolveCharacterIds(history.Players.Select(p => p.Character));
            var fallbackSeed = SsaSnapshotPersistence.DeterministicSeedFromString(history.Seed);
            _ = SsaRunManager.RestoreFromSnapshotPayload(payload, fallbackSeed, chars, isHistoryView: true);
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

        [HarmonyPostfix]
        public static void Postfix(NCardLibrary __instance)
        {
            if (PoolFiltersField?.GetValue(__instance) is not Dictionary<NCardPoolFilter, Func<CardModel, bool>> filters)
                return;

            foreach (var host in SsaRunManager.AllHosts)
            {
                var filterCtrl = host.Registration.LibraryFilterResolver?.Invoke(__instance);
                if (filterCtrl is null || !filters.ContainsKey(filterCtrl))
                    continue;
                var origType = host.Registration.OriginalCardPoolType;
                var ssaType = host.SsaPoolType;
                filters[filterCtrl] = c => c.Pool.GetType() == origType || c.Pool.GetType() == ssaType;
            }
        }
    }

    [HarmonyPatch(typeof(NCardLibraryGrid), nameof(NCardLibraryGrid.RefreshVisibility))]
    internal static class CardLibraryVisibilityPatch
    {
        private static readonly FieldInfo? UnlockedCardsField = AccessTools.Field(typeof(NCardLibraryGrid), "_unlockedCards");
        private static readonly FieldInfo? SeenCardsField = AccessTools.Field(typeof(NCardLibraryGrid), "_seenCards");

        [HarmonyPostfix]
        public static void Postfix(NCardLibraryGrid __instance)
        {
            var ssaIds = ModelDb.AllCards.OfType<SsaCardModel>().Select(c => c.Id).ToList();
            if (ssaIds.Count == 0) return;

            if (UnlockedCardsField?.GetValue(__instance) is HashSet<ModelId> unlocked)
            {
                foreach (var id in ssaIds) unlocked.Add(id);
            }
            if (SeenCardsField?.GetValue(__instance) is HashSet<ModelId> seen)
            {
                foreach (var id in ssaIds) seen.Add(id);
            }
        }
    }

    [HarmonyPatch(typeof(PowerModel), nameof(PowerModel.PackedIconPath), MethodType.Getter)]
    internal static class PowerPackedIconPathPatch
    {
        [HarmonyPostfix]
        public static void Postfix(PowerModel __instance, ref string __result)
        {
            if (__instance is SsaEventPower)
                __result = ModelDb.Power<StrengthPower>().PackedIconPath;
        }
    }

    [HarmonyPatch(typeof(PowerModel), nameof(PowerModel.IconPath), MethodType.Getter)]
    internal static class PowerIconPathPatch
    {
        [HarmonyPostfix]
        public static void Postfix(PowerModel __instance, ref string __result)
        {
            if (__instance is SsaEventPower)
                __result = ModelDb.Power<StrengthPower>().IconPath;
        }
    }

    [HarmonyPatch(typeof(NPower), "Reload")]
    internal static class NPowerReloadPatch
    {
        private static readonly FieldInfo? ModelField = AccessTools.Field(typeof(NPower), "_model");
        private static readonly FieldInfo? IconField = AccessTools.Field(typeof(NPower), "_icon");

        [HarmonyPostfix]
        public static void Postfix(NPower __instance)
        {
            if (ModelField?.GetValue(__instance) is SsaEventPower
                && IconField?.GetValue(__instance) is TextureRect icon)
            {
                icon.Texture ??= ModelDb.Power<StrengthPower>().Icon;
            }
        }
    }
}
