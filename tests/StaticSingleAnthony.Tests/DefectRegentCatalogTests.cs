using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using StaticSingleAnthony.Runtime;

internal static class DefectRegentCatalogTests
{
    internal static void Run(Action<bool, string> assert, SsaExtensionRegistry registry)
    {
        var interpreter = new SsaInterpreter(registry);
        var defect = DefectCatalog.BuildAll().ToDictionary(card => card.Shell.Id);
        var defend = defect["Defect/DefendDefect"];
        foreach (var quadcast in new[] { defect["Defect/Quadcast"], DefectCatalog.BuildAll(true).Single(card => card.Shell.Id == "Defect/Quadcast") })
        {
            var state = new MockCombatState();
            state.Player.Orbs.AddRange(["lightning", "frost", "dark"]);
            var listener = defend with { Body = SsaRegion.FromOps(new OnEventOp("lightning_evoked", EventLifetime.Combat,
                SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(1), DamageProps.Unpowered)))) };
            interpreter.PlayCard(state, new MockCardInstance(listener));
            interpreter.PlayCard(state, new MockCardInstance(quadcast));
            assert(state.Player.Actor.Block == 4 && state.Player.Orbs.SequenceEqual(["frost", "dark"]),
                "Quadcast must evoke the first channeled orb four times and remove it only once.");
        }

        var twice = new IntExpr.Const(2);
        assert(new EvokeOrbOp("all", twice).GetEvocations(2, 2)
                .SequenceEqual([(false, false), (false, true), (false, false), (false, true)])
            && !new EvokeOrbOp("all", twice).GetEvocations(2, 0).Any()
            && new EvokeOrbOp("leftmost", twice).GetEvocations(3, 2).SequenceEqual([(true, false), (true, true)]),
            "Evoking all orbs must finish each orb before advancing. The leftmost orb is the tail of the native queue.");

        foreach (var upgraded in new[] { false, true })
        {
            var state = new MockCombatState();
            var enemy = new MockActor("dummy", 100, 100);
            state.Enemies.Add(enemy);
            var ftl = DefectCatalog.BuildAll(upgraded).Single(card => card.Shell.Id == "Defect/Ftl");
            for (var play = 0; play < 3; play++)
                interpreter.PlayCard(state, new MockCardInstance(defend));
            var top = new MockCardInstance(defend, ZoneId.Draw);
            interpreter.AddCardToZone(state, top, ZoneId.Draw);
            interpreter.PlayCard(state, new MockCardInstance(ftl), enemy);
            assert(state.Player.Hand.Contains(top) == upgraded,
                "With three prior plays, only FTL+ may draw the top card.");
        }

        {
            var state = new MockCombatState();
            var enemy = new MockActor("dummy", 100, 100);
            state.Enemies.Add(enemy);
            interpreter.PlayCard(state, new MockCardInstance(defend));
            var drill = defect["Defect/HelixDrill"];
            var shell = drill.Shell with { Cost = 2 };
            drill = drill with { Shell = shell, Prelude = SsaPrelude.FromShell(shell) };
            interpreter.PlayCard(state, new MockCardInstance(drill), enemy);
            assert(enemy.Hp == 97, "Helix Drill must exclude energy spent on its own play.");
        }

        {
            var state = new MockCombatState();
            var template = defend with { Shell = defend.Shell with { Id = "tok_sovereign_blade" } };
            var sword = new MockCardInstance(template, ZoneId.Exhaust);
            interpreter.AddCardToZone(state, sword, ZoneId.Exhaust);
            var summon = RegentCatalog.BuildAll(true).Single(card => card.Shell.Id == "Regent/SummonForth");
            interpreter.PlayCard(state, new MockCardInstance(summon));
            assert(state.Player.Hand.SequenceEqual([sword]) && state.Player.Exhaust.Count == 0,
                "Summon Forth must recover the same exhausted blade.");
            assert(state.Player.GetResource("forge") == 11, "Summon Forth+ must Forge 11.");
        }
    }
}
