using StaticSingleAnthony.IR;
using static StaticSingleAnthony.Core.VanillaCatalogBuilder;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Complete 86-card native Defect catalog lowered into StaticSingleAnthony SSA IR.
/// </summary>
public static class DefectCatalog
{
    private const string Pfx = "Defect";

    private static SsaCard Atk(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> body, CardKeyword[]? kw = null, bool hasCostX = false, SsaRegion? passives = null) =>
        MakeAttack(Pfx, id, zh, en, cost, rarity, target, body, kw, hasCostX: hasCostX, passives: passives);

    private static SsaCard Skl(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> body, CardKeyword[]? kw = null, bool hasCostX = false) =>
        MakeSkill(Pfx, id, zh, en, cost, rarity, target, body, kw, hasCostX: hasCostX);

    private static SsaCard Pwr(string id, string zh, string en, int cost, CardRarity rarity,
        Func<SsaRegion> body, CardKeyword[]? kw = null) =>
        MakePower(Pfx, id, zh, en, cost, rarity, body, kw);

    public static IReadOnlyList<SsaCard> BuildAll() => BuildAll(upgraded: false);

    private static SsaRegion WithEnergyXBonus(bool upgraded, Func<IntExpr, SsaOp> effect)
    {
        var energy = new IntExpr.XParam("energy");
        var count = Val("%orb_count", SsaType.Int);
        return upgraded
            ? SsaRegion.FromOps(new AddIntOp(energy, C(1, false), count), effect(V(count)))
            : SsaRegion.FromOps(effect(energy));
    }

    public static IReadOnlyList<SsaCard> BuildAll(bool upgraded)
    {
        int Rank(int basic, int plus) => upgraded ? plus : basic;

        SsaValue cp = Val("%cp", SsaType.CardBag);
        SsaValue bag = Val("%bag", SsaType.CardBag);
        SsaValue sel = Val("%sel", SsaType.CardBag);
        SsaValue dr = Val("%dr", SsaType.CardBag);
        SsaValue exh = Val("%exh", SsaType.CardBag);
        SsaValue toks = Val("%toks", SsaType.CardBag);
        SsaValue cnt = Val("%cnt", SsaType.Int);
        SsaValue st = Val("%st", SsaType.Int);
        SsaValue cond = Val("%cond", SsaType.Bool);
        SsaValue kills = Val("%kills", SsaType.Int);
        SsaValue it = Val("%it", SsaType.CardRef);
        SsaValue evCard = Val("%ev_card", SsaType.CardRef);
        SsaValue evActor = Val("%ev_actor", SsaType.Actor);
        SsaValue chk = Val("%chk", SsaType.Bool);
        SsaValue cur = Val("%cur", SsaType.Int);
        SsaValue next = Val("%next", SsaType.Int);

        return
        [
            Atk("AdaptiveStrike", "适应打击", "Adaptive Strike", 2, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(18, 23)), C(1, false), DamageProps.Powered),
                new CloneCardOp(SelfCard, C(1, false), cp),
                new ModifyCardOp(cp, CardModKind.SetCost, C(0, false), CardModLifetime.Combat),
                new MoveCardsOp(cp, ZoneId.Discard))),

            Atk("AllForOne", "万物一心", "All for One", 2, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(10, 14)), C(1, false), DamageProps.Powered),
                new FilterZoneOp(ZoneId.Discard, "zero_cost_standard_card", bag),
                new MoveCardsOp(bag, ZoneId.Hand, ZoneId.Discard))),

            Atk("BallLightning", "球状闪电", "Ball Lightning", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(7, 10)), C(1, false), DamageProps.Powered),
                new ChannelOrbOp("lightning", C(1)))),

            Atk("Barrage", "弹幕齐射", "Barrage", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryStatOp(Player, "orb_count", cnt),
                new DealDamageOp(tgt, C(Rank(5, 7)), V(cnt), DamageProps.Powered))),

            Atk("BeamCell", "光束射线", "Beam Cell", 0, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(3, 4)), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(tgt, "vulnerable", C(Rank(1, 2))))),

            Pwr("BiasedCognition", "偏差认知", "Biased Cognition", 1, CardRarity.Ancient, () => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "focus", C(Rank(5, 6))),
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ModifyPowerOp(Player, "focus", C(-1))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("BoostAway", "高速脱离", "Boost Away", 0, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Rank(6, 9)), DamageProps.Powered),
                new InstantiateTokenOp("dazed", null, false, C(1), toks),
                new MoveCardsOp(toks, ZoneId.Discard))),

            Skl("BootSequence", "启动流程", "Boot Sequence", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Rank(10, 13)), DamageProps.Powered)), [CardKeyword.Innate, CardKeyword.Exhaust]),

            Pwr("Buffer", "缓冲", "Buffer", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new ApplyRuleOp("defect_buffer", C(Rank(1, 2))))),

            Pwr("BulkUp", "暴涨", "Bulk Up", 2, CardRarity.Uncommon, () => SsaRegion.FromOps(
                VanillaOp("lose_orb_slots", 1),
                new ModifyPowerOp(Player, "strength", C(Rank(2, 3))),
                new ModifyPowerOp(Player, "dexterity", C(Rank(2, 3))))),

            Pwr("Capacitor", "扩容", "Capacitor", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new GainResourceOp("orb_slot", C(Rank(2, 3))))),

            Skl("Chaos", "混沌", "Chaos", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new ChannelOrbOp("random", C(Rank(1, 2))))),

            Skl("ChargeBattery", "充电", "Charge Battery", 1, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Rank(7, 10)), DamageProps.Powered),
                new ModifyPowerOp(Player, "energy_next_turn", C(1)))),

            Skl("Chill", "冰寒", "Chill", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new QueryCounterOp("enemies_count", cnt),
                new ChannelOrbOp("frost", V(cnt))), upgraded ? [] : [CardKeyword.Exhaust]),

            Atk("Claw", "爪击", "Claw", 0, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(3, 4)), C(1, false), DamageProps.Powered),
                VanillaOp("increase_same_card_damage", Rank(2, 3)))),

            Atk("ColdSnap", "寒流", "Cold Snap", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(6, 9)), C(1, false), DamageProps.Powered),
                new ChannelOrbOp("frost", C(1)))),

            Skl("Compact", "压缩", "Compact", 1, CardRarity.Uncommon, TargetMode.Self, _ => TransformInto(upgraded, "fuel", bag,
                new GainBlockOp(Player, C(Rank(6, 7)), DamageProps.Powered),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.All, C(1, false), "status", bag))),

            Atk("CompileDriver", "编译冲击", "Compile Driver", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(7, 10)), C(1, false), DamageProps.Powered),
                new QueryStatOp(Player, "unique_orb_count", cnt),
                new DrawCardsOp(V(cnt)))),

            Pwr("ConsumingShadow", "吞噬暗影", "Consuming Shadow", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new ChannelOrbOp("dark", C(Rank(2, 3))),
                new OnEventOp("turn_end", EventLifetime.Combat, SsaRegion.FromOps(
                    new EvokeOrbOp("leftmost", C(1, false))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Pwr("Coolant", "冷却剂", "Coolant", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new QueryStatOp(Player, "unique_orb_count", cnt),
                    new RatioScaleOp(cnt, Rank(2, 3), 1, st),
                    new GainBlockOp(Player, V(st), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Coolheaded", "冷静头脑", "Coolheaded", 1, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new ChannelOrbOp("frost", C(1)),
                new DrawCardsOp(C(Rank(1, 2))))),

            Pwr("CreativeAi", "创造性AI", "Creative AI", Rank(3, 2), CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new SamplePoolOp("current_character_pool", C(1), "power", toks),
                    new MoveCardsOp(toks, ZoneId.Hand)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Darkness", "漆黑", "Darkness", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new ChannelOrbOp("dark", C(1)),
                new TriggerOrbPassiveOp("dark", C(Rank(1, 2))))),

            Skl("DefendDefect", "防御", "Defend", 1, CardRarity.Basic, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Rank(5, 8)), DamageProps.Powered))),

            Pwr("Defragment", "碎片整理", "Defragment", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "focus", C(Rank(1, 2))))),

            Skl("DoubleEnergy", "双倍能量", "Double Energy", Rank(1, 0), CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new QueryResourceOp(Player, "energy", cnt),
                new GainResourceOp("energy", V(cnt))), [CardKeyword.Exhaust]),

            Skl("Dualcast", "双重释放", "Dualcast", Rank(1, 0), CardRarity.Basic, TargetMode.Self, _ => SsaRegion.FromOps(
                new EvokeOrbOp("rightmost", C(2, false)))),

            Pwr("EchoForm", "回响形态", "Echo Form", 3, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("card_played", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new ReadStateOp("uses_left", cur),
                    new CompareIntOp(V(cur), CompareOp.GreaterThan, C(0, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(
                        new AddIntOp(V(cur), C(-1, false), next),
                        new WriteStateOp("uses_left", V(next)),
                        new ReplayCardOp(evCard, C(1, false))))),
                    StateSlots: [new("uses_left", SsaType.Int, C(1, false))]) /* per turn reset by turn_start */), upgraded ? [] : [CardKeyword.Ethereal]),

            Pwr("Feral", "野性", "Feral", Rank(2, 1), CardRarity.Uncommon, () => SsaRegion.FromOps(
                GuardCardEvent("card_played", EventLifetime.Combat, "zero_cost_attack", [
                    new ReadStateOp("uses_left", cur),
                    new CompareIntOp(V(cur), CompareOp.GreaterThan, C(0, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(
                        new AddIntOp(V(cur), C(-1, false), next),
                        new WriteStateOp("uses_left", V(next)),
                        new MoveCardsOp(evCard, ZoneId.Hand, ZoneId.Play)))
                ], algebra: PowerAlgebraKind.AdditiveGroup,
                   stateSlots: [new PowerStateSlot("uses_left", SsaType.Int, C(1, false), ExposedAsAmount: true)]))),

            Skl("FightThrough", "强撑", "Fight Through", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Rank(13, 17)), DamageProps.Powered),
                new InstantiateTokenOp("wound", null, false, C(2), toks),
                new MoveCardsOp(toks, ZoneId.Discard))),

            Atk("FlakCannon", "散射炮", "Flak Cannon", 2, CardRarity.Rare, TargetMode.RandomEnemy, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.OutsideExhaust, SelectionMode.All, C(1, false), "status", bag),
                new ExhaustCardsOp(bag, exh),
                new ForEachOp(exh, SsaRegion.WithParams([it],
                    new DealDamageOp(RandomEnemy, C(Rank(8, 11)), C(1, false), DamageProps.Powered))))),

            Atk("FocusedStrike", "集中打击", "Focused Strike", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(9, 11)), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(Player, "focus_this_turn", C(Rank(1, 2))))),

            Atk("Ftl", "超越光速", "FTL", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(5, 6)), C(1, false), DamageProps.Powered),
                new QueryCounterOp("completed_plays_this_turn", cnt),
                new CompareIntOp(V(cnt), CompareOp.LessThan, C(Rank(3, 4)), cond),
                new IfOp(cond, SsaRegion.FromOps(new DrawCardsOp(C(1)))))),

            Skl("Fusion", "聚变", "Fusion", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new ChannelOrbOp("plasma", C(1))), upgraded ? [] : [CardKeyword.Exhaust]),

            Skl("GeneticAlgorithm", "遗传算法", "Genetic Algorithm", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(1), DamageProps.Powered),
                VanillaOp("increase_this_card_block_run", Rank(3, 4))), [CardKeyword.Exhaust]),

            Skl("Glacier", "冰川", "Glacier", 2, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Rank(6, 9)), DamageProps.Powered),
                new ChannelOrbOp("frost", C(2)))),

            Skl("Glasswork", "玻璃工艺", "Glasswork", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Rank(5, 8)), DamageProps.Powered),
                new ChannelOrbOp("glass", C(1)))),

            Atk("GoForTheEyes", "眼部攻击", "Go for the Eyes", 0, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(3, 4)), C(1, false), DamageProps.Powered),
                new QueryStatOp(tgt, "target_intends_attack", st),
                new CompareIntOp(V(st), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new ModifyPowerOp(tgt, "weak", C(Rank(1, 2))))))),

            Atk("GunkUp", "污秽攻击", "Gunk Up", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(4, 5)), C(3, false), DamageProps.Powered),
                new InstantiateTokenOp("slimed", null, false, C(1), toks),
                new MoveCardsOp(toks, ZoneId.Discard))),

            Pwr("Hailstorm", "冰雹风暴", "Hailstorm", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("turn_end", EventLifetime.Combat, SsaRegion.FromOps(
                    new HasOrbOp(Player, "frost", cond),
                    new IfOp(cond, SsaRegion.FromOps(
                        new ReadStateOp("damage", st),
                        new DealDamageOp(AllEnemies, V(st), C(1, false), DamageProps.Unpowered)))),
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots: [new("damage", SsaType.Int, C(Rank(6, 8)), ExposedAsAmount: true)]))),

            Atk("HelixDrill", "螺旋钻击", "Helix Drill", 0, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryStatOp(new TargetExpr.BoundCard(SelfCard), "other_card_energy_this_turn", cnt),
                new DealDamageOp(tgt, C(Rank(3, 5)), V(cnt), DamageProps.Powered))),

            Skl("Hologram", "全息影像", "Hologram", 1, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Rank(3, 5)), DamageProps.Powered),
                new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, C(1, false), "any", sel),
                new MoveCardsOp(sel, ZoneId.Hand, ZoneId.Discard)), upgraded ? [] : [CardKeyword.Exhaust]),

            Skl("Hotfix", "热修复", "Hotfix", 0, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "focus_this_turn", C(2))), upgraded ? [] : [CardKeyword.Exhaust]),

            Atk("Hyperbeam", "超能光束", "Hyperbeam", 2, CardRarity.Rare, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(Rank(24, 30)), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(Player, "focus_this_turn", C(-3)))),

            Atk("IceLance", "冰之长枪", "Ice Lance", 3, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(19, 24)), C(1, false), DamageProps.Powered),
                new ChannelOrbOp("frost", C(3)))),

            Pwr("Iteration", "迭代", "Iteration", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("status_drawn_first", EventLifetime.Combat, SsaRegion.FromOps(
                    new DrawCardsOp(C(Rank(2, 3)))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Leap", "飞跃", "Leap", 1, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Rank(9, 12)), DamageProps.Powered))),

            Skl("LightningRod", "引雷针", "Lightning Rod", 1, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Rank(4, 7)), DamageProps.Powered),
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ReadStateOp("turns_left", cur),
                    new AddIntOp(V(cur), C(-1, false), next),
                    new WriteStateOp("turns_left", V(next)),
                    new ChannelOrbOp("lightning", C(1)),
                    new CompareIntOp(V(next), CompareOp.LessOrEqual, C(0, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(new RemoveSelfPowerOp()))),
                    StateSlots: [new("turns_left", SsaType.Int, C(2, false), ExposedAsAmount: true)]))),

            Pwr("Loop", "循环", "Loop", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new TriggerOrbPassiveOp("rightmost", C(Rank(1, 2), false))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Pwr("MachineLearning", "机器学习", "Machine Learning", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new DrawCardsOp(C(1))), Algebra: PowerAlgebraKind.AdditiveGroup)), upgraded ? [CardKeyword.Innate] : []),

            Atk("MeteorStrike", "陨石打击", "Meteor Strike", 5, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(24, 30)), C(1, false), DamageProps.Powered),
                new ChannelOrbOp("plasma", C(3)))),

            Skl("Modded", "模组改造", "Modded", 0, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainResourceOp("orb_slot", C(1)),
                new DrawCardsOp(C(Rank(1, 2))),
                new ModifyCardOp(SelfCard, CardModKind.CostDelta, C(1, false), CardModLifetime.Combat))),

            Atk("MomentumStrike", "趁势打击", "Momentum Strike", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(11, 15)), C(1, false), DamageProps.Powered),
                new ModifyCardOp(SelfCard, CardModKind.SetCost, C(0, false), CardModLifetime.Combat))),

            Skl("MultiCast", "多重释放", "Multi-Cast", 0, CardRarity.Rare, TargetMode.Self, _ => WithEnergyXBonus(upgraded, times => new EvokeOrbOp("rightmost", times)), hasCostX: true),

            Atk("Null", "空值", "Null", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(10, 13)), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(tgt, "weak", C(Rank(1, 2))),
                new ChannelOrbOp("dark", C(1)))),

            Skl("Overclock", "超频", "Overclock", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(Rank(2, 3))),
                new InstantiateTokenOp("burn", null, false, C(1), toks),
                new MoveCardsOp(toks, ZoneId.Discard))),

            Skl("Quadcast", "四重释放", "Quadcast", Rank(1, 0), CardRarity.Ancient, TargetMode.Self, _ => SsaRegion.FromOps(
                new EvokeOrbOp("rightmost", C(4)))),

            Skl("Rainbow", "彩虹", "Rainbow", 2, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new ChannelOrbOp("lightning", C(1)),
                new ChannelOrbOp("frost", C(1)),
                new ChannelOrbOp("dark", C(1))), upgraded ? [] : [CardKeyword.Exhaust]),

            Skl("Reboot", "重启", "Reboot", 0, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                VanillaOp("shuffle_unexhausted_into_draw"),
                new DrawCardsOp(C(Rank(4, 6)))), [CardKeyword.Exhaust]),

            Atk("Refract", "折射", "Refract", 3, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(10, 13)), C(2, false), DamageProps.Powered),
                new ChannelOrbOp("glass", C(2)))),

            Atk("RocketPunch", "火箭飞拳", "Rocket Punch", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(13, 14)), C(1, false), DamageProps.Powered),
                new DrawCardsOp(C(Rank(1, 2)))),
                passives: SsaRegion.FromOps(
                    new OnEventOp("status_generated", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                        new ModifyCardOp(SelfCard, CardModKind.CostDelta, C(-1, false), CardModLifetime.UntilPlayed))))),

            Skl("Scavenge", "内存清理", "Scavenge", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new ExhaustCardsOp(sel),
                new ModifyPowerOp(Player, "energy_next_turn", C(Rank(2, 3))))),

            Atk("Scrape", "刮削", "Scrape", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(7, 10)), C(1, false), DamageProps.Powered),
                new DrawCardsOp(C(Rank(4, 5)), dr),
                new ForEachOp(dr, SsaRegion.WithParams([it],
                    new CheckCardOp(it, "non_zero_cost", chk),
                    new IfOp(chk, SsaRegion.FromOps(new DiscardCardsOp(it))))))),

            Skl("ShadowShield", "暗影之盾", "Shadow Shield", 2, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Rank(11, 15)), DamageProps.Powered),
                new ChannelOrbOp("dark", C(1)))),

            Atk("Shatter", "打碎", "Shatter", 1, CardRarity.Rare, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(Rank(7, 11)), C(1, false), DamageProps.Powered),
                new EvokeOrbOp("all", C(2))), [CardKeyword.Exhaust]),

            Skl("SignalBoost", "信号增强", "Signal Boost", Rank(1, 0), CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new ApplyRuleOp("defect_signal_boost")), [CardKeyword.Exhaust]),

            Skl("Skim", "快速检索", "Skim", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(Rank(3, 4))))),

            Pwr("Smokestack", "烟囱", "Smokestack", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("status_generated", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new DealDamageOp(AllEnemies, C(Rank(5, 7)), C(1, false), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Pwr("Spinner", "旋转工艺", "Spinner", 1, CardRarity.Rare, () =>
            {
                var eachTurn = new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ChannelOrbOp("glass", C(1))), Algebra: PowerAlgebraKind.AdditiveGroup);
                return upgraded
                    ? SsaRegion.FromOps(new ChannelOrbOp("glass", C(1)), eachTurn)
                    : SsaRegion.FromOps(eachTurn);
            }),

            Pwr("Storm", "雷暴", "Storm", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                GuardCardEvent("card_played", EventLifetime.Combat, "power", [new ChannelOrbOp("lightning", C(Rank(1, 2)))],
                    algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("StrikeDefect", "打击", "Strike", 1, CardRarity.Basic, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(6, 9)), C(1, false), DamageProps.Powered))),

            Pwr("Subroutine", "子程序", "Subroutine", Rank(1, 0), CardRarity.Uncommon, () => SsaRegion.FromOps(
                GuardCardEvent("card_played", EventLifetime.Combat, "power", [new GainResourceOp("energy", C(1))],
                    algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("Sunder", "分离", "Sunder", 3, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(26, 34)), C(1, false), DamageProps.Powered, FatalCountResult: kills),
                new CompareIntOp(V(kills), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new GainResourceOp("energy", C(3)))))),

            Skl("Supercritical", "超临界态", "Supercritical", 0, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainResourceOp("energy", C(Rank(4, 6)))), [CardKeyword.Exhaust]),

            Atk("SweepingBeam", "扫荡射线", "Sweeping Beam", 1, CardRarity.Common, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(Rank(6, 9)), C(1, false), DamageProps.Powered),
                new DrawCardsOp(C(1)))),

            Skl("Synchronize", "同步", "Synchronize", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new QueryStatOp(Player, "unique_orb_count", cnt),
                new RatioScaleOp(cnt, Rank(1, 2), 1, st),
                new ModifyPowerOp(Player, "focus_this_turn", V(st)))),

            Atk("Synthesis", "人工合成", "Synthesis", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(14, 20)), C(1, false), DamageProps.Powered),
                new ModifyCardCostRuleOp("power", C(0, false), EventLifetime.Combat, C(1, false), HandOrPlayOnly: true))),

            Skl("Tempest", "暴风雨", "Tempest", 0, CardRarity.Uncommon, TargetMode.Self, _ => WithEnergyXBonus(upgraded, times => new ChannelOrbOp("lightning", times)), hasCostX: true),

            Atk("TeslaCoil", "特斯拉线圈", "Tesla Coil", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(3, 4)), C(1, false), DamageProps.Powered),
                new TriggerOrbPassiveOp("lightning", C(Rank(1, 2)), tgt))),

            Pwr("Thunder", "雷霆", "Thunder", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("lightning_evoked", EventLifetime.Combat, SsaRegion.WithParams([evActor],
                    new DealDamageOp(new TargetExpr.BoundActor(evActor), C(Rank(8, 11)), C(1, false), DamageProps.Unpowered)),
                    Algebra: PowerAlgebraKind.AdditiveGroup))),

            Pwr("TrashToTreasure", "化废为宝", "Trash to Treasure", Rank(1, 0), CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("status_generated", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new ChannelOrbOp("random", C(1))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Turbo", "内核加速", "TURBO", 0, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainResourceOp("energy", C(Rank(2, 3))),
                new InstantiateTokenOp("void", null, false, C(1), toks),
                new MoveCardsOp(toks, ZoneId.Discard))),

            Atk("Uproar", "骚动", "Uproar", 2, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Rank(6, 8)), C(2, false), DamageProps.Powered),
                new SampleZoneOp(ZoneId.Draw, C(1, false), "attack", bag),
                new AutoPlayOp(bag))),

            Skl("Voltaic", "电流相生", "Voltaic", 3, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new QueryCounterOp("lightning_channeled_combat", cnt),
                new ChannelOrbOp("lightning", V(cnt))), upgraded ? [] : [CardKeyword.Exhaust]),

            Skl("WhiteNoise", "白噪声", "White Noise", Rank(1, 0), CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new SamplePoolOp("current_character_pool", C(1, false), "power", toks),
                new ModifyCardOp(toks, CardModKind.MakeFree, C(0, false), CardModLifetime.ThisTurn),
                new MoveCardsOp(toks, ZoneId.Hand)), [CardKeyword.Exhaust]),

            Skl("Zap", "电击", "Zap", Rank(1, 0), CardRarity.Basic, TargetMode.Self, _ => SsaRegion.FromOps(
                new ChannelOrbOp("lightning", C(1))))
        ];
    }
}
