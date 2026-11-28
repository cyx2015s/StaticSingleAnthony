using StaticSingleAnthony.IR;
using static StaticSingleAnthony.Core.VanillaCatalogBuilder;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Complete 86-card native Regent catalog lowered into StaticSingleAnthony SSA IR.
/// </summary>
public static class RegentCatalog
{
    private const string Pfx = "Regent";

    private static SsaCard Atk(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> body, CardKeyword[]? kw = null, int starCost = -1, bool hasCostX = false, bool hasStarX = false, SsaRegion? passives = null) =>
        MakeAttack(Pfx, id, zh, en, cost, rarity, target, body, kw, starCost: starCost, hasCostX: hasCostX, hasStarCostX: hasStarX, passives: passives);

    private static SsaCard Skl(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> body, CardKeyword[]? kw = null, int starCost = -1, bool hasCostX = false, bool hasStarX = false, SsaRegion? passives = null) =>
        MakeSkill(Pfx, id, zh, en, cost, rarity, target, body, kw, starCost: starCost, hasCostX: hasCostX, hasStarCostX: hasStarX, passives: passives);

    private static SsaCard Pwr(string id, string zh, string en, int cost, CardRarity rarity,
        Func<SsaRegion> body, CardKeyword[]? kw = null, int starCost = -1, bool hasStarX = false) =>
        MakePower(Pfx, id, zh, en, cost, rarity, body, kw, starCost: starCost, hasStarCostX: hasStarX);

    public static IReadOnlyList<SsaCard> BuildAll()
    {
        SsaValue bag = Val("%bag", SsaType.CardBag);
        SsaValue sel = Val("%sel", SsaType.CardBag);
        SsaValue toks = Val("%toks", SsaType.CardBag);
        SsaValue cp = Val("%cp", SsaType.CardBag);
        SsaValue cnt = Val("%cnt", SsaType.Int);
        SsaValue st = Val("%st", SsaType.Int);
        SsaValue scaled = Val("%scaled", SsaType.Int);
        SsaValue sum = Val("%sum", SsaType.Int);
        SsaValue cond = Val("%cond", SsaType.Bool);
        SsaValue kills = Val("%kills", SsaType.Int);
        SsaValue evCard = Val("%ev_card", SsaType.CardRef);
        SsaValue evActor = Val("%ev_actor", SsaType.Actor);

        return
        [
            Skl("Alignment", "星位序列", "Alignment", 0, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("energy", C(2))), starCost: 2),

            Pwr("Arsenal", "武器库", "Arsenal", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("card_generated", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new ModifyPowerOp(Player, "strength", C(1))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("AstralPulse", "星界脉冲", "Astral Pulse", 0, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(6), C(2, false), DamageProps.Powered)), starCost: 3),

            Atk("BeatIntoShape", "锻打成型", "Beat into Shape", 1, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(5), C(1, false), DamageProps.Powered),
                new GainResourceOp("forge", C(5)),
                new QueryCounterOp("prior_attack_hits_target", cnt),
                new RatioScaleOp(cnt, 5, 1, scaled),
                new GainResourceOp("forge", V(scaled)))),

            Skl("Begone", "下去！", "BEGONE!", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new TransformCardsOp(sel, "minion_strike"))),

            Skl("BigBang", "大爆炸", "Big Bang", 0, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(1)),
                new GainResourceOp("energy", C(1)),
                new GainResourceOp("star", C(1)),
                new GainResourceOp("forge", C(5))), [CardKeyword.Exhaust]),

            Pwr("BlackHole", "黑洞", "Black Hole", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("star_gained_or_spent", EventLifetime.Combat, SsaRegion.FromOps(
                    new DealDamageOp(AllEnemies, C(3), C(1, false), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("Bombardment", "轰击", "Bombardment", 3, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(18), C(1, false), DamageProps.Powered)), [CardKeyword.Exhaust],
                passives: SsaRegion.FromOps(
                    new OnEventOp("turn_start", EventLifetime.WhileInZone, SsaRegion.FromOps(
                        new AutoPlayOp(SelfCard)), RequiredSelfZone: ZoneId.Exhaust))),

            Skl("Bulwark", "铸墙", "Bulwark", 2, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(12), DamageProps.Powered),
                new GainResourceOp("forge", C(10)))),

            Skl("BundleOfJoy", "新生之喜", "Bundle of Joy", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new SamplePoolOp("colorless_pool", C(3), "any", toks),
                new MoveCardsOp(toks, ZoneId.Hand)), [CardKeyword.Exhaust]),

            Atk("CelestialMight", "天穹之力", "Celestial Might", 2, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(6), C(3, false), DamageProps.Powered))),

            Skl("Charge", "冲锋！！", "CHARGE!!", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Draw, SelectionMode.Exact, C(2, false), "any", sel),
                new TransformCardsOp(sel, "minion_dive_bomb"))),

            Pwr("ChildOfTheStars", "群星之子", "Child of the Stars", 1, CardRarity.Uncommon, () =>
            {
                var evAmt = Val("%ev_amt", SsaType.Int);
                var scaledBlk = Val("%scaled_blk", SsaType.Int);
                return SsaRegion.FromOps(
                    new OnEventOp("star_spent", EventLifetime.Combat, SsaRegion.FromOps(
                        new QueryStatOp(Player, "event_amount", evAmt),
                        new RatioScaleOp(evAmt, 2, 1, scaledBlk, UpgradableMultiplier: true, UpgradableDivisor: false),
                        new GainBlockOp(Player, V(scaledBlk), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup));
            }),

            Skl("CloakOfStars", "群星斗篷", "Cloak of Stars", 0, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(7), DamageProps.Powered)), starCost: 1),

            Atk("CollisionCourse", "碰撞轨迹", "Collision Course", 0, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(10), C(1, false), DamageProps.Powered),
                new InstantiateTokenOp("debris", null, false, C(1), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Atk("Comet", "彗星", "Comet", 0, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(33), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(tgt, "weak", C(3)),
                new ModifyPowerOp(tgt, "vulnerable", C(3))), starCost: 5),

            Skl("Conqueror", "征服者", "Conqueror", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new GainResourceOp("forge", C(3)),
                VanillaOp("double_sovereign_blade_target", target: tgt))),

            Skl("Convergence", "汇流", "Convergence", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new ApplyRuleOp("retain_hand_this_turn"),
                new ModifyPowerOp(Player, "energy_next_turn", C(1)),
                new ModifyPowerOp(Player, "star_next_turn", C(1)))),

            Skl("CosmicIndifference", "宇宙冷漠", "Cosmic Indifference", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(6), DamageProps.Powered),
                new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, C(1, false), "any", sel),
                new MoveCardsOp(sel, ZoneId.Draw, ZoneId.Discard, ZoneEdge.Top))),

            Atk("CrashLanding", "迫降", "Crash Landing", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(21), C(1, false), DamageProps.Powered),
                new QueryStatOp(Player, "hand_space", cnt),
                new InstantiateTokenOp("debris", null, false, V(cnt), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Atk("CrescentSpear", "新月长矛", "Crescent Spear", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("star_cost_cards_owned", cnt),
                new RatioScaleOp(cnt, 2, 1, scaled),
                new AddIntOp(C(8), V(scaled), sum),
                new DealDamageOp(tgt, V(sum), C(1, false), DamageProps.Powered)), starCost: 1),

            Atk("CrushUnder", "下砸", "Crush Under", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(8), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(AllEnemies, "strength_loss_this_turn", C(1)))),

            Skl("DecisionsDecisions", "抉择，抉择", "Decisions, Decisions", 0, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(3)),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "skill", sel),
                new RepeatOp(C(3, false), SsaRegion.FromOps(new AutoPlayOp(sel)))), [CardKeyword.Exhaust], starCost: 6),

            Skl("DefendRegent", "防御", "Defend", 1, CardRarity.Basic, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(5), DamageProps.Powered))),

            Atk("Devastate", "葬送", "Devastate", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(35), C(1, false), DamageProps.Powered)), starCost: 4),

            Atk("DyingStar", "星灭", "Dying Star", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(9), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(AllEnemies, "strength_loss_this_turn", C(9))), [CardKeyword.Ethereal], starCost: 3),

            Atk("FallingStar", "陨星", "Falling Star", 0, CardRarity.Basic, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(8), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(tgt, "weak", C(1)),
                new ModifyPowerOp(tgt, "vulnerable", C(1))), starCost: 2),

            Skl("ForegoneConclusion", "既定事项", "Foregone Conclusion", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new SelectCardsOp(ZoneId.Draw, SelectionMode.Exact, C(2), "any", sel),
                    new MoveCardsOp(sel, ZoneId.Hand, ZoneId.Draw),
                    new RemoveSelfPowerOp())))),

            Pwr("Furnace", "熔炉", "Furnace", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainResourceOp("forge", C(5))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("GammaBlast", "伽马爆破", "Gamma Blast", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(13), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(tgt, "weak", C(2)),
                new ModifyPowerOp(tgt, "vulnerable", C(2))), starCost: 3),

            Skl("GatherLight", "收集光辉", "Gather Light", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(8), DamageProps.Powered),
                new GainResourceOp("star", C(1)))),

            Pwr("Genesis", "创世纪", "Genesis", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainResourceOp("star", C(2))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Glimmer", "微光", "Glimmer", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(3)),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new MoveCardsOp(sel, ZoneId.Draw, ZoneId.Hand, ZoneEdge.Top))),

            Skl("Glitterstream", "流光溢彩", "Glitterstream", 2, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(11), DamageProps.Powered),
                new ModifyPowerOp(Player, "block_next_turn", C(5)))),

            Skl("Glow", "辉光", "Glow", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("star", C(1)),
                new DrawCardsOp(C(1)),
                new ModifyPowerOp(Player, "draw_next_turn", C(1)))),

            Skl("Guards", "护驾！！！", "GUARDS!!!", 2, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Hand, SelectionMode.UpTo, C(99, false), "any", sel),
                new TransformCardsOp(sel, "minion_sacrifice")), [CardKeyword.Exhaust]),

            Atk("GuidingStar", "引导之星", "Guiding Star", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(12), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(Player, "draw_next_turn", C(2))), starCost: 1),

            Atk("HeavenlyDrill", "天际钻头", "Heavenly Drill", 0, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new CompareIntOp(V(SsaPrelude.EnergyXValue), CompareOp.GreaterOrEqual, C(4, false), cond),
                new IfOp(cond,
                    Then: SsaRegion.FromOps(
                        new RatioScaleOp(SsaPrelude.EnergyXValue, 2, 1, scaled, UpgradableMultiplier: false, UpgradableDivisor: false),
                        new YieldOp(scaled)),
                    Else: SsaRegion.FromOps(new YieldOp(SsaPrelude.EnergyXValue)),
                    Result: sum),
                new DealDamageOp(tgt, C(8), V(sum), DamageProps.Powered)), hasCostX: true),

            Atk("Hegemony", "霸权", "Hegemony", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(15), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(Player, "energy_next_turn", C(2)))),

            Atk("HeirloomHammer", "传承之锤", "Heirloom Hammer", 2, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(20), C(1, false), DamageProps.Powered),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "colorless", sel),
                new CloneCardOp(sel, C(1, false), cp),
                new MoveCardsOp(cp, ZoneId.Hand))),

            Skl("HiddenCache", "隐秘藏品", "Hidden Cache", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("star", C(1)),
                new ModifyPowerOp(Player, "star_next_turn", C(3)))),

            Skl("IAmInvincible", "所向无敌", "I Am Invincible", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(10), DamageProps.Powered)),
                passives: SsaRegion.FromOps(
                    new OnEventOp("turn_end", EventLifetime.WhileInZone, SsaRegion.FromOps(
                        new QueryStatOp(Player, "top_of_draw", st),
                        new CompareIntOp(V(st), CompareOp.GreaterThan, C(0, false), cond),
                        new IfOp(cond, SsaRegion.FromOps(new AutoPlayOp(SelfCard)))), RequiredSelfZone: ZoneId.Draw))),

            Atk("KinglyKick", "王者之踢", "Kingly Kick", 4, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(27), C(1, false), DamageProps.Powered)),
                passives: SsaRegion.FromOps(
                    new OnEventOp("self_drawn", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                        new ModifyCardOp(SelfCard, CardModKind.CostDelta, C(-1, false), CardModLifetime.Combat))))),

            Atk("KinglyPunch", "王者之拳", "Kingly Punch", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(8), C(1, false), DamageProps.Powered)),
                passives: SsaRegion.FromOps(
                    new OnEventOp("self_drawn", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                        new ModifyCardOp(SelfCard, CardModKind.DamageDelta, C(4), CardModLifetime.Combat))))),

            Atk("KnockoutBlow", "决胜一击", "Knockout Blow", 3, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(30), C(1, false), DamageProps.Powered, FatalCountResult: kills),
                new CompareIntOp(V(kills), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new GainResourceOp("star", C(5)))))),

            Skl("KnowThyPlace", "何人僭越", "Know Thy Place", 0, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new ModifyPowerOp(tgt, "weak", C(1)),
                new ModifyPowerOp(tgt, "vulnerable", C(1))), [CardKeyword.Exhaust]),

            Atk("LunarBlast", "月面射击", "Lunar Blast", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("skills_played_this_turn", cnt),
                new DealDamageOp(tgt, C(4), V(cnt), DamageProps.Powered))),

            Atk("MakeItSo", "如此甚好", "Make It So", 0, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(6), C(1, false), DamageProps.Powered)),
                passives: SsaRegion.FromOps(
                    GuardCardEvent("card_played", EventLifetime.WhileInZone, "skill",
                    [
                        new QueryCounterOp("skills_played_this_turn", cnt),
                        new CompareIntOp(V(cnt), CompareOp.GreaterThan, C(0, false), cond),
                        new IfOp(cond, SsaRegion.FromOps(
                            new RatioScaleOp(cnt, 1, 3, scaled, UpgradableMultiplier: false, UpgradableDivisor: false),
                            new RatioScaleOp(scaled, 3, 1, sum, UpgradableMultiplier: false, UpgradableDivisor: false),
                            new CompareIntOp(V(cnt), CompareOp.Equal, V(sum), Val("%cond_mod", SsaType.Bool)),
                            new IfOp(Val("%cond_mod", SsaType.Bool), SsaRegion.FromOps(
                                new MoveCardsOp(SelfCard, ZoneId.Hand, ZoneId.Discard)))))
                    ], requiredSelfZone: ZoneId.Discard))),

            Skl("ManifestAuthority", "君权自授", "Manifest Authority", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(7), DamageProps.Powered),
                new SamplePoolOp("colorless_pool", C(1), "any", toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Atk("MeteorShower", "流星雨", "Meteor Shower", 0, CardRarity.Ancient, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(14), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(AllEnemies, "weak", C(2)),
                new ModifyPowerOp(AllEnemies, "vulnerable", C(2))), starCost: 2),

            Pwr("MonarchsGaze", "王之凝视", "Monarch's Gaze", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("attack_damages_enemy", EventLifetime.Combat, SsaRegion.WithParams([evActor],
                    new ModifyPowerOp(new TargetExpr.BoundActor(evActor), "strength_loss_this_turn", C(1))),
                    Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Monologue", "独白", "Monologue", 0, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new OnEventOp("card_played", EventLifetime.ThisTurn, SsaRegion.WithParams([evCard],
                    new ModifyPowerOp(Player, "strength_this_turn", C(1)))))),

            Pwr("NeutronAegis", "中子护盾", "Neutron Aegis", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "plating", C(8))), starCost: 5),

            Pwr("Orbit", "环绕轨道", "Orbit", 2, CardRarity.Uncommon, () =>
            {
                var cur = Val("%cur", SsaType.Int);
                var evAmt = Val("%ev_amt", SsaType.Int);
                var used = Val("%used", SsaType.Int);
                return SsaRegion.FromOps(
                    new OnEventOp("energy_spent", EventLifetime.Combat, SsaRegion.FromOps(
                        new ReadStateOp("spent", cur),
                        new QueryStatOp(Player, "event_amount", evAmt),
                        new AddIntOp(V(cur), V(evAmt), sum),
                        new RatioScaleOp(sum, 1, 4, cnt, UpgradableMultiplier: false, UpgradableDivisor: false),
                        new RatioScaleOp(cnt, 4, 1, used, UpgradableMultiplier: false, UpgradableDivisor: false),
                        new SubIntOp(V(sum), V(used), scaled),
                        new WriteStateOp("spent", V(scaled)),
                        new ReadStateOp("amt", st),
                        new RepeatOp(V(cnt), SsaRegion.FromOps(
                            new GainResourceOp("energy", V(st))))),
                        Algebra: PowerAlgebraKind.AdditiveGroup,
                        StateSlots:
                        [
                            new PowerStateSlot("spent", SsaType.Int, C(0, false)),
                            new PowerStateSlot("amt", SsaType.Int, C(1, false), ExposedAsAmount: true)
                        ]));
            }),

            Pwr("PaleBlueDot", "暗淡蓝点", "Pale Blue Dot", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("turn_end", EventLifetime.Combat, SsaRegion.FromOps(
                    new QueryCounterOp("cards_played_this_turn", cnt),
                    new CompareIntOp(V(cnt), CompareOp.GreaterOrEqual, C(5, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(new ModifyPowerOp(Player, "draw_next_turn", C(1))))),
                    Algebra: PowerAlgebraKind.AdditiveGroup))),

            Pwr("Parry", "招架", "Parry", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new ApplyRuleOp("regent_sovereign_blade_block", C(10)))),

            Skl("ParticleWall", "粒子墙", "Particle Wall", 0, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(9), DamageProps.Powered),
                new MoveCardsOp(SelfCard, ZoneId.Hand, ZoneId.Play)), starCost: 2),

            Skl("Patter", "星星点点", "Patter", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(8), DamageProps.Powered),
                new ModifyPowerOp(Player, "vigor", C(2)))),

            Atk("PhotonCut", "光子切割", "Photon Cut", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(10), C(1, false), DamageProps.Powered),
                new DrawCardsOp(C(1)),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new MoveCardsOp(sel, ZoneId.Draw, ZoneId.Hand, ZoneEdge.Top))),

            Pwr("PillarOfCreation", "创世之柱", "Pillar of Creation", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("card_generated", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new GainBlockOp(Player, C(2), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Prophesize", "预言", "Prophesize", 2, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(6)))),

            Skl("Quasar", "类星体", "Quasar", 0, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new SamplePoolOp("colorless_pool", C(3, false), "any", toks),
                new SelectFromBagOp(toks, C(1, false), sel),
                new MoveCardsOp(sel, ZoneId.Hand)), starCost: 2),

            Atk("Radiate", "辐射", "Radiate", 0, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new QueryCounterOp("stars_gained_this_turn", cnt),
                new DealDamageOp(AllEnemies, C(3), V(cnt), DamageProps.Powered))),

            Skl("RefineBlade", "淬炼刀刃", "Refine Blade", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("forge", C(8)),
                new ModifyPowerOp(Player, "energy_next_turn", C(1)))),

            Skl("Reflect", "倒映", "Reflect", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(15), DamageProps.Powered),
                VanillaOp("reflect_blocked_damage_turn")), starCost: 3),

            Skl("Resonance", "共鸣", "Resonance", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "strength", C(1)),
                new ModifyPowerOp(AllEnemies, "strength", C(-1))), starCost: 2),

            Skl("RoyalGamble", "胜券在王", "Royal Gamble", 0, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("star", C(9))), [CardKeyword.Exhaust], starCost: 5),

            Pwr("Royalties", "王国资产", "Royalties", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new ApplyRuleOp("regent_royalties_gold", C(30)))),

            Pwr("SeekingEdge", "追踪之刃", "Seeking Edge", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new ApplyRuleOp("regent_sovereign_blade_all"),
                new GainResourceOp("forge", C(7)))),

            Atk("SevenStars", "七星", "Seven Stars", 2, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(7), C(7, false), DamageProps.Powered)), starCost: 7),

            Atk("ShiningStrike", "明耀打击", "Shining Strike", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(8), C(1, false), DamageProps.Powered),
                new GainResourceOp("star", C(2)),
                new MoveCardsOp(SelfCard, ZoneId.Draw, ZoneId.Play, ZoneEdge.Top))),

            Atk("SolarStrike", "太阳打击", "Solar Strike", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(9), C(1, false), DamageProps.Powered),
                new GainResourceOp("star", C(1)))),

            Pwr("SpectrumShift", "光谱偏移", "Spectrum Shift", 2, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new SamplePoolOp("colorless_pool", C(1), "any", toks),
                    new MoveCardsOp(toks, ZoneId.Hand)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("SpoilsOfBattle", "战利品", "Spoils of Battle", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("forge", C(6)),
                new DrawCardsOp(C(2)))),

            Atk("Stardust", "星尘", "Stardust", 0, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(RandomEnemy, C(5), new IntExpr.XParam("star"), DamageProps.Powered)), hasStarX: true),

            Atk("StrikeRegent", "打击", "Strike", 1, CardRarity.Basic, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(6), C(1, false), DamageProps.Powered))),

            Skl("SummonForth", "征召上前", "Summon Forth", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new InstantiateTokenOp("sovereign_blade", null, false, C(1, false), toks),
                new MoveCardsOp(toks, ZoneId.Hand),
                new GainResourceOp("forge", C(8)))),

            Atk("Supermassive", "超质量体", "Supermassive", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("cards_generated_combat", cnt),
                new RatioScaleOp(cnt, 3, 1, scaled),
                new AddIntOp(C(5), V(scaled), sum),
                new DealDamageOp(tgt, V(sum), C(1, false), DamageProps.Powered))),

            Pwr("SwordSage", "剑圣", "Sword Sage", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new ApplyRuleOp("regent_sovereign_blade_replay", C(1)))),

            Skl("Terraforming", "地形改造", "Terraforming", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "vigor", C(7)))),

            Pwr("TheSealedThrone", "封印王座", "The Sealed Throne", 1, CardRarity.Ancient, () => SsaRegion.FromOps(
                new OnEventOp("card_played", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new GainResourceOp("star", C(1))), Algebra: PowerAlgebraKind.AdditiveGroup)), starCost: 3),

            Skl("TheSmith", "铸剑者", "The Smith", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("forge", C(30))), starCost: 4),

            Pwr("Tyranny", "暴政", "Tyranny", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new DrawCardsOp(C(1)),
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                    new ExhaustCardsOp(sel)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Venerate", "崇拜", "Venerate", 1, CardRarity.Basic, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("star", C(2)))),

            Pwr("VoidForm", "虚空形态", "Void Form", 3, CardRarity.Rare, () => SsaRegion.FromOps(
                VanillaOp("end_turn"),
                new ApplyRuleOp("regent_void_form", C(2))), [CardKeyword.Ethereal]),

            Atk("WroughtInWar", "战火铸就", "Wrought in War", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(7), C(1, false), DamageProps.Powered),
                new GainResourceOp("forge", C(7))))
        ];
    }
}
