using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using StaticSingleAnthony.Runtime;

internal static class MultiplayerCatalogTests
{
    public static void Run(Action<bool, string> assert)
    {
        var registry = SsaExtensionRegistry.CreateWithBuiltIns();
        var printer = new SsaPrettyPrinter(registry);
        var interpreter = new SsaInterpreter(registry);
        SsaCard Card(string id, int level = 0)
        {
            if (VanillaCatalogRegistry.TryGetByCardId(id, out var entry)
                && VanillaCatalogRegistry.TryGetAtUpgradeLevel(entry.Card, level, out var card))
                return card;
            throw new InvalidOperationException($"Missing catalog definition for {id} at upgrade level {level}.");
        }

        var shivs = printer.RenderEnglish(Card("BladeSymphony"));
        assert(shivs.Contains("each player add 2 Shivs into their Hand", StringComparison.Ordinal),
            $"Each player's Shivs must enter that player's own Hand. Got {shivs}");
        var joys = printer.RenderEnglish(Card("SelfDeprecate", 1));
        assert(joys.Contains("your Hand", StringComparison.Ordinal) && joys.Contains("their Hand", StringComparison.Ordinal),
            $"Sadness and Joy go to different recipients. Got {joys}");
        var cacophony = printer.RenderEnglish(Card("Cacophony", 1));
        assert(cacophony.Contains("33 cards drawn across the party", StringComparison.Ordinal)
            && cacophony.Contains("99 damage", StringComparison.Ordinal),
            $"Cacophony+ counts draws across all players towards one threshold. Got {cacophony}");

        var combat = new MockCombatState();
        combat.Player.Resources["energy"] = 10;
        var enemy = new MockActor("Target", 100, 100) { AttackHitsFromOtherPlayersThisTurn = 3, AttackHitsReceivedThisTurn = 1 };
        combat.Enemies.Add(enemy);
        interpreter.PlayCard(combat, new MockCardInstance(Card("GangUp", 1)), enemy);
        assert(enemy.Hp == 74, "Gang Up+ must deal 5 + 7 per allied hit against the selected enemy this turn.");
        var ally = new MockActor("Ally", 50, 50) { Block = 12 };
        combat.Player.Actor.Block = 3;
        interpreter.PlayCard(combat, new MockCardInstance(Card("Mimic")), ally);
        assert(combat.Player.Actor.Block == 15 && ally.Block == 12, "Mimic must read the ally's Block and grant it to the caster.");
        interpreter.FireTurnStart(combat);
        assert(combat.GetCounter("party_cards_exhausted_this_combat") == 1 && combat.CardsExhaustedThisTurn == 0,
            "Midnight's total must include cards Exhausted on previous turns.");

        // Ki Verse and Ki Verse+ contribute one and two charges to the same effect.
        // A charge must survive a turn boundary and disappear after the third qualifying play.
        var state = new MockCombatState();
        var target = new MockActor("Target", 300, 300);
        var otherEnemy = new MockActor("Other", 100, 100);
        state.Enemies.Add(otherEnemy);
        state.Enemies.Add(target);
        state.Player.Resources["energy"] = 10;
        interpreter.PlayCard(state, new MockCardInstance(Card("KiVerse")));
        interpreter.PlayCard(state, new MockCardInstance(Card("KiVerse", 1)));
        var verseText = printer.RenderEnglish(Card("KiVerse", 1));
        assert(verseText.Contains("next 2", StringComparison.Ordinal) && !verseText.Contains("each turn", StringComparison.Ordinal),
            $"Ki Verse charges must span turns. Got {verseText}");
        for (int i = 0; i < 4; i++)
        {
            interpreter.FireTurnEnd(state);
            interpreter.FireTurnStart(state);
            state.Player.Resources["energy"] = 10;
            var hp = target.Hp;
            interpreter.PlayCard(state, new MockCardInstance(Card("WahCho")), target);
            assert(hp - target.Hp == (i < 3 ? 6 : 3) && otherEnemy.Hp == 100,
                $"Qualifying play {i + 1} must spend at most one Ki Verse charge. Damage was {hp - target.Hp}.");
        }
        assert(state.Listeners.Count == 0, "The depleted Ki Verse effect must be removed.");
    }
}
