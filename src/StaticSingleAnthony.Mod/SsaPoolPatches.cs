using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.Core.Runs;

namespace StaticSingleAnthony.Mod;

/// <summary>
/// Harmony patches wiring StaticSingleAnthony into STS2 model registration,
/// Ironclad starting deck / card pool, run lifecycle, card library filter, and SsaEventPower icon fallback.
/// </summary>
internal static class SsaPoolPatches
{
    [HarmonyPatch(typeof(ModelDb), nameof(ModelDb.InitIds))]
    internal static class ModelDbInitIdsPatch
    {
        private static readonly FieldInfo? AllCardPoolsField = AccessTools.Field(typeof(ModelDb), "_allCardPools");
        private static readonly FieldInfo? AllCardsField = AccessTools.Field(typeof(ModelDb), "_allCards");

        [HarmonyPostfix]
        public static void Postfix()
        {
            // Keep Ironclad.CardPool pointing at vanilla IroncladCardPool during ModelDb boot
            // so IroncladCardPool enters AllCharacterCardPools/AllCardPools and caches AllCardIds.
            SsaRunManager.SetActive(false);

            var vanillaPool = ModelDb.CardPool<IroncladCardPool>();
            _ = vanillaPool.AllCardIds;

            var ssaPool = ModelDb.CardPool<SsaIroncladCardPool>();
            var pools = ModelDb.AllCardPools.ToList();
            if (!pools.Contains(ssaPool))
            {
                pools.Add(ssaPool);
                AllCardPoolsField?.SetValue(null, pools);
            }
            _ = ssaPool.AllCardIds;

            var merged = ModelDb.AllCards.ToList();
            var seenIds = merged.Select(c => c.Id).ToHashSet();
            foreach (var t in SsaCardRegistry.IroncladTypes)
            {
                var id = ModelDb.GetId(t);
                var card = ModelDb.GetById<CardModel>(id);
                if (seenIds.Add(card.Id))
                    merged.Add(card);
            }
            AllCardsField?.SetValue(null, merged);

            SsaRunManager.InitializeDefaults();
            SsaRunManager.InstallAllDescriptions();
        }
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpNewSingleplayer))]
    internal static class RunManagerSetUpPatch
    {
        [HarmonyPrefix]
        public static void Prefix(RunState state)
        {
            if (state.Players.Any(p => p.Character is Ironclad))
            {
                var seed = unchecked((int)(state.Rng.Seed ^ (state.Rng.Seed >> 32)));
                if (seed == 0) seed = 20261124;
                SsaRunManager.ActivateForRun(seed);
                foreach (var card in state.Players.SelectMany(p => p.Deck.Cards).OfType<SsaCardModel>())
                    card.ResetCachedShellProperties();
            }
            else
            {
                SsaRunManager.SetActive(false);
            }
        }
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.CleanUp))]
    internal static class RunManagerCleanUpPatch
    {
        [HarmonyPostfix]
        public static void Postfix() => SsaRunManager.SetActive(false);
    }

    [HarmonyPatch(typeof(Ironclad), nameof(Ironclad.CardPool), MethodType.Getter)]
    internal static class IroncladCardPoolPatch
    {
        [HarmonyPostfix]
        public static void Postfix(ref CardPoolModel __result)
        {
            if (!SsaRunManager.IsIroncladRunActive) return;
            __result = ModelDb.CardPool<SsaIroncladCardPool>();
        }
    }

    [HarmonyPatch(typeof(Ironclad), nameof(Ironclad.StartingDeck), MethodType.Getter)]
    internal static class IroncladStartingDeckPatch
    {
        [HarmonyPostfix]
        public static void Postfix(ref IEnumerable<CardModel> __result)
        {
            SsaRunManager.InitializeDefaults();
            var deck = new List<CardModel>(10)
            {
                ModelDb.Card<StrikeIronclad>(),
                ModelDb.Card<StrikeIronclad>(),
                ModelDb.Card<StrikeIronclad>(),
                ModelDb.Card<DefendIronclad>(),
                ModelDb.Card<DefendIronclad>(),
                ModelDb.Card<DefendIronclad>()
            };

            // Give the player 4 varied starter SSA cards (Attack + Skill across slots 0..3)
            var slotIndices = new[] { 0, 2, 1, 3 };
            foreach (var idx in slotIndices)
            {
                var t = SsaCardRegistry.IroncladTypes[idx];
                deck.Add(ModelDb.GetById<CardModel>(ModelDb.GetId(t)));
            }

            __result = deck;
        }
    }

    [HarmonyPatch(typeof(CardCreationOptions), nameof(CardCreationOptions.GetPossibleCards))]
    internal static class CardCreationOptionsPossibleCardsPatch
    {
        private static readonly FieldInfo? CardPoolsField = AccessTools.Field(typeof(CardCreationOptions), "_cardPools");

        [HarmonyPrefix]
        public static void Prefix(CardCreationOptions __instance)
        {
            if (!SsaRunManager.IsIroncladRunActive) return;
            if (CardPoolsField?.GetValue(__instance) is not List<CardPoolModel> pools) return;

            var ssaPool = ModelDb.CardPool<SsaIroncladCardPool>();
            for (var i = 0; i < pools.Count; i++)
            {
                if (pools[i] is IroncladCardPool)
                    pools[i] = ssaPool;
            }
        }
    }

    [HarmonyPatch(typeof(NCardLibrary), "_Ready")]
    internal static class CardLibraryPoolFilterPatch
    {
        private static readonly FieldInfo? PoolFiltersField = AccessTools.Field(typeof(NCardLibrary), "_poolFilters");
        private static readonly FieldInfo? IroncladFilterField = AccessTools.Field(typeof(NCardLibrary), "_ironcladFilter");

        [HarmonyPostfix]
        public static void Postfix(NCardLibrary __instance)
        {
            if (PoolFiltersField?.GetValue(__instance) is Dictionary<NCardPoolFilter, Func<CardModel, bool>> filters
                && IroncladFilterField?.GetValue(__instance) is NCardPoolFilter ironcladFilter
                && filters.ContainsKey(ironcladFilter))
            {
                filters[ironcladFilter] = c => c.Pool is IroncladCardPool || c.Pool is SsaIroncladCardPool;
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
