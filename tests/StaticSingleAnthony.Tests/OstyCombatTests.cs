using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using StaticSingleAnthony.Runtime;

internal static class OstyCombatTests
{
    internal static void Run(SsaExtensionRegistry registry, Action<bool, string> assert)
    {
        var interpreter = new SsaInterpreter(registry);
        foreach (var upgraded in new[] { false, true })
        {
            var cards = NecrobinderCatalog.BuildAll(upgraded).ToDictionary(card => card.Shell.Id.Split('/')[1]);
            var state = new MockCombatState();
            var target = new MockActor("Target", 200, 200);
            state.Enemies.Add(target);
            state.Player.Resources["energy"] = 20;
            state.Player.Resources["osty_summon"] = 10;
            state.Player.Actor.Block = 4;
            state.Player.Actor.Powers["strength"] = 30;
            int Stat(string id) => state.StatQueries[id](state, new TargetExpr.PlayerSelf(), null);
            void Play(string id) => interpreter.PlayCard(state, new MockCardInstance(cards[id]), target);

            var hpLost = interpreter.SimulateEnemyAttackOnPlayer(state, target, 4);
            assert(hpLost == 0 && state.Player.Actor.Block == 0 && Stat("osty_hp") == 10,
                "A fully blocked attack must leave Osty at full health.");
            state.Player.Actor.Block = 4;
            hpLost = interpreter.SimulateEnemyAttackOnPlayer(state, target, 11);
            assert(hpLost == 0 && state.Player.Actor.Block == 0 && state.Player.Actor.Hp == 80
                && state.HpLossEventsCombat == 0 && Stat("osty_hp") == 3 && Stat("osty_max_hp") == 10,
                "Player Block must absorb four damage before Osty absorbs the remaining seven.");
            target.Block = 9;
            target.Powers["vulnerable"] = 1;
            Play("Protector");
            var damage = upgraded ? 37 : 30;
            assert(target.Hp == 200 - damage + 9 && target.Block == 0 && state.OstyAttacksThisTurn == 1,
                "Protector must use Osty's maximum HP, apply Vulnerable and consume Block.");
            target.Powers.Remove("vulnerable");
            var before = target.Hp;
            Play("Unleash");
            assert(before - target.Hp == (upgraded ? 12 : 9), "Unleash must use Osty's current HP.");

            Play("Spur");
            assert(Stat("osty_hp") == (upgraded ? 15 : 11) && Stat("osty_max_hp") == (upgraded ? 15 : 13),
                "Summoning while injured increases current and maximum HP equally. Spur's heal is capped by maximum HP.");
            state.Player.Actor.Block = 2;
            hpLost = interpreter.SimulateEnemyAttackOnPlayer(state, target, 2 + Stat("osty_hp") + 4);
            assert(hpLost == 4 && state.Player.Actor.Hp == 76 && state.HpLossEventsCombat == 1
                && Stat("osty_alive") == 0 && Stat("osty_max_hp") == 0, "Only overflow from a lethal hit on Osty reaches the player.");
            before = target.Hp;
            Play("Protector");
            assert(before == target.Hp && state.OstyAttacksThisTurn == 2, "Missing Osty cannot attack.");
            Play("Spur");
            var resummoned = upgraded ? 5 : 3;
            assert(Stat("osty_hp") == resummoned && Stat("osty_max_hp") == resummoned, "Resummoning resets Osty's maximum HP.");
            Play("Sacrifice");
            assert(state.Player.Actor.Block == 3 * resummoned && Stat("osty_alive") == 0, "Sacrifice kills the resummoned Osty.");

            state.Player.AddResource("osty_summon", 2);
            var other = new MockActor("Other", 100, 100) { Block = 30 };
            state.Enemies.Add(other);
            target.Block = 3;
            target.Powers["vulnerable"] = 1;
            before = target.Hp;
            Play("HighFive");
            var aoe = upgraded ? 13 : 11;
            assert(before - target.Hp == aoe * 3 / 2 - 3 && target.Block == 0 && other.Hp == 100
                && other.Block == 30 - aoe && state.OstyAttacksThisTurn == 3,
                "One Osty area attack resolves each target's own Vulnerable and Block without the summoner's Strength.");
            var bloodletting = IroncladCatalog.BuildAll(upgraded).Single(card => card.Shell.Id == "Ironclad/Bloodletting");
            interpreter.PlayCard(state, new MockCardInstance(bloodletting));
            assert(state.Player.Actor.Hp == 73 && Stat("osty_hp") == 2 && state.Player.Actor.Block == 3 * resummoned,
                "Paying HP bypasses both Block and Osty.");

            var reaper = new MockCombatState();
            var reaperForm = cards["ReaperForm"];
            var printer = new SsaPrettyPrinter(registry);
            assert(printer.RenderChinese(reaperForm).Split("造成伤害时").Length == 2
                && printer.RenderEnglish(reaperForm).Split("deals damage").Length == 2,
                "Both languages must describe Reaper Form's owner and pet trigger in one clause.");
            var first = new MockActor("First", 200, 200) { Block = 50 };
            var second = new MockActor("Second", 200, 200);
            reaper.Enemies.AddRange([first, second]);
            reaper.Player.Resources["energy"] = 20;
            reaper.Player.AddResource("osty_summon", 3);
            void PlayReaperCard(string id) => interpreter.PlayCard(reaper, new MockCardInstance(cards[id]), first);
            PlayReaperCard("ReaperForm");
            PlayReaperCard("ReaperForm");
            PlayReaperCard("StrikeNecrobinder");
            var strikeDamage = upgraded ? 9 : 6;
            assert(first.Hp == 200 && first.Powers["doom"] == 2 * strikeDamage && second.Powers.GetValueOrDefault("doom") == 0,
                "Two Reaper Form stacks count a fully blocked player attack once each.");
            PlayReaperCard("HighFive");
            assert(first.Hp == 200 && first.Powers["doom"] == 2 * (strikeDamage + aoe) && second.Powers["doom"] == 2 * aoe,
                "Reaper Form applies Doom independently to each target of Osty's area attack, including blocked hits.");
            PlayReaperCard("Rattle");
            var rattleDamage = (upgraded ? 9 : 7) * 3 / 2;
            var expectedDoom = 2 * (strikeDamage + aoe + 2 * rattleDamage);
            assert(first.Powers["doom"] == expectedDoom && second.Powers["doom"] == 2 * aoe,
                "Each of Rattle's two hits counts once per Reaper Form stack.");
            var strike = cards["StrikeNecrobinder"];
            var hit = (DealDamageOp)strike.Body.Operations.Single();
            var unpowered = strike with { Body = SsaRegion.FromOps(hit with { Props = DamageProps.Unpowered }) };
            interpreter.PlayCard(reaper, new MockCardInstance(unpowered), first);
            assert(first.Powers["doom"] == expectedDoom, "Unpowered damage must not trigger Reaper Form.");
        }
    }
}
