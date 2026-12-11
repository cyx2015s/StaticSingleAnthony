using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using StaticSingleAnthony.Runtime;

internal static class AncientPowerTests
{
    internal static void Run(SsaExtensionRegistry registry, Action<bool, string> assert)
    {
        var interpreter = new SsaInterpreter(registry);
        foreach (var (cardId, penalty, stat, benefit, amount) in new[]
        {
            ("BiasedCognition", "biased_cognition", "focus", "focus", 5),
            ("WraithForm", "wraith_form", "dexterity", "intangible", 2)
        })
        {
            var card = VanillaCatalogRegistry.AllEntries.Single(entry => entry.CardId == cardId).Card;
            var state = new MockCombatState();
            var actor = state.Player.Actor;
            state.Player.Resources["energy"] = 20;
            actor.Powers["artifact"] = 1;
            interpreter.PlayCard(state, new MockCardInstance(card));
            assert(actor.Powers["artifact"] == 0 && actor.Powers.GetValueOrDefault(penalty) == 0
                && actor.Powers[benefit] == amount, $"{cardId}: Artifact must block the recurring debuff when the card is played.");

            interpreter.PlayCard(state, new MockCardInstance(card));
            interpreter.PlayCard(state, new MockCardInstance(card));
            assert(actor.Powers[penalty] == 2, $"{cardId}: the two unblocked applications must stack.");
            int before = actor.Powers.GetValueOrDefault(stat);
            actor.Powers["artifact"] = 1;
            interpreter.FireTurnStart(state);
            assert(actor.Powers["artifact"] == 0 && actor.Powers.GetValueOrDefault(stat) == before,
                $"{cardId}: Artifact acquired later must block the entire stacked loss once.");
            var snapshot = new SsaValue("%stat", SsaType.Int);
            var selfTarget = new TargetExpr.PlayerSelf();
            var listener = new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                new QueryPowerOp(selfTarget, stat, snapshot),
                new ModifyPowerOp(selfTarget, "observed_stat", new IntExpr.Var(snapshot))));
            interpreter.RegisterCard(state, new MockCardInstance(card with { Passives = SsaRegion.FromOps(listener) }));
            interpreter.FireTurnStart(state);
            assert(actor.Powers[stat] == before - 2 && actor.Powers["observed_stat"] == before - 2,
                $"{cardId}: the owner's side-turn penalty must resolve before the ordinary player-turn hook.");
        }

        var throne = VanillaCatalogRegistry.AllEntries.Single(entry => entry.CardId == "TheSealedThrone").Card;
        var run = new MockCombatState();
        run.Player.Resources["star"] = 8;
        interpreter.PlayCard(run, new MockCardInstance(throne));
        assert(run.StarsGainedThisTurn == 0, "The first Sealed Throne must not trigger on its arming play.");
        interpreter.PlayCard(run, new MockCardInstance(throne));
        assert(run.StarsGainedThisTurn == 1 && run.Player.GetResource("star") == 3,
            "Only the first Sealed Throne can grant a star before the second copy resolves.");

        var stars = new SsaValue("%stars", SsaType.Int);
        var self = new TargetExpr.PlayerSelf();
        var shell = new CardShell("test/ObserveStars", "观测", "Observe", 0, CardType.Skill, TargetMode.Self, CardRarity.Common, [], []);
        var observer = new MockCardInstance(new SsaCard(shell, SsaCard.DefaultEnvironment(shell.Target),
            SsaPrelude.FromShell(shell),
            SsaRegion.FromOps(new OnEventOp("star_gained", EventLifetime.Combat,
                SsaRegion.FromOps(new GainResourceOp("gold", new IntExpr.Const(1))))),
            SsaRegion.FromOps(new QueryCounterOp("stars_gained_this_turn", stars), new GainBlockOp(self, new IntExpr.Var(stars), DamageProps.Unpowered))));
        var initialGold = run.Player.GetResource("gold");
        interpreter.PlayCard(run, observer);
        assert(run.Player.Actor.Block == 3 && run.StarsGainedThisTurn == 3,
            "Both Sealed Throne stacks must grant their stars before the card reads the turn counter.");
        interpreter.PlayCard(run, observer, mode: PlayMode.Replay);
        assert(run.Player.Actor.Block == 8 && run.StarsGainedThisTurn == 5 && run.Player.GetResource("gold") == initialGold + 2,
            "Each play, including a replay, must emit one combined star grant before the body.");
    }
}
