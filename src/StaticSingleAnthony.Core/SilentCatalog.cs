using StaticSingleAnthony.IR;
using static StaticSingleAnthony.Core.VanillaCatalogBuilder;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Complete 86-card native Silent catalog lowered into StaticSingleAnthony SSA IR.
/// </summary>
public static class SilentCatalog
{
    private const string Pfx = "Silent";

    private static SsaCard Atk(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> body, CardKeyword[]? kw = null, bool hasCostX = false, SsaRegion? passives = null, SsaRegion? prelude = null) =>
        MakeAttack(Pfx, id, zh, en, cost, rarity, target, body, kw, hasCostX: hasCostX, passives: passives, customPrelude: prelude);

    private static SsaCard Skl(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> body, CardKeyword[]? kw = null, bool hasCostX = false) =>
        MakeSkill(Pfx, id, zh, en, cost, rarity, target, body, kw, hasCostX: hasCostX);

    private static SsaCard Pwr(string id, string zh, string en, int cost, CardRarity rarity,
        Func<SsaRegion> body, CardKeyword[]? kw = null) =>
        MakePower(Pfx, id, zh, en, cost, rarity, body, kw);

    public static IReadOnlyList<SsaCard> BuildAll() => BuildAll(upgraded: false);

    public static IReadOnlyList<SsaCard> BuildAll(bool upgraded)
    {
        SsaValue bag = Val("%bag", SsaType.CardBag);
        SsaValue sel = Val("%sel", SsaType.CardBag);
        SsaValue disc = Val("%disc", SsaType.CardBag);
        SsaValue drawn = Val("%drawn", SsaType.CardBag);
        SsaValue toks = Val("%toks", SsaType.CardBag);
        SsaValue cnt = Val("%cnt", SsaType.Int);
        SsaValue amt = Val("%amt", SsaType.Int);
        SsaValue scaled = Val("%scaled", SsaType.Int);
        SsaValue sum = Val("%sum", SsaType.Int);
        SsaValue cond = Val("%cond", SsaType.Bool);
        SsaValue kills = Val("%kills", SsaType.Int);
        SsaValue it = Val("%it", SsaType.CardRef);
        SsaValue evActor = Val("%ev_actor", SsaType.Actor);
        SsaValue evCard = Val("%ev_card", SsaType.CardRef);
        SsaValue chk = Val("%chk", SsaType.Bool);

        return
        [
            Pwr("Abrasive", "磨蚀", "Abrasive", 3, CardRarity.Rare, () => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "dexterity", C(1)),
                new ModifyPowerOp(Player, "thorns", C(upgraded ? 6 : 4))), [CardKeyword.Sly]),

            Pwr("Accelerant", "触媒", "Accelerant", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new ApplyRuleOp("silent_poison_extra_triggers", C(upgraded ? 2 : 1)))),

            Pwr("Accuracy", "精准", "Accuracy", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new ApplyRuleOp("silent_shiv_bonus_damage", C(upgraded ? 6 : 4)))),

            Skl("Acrobatics", "杂技", "Acrobatics", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(upgraded ? 4 : 3)),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new DiscardCardsOp(sel))),

            Skl("Adrenaline", "肾上腺素", "Adrenaline", 0, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainResourceOp("energy", C(upgraded ? 2 : 1)),
                new DrawCardsOp(C(2))), [CardKeyword.Exhaust]),

            Pwr("Afterimage", "余像", "Afterimage", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("card_played", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new GainBlockOp(Player, C(1), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup)), upgraded ? [CardKeyword.Innate] : []),

            Skl("Anticipate", "预判", "Anticipate", 0, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "dexterity_this_turn", C(upgraded ? 4 : 2)))),

            Atk("Assassinate", "刺杀", "Assassinate", 0, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 13 : 10), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(tgt, "vulnerable", C(upgraded ? 2 : 1))), [CardKeyword.Exhaust, CardKeyword.Innate]),

            Skl("Backflip", "后空翻", "Backflip", 1, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(upgraded ? 8 : 5), DamageProps.Powered),
                new DrawCardsOp(C(2)))),

            Atk("Backstab", "背刺", "Backstab", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 15 : 11), C(1, false), DamageProps.Powered)), [CardKeyword.Exhaust, CardKeyword.Innate]),

            Skl("BladeOfInk", "墨之刃", "Blade of Ink", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new InstantiateTokenOp("ink_shiv", null, false, C(upgraded ? 3 : 2), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Skl("BladeDance", "刀刃之舞", "Blade Dance", 1, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new InstantiateTokenOp("shiv", null, false, C(upgraded ? 4 : 3), toks),
                new MoveCardsOp(toks, ZoneId.Hand)), [CardKeyword.Exhaust]),

            Skl("Blur", "残影", "Blur", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(upgraded ? 8 : 5), DamageProps.Powered),
                new ApplyRuleOp("keep_block_next_turn"))),

            Skl("BouncingFlask", "弹跳药瓶", "Bouncing Flask", 2, CardRarity.Uncommon, TargetMode.RandomEnemy, _ => SsaRegion.FromOps(
                new RepeatOp(C(upgraded ? 4 : 3), SsaRegion.FromOps(new ModifyPowerOp(RandomEnemy, "poison", C(3, false)))))),

            Skl("BubbleBubble", "咕嘟冒泡", "Bubble Bubble", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryPowerOp(tgt, "poison", amt),
                new CompareIntOp(V(amt), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new ModifyPowerOp(tgt, "poison", C(upgraded ? 12 : 9)))))),

            Skl("BulletTime", "子弹时间", "Bullet Time", upgraded ? 2 : 3, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "fixed_energy_cost", bag),
                new ModifyCardOp(bag, CardModKind.MakeFree, C(0, false), CardModLifetime.ThisTurn),
                new TurnActionLimitOp(TurnActionKind.CardDraw, C(0, false), EventLifetime.ThisTurn))),

            Skl("Burst", "爆发", "Burst", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new ApplyRuleOp("silent_replay_next_skills", C(upgraded ? 2 : 1)))),

            Skl("CalculatedGamble", "计算下注", "Calculated Gamble", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "any", bag),
                new DiscardCardsOp(bag, disc),
                new CountBagOp(disc, cnt),
                new DrawCardsOp(V(cnt))), upgraded ? [CardKeyword.Exhaust, CardKeyword.Retain] : [CardKeyword.Exhaust]),

            Skl("CloakAndDagger", "斗篷与匕首", "Cloak and Dagger", 1, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(6), DamageProps.Powered),
                new InstantiateTokenOp("shiv", null, false, C(upgraded ? 2 : 1), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Skl("CorrosiveWave", "腐蚀波", "Corrosive Wave", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new OnEventOp("card_drawn", EventLifetime.ThisTurn, SsaRegion.WithParams([evCard],
                    new ModifyPowerOp(AllEnemies, "poison", C(upgraded ? 3 : 2)))))),

            Atk("DaggerSpray", "匕首雨", "Dagger Spray", 1, CardRarity.Common, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(upgraded ? 6 : 4), C(2, false), DamageProps.Powered))),

            Atk("DaggerThrow", "投掷匕首", "Dagger Throw", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 12 : 9), C(1, false), DamageProps.Powered),
                new DrawCardsOp(C(1, false)),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new DiscardCardsOp(sel))),

            Atk("Dash", "冲刺", "Dash", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new GainBlockOp(Player, C(upgraded ? 13 : 10), DamageProps.Powered),
                new DealDamageOp(tgt, C(upgraded ? 13 : 10), C(1, false), DamageProps.Powered))),

            Skl("DeadlyPoison", "致命毒药", "Deadly Poison", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new ModifyPowerOp(tgt, "poison", C(upgraded ? 7 : 5)))),

            Skl("DefendSilent", "防御", "Defend", 1, CardRarity.Basic, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(upgraded ? 8 : 5), DamageProps.Powered))),

            Skl("Deflect", "偏折", "Deflect", 0, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(upgraded ? 7 : 4), DamageProps.Powered))),

            Skl("DodgeAndRoll", "闪躲翻滚", "Dodge and Roll", 1, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(upgraded ? 6 : 4), DamageProps.Powered, GainedResult: amt),
                new ModifyPowerOp(Player, "block_next_turn", V(amt)))),

            Atk("EchoingSlash", "回响斩击", "Echoing Slash", 1, CardRarity.Uncommon, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(upgraded ? 13 : 10), C(1, false), DamageProps.Powered),
                VanillaOp("repeat_area_on_kill"))),

            Pwr("Envenom", "涂毒", "Envenom", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("attack_unblocked_damage", EventLifetime.Combat, SsaRegion.WithParams([evActor],
                    new ModifyPowerOp(new TargetExpr.BoundActor(evActor), "poison", C(upgraded ? 2 : 1))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("EscapePlan", "逃脱计划", "Escape Plan", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(1, false), drawn),
                new ForEachOp(drawn, SsaRegion.WithParams([it],
                    new CheckCardOp(it, "skill", chk),
                    new IfOp(chk, SsaRegion.FromOps(new GainBlockOp(Player, C(upgraded ? 5 : 3), DamageProps.Powered))))))),

            Skl("Expertise", "独门技术", "Expertise", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(upgraded ? 3 : 2)),
                new ApplyRuleOp("retain_hand_this_turn"))),

            Skl("Expose", "暴露", "Expose", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                VanillaOp("remove_block_and_artifact", target: tgt),
                new ModifyPowerOp(tgt, "vulnerable", C(upgraded ? 3 : 2))), [CardKeyword.Exhaust]),

            Pwr("FanOfKnives", "刀扇", "Fan of Knives", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new ApplyRuleOp("silent_shivs_hit_all"),
                new InstantiateTokenOp("shiv", null, false, C(upgraded ? 5 : 4), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Atk("Finisher", "终结技", "Finisher", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("attacks_played_this_turn", cnt),
                new DealDamageOp(tgt, C(upgraded ? 8 : 6), V(cnt), DamageProps.Powered))),

            Atk("Flechettes", "飞镖", "Flechettes", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "skill", bag),
                new CountBagOp(bag, cnt),
                new DealDamageOp(tgt, C(upgraded ? 7 : 5), V(cnt), DamageProps.Powered))),

            Atk("FlickFlack", "翻越撑击", "Flick-Flack", 1, CardRarity.Common, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(upgraded ? 9 : 7), C(1, false), DamageProps.Powered)), [CardKeyword.Sly]),

            Skl("Sidestep", "侧步", "Sidestep", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "energy_next_turn", C(upgraded ? 2 : 1)))),

            Pwr("Footwork", "灵动步法", "Footwork", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "dexterity", C(upgraded ? 3 : 2)))),

            Atk("GrandFinale", "华丽收场", "Grand Finale", 0, CardRarity.Rare, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(upgraded ? 75 : 60), C(1, false), DamageProps.Powered)),
                prelude: SsaPrelude.WithExtraGuard(
                    new CardShell("Silent/GrandFinale", "华丽收场", "Grand Finale", 0, CardType.Attack, TargetMode.Self, CardRarity.Rare, [], []),
                    new FilterZoneOp(ZoneId.Draw, "any", bag),
                    new CountBagOp(bag, cnt),
                    new CompareIntOp(V(cnt), CompareOp.Equal, C(0, false), cond),
                    new RequireGateOp(cond))),

            Skl("HandTrick", "手上技法", "Hand Trick", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(upgraded ? 10 : 7), DamageProps.Powered),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "skill", sel),
                new ModifyCardOp(sel, CardModKind.AddSly, C(1, false), CardModLifetime.ThisTurn))),

            Skl("Haze", "迷雾", "Haze", 2, CardRarity.Uncommon, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new ModifyPowerOp(AllEnemies, "poison", C(upgraded ? 6 : 4)),
                new ModifyPowerOp(AllEnemies, "weak", C(upgraded ? 2 : 1)))),

            Skl("HiddenDaggers", "隐秘匕首", "Hidden Daggers", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(2, false), "any", sel),
                new DiscardCardsOp(sel),
                new InstantiateTokenOp("shiv", null, upgraded, C(2), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Pwr("InfiniteBlades", "无尽刀刃", "Infinite Blades", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new InstantiateTokenOp("shiv", null, false, C(1), toks),
                    new MoveCardsOp(toks, ZoneId.Hand)), Algebra: PowerAlgebraKind.AdditiveGroup)), upgraded ? [CardKeyword.Innate] : []),

            Skl("KnifeTrap", "刀刃陷阱", "Knife Trap", 2, CardRarity.Rare, TargetMode.SingleEnemy, tgt => new SsaRegion([], [
                new FilterZoneOp(ZoneId.Exhaust, "shiv", bag),
                .. (upgraded ? new SsaOp[] { new UpgradeCardsOp(bag) } : []),
                new AutoPlayOp(bag, tgt)
            ])),

            Atk("LeadingStrike", "先制打击", "Leading Strike", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 6 : 3), C(1, false), DamageProps.Powered),
                new InstantiateTokenOp("shiv", null, false, C(2), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Skl("LegSweep", "扫腿", "Leg Sweep", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new ModifyPowerOp(tgt, "weak", C(upgraded ? 3 : 2)),
                new GainBlockOp(Player, C(upgraded ? 14 : 11), DamageProps.Powered))),

            Skl("Malaise", "萎靡", "Malaise", 0, CardRarity.Rare, TargetMode.SingleEnemy, tgt =>
            {
                var x = V(SsaPrelude.EnergyXValue);
                var stacks = upgraded ? V(sum) : x;
                return new SsaRegion([], [
                    .. (upgraded ? new SsaOp[] { new AddIntOp(x, C(1, false), sum) } : []),
                    new SubIntOp(C(0, false), stacks, cnt),
                    new ModifyPowerOp(tgt, "strength", V(cnt)),
                    new ModifyPowerOp(tgt, "weak", stacks)
                ]);
            }, [CardKeyword.Exhaust], hasCostX: true),

            Pwr("MasterPlanner", "谋划专家", "Master Planner", upgraded ? 1 : 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new ApplyRuleOp("silent_played_skills_gain_sly"))),

            Atk("MementoMori", "铭记死亡", "Memento Mori", 3, CardRarity.Uncommon, TargetMode.RandomEnemy, _ => SsaRegion.FromOps(
                new DealDamageOp(new TargetExpr.LowestHpEnemy(), C(upgraded ? 23 : 19), C(1, false), DamageProps.Powered)), [CardKeyword.Sly]),

            Skl("Mirage", "蜃景", "Mirage", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new QueryStatOp(Player, "all_poison_sum", amt),
                new GainBlockOp(Player, V(amt), DamageProps.Powered)), upgraded ? [] : [CardKeyword.Exhaust]),

            Atk("Murder", "谋杀", "Murder", upgraded ? 2 : 3, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("cards_drawn_this_combat", cnt),
                new RatioScaleOp(cnt, 1, 1, scaled),
                new AddIntOp(C(1), V(scaled), sum),
                new DealDamageOp(tgt, V(sum), C(1, false), DamageProps.Powered))),

            Atk("Neutralize", "中和", "Neutralize", 0, CardRarity.Basic, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 4 : 3), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(tgt, "weak", C(upgraded ? 2 : 1)))),

            Skl("Nightmare", "夜魇", "Nightmare", upgraded ? 2 : 3, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new CloneCardOp(sel, C(3, false), toks),
                    new MoveCardsOp(toks, ZoneId.Hand),
                    new RemoveSelfPowerOp()), Algebra: PowerAlgebraKind.InstancedStateful)), [CardKeyword.Exhaust]),

            Pwr("NoxiousFumes", "毒雾", "Noxious Fumes", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ModifyPowerOp(AllEnemies, "poison", C(upgraded ? 3 : 2))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Outbreak", "毒性爆发", "Outbreak", 3, CardRarity.Rare, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new ModifyPowerOp(AllEnemies, "poison", C(upgraded ? 12 : 9)),
                VanillaOp("trigger_poison_now"))),

            Pwr("PhantomBlades", "幻影之刃", "Phantom Blades", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new ApplyRuleOp("silent_shivs_retain"),
                new ApplyRuleOp("silent_first_shiv_bonus", C(upgraded ? 11 : 8)))),

            Skl("PiercingWail", "尖啸", "Piercing Wail", 1, CardRarity.Common, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new ModifyPowerOp(AllEnemies, "strength_loss_this_turn", C(upgraded ? 8 : 6))), [CardKeyword.Exhaust]),

            Atk("Pinpoint", "精密瞄准", "Pinpoint", 3, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 19 : 15), C(1, false), DamageProps.Powered),
                new ApplyRuleOp("silent_pinpoint_cost_per_skill", C(1)))),

            Atk("PoisonedStab", "带毒刺击", "Poisoned Stab", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 8 : 6), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(tgt, "poison", C(upgraded ? 4 : 3)))),

            Atk("Pounce", "猛扑", "Pounce", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 20 : 14), C(1, false), DamageProps.Powered),
                new ModifyCardCostRuleOp("skill", C(0, false), EventLifetime.Combat, C(1, false), HandOrPlayOnly: true))),

            Atk("PreciseCut", "精确切击", "Precise Cut", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryStatOp(Player, "other_cards_in_hand", cnt),
                new RatioScaleOp(cnt, 2, 1, scaled),
                new SubIntOp(C(upgraded ? 16 : 13), V(scaled), sum),
                new DealDamageOp(tgt, V(sum), C(1, false), DamageProps.Powered))),

            Atk("Predator", "猎杀者", "Predator", 2, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 20 : 15), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(Player, "draw_next_turn", C(2)))),

            Skl("Prepared", "早有准备", "Prepared", 0, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(upgraded ? 2 : 1)),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(upgraded ? 2 : 1, false), "any", sel),
                new DiscardCardsOp(sel))),

            Skl("Reflex", "本能反应", "Reflex", 3, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(upgraded ? 3 : 2))), [CardKeyword.Sly]),

            Atk("Ricochet", "连续反弹", "Ricochet", 2, CardRarity.Common, TargetMode.RandomEnemy, _ => SsaRegion.FromOps(
                new DealDamageOp(RandomEnemy, C(3), C(upgraded ? 5 : 4), DamageProps.Powered)), [CardKeyword.Sly]),

            Pwr("SerpentForm", "群蛇形态", "Serpent Form", 3, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("card_played", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new DealDamageOp(RandomEnemy, C(upgraded ? 6 : 4), C(1, false), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("ShadowStep", "暗影步", "Shadow Step", upgraded ? 0 : 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "any", bag),
                new DiscardCardsOp(bag),
                new ApplyRuleOp("silent_double_attack_next_turn"))),

            Skl("Shadowmeld", "融入暗影", "Shadowmeld", upgraded ? 0 : 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new ApplyRuleOp("silent_double_block_this_turn"))),

            Atk("Skewer", "串刺", "Skewer", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 11 : 8), new IntExpr.XParam("energy"), DamageProps.Powered)), hasCostX: true),

            Atk("Slice", "切割", "Slice", 0, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 9 : 6), C(1, false), DamageProps.Powered))),

            Skl("Snakebite", "蛇咬", "Snakebite", 2, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new ModifyPowerOp(tgt, "poison", C(upgraded ? 10 : 7))), [CardKeyword.Retain]),

            Pwr("Speedster", "速行者", "Speedster", 2, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("card_drawn_during_turn", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new DealDamageOp(AllEnemies, C(3), C(1, false), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup)), upgraded ? [CardKeyword.Innate] : []),

            Skl("StormOfSteel", "钢铁风暴", "Storm of Steel", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "any", bag),
                new DiscardCardsOp(bag, disc),
                new ForEachOp(disc, SsaRegion.WithParams([it],
                    new InstantiateTokenOp("shiv", null, upgraded, C(1, false), toks),
                    new MoveCardsOp(toks, ZoneId.Hand))))),

            Atk("Strangle", "紧勒", "Strangle", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 10 : 8), C(1, false), DamageProps.Powered),
                VanillaOp("strangle_lose_hp_per_play", upgraded ? 3 : 2, target: tgt))),

            Atk("StrikeSilent", "打击", "Strike", 1, CardRarity.Basic, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 9 : 6), C(1, false), DamageProps.Powered))),

            Atk("SuckerPunch", "突然一拳", "Sucker Punch", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 10 : 8), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(tgt, "weak", C(upgraded ? 2 : 1)))),

            Atk("Suppress", "压制", "Suppress", 0, CardRarity.Ancient, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 17 : 11), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(tgt, "weak", C(upgraded ? 5 : 3))), [CardKeyword.Innate]),

            Skl("Survivor", "生存者", "Survivor", 1, CardRarity.Basic, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(upgraded ? 11 : 8), DamageProps.Powered),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new DiscardCardsOp(sel))),

            Skl("Tactician", "战术大师", "Tactician", 3, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainResourceOp("energy", C(upgraded ? 2 : 1))), [CardKeyword.Sly]),

            Atk("TheHunt", "狩猎", "The Hunt", 1, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(upgraded ? 15 : 10), C(1, false), DamageProps.Powered, FatalCountResult: kills),
                new CompareIntOp(V(kills), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new ApplyRuleOp("silent_add_card_reward")))), [CardKeyword.Exhaust]),

            Pwr("ToolsOfTheTrade", "必备工具", "Tools of the Trade", upgraded ? 0 : 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new DrawCardsOp(C(1)),
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                    new DiscardCardsOp(sel)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Pwr("Tracking", "跟踪", "Tracking", upgraded ? 1 : 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "tracking", C(50, false)))),

            Skl("Untouchable", "触不可及", "Untouchable", 2, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(upgraded ? 9 : 6), DamageProps.Powered)), [CardKeyword.Sly]),

            Skl("UpMySleeve", "袖里乾坤", "Up My Sleeve", 2, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new InstantiateTokenOp("shiv", null, false, C(upgraded ? 4 : 3), toks),
                new MoveCardsOp(toks, ZoneId.Hand),
                new ModifyCardOp(SelfCard, CardModKind.CostDelta, C(-1, false), CardModLifetime.Combat))),

            Pwr("WellLaidPlans", "计划妥当", "Well-Laid Plans", upgraded ? 1 : 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new ApplyRuleOp("silent_well_laid_plans"))),

            Pwr("WraithForm", "幽魂形态", "Wraith Form", 3, CardRarity.Ancient, () => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "intangible", C(upgraded ? 3 : 2)),
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ModifyPowerOp(Player, "dexterity", C(-1, false))), Algebra: PowerAlgebraKind.AdditiveGroup)))
        ];
    }
}
