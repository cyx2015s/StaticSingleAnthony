using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;

internal static class SupplementalCatalogTests
{
    internal static void Run(SsaExtensionRegistry registry, Action<bool, string> assert)
    {
        var extras = VanillaCatalogRegistry.AllEntries.Where(entry => !entry.IsSynthesisReference).ToArray();
        var corpus = registry.AllReferenceCards.Select(card => card.Shell.Id).ToHashSet(StringComparer.Ordinal);
        assert(extras.Length == 43 && corpus.SetEquals(VanillaCatalogRegistry.SynthesisEntries.Select(e => e.Card.Shell.Id))
            && extras.All(entry => !corpus.Contains(entry.Card.Shell.Id)), "Multiplayer-only rewards must stay outside every built-in synthesis corpus.");
        var covered = VanillaCatalogRegistry.AllEntries;
        var characterCards = covered.Where(entry => entry.CharacterId != "colorless").ToArray();
        assert(characterCards.Count(e => e.Card.Shell.Rarity == CardRarity.Basic) == 22
            && characterCards.Count(e => e.Card.Shell.Rarity is CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare) == 511
            && characterCards.Count(e => e.Card.Shell.Rarity == CardRarity.Ancient) == 12
            && covered.Count(e => e.CharacterId == "colorless") == 66,
            "The encyclopedia must cover all character starters, reward and Ancient cards, and the shop colorless pool.");
        assert(VanillaCatalogRegistry.RewardAndStarterEntries.ToHashSet().SetEquals(covered.Where(e => e.Card.Shell.Rarity != CardRarity.Ancient))
            && extras.Count(e => e.CharacterId == "colorless") == 12,
            "The reward and starter subset includes multiplayer rewards from both character and shop pools.");
        assert(covered.All(e => e.MaxUpgradeLevel == 1 && VanillaCatalogRegistry.TryGetReviewedUpgrade(e.Card, out _))
            && !VanillaCatalogRegistry.TryGetByModelEntry("ASCENDERS_BANE", out _),
            "Every encyclopedia entry must have its reviewed upgrade. Ascension curses belong to a separate pool.");
        assert(!registry.GetAllowedCustomOps(null).Any(op => op.Key.StartsWith("native_reference:", StringComparison.Ordinal)),
            "Multiplayer reference effects must stay outside synthesis in FreeChaos too.");

        var allCards = VanillaCatalogRegistry.AllEntries.Select(e => e.Card).ToArray();
        var adapter = new SsaExtensionRegistry();
        adapter.RegisterReferenceCatalog("all_native", allCards);
        assert(adapter.AllReferenceCards.Count == 568, "Registering the full catalog must keep reference-only frames out of the corpus.");
        var bank = SsaCorpusClauseBank.BuildFrom(extras.Select(e => e.Card), registry);
        assert(bank.BodyClauses.Count == 0, "Reference-only frames must not contribute reusable combat effects.");

        var printer = new SsaPrettyPrinter(registry);
        foreach (var entry in extras)
        {
            var card = entry.Card;
            var hasUpgrade = VanillaCatalogRegistry.TryGetReviewedUpgrade(card, out var plus);
            assert(hasUpgrade == (entry.MaxUpgradeLevel > 0)
                && !VanillaCatalogRegistry.TryGetAtUpgradeLevel(card, -1, out _)
                && !VanillaCatalogRegistry.TryGetAtUpgradeLevel(card, entry.MaxUpgradeLevel + 1, out _),
                $"Upgrade boundaries for {card.Shell.Id} must match the native frame.");
            foreach (var stage in hasUpgrade ? new[] { card, plus } : [card])
            {
                var restored = SsaIrSerializer.DeserializeCard(SsaIrSerializer.SerializeCard(stage));
                var issues = registry.ValidateReferenceCards(entry.CharacterId, [restored]);
                assert(issues.IsValid, issues.FormatReport(stage.Shell.Id));
                foreach (var chinese in new[] { true, false })
                {
                    var text = SsaCardDescriptionFormatter.FormatForSts2(restored, printer, registry, chinese,
                        includeBuiltInKeywords: true, formatEnergyIcons: false);
                    assert(text.Length > 0 && !text.Contains("{body}", StringComparison.Ordinal) && !text.Contains("{0}", StringComparison.Ordinal)
                        && !System.Text.RegularExpressions.Regex.IsMatch(text, @"%[a-z_]"), $"Unresolved description for {card.Shell.Id}: {text}");
                }
            }
        }
    }
}
