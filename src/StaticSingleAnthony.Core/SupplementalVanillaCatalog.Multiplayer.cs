using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

internal static partial class SupplementalVanillaCatalog
{
    internal static void RegisterMultiplayerSymbols(SsaExtensionRegistry registry)
    {
        registry.RegisterStat(new("chosen_ally_block", "所选队友的当前格挡", "the selected ally's current Block",
            AllowInSynthesis: false));
        registry.RegisterStat(new("other_player_hits_on_target_this_turn", "本回合队友对此敌人的攻击命中次数",
            "Attack hits by other players on this enemy this turn", 1.5, AllowInSynthesis: false)
        {
            Scaling = new("本回合队友的攻击每命中此敌人{0}次",
                "for each time another player's Attack has hit this enemy this turn",
                "for every {0} Attack hits by other players on this enemy this turn")
        });
        registry.RegisterCounter(new("party_cards_exhausted_this_combat", "本场战斗所有玩家已消耗的牌数",
            "cards Exhausted by all players this combat", 3, AllowInSynthesis: false)
        {
            Scaling = new("本场战斗中任意玩家每消耗{0}张牌",
                "for each card any player has Exhausted this combat",
                "for every {0} cards Exhausted by any player this combat")
        });
    }

    private static SsaRegion MultiplayerBody(string id, int level)
    {
        int Rank(int baseValue, int upgradedValue) => level > 0 ? upgradedValue : baseValue;
        var eventActor = new SsaValue("%ev_actor", SsaType.Actor);
        var struck = new TargetExpr.BoundActor(eventActor);
        var eventCard = new SsaValue("%ev_card", SsaType.CardRef);
        var cards = new SsaValue("%cards", SsaType.CardBag);
        var amount = new SsaValue("%amount", SsaType.Int);
        var chosenAlly = new TargetExpr.BoundActor(new("%target", SsaType.Actor));

        return id switch
        {
            "BeaconOfHope" => R(Scope("when_owner_gains_block_on_own_turn",
                "当你在自己的回合获得格挡时，{body}", "Whenever you gain Block during your turn, {body}",
                R(MpOtherPlayers(Mechanic("gain_fraction_of_block_just_gained",
                    "获得此次格挡的{0}%。", "Gain {0}% of that Block.", N(50)))))),
            "BelieveInYou" => R(MpChosenAlly(new GainResourceOp("energy", N(Rank(2, 3))))),
            "BladeSymphony" => R(MpAllPlayers(MpCreate("shiv", 2, ZoneId.Hand))),
            "Blaze" => R(MpChosenAlly(MpPower("strength", Rank(5, 7)))),
            "Cacophony" => R(Scope("on_every_n_cards_drawn_by_party",
                "所有玩家合计每抽{0}张牌，{body}", "For every {0} cards drawn across the party, {body}",
                R(new DealDamageOp(RandomEnemy, N(Rank(66, 99)), N(1), DamageProps.Unpowered)), N(33))),
            "Compost" => R(new OnEventOp("creature_dies", EventLifetime.Combat,
                R(MpAllPlayers(new GainResourceOp("energy", N(Rank(1, 2))))))),
            "Concoct" => R(Scope("chosen_ally_unblocked_attack_this_turn",
                "本回合，所选队友每次造成未被格挡的攻击伤害时，{body}",
                "This turn, whenever the selected ally deals unblocked Attack damage, {body}",
                SsaRegion.WithParams([eventActor], new ModifyPowerOp(struck, "poison", N(Rank(3, 4)))))
                with { TargetArgs = new Dictionary<string, TargetExpr> { ["ally"] = chosenAlly } }),
            "Constellation" => R(MpChosenAlly(new DrawCardsOp(N(1)),
                new GainResourceOp("energy", N(1)), MpBlock(Rank(9, 12)))),
            "Coordinate" => R(MpChosenAlly(MpPower("strength_this_turn", Rank(5, 8)))),
            "CoveringFire" => R(new OnEventOp("arrow_shot", EventLifetime.Combat,
                R(MpOtherPlayers(MpBlock(Rank(8, 11), DamageProps.Unpowered))))),
            "DemonicShield" => R(new SpendResourceOp("hp", N(1)), new QueryStatOp(Player, "block", amount),
                Mechanic("give_chosen_ally_block_equal_to", "给予所选队友等同于{0}的格挡。",
                    "Give the selected ally Block equal to {0}.", new IntExpr.Var(amount))
                    with { TargetArgs = new Dictionary<string, TargetExpr> { ["ally"] = chosenAlly } }),
            "EnergySurge" => R(MpAllPlayers(new GainResourceOp("energy", N(Rank(2, 3))))),
            "Enrapture" => R(MpChosenAlly(MpPower("vigor", Rank(6, 9)), MpPower("stretch", Rank(6, 9)))),
            "Ensemble" => R(Scope("next_n_cards_played_by_other_players",
                "其他玩家接下来合计打出的{0}张牌，{body}",
                "For the next {0} cards played by the other players collectively, {body}",
                R(Mechanic("override_energy_cost_of_affected_card", "能量耗费变为{0}。",
                    "Set the card's Energy cost to {0}.", N(0))), N(Rank(4, 5)))),
            "Fade" => R(MpChosenAlly(MpPower("dexterity_this_turn", Rank(6, 9)))),
            "Flanking" => R(MpMultiplyAllyAttacks(2)),
            "GangUp" => MpGangUp(Rank(5, 7)),
            "GlimpseBeyond" => R(MpAllPlayers(MpCreate("soul", Rank(3, 4), ZoneId.Draw))),
            "HammerTime" => R(Scope("on_owner_forge", "每当你铸造时，{body}", "Whenever you Forge, {body}",
                R(MpOtherPlayers(Mechanic("forge_event_amount", "铸造等量数值。", "Forge the same amount."))))),
            "Hibernate" => R(Mechanic("share_frost_block_this_turn",
                "本回合，你的冰霜充能球也给予所有队友等量格挡。", "This turn, your Frost Orbs also give their Block to every ally."),
                new ChannelOrbOp("frost", N(Rank(2, 3)))),
            "HuddleUp" => R(MpAllPlayers(new DrawCardsOp(N(Rank(2, 3))))),
            "Ignition" => R(MpChosenAlly(new ChannelOrbOp("plasma", N(1)))),
            "ImitationLearning" => R(Scope("next_n_powers_played_by_chosen_ally",
                "所选队友接下来打出的{0}张能力牌，每张都由你{body}。",
                "For the selected ally's next {0} Power plays, {body}",
                SsaRegion.WithParams([eventCard], new CloneCardOp(eventCard, N(1), cards), new AutoPlayOp(cards)),
                N(Rank(2, 3))) with { TargetArgs = new Dictionary<string, TargetExpr> { ["ally"] = chosenAlly } }),
            "Intercept" => R(MpBlock(Rank(9, 13)), Mechanic("redirect_attacks_on_chosen_ally_this_turn",
                "本回合由你承受原本攻向所选队友的攻击。", "This turn, attacks aimed at the selected ally are redirected to you.")
                with { TargetArgs = new Dictionary<string, TargetExpr> { ["ally"] = chosenAlly, ["recipient"] = Player } }),
            "Knockdown" => R(MpAttack(Rank(10, 14)), MpMultiplyAllyAttacks(Rank(2, 3))),
            "Largesse" => R(MpChosenAlly(new SamplePoolOp("colorless_pool", N(1), "any", cards, level > 0),
                new MoveCardsOp(cards, ZoneId.Hand))),
            "LegionOfBone" => R(MpAllPlayers(new GainResourceOp("osty_summon", N(Rank(6, 8))))),
            "Lift" => R(MpChosenAlly(MpBlock(Rank(11, 16)))),
            "Midnight" => R(MpAttack(Rank(60, 72))),
            "Mimic" => R(new QueryStatOp(chosenAlly, "chosen_ally_block", amount),
                new GainBlockOp(Player, new IntExpr.Var(amount), DamageProps.Powered)),
            "OneForAll" => R(MpAllPlayers(Mechanic("bonus_damage_on_zero_energy_attacks",
                "用0费攻击牌额外造成{0}点伤害。", "Deal {0} extra damage with 0-cost Attacks.", N(Rank(3, 4))))),
            "Outrage" => R(MpAttack(Rank(9, 13)), MpAllPlayers(new CloneCardOp(Self, N(1), cards),
                new MoveCardsOp(cards, ZoneId.Discard))),
            "Plot" => R(MpAllPlayers(MpPower("draw_next_turn", Rank(2, 3)))),
            "Rally" => R(MpAllPlayers(MpBlock(Rank(12, 17)))),
            "SelfDeprecate" => R([.. MpCreate("sadness", 1, ZoneId.Hand),
                MpOtherPlayers(MpCreate("joy", Rank(1, 2), ZoneId.Hand))]),
            "Sneaky" => R(Scope("on_other_player_attack", "每当其他玩家攻击敌人时，{body}",
                "Whenever another player attacks an enemy, {body}", R(MpBlock(Rank(1, 2), DamageProps.Unpowered)))),
            "Soulbound" => R(Scope("on_owner_creates_soul", "每当你生成灵魂时，{body}",
                "Whenever you create a Soul, {body}", R(MpChosenAlly(MpCreate("soul", 1, ZoneId.Draw))))),
            "TagTeam" => R(MpAttack(Rank(11, 15)), Scope("on_next_allied_attack_on_enemy",
                "队友下一次对该敌人打出攻击牌时，{body}", "The next time another player plays an Attack on this enemy, {body}",
                SsaRegion.WithParams([eventCard], new ReplayCardOp(eventCard, N(1))))
                with { TargetArgs = new Dictionary<string, TargetExpr> { ["enemy"] = Enemy } }),
            "Tank" => R(new DamageMultiplierRuleOp(DamageSide.Incoming, "any", N(50)),
                MpOtherPlayers(Mechanic("take_less_damage_from_enemy_attacks", "受到的敌方攻击伤害减少{0}%。",
                    "Take {0}% less damage from enemy attacks.", N(50)))),
            "TheBall" => R(MpAttack(10), new ModifyCardOp(Self, CardModKind.DamageDelta, N(Rank(10, 15)), CardModLifetime.Combat),
                Mechanic("pass_played_card_to_random_ally", "打出后，将此牌交给一名随机队友。",
                    "After it is played, pass this card to a random ally.")
                    with { ValueArgs = new Dictionary<string, SsaValue> { ["card"] = Self } }),
            "Tutor" => R(MpChosenAlly(new SelectCardsOp(ZoneId.Draw, SelectionMode.Exact, N(1), "any", cards),
                new MoveCardsOp(cards, ZoneId.Hand, ZoneId.Draw))),
            "Underworld" => R(Scope("on_allied_attack_damage_this_turn",
                "本回合，每当队友对敌人造成攻击伤害时，{body}",
                "This turn, whenever another player deals Attack damage to an enemy, {body}",
                SsaRegion.WithParams([eventActor], new QueryStatOp(Player, "event_amount", amount),
                    new ModifyPowerOp(struck, "doom", new IntExpr.Var(amount))))),
            "Yoga" => R(MpAllPlayers(MpPower("stretch", Rank(6, 8)))),
            _ => throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown multiplayer card.")
        };
    }

    private static SsaRegion MultiplayerPassives(string id, int level) =>
        id == "Midnight" ? VanillaCatalogBuilder.CostLessPerCount("party_cards_exhausted_this_combat") : R();

    private static SsaRegion MpGangUp(int bonusPerHit)
    {
        SsaValue hits = new("%hits", SsaType.Int);
        SsaValue bonus = new("%bonus", SsaType.Int);
        SsaValue damage = new("%damage", SsaType.Int);
        return R(new QueryStatOp(Enemy, "other_player_hits_on_target_this_turn", hits),
            new RatioScaleOp(hits, bonusPerHit, 1, bonus), new AddIntOp(N(5), new IntExpr.Var(bonus), damage),
            new DealDamageOp(Enemy, new IntExpr.Var(damage), N(1), DamageProps.Powered));
    }

    private static SsaOp MpChosenAlly(params SsaOp[] body) => RecipientScope("chosen_other_player",
        "使所选队友{body}", "Have the selected ally {body}", R(body))
        with { TargetArgs = new Dictionary<string, TargetExpr> { ["ally"] = new TargetExpr.BoundActor(new("%target", SsaType.Actor)) } };

    private static SsaOp MpAllPlayers(params SsaOp[] body) => RecipientScope("each_player",
        "每名玩家各自{body}", "Have each player {body}", R(body));

    private static SsaOp MpOtherPlayers(params SsaOp[] body) => RecipientScope("each_other_player",
        "其他玩家各自{body}", "Have each other player {body}", R(body));

    private static SsaOp[] MpCreate(string token, int count, ZoneId destination)
    {
        var created = new SsaValue("%" + token + "_copies", SsaType.CardBag);
        return [new InstantiateTokenOp(token, null, false, N(count), created), new MoveCardsOp(created, destination)];
    }

    private static DealDamageOp MpAttack(int amount) => new(Enemy, N(amount), N(1), DamageProps.Powered);

    private static GainBlockOp MpBlock(int amount, DamageProps props = DamageProps.Powered) =>
        new(Player, N(amount), props);

    private static ModifyPowerOp MpPower(string id, int amount) => new(Player, id, N(amount));

    private static SsaOp MpMultiplyAllyAttacks(int factor) => Mechanic("other_player_attack_multiplier_on_enemy_this_turn",
        "本回合，该敌人受到的来自其他玩家的攻击伤害变为{0}倍。",
        "This turn, multiply other players' Attack damage to this enemy by {0}.", N(factor))
        with { TargetArgs = new Dictionary<string, TargetExpr> { ["enemy"] = Enemy } };
}
