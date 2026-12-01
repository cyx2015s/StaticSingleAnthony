using StaticSingleAnthony.IR;
using static StaticSingleAnthony.Core.VanillaCatalogBuilder;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Complete 86-card native Necrobinder catalog lowered into StaticSingleAnthony SSA IR.
/// </summary>
public static class NecrobinderCatalog
{
    private const string Pfx = "Necrobinder";

    private static SsaCard Atk(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> body, CardKeyword[]? kw = null, bool hasCostX = false, SsaRegion? passives = null) =>
        MakeAttack(Pfx, id, zh, en, cost, rarity, target, body, kw, hasCostX: hasCostX, passives: passives);

    private static SsaCard Skl(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> body, CardKeyword[]? kw = null, bool hasCostX = false, SsaRegion? passives = null) =>
        MakeSkill(Pfx, id, zh, en, cost, rarity, target, body, kw, hasCostX: hasCostX, passives: passives);

    private static SsaCard Pwr(string id, string zh, string en, int cost, CardRarity rarity,
        Func<SsaRegion> body, CardKeyword[]? kw = null) =>
        MakePower(Pfx, id, zh, en, cost, rarity, body, kw);

    public static IReadOnlyList<SsaCard> BuildAll()
    {
        SsaValue bag = Val("%bag", SsaType.CardBag);
        SsaValue sel = Val("%sel", SsaType.CardBag);
        SsaValue rnd = Val("%rnd", SsaType.CardBag);
        SsaValue toks = Val("%toks", SsaType.CardBag);
        SsaValue flag = Val("%flag", SsaType.Bool);
        SsaValue cnt = Val("%cnt", SsaType.Int);
        SsaValue st = Val("%st", SsaType.Int);
        SsaValue scaled = Val("%scaled", SsaType.Int);
        SsaValue sum = Val("%sum", SsaType.Int);
        SsaValue cond = Val("%cond", SsaType.Bool);
        SsaValue evCard = Val("%ev_card", SsaType.CardRef);
        SsaValue evActor = Val("%ev_actor", SsaType.Actor);

        return
        [
            Skl("Afterlife", "来生", "Afterlife", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("osty_summon", C(6))), [CardKeyword.Exhaust]),

            Atk("BansheesCry", "女妖之嚎", "Banshee's Cry", 9, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(33), C(1, false), DamageProps.Powered),
                new QueryCounterOp("ethereal_cards_played_combat", cnt),
                new RatioScaleOp(cnt, 2, 1, scaled, UpgradableMultiplier: false, UpgradableDivisor: false),
                new SubIntOp(C(0, false), V(scaled), sum),
                new ModifyCardOp(SelfCard, CardModKind.CostDelta, V(sum), CardModLifetime.Combat))),

            Atk("BlightStrike", "荒疫打击", "Blight Strike", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(8), C(1, false), DamageProps.Powered, DealtResult: cnt),
                new ModifyPowerOp(tgt, "doom", V(cnt)))),

            Skl("Bodyguard", "护卫", "Bodyguard", 1, CardRarity.Basic, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("osty_summon", C(5)))),

            Atk("BoneShards", "碎骨", "Bone Shards", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new QueryStatOp(Player, "osty_alive", st),
                new CompareIntOp(V(st), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(
                    VanillaOp("osty_all_damage", 9, isDamage: true),
                    new GainBlockOp(Player, C(9), DamageProps.Powered),
                    VanillaOp("kill_osty"))))),

            Skl("BorrowedTime", "预借时间", "Borrowed Time", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("energy", C(4)),
                VanillaOp("increase_all_costs_turn", 1))),

            Atk("Bury", "埋葬", "Bury", 4, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(52), C(1, false), DamageProps.Powered))),

            Pwr("Calcify", "钙化", "Calcify", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new ApplyRuleOp("necro_calcify", C(4)))),

            Pwr("CallOfTheVoid", "虚空之唤", "Call of the Void", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new SamplePoolOp("current_character_pool", C(1), "any", toks),
                    new ModifyCardOp(toks, CardModKind.AddEthereal, C(1, false), CardModLifetime.Combat),
                    new MoveCardsOp(toks, ZoneId.Hand)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("CaptureSpirit", "捕捉灵魂", "Capture Spirit", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(3), C(1, false), DamageProps.Unblockable),
                new InstantiateTokenOp("soul", null, false, C(3), toks),
                new MoveCardsOp(toks, ZoneId.Draw))),

            Skl("Cleanse", "洁净", "Cleanse", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("osty_summon", C(3)),
                new SelectCardsOp(ZoneId.Draw, SelectionMode.Exact, C(1, false), "any", sel),
                new ExhaustCardsOp(sel))),

            Pwr("Countdown", "倒数计时", "Countdown", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ModifyPowerOp(RandomEnemy, "doom", C(6))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Pwr("DanseMacabre", "死亡之舞", "Danse Macabre", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                GuardCardEvent("card_played", EventLifetime.Combat, "cost_at_least_2", [new GainBlockOp(Player, C(4), DamageProps.Unpowered)],
                    algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("DeathMarch", "死亡行军", "Death March", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("cards_drawn_this_turn", cnt),
                new RatioScaleOp(cnt, 4, 1, scaled),
                new AddIntOp(C(8), V(scaled), sum),
                new DealDamageOp(tgt, V(sum), C(1, false), DamageProps.Powered))),

            Skl("Deathbringer", "死亡使者", "Deathbringer", 2, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new ModifyPowerOp(AllEnemies, "doom", C(21)),
                new ModifyPowerOp(AllEnemies, "weak", C(1)))),

            Skl("DeathsDoor", "死亡之门", "Death's Door", 1, CardRarity.Uncommon, TargetMode.Other, _ =>
            {
                var t2 = Val("%t2", SsaType.Int);
                var f0 = Val("%f0", SsaType.Int);
                var bonus = Val("%bonus_blk", SsaType.Int);
                var totalCnt = Val("%blk_cnt", SsaType.Int);
                return SsaRegion.FromOps(
                    new QueryStatOp(Player, "doom_applied_this_turn", st),
                    new CompareIntOp(V(st), CompareOp.GreaterThan, C(0, false), cond),
                    new IfOp(cond,
                        Then: SsaRegion.FromOps(new AddIntOp(C(2, false), C(0, false), t2), new YieldOp(t2)),
                        Else: SsaRegion.FromOps(new AddIntOp(C(0, false), C(0, false), f0), new YieldOp(f0)),
                        Result: bonus),
                    new AddIntOp(C(1, false), V(bonus), totalCnt),
                    new RepeatOp(V(totalCnt), SsaRegion.FromOps(new GainBlockOp(Player, C(6), DamageProps.Powered))));
            }),

            Atk("Debilitate", "摧残", "Debilitate", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(10), C(1, false), DamageProps.Powered),
                VanillaOp("double_vuln_weak", 2, target: tgt))),

            Skl("DefendNecrobinder", "防御", "Defend", 1, CardRarity.Basic, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(5), DamageProps.Powered))),

            Atk("Defile", "玷污", "Defile", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(13), C(1, false), DamageProps.Powered)), [CardKeyword.Ethereal]),

            Skl("Defy", "违逆", "Defy", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new GainBlockOp(Player, C(6), DamageProps.Powered),
                new ModifyPowerOp(tgt, "weak", C(1))), [CardKeyword.Ethereal]),

            Skl("Delay", "拖延", "Delay", 2, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(11), DamageProps.Powered),
                new ModifyPowerOp(Player, "energy_next_turn", C(1)))),

            Pwr("Demesne", "领域", "Demesne", 3, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainResourceOp("energy", C(1)),
                    new DrawCardsOp(C(1))), Algebra: PowerAlgebraKind.AdditiveGroup)), [CardKeyword.Ethereal]),

            Pwr("DevourLife", "吞噬生命", "Devour Life", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("card_played", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new CheckCardOp(evCard, "soul", flag),
                    new IfOp(flag, SsaRegion.FromOps(new GainResourceOp("osty_summon", C(1))))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Dirge", "挽歌", "Dirge", 0, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new RepeatOp(new IntExpr.XParam("energy"), SsaRegion.FromOps(new GainResourceOp("osty_summon", C(3)))),
                new InstantiateTokenOp("soul", null, false, new IntExpr.XParam("energy"), toks),
                new MoveCardsOp(toks, ZoneId.Draw)), [CardKeyword.Exhaust], hasCostX: true),

            Atk("DrainPower", "能量汲取", "Drain Power", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(10), C(1, false), DamageProps.Powered),
                new SampleZoneOp(ZoneId.Discard, C(2, false), "any", rnd),
                new UpgradeCardsOp(rnd))),

            Skl("Dredge", "清淤", "Dredge", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, C(3, false), "any", sel),
                new MoveCardsOp(sel, ZoneId.Hand, ZoneId.Discard)), [CardKeyword.Exhaust]),

            Skl("Eidolon", "幻景", "Eidolon", 2, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Exhaust, "ethereal", bag),
                new AutoPlayOp(bag)), [CardKeyword.Exhaust]),

            Skl("EndOfDays", "末日降临", "End of Days", 3, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new ModifyPowerOp(AllEnemies, "doom", C(29)),
                VanillaOp("kill_enemies_at_doom_threshold"))),

            Skl("EnfeeblingTouch", "弱化之触", "Enfeebling Touch", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new ModifyPowerOp(tgt, "strength_loss_this_turn", C(8))), [CardKeyword.Ethereal]),

            Atk("Eradicate", "根除", "Eradicate", 0, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(11), new IntExpr.XParam("energy"), DamageProps.Powered)), [CardKeyword.Retain], hasCostX: true),

            Atk("Fear", "恐惧", "Fear", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(7), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(tgt, "vulnerable", C(1))), [CardKeyword.Ethereal]),

            Atk("Fetch", "取回", "Fetch", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                VanillaOp("osty_damage", 3, target: tgt, isDamage: true),
                new QueryStatOp(Player, "first_play_this_turn", st),
                new CompareIntOp(V(st), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new DrawCardsOp(C(1)))))),

            Atk("Flatten", "重压", "Flatten", 2, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                VanillaOp("osty_damage", 12, target: tgt, isDamage: true)),
                passives: SsaRegion.FromOps(
                    new OnEventOp("osty_attacked", EventLifetime.WhileInZone, SsaRegion.FromOps(
                        new ModifyCardOp(SelfCard, CardModKind.SetCost, C(0, false), CardModLifetime.ThisTurn))),
                    new OnEventOp("self_entered_combat", EventLifetime.WhileInZone, SsaRegion.FromOps(
                        new QueryCounterOp("osty_creature_attacks_this_turn", st),
                        new CompareIntOp(V(st), CompareOp.GreaterThan, C(0, false), cond),
                        new IfOp(cond, SsaRegion.FromOps(
                            new ModifyCardOp(SelfCard, CardModKind.SetCost, C(0, false), CardModLifetime.ThisTurn))))))),

            Pwr("ForbiddenGrimoire", "禁忌魔典", "Forbidden Grimoire", 2, CardRarity.Ancient, () => SsaRegion.FromOps(
                new ApplyRuleOp("necro_forbidden_grimoire")), [CardKeyword.Eternal]),

            Pwr("Friendship", "友谊", "Friendship", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "strength", C(-2)),
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainResourceOp("energy", C(1))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("GraveWarden", "守墓人", "Grave Warden", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(8), DamageProps.Powered),
                new InstantiateTokenOp("soul", null, false, C(1), toks),
                new MoveCardsOp(toks, ZoneId.Draw))),

            Atk("Graveblast", "坟冢爆射", "Graveblast", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(4), C(1, false), DamageProps.Powered),
                new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, C(1, false), "any", sel),
                new MoveCardsOp(sel, ZoneId.Hand, ZoneId.Discard)), [CardKeyword.Exhaust]),

            Atk("Hang", "吊杀", "Hang", 1, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(10), C(1, false), DamageProps.Powered),
                VanillaOp("double_same_card_damage", target: tgt))),

            Pwr("Haunt", "纠缠", "Haunt", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("card_played", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new CheckCardOp(evCard, "soul", flag),
                    new IfOp(flag, SsaRegion.FromOps(new DealDamageOp(new TargetExpr.RandomEnemy(), C(7), C(1, false), DamageProps.Unblockable)))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("HighFive", "击掌", "High Five", 2, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                VanillaOp("osty_all_damage", 11, isDamage: true),
                new ModifyPowerOp(AllEnemies, "vulnerable", C(2)))),

            Skl("Invoke", "唤起", "Invoke", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainResourceOp("osty_summon", C(2)),
                    new GainResourceOp("energy", C(2)),
                    new RemoveSelfPowerOp())))),

            Pwr("Lethality", "致死性", "Lethality", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new TurnCardMultiplierOp(CombatStatKind.Damage, "attack", C(50), C(1, false), EventLifetime.Combat)), [CardKeyword.Ethereal]),

            Skl("Melancholy", "忧郁", "Melancholy", 3, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(13), DamageProps.Powered)),
                passives: SsaRegion.FromOps(
                    new OnEventOp("creature_dies", EventLifetime.Combat, SsaRegion.FromOps(
                        new ModifyCardOp(SelfCard, CardModKind.CostDelta, C(-1, false), CardModLifetime.Combat))))),

            Atk("Misery", "苦难", "Misery", 0, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(7), C(1, false), DamageProps.Powered),
                VanillaOp("copy_target_debuffs", target: tgt))),

            Pwr("NecroMastery", "亡灵精通", "Necro Mastery", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new GainResourceOp("osty_summon", C(5)),
                new OnEventOp("osty_loses_hp", EventLifetime.Combat, SsaRegion.FromOps(
                    new QueryStatOp(Player, "event_amount", st),
                    new DealDamageOp(AllEnemies, V(st), C(1, false), DamageProps.Unblockable)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("NegativePulse", "负能量脉冲", "Negative Pulse", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(5), DamageProps.Powered),
                new ModifyPowerOp(AllEnemies, "doom", C(7)))),

            Pwr("Neurosurge", "精神过载", "Neurosurge", 0, CardRarity.Rare, () => SsaRegion.FromOps(
                new GainResourceOp("energy", C(3)),
                new DrawCardsOp(C(2)),
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ModifyPowerOp(Player, "doom", C(3, false))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("NoEscape", "无处可逃", "No Escape", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryPowerOp(tgt, "doom", cnt),
                new RatioScaleOp(cnt, 5, 10, scaled),
                new AddIntOp(C(10), V(scaled), sum),
                new ModifyPowerOp(tgt, "doom", V(sum)))),

            Skl("Oblivion", "湮灭", "Oblivion", 0, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                VanillaOp("oblivion_doom_per_play", 3, target: tgt))),

            Pwr("Pagestorm", "书页风暴", "Pagestorm", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("card_drawn", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new CheckCardOp(evCard, "ethereal", flag),
                    new IfOp(flag, SsaRegion.FromOps(new DrawCardsOp(C(1))))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Parse", "领会", "Parse", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(3))), [CardKeyword.Ethereal]),

            Atk("Poke", "戳击", "Poke", 0, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                VanillaOp("osty_damage", 6, target: tgt, isDamage: true))),

            Atk("Protector", "守护者", "Protector", 1, CardRarity.Ancient, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryStatOp(Player, "osty_max_hp", st),
                new AddIntOp(C(10), V(st), sum),
                VanillaOp("osty_damage", target: tgt, isDamage: true, amountExpr: V(sum)))),

            Skl("PullAggro", "吸引仇恨", "Pull Aggro", 2, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("osty_summon", C(4)),
                new GainBlockOp(Player, C(7), DamageProps.Powered))),

            Atk("PullFromBelow", "亡魂牵引", "Pull from Below", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("ethereal_cards_played_combat", cnt),
                new DealDamageOp(tgt, C(5), V(cnt), DamageProps.Powered))),

            Skl("Putrefy", "腐败", "Putrefy", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new ModifyPowerOp(tgt, "weak", C(2)),
                new ModifyPowerOp(tgt, "vulnerable", C(2))), [CardKeyword.Exhaust]),

            Atk("Rattle", "猛晃", "Rattle", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("osty_attacks_this_turn", cnt),
                new AddIntOp(C(1, false), V(cnt), sum),
                new RepeatOp(V(sum), SsaRegion.FromOps(VanillaOp("osty_damage", 7, target: tgt, isDamage: true))))),

            Skl("Reanimate", "死者苏生", "Reanimate", 3, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("osty_summon", C(20))), [CardKeyword.Exhaust]),

            Atk("Reap", "收割", "Reap", 3, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(27), C(1, false), DamageProps.Powered)), [CardKeyword.Retain]),

            Pwr("ReaperForm", "死神形态", "Reaper Form", 3, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("attack_damages_enemy", EventLifetime.Combat, SsaRegion.WithParams([evActor],
                    new QueryStatOp(Player, "event_amount", st),
                    new ModifyPowerOp(new TargetExpr.BoundActor(evActor), "doom", V(st))),
                    Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("Reave", "剥夺", "Reave", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(10), C(1, false), DamageProps.Powered),
                new InstantiateTokenOp("soul", null, false, C(1), toks),
                new MoveCardsOp(toks, ZoneId.Draw))),

            Atk("RightHandHand", "得力助手", "Right Hand Hand", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                VanillaOp("osty_damage", 4, target: tgt, isDamage: true)),
                passives: SsaRegion.FromOps(
                    GuardCardEvent("card_played", EventLifetime.WhileInZone, "cost_at_least_2",
                        [new MoveCardsOp(SelfCard, ZoneId.Hand, ZoneId.Discard)], requiredSelfZone: ZoneId.Discard))),

            Skl("Sacrifice", "牺牲", "Sacrifice", 1, CardRarity.Rare, TargetMode.Other, _ =>
            {
                var ostyMax = Val("%osty_max", SsaType.Int);
                return SsaRegion.FromOps(
                    new QueryStatOp(Player, "osty_alive", st),
                    new CompareIntOp(V(st), CompareOp.GreaterThan, C(0, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(
                        VanillaOp("kill_osty"),
                        new QueryStatOp(Player, "osty_max_hp", ostyMax),
                        new RatioScaleOp(ostyMax, 3, 1, scaled, UpgradableMultiplier: false, UpgradableDivisor: false),
                        new GainBlockOp(Player, V(scaled), DamageProps.Powered))));
            }, [CardKeyword.Retain]),

            Skl("Scourge", "鞭打", "Scourge", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new ModifyPowerOp(tgt, "doom", C(13)),
                new DrawCardsOp(C(1)))),

            Atk("SculptingStrike", "雕琢打击", "Sculpting Strike", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(9), C(1, false), DamageProps.Powered),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new ModifyCardOp(sel, CardModKind.AddEthereal, C(1, false), CardModLifetime.Combat))),

            Skl("Seance", "降灵", "Seance", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Draw, SelectionMode.Exact, C(1, false), "any", sel),
                new TransformCardsOp(sel, "soul")), [CardKeyword.Ethereal]),

            Pwr("SentryMode", "哨卫模式", "Sentry Mode", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new InstantiateTokenOp("sweeping_gaze", null, false, C(1), toks),
                    new MoveCardsOp(toks, ZoneId.Hand)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("Severance", "切断", "Severance", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(13), C(1, false), DamageProps.Powered),
                new InstantiateTokenOp("soul", null, false, C(1), toks),
                new MoveCardsOp(toks, ZoneId.Draw),
                new InstantiateTokenOp("soul", null, false, C(1), Val("%toks2", SsaType.CardBag)),
                new MoveCardsOp(Val("%toks2", SsaType.CardBag), ZoneId.Hand),
                new InstantiateTokenOp("soul", null, false, C(1), Val("%toks3", SsaType.CardBag)),
                new MoveCardsOp(Val("%toks3", SsaType.CardBag), ZoneId.Discard))),

            Skl("SharedFate", "命运同担", "Shared Fate", 0, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "strength", C(-2, false)),
                new ModifyPowerOp(tgt, "strength", C(-2))), [CardKeyword.Exhaust]),

            Pwr("Shroud", "厄运之衣", "Shroud", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("doom_applied", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainBlockOp(Player, C(3), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("SicEm", "紧追不放", "Sic 'Em", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                VanillaOp("osty_damage", 5, target: tgt, isDamage: true),
                VanillaOp("sic_em_osty_summon", 3, target: tgt))),

            Pwr("SleightOfFlesh", "血肉戏法", "Sleight of Flesh", 2, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("debuff_applied", EventLifetime.Combat, SsaRegion.WithParams([evActor],
                    new DealDamageOp(new TargetExpr.BoundActor(evActor), C(9), C(1, false), DamageProps.Unpowered)),
                    Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("Snap", "响指", "Snap", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                VanillaOp("osty_damage", 7, target: tgt, isDamage: true),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new ModifyCardOp(sel, CardModKind.AddRetain, C(1, false), CardModLifetime.Combat))),

            Atk("SoulStorm", "灵魂风暴", "Soul Storm", 1, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Exhaust, "soul", bag),
                new CountBagOp(bag, cnt),
                new RatioScaleOp(cnt, 4, 1, scaled),
                new AddIntOp(C(9), V(scaled), sum),
                new DealDamageOp(tgt, V(sum), C(1, false), DamageProps.Powered))),

            Atk("Sow", "播种", "Sow", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(8), C(1, false), DamageProps.Powered)), [CardKeyword.Retain]),

            Pwr("SpiritOfAsh", "灰烬之灵", "Spirit of Ash", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("card_played", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new CheckCardOp(evCard, "ethereal", flag),
                    new IfOp(flag, SsaRegion.FromOps(new GainBlockOp(Player, C(4), DamageProps.Unpowered)))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Spur", "增生", "Spur", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("osty_summon", C(3)),
                VanillaOp("heal_osty", 5)), [CardKeyword.Retain]),

            Atk("Squeeze", "榨取", "Squeeze", 3, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("other_osty_attack_cards_owned", cnt),
                new RatioScaleOp(cnt, 5, 1, scaled),
                new AddIntOp(C(25), V(scaled), sum),
                VanillaOp("osty_damage", target: tgt, isDamage: true, amountExpr: V(sum)))),

            Atk("StrikeNecrobinder", "打击", "Strike", 1, CardRarity.Basic, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(6), C(1, false), DamageProps.Powered))),

            Atk("TheScythe", "巨镰", "The Scythe", 2, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(13), C(1, false), DamageProps.Powered),
                VanillaOp("increase_this_card_damage_run", 5)), [CardKeyword.Exhaust]),

            Atk("TimesUp", "大限已至", "Time's Up", 2, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryPowerOp(tgt, "doom", cnt),
                new DealDamageOp(tgt, V(cnt), C(1, false), DamageProps.Powered))),

            Skl("Transfigure", "重构", "Transfigure", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new ModifyCardOp(sel, CardModKind.AddReplay, C(1, false), CardModLifetime.Combat),
                new ModifyCardOp(sel, CardModKind.CostDelta, C(1, false), CardModLifetime.Combat)), [CardKeyword.Exhaust]),

            Skl("Undeath", "不死", "Undeath", 0, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(7), DamageProps.Powered),
                new CloneCardOp(SelfCard, C(1, false), sel),
                new MoveCardsOp(sel, ZoneId.Discard))),

            Atk("Unleash", "出击", "Unleash", 1, CardRarity.Basic, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryStatOp(Player, "osty_hp", st),
                new AddIntOp(C(6), V(st), sum),
                VanillaOp("osty_damage", target: tgt, isDamage: true, amountExpr: V(sum)))),

            Atk("Veilpiercer", "刺破帷幕", "Veilpiercer", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(10), C(1, false), DamageProps.Powered),
                new ModifyCardCostRuleOp("ethereal", C(0, false), EventLifetime.Combat, C(1, false), HandOrPlayOnly: true))),

            Skl("Wisp", "鬼火", "Wisp", 0, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("energy", C(1))), [CardKeyword.Exhaust])
        ];
    }
}
