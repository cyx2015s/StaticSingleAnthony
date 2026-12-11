using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using StaticSingleAnthony.Runtime;

internal static class IroncladSilentCatalogTests
{
    public static void Run(SsaExtensionRegistry registry, Action<bool, string> assert)
    {
        var interpreter = new SsaInterpreter(registry);
        foreach (var upgraded in new[] { false, true })
        {
            var ironclad = IroncladCatalog.BuildAll(upgraded).ToDictionary(card => card.Shell.Id);
            var silent = SilentCatalog.BuildAll(upgraded).ToDictionary(card => card.Shell.Id);
            var strike = IroncladCatalog.BuildAll().Single(card => card.Shell.Id == "Ironclad/StrikeIronclad");
            var strikeA = new MockCardInstance(strike, ZoneId.Draw);
            var strikeB = new MockCardInstance(strike, ZoneId.Discard);

            var cascade = new MockCombatState();
            var enemy = new MockActor("Enemy", 100, 100);
            cascade.Enemies.Add(enemy);
            cascade.Player.Resources["energy"] = 1;
            interpreter.AddCardToZone(cascade, strikeA, ZoneId.Draw);
            interpreter.AddCardToZone(cascade, strikeB, ZoneId.Discard);
            interpreter.PlayCard(cascade, new MockCardInstance(ironclad["Ironclad/Cascade"]));
            assert(enemy.Hp == (upgraded ? 88 : 94) && cascade.CardsDrawnThisTurn == 0,
                "Cascade must autoplay X or X+1 cards across a reshuffle without drawing them.");

            var dodge = new MockCombatState();
            dodge.Player.Actor.Powers["dexterity"] = 3;
            interpreter.PlayCard(dodge, new MockCardInstance(silent["Silent/DodgeAndRoll"]));
            var block = upgraded ? 9 : 7;
            assert(dodge.Player.Actor.Block == block && dodge.Player.Actor.Powers["block_next_turn"] == block,
                "Dodge and Roll must carry the actual Block gained, including Dexterity, into next turn.");

            var malaise = new MockCombatState();
            var target = new MockActor("Enemy", 100, 100);
            malaise.Enemies.Add(target);
            malaise.Player.Resources["energy"] = 0;
            interpreter.PlayCard(malaise, new MockCardInstance(silent["Silent/Malaise"]), target);
            assert(target.Powers.GetValueOrDefault("strength") == (upgraded ? -1 : 0)
                   && target.Powers.GetValueOrDefault("weak") == (upgraded ? 1 : 0),
                "Malaise+ must apply one stack of each effect even when zero energy is spent.");

            var expertise = new MockCombatState();
            for (var i = 0; i < 4; i++)
                interpreter.AddCardToZone(expertise, new MockCardInstance(strike), ZoneId.Draw);
            interpreter.PlayCard(expertise, new MockCardInstance(silent["Silent/Expertise"]));
            assert(expertise.Player.Hand.Count == (upgraded ? 3 : 2),
                "Expertise must draw its base or upgraded card count before retaining the hand.");
        }

        var cards = IroncladCatalog.BuildAll().ToDictionary(card => card.Shell.Id);
        var stampede = cards["Ironclad/Stampede"];
        var hellraiser = cards["Ironclad/Hellraiser"];
        var printer = new SsaPrettyPrinter(registry);
        foreach (var power in new[] { stampede, hellraiser })
            assert(printer.RenderEnglish(power).Contains("against a random enemy", StringComparison.Ordinal)
                && printer.RenderChinese(power).Contains("随机敌人", StringComparison.Ordinal),
                $"{power.Shell.Id} must state its automatic play's target in both languages.");

        var lateEntry = new MockCombatState();
        lateEntry.Player.Resources["energy"] = 5;
        var lateEnemy = new MockActor("Target", 200, 200);
        lateEntry.Enemies.Add(lateEnemy);
        for (var i = 0; i < 2; i++)
            interpreter.PlayCard(lateEntry, new MockCardInstance(cards["Ironclad/StrikeIronclad"]), lateEnemy);
        var lateStomp = new MockCardInstance(cards["Ironclad/Stomp"]);
        interpreter.AddCardToZone(lateEntry, lateStomp, ZoneId.Hand);
        assert(interpreter.GetDynamicEnergyCost(lateEntry, lateStomp) == 1,
            "Stomp entering the hand after two Attacks must immediately cost 1 Energy.");
        interpreter.FireTurnEnd(lateEntry);
        interpreter.FireTurnStart(lateEntry);
        assert(interpreter.GetDynamicEnergyCost(lateEntry, lateStomp) == 3, "Stomp's discount must expire on the next turn.");

        var drawn = new MockCombatState();
        drawn.Player.Resources["energy"] = 3;
        var targets = new[] { new MockActor("Left", 200, 200), new MockActor("Right", 200, 200) };
        drawn.Enemies.AddRange(targets);
        interpreter.PlayCard(drawn, new MockCardInstance(hellraiser));
        for (var i = 0; i < 10; i++)
            interpreter.AddCardToZone(drawn, new MockCardInstance(cards["Ironclad/StrikeIronclad"]), ZoneId.Draw);
        interpreter.DrawStartingHand(drawn, 10);
        assert(targets.All(enemy => enemy.Hp < 200) && targets.Sum(enemy => enemy.Hp) == 340,
            "Hellraiser must distribute drawn Strikes among living enemies through the combat RNG.");

        var herd = new MockCombatState();
        herd.Player.Resources["energy"] = 3;
        var left = new MockActor("Left", 60, 60);
        var right = new MockActor("Right", 60, 60);
        herd.Enemies.AddRange([left, right]);
        var blockedAttack = cards["Ironclad/StrikeIronclad"];
        blockedAttack = blockedAttack with { Shell = blockedAttack.Shell with { Keywords = [CardKeyword.Unplayable] } };
        var unplayable = new MockCardInstance(blockedAttack);
        interpreter.AddCardToZone(herd, unplayable, ZoneId.Hand);
        interpreter.AddCardToZone(herd, new MockCardInstance(cards["Ironclad/Stomp"]), ZoneId.Hand);
        interpreter.PlayCard(herd, new MockCardInstance(stampede));
        interpreter.FireTurnEnd(herd);
        assert(left.Hp == 48 && right.Hp == 48 && unplayable.CurrentZone == ZoneId.Hand,
            "Stampede must exclude Unplayable Attacks and leave an all-enemy Attack's native targeting intact.");

        var havoc = new MockCombatState();
        var victim = new MockActor("Enemy", 100, 100);
        havoc.Enemies.Add(victim);
        var alreadyExhausts = new MockCardInstance(cards["Ironclad/Tremble"]);
        interpreter.AddCardToZone(havoc, alreadyExhausts, ZoneId.Discard);
        interpreter.PlayCard(havoc, new MockCardInstance(cards["Ironclad/Havoc"]));
        assert(havoc.Player.Exhaust.SequenceEqual([alreadyExhausts]) && havoc.CardsExhaustedThisTurn == 1
               && victim.Powers.GetValueOrDefault("vulnerable") == 3,
            "Havoc must retrieve its card from a reshuffle and exhaust it exactly once.");

        var multipliers = new MockCombatState();
        multipliers.Player.Resources["energy"] = 10;
        var weakAndVulnerable = new MockActor("Enemy", 100, 100);
        multipliers.Enemies.Add(weakAndVulnerable);
        weakAndVulnerable.Powers["weak"] = 1;
        weakAndVulnerable.Powers["vulnerable"] = 1;
        var tracking = SilentCatalog.BuildAll().Single(card => card.Shell.Id == "Silent/Tracking");
        interpreter.PlayCard(multipliers, new MockCardInstance(cards["Ironclad/Cruelty"]));
        interpreter.PlayCard(multipliers, new MockCardInstance(tracking));
        interpreter.PlayCard(multipliers, new MockCardInstance(cards["Ironclad/StrikeIronclad"]), weakAndVulnerable);
        assert(weakAndVulnerable.Hp == 85,
            "Cruelty changes Vulnerable to 1.75x. Tracking independently multiplies attack damage by 1.5.");

        var blockHistory = new MockCombatState();
        blockHistory.Player.Resources["energy"] = 10;
        interpreter.PlayCard(blockHistory, new MockCardInstance(cards["Ironclad/Unmovable"]));
        interpreter.PlayCard(blockHistory, new MockCardInstance(cards["Ironclad/Unmovable"]));
        for (var i = 0; i < 3; i++)
            interpreter.PlayCard(blockHistory, new MockCardInstance(cards["Ironclad/DefendIronclad"]));
        assert(blockHistory.Player.Actor.Block == 25,
            "Two Unmovables double the first two Block-granting plays, then the third grants normal Block.");

        var powers = new MockCombatState();
        powers.Player.Actor.Powers["dexterity"] = 9;
        interpreter.PlayCard(powers, new MockCardInstance(cards["Ironclad/CrimsonMantle"]));
        interpreter.PlayCard(powers, new MockCardInstance(cards["Ironclad/CrimsonMantle"]));
        interpreter.FireTurnStart(powers);
        assert(powers.Player.Actor.Hp == 78 && powers.Player.Actor.Block == 14,
            "Two Crimson Mantles lose 2 HP and grant 14 unpowered Block.");
    }
}
