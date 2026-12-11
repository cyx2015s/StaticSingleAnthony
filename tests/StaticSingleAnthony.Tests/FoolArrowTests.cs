using StaticSingleAnthony.Core;
using StaticSingleAnthony.Runtime;

internal static class FoolArrowTests
{
    internal static void Run(Action<bool, string> assert, SsaExtensionRegistry registry)
    {
        var interpreter = new SsaInterpreter(registry);
        foreach (var upgraded in new[] { false, true })
        {
            var shot = FoolCatalog.BuildAll(upgraded).Single(card => card.Shell.Id == "Fool/DivineShot");
            var damage = upgraded ? 50 : 40;
            var state = new MockCombatState();
            state.Player.AddResource("arrow_slot", 1);
            var target = new MockActor("Target", damage * 2, damage * 2);
            state.Enemies.Add(target);

            interpreter.PlayCard(state, new MockCardInstance(shot), target);
            assert(target.Hp == damage && target.EmbeddedArrows == 1 && target.Powers.GetValueOrDefault("impaled") == 3
                && state.Player.GetResource("arrow") == 1,
                "Divine Shot must deal damage before embedding the arrow with all three hits remaining.");

            interpreter.PlayCard(state, new MockCardInstance(shot), target);
            assert(!target.IsAlive && target.EmbeddedArrows == 0 && target.Powers.GetValueOrDefault("impaled") == 0
                && state.Player.GetResource("arrow") == 2 && state.FirstArrowDislodgedThisTurn,
                "A lethal Divine Shot must recover both the previously embedded arrow and the killing arrow.");

            var secondTarget = new MockActor("Impaled", 100, 100) { EmbeddedArrows = 1 };
            secondTarget.Powers["impaled"] = 1;
            state.Enemies.Add(secondTarget);
            state.Player.AddResource("arrow", -1);
            interpreter.PlayCard(state, new MockCardInstance(shot), secondTarget);
            assert(secondTarget.Hp == 100 - damage && secondTarget.EmbeddedArrows == 1
                && secondTarget.Powers.GetValueOrDefault("impaled") == 3 && state.Player.GetResource("arrow") == 1,
                "On the third hit, Divine Shot must dislodge the old arrow before embedding the new one.");
        }
    }
}
