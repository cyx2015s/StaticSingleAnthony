using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.Core.Runs;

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
