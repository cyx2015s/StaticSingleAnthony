using StaticSingleAnthony.IR;
using static StaticSingleAnthony.Core.VanillaCatalogBuilder;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Complete 54-card native Colorless catalog lowered into StaticSingleAnthony SSA IR.
/// </summary>
public static class ColorlessCatalog
{
    private const string Pfx = "Colorless";

    private static SsaCard Atk(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> body, CardKeyword[]? kw = null, bool hasCostX = false) =>
        MakeAttack(Pfx, id, zh, en, cost, rarity, target, body, kw, hasCostX: hasCostX);

    private static SsaCard Skl(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> body, CardKeyword[]? kw = null, bool hasCostX = false) =>
        MakeSkill(Pfx, id, zh, en, cost, rarity, target, body, kw, hasCostX: hasCostX);

    private static SsaCard Pwr(string id, string zh, string en, int cost, CardRarity rarity,
        Func<SsaRegion> body, CardKeyword[]? kw = null) =>
        MakePower(Pfx, id, zh, en, cost, rarity, body, kw);

    public static IReadOnlyList<SsaCard> BuildAll() => BuildAll(upgraded: false);

    public static IReadOnlyList<SsaCard> BuildAll(bool upgraded)
    {
        int Amount(int normal, int improved) => upgraded ? improved : normal;

        SsaValue bag = Val("%bag", SsaType.CardBag);
        SsaValue sel = Val("%sel", SsaType.CardBag);
        SsaValue rnd = Val("%rnd", SsaType.CardBag);
        SsaValue top = Val("%top", SsaType.CardBag);
        SsaValue toks = Val("%toks", SsaType.CardBag);
        SsaValue cnt = Val("%cnt", SsaType.Int);
        SsaValue st = Val("%st", SsaType.Int);
        SsaValue scaled = Val("%scaled", SsaType.Int);
        SsaValue sum = Val("%sum", SsaType.Int);
        SsaValue cur = Val("%cur", SsaType.Int);
        SsaValue next = Val("%next", SsaType.Int);
        SsaValue cond = Val("%cond", SsaType.Bool);
        SsaValue kills = Val("%kills", SsaType.Int);
        SsaValue evCard = Val("%ev_card", SsaType.CardRef);

        return
        [
            Skl("Alchemize", "炼制药水", "Alchemize", Amount(1, 0), CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                VanillaOp("procure_random_potion")), [CardKeyword.Exhaust]),

            Skl("Anointed", "天选", "Anointed", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Draw, "rare", bag),
                new MoveCardsOp(bag, ZoneId.Hand, ZoneId.Draw)), upgraded ? [CardKeyword.Exhaust, CardKeyword.Retain] : [CardKeyword.Exhaust]),

            Pwr("Automation", "自动化", "Automation", Amount(1, 0), CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("card_drawn", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new ReadStateOp("countdown", cur),
                    new AddIntOp(V(cur), C(-1, false), next),
                    new CompareIntOp(V(next), CompareOp.LessOrEqual, C(0, false), cond),
                    new IfOp(cond,
                        SsaRegion.FromOps(new WriteStateOp("countdown", C(10, false)), new GainResourceOp("energy", C(1))),
                        SsaRegion.FromOps(new WriteStateOp("countdown", V(next))))),
                    StateSlots: [new("countdown", SsaType.Int, C(10, false), ExposedAsAmount: true)]))),

            Skl("BeatDown", "狠揍", "Beat Down", 3, CardRarity.Rare, TargetMode.RandomEnemy, _ => SsaRegion.FromOps(
                new SampleZoneOp(ZoneId.Discard, C(Amount(3, 4)), "attack", rnd),
                new AutoPlayOp(rnd))),

            Atk("Bolas", "流星锤", "Bolas", 0, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(3, 4)), C(1, false), DamageProps.Powered),
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new MoveCardsOp(SelfCard, ZoneId.Hand),
                    new RemoveSelfPowerOp())))),

            Pwr("Calamity", "劫难", "Calamity", Amount(3, 2), CardRarity.Rare, () => SsaRegion.FromOps(
                GuardCardEvent("card_played", EventLifetime.Combat, "attack",
                    [new SamplePoolOp("current_character_pool", C(1), "attack", toks), new MoveCardsOp(toks, ZoneId.Hand)],
                    algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Catastrophe", "横祸", "Catastrophe", 2, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new SampleZoneOp(ZoneId.Draw, C(Amount(2, 3)), "any", rnd),
                new AutoPlayOp(rnd))),

            Skl("DarkShackles", "黑暗镣铐", "Dark Shackles", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new ModifyPowerOp(tgt, "strength_loss_this_turn", C(Amount(9, 15)))), [CardKeyword.Exhaust]),

            Skl("Discovery", "发现", "Discovery", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new SamplePoolOp("current_character_pool", C(3, false), "any", toks),
                new SelectFromBagOp(toks, C(1, false), sel, CanSkip: true),
                new ModifyCardOp(sel, CardModKind.MakeFree, C(0, false), CardModLifetime.ThisTurn),
                new MoveCardsOp(sel, ZoneId.Hand)), upgraded ? [] : [CardKeyword.Exhaust]),

            Atk("DramaticEntrance", "闪亮登场", "Dramatic Entrance", 0, CardRarity.Uncommon, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(Amount(11, 15)), C(1, false), DamageProps.Powered)), [CardKeyword.Exhaust, CardKeyword.Innate]),

            Pwr("Entropy", "熵", "Entropy", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                    new SamplePoolOp("current_character_pool", C(1, false), "any", rnd),
                    new TransformCardsOp(sel, "", TargetCardOrBag: rnd)), Algebra: PowerAlgebraKind.AdditiveGroup)), kw: upgraded ? [CardKeyword.Innate] : []),

            Skl("Equilibrium", "均衡", "Equilibrium", 2, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(13, 16)), DamageProps.Powered),
                new ApplyRuleOp("retain_hand_this_turn"))),

            Pwr("EternalArmor", "永恒铠甲", "Eternal Armor", 3, CardRarity.Rare, () => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "plating", C(Amount(9, 12))))),

            Pwr("Fasten", "勒紧", "Fasten", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "fasten", C(Amount(4, 6))))),

            Skl("Finesse", "妙计", "Finesse", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(4, 7)), DamageProps.Powered),
                new DrawCardsOp(C(1)))),

            Atk("Fisticuffs", "拳斗", "Fisticuffs", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(7, 9)), C(1, false), DamageProps.Powered, DealtResult: cnt),
                new GainBlockOp(Player, V(cnt), DamageProps.Unpowered))),

            Atk("FlashOfSteel", "亮剑", "Flash of Steel", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(5, 8)), C(1, false), DamageProps.Powered),
                new DrawCardsOp(C(1)))),

            Atk("GoldAxe", "金斧", "Gold Axe", 1, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("cards_played_combat", cnt),
                new DealDamageOp(tgt, V(cnt), C(1, false), DamageProps.Powered)), kw: upgraded ? [CardKeyword.Retain] : []),

            Atk("HandOfGreed", "贪婪之手", "Hand of Greed", 2, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(20, 25)), C(1, false), DamageProps.Powered, FatalCountResult: kills),
                new CompareIntOp(V(kills), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new GainResourceOp("gold", C(Amount(20, 25))))))),

            Skl("HiddenGem", "未掘宝石", "Hidden Gem", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new SampleZoneOp(ZoneId.Draw, C(1, false), "no_replay", bag),
                new ModifyCardOp(bag, CardModKind.AddReplay, C(Amount(2, 3)), CardModLifetime.Combat))),

            Skl("Impatience", "急躁", "Impatience", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "attack", bag),
                new CountBagOp(bag, cnt),
                new CompareIntOp(V(cnt), CompareOp.Equal, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new DrawCardsOp(C(Amount(2, 3))))))),

            Skl("JackOfAllTrades", "花样百出", "Jack of All Trades", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new SamplePoolOp("colorless_pool", C(Amount(1, 2)), "any", toks),
                new MoveCardsOp(toks, ZoneId.Hand)), [CardKeyword.Exhaust]),

            Atk("Jackpot", "大奖", "Jackpot", 3, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(25, 30)), C(1, false), DamageProps.Powered),
                new SamplePoolOp("current_character_pool", C(3), "zero_cost", toks, Upgraded: upgraded),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Skl("MasterOfStrategy", "战略大师", "Master of Strategy", 0, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(Amount(3, 4)))), [CardKeyword.Exhaust]),

            Pwr("Mayhem", "乱战", "Mayhem", Amount(2, 1), CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new PeekZoneOp(ZoneId.Draw, ZoneEdge.Top, C(1, false), bag),
                    new AutoPlayOp(bag)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("MindBlast", "心灵震慑", "Mind Blast", Amount(1, 0), CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Draw, "any", bag),
                new CountBagOp(bag, cnt),
                new DealDamageOp(tgt, V(cnt), C(1, false), DamageProps.Powered)), [CardKeyword.Innate]),

            Atk("MyShinies", "我的小钱钱", "My Shinies", 1, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryResourceOp(Player, "gold", st),
                new RatioScaleOp(st, 1, 25, scaled, UpgradableMultiplier: false, UpgradableDivisor: false),
                new AddIntOp(C(1, false), V(scaled), cnt),
                new DealDamageOp(tgt, C(Amount(2, 3)), V(cnt), DamageProps.Powered))),

            Pwr("Nostalgia", "怀旧", "Nostalgia", Amount(1, 0), CardRarity.Rare, () =>
            {
                var cur = Val("%cur", SsaType.Int);
                var next = Val("%next", SsaType.Int);
                return SsaRegion.FromOps(
                    GuardCardEvent("card_played", EventLifetime.Combat, "attack_or_skill", [
                        new ReadStateOp("uses_left", cur),
                        new CompareIntOp(V(cur), CompareOp.GreaterThan, C(0, false), cond),
                        new IfOp(cond, SsaRegion.FromOps(
                            new AddIntOp(V(cur), C(-1, false), next),
                            new WriteStateOp("uses_left", V(next)),
                            new MoveCardsOp(evCard, ZoneId.Draw, ZoneId.Play, ZoneEdge.Top)))
                    ], algebra: PowerAlgebraKind.AdditiveGroup,
                       stateSlots: [new PowerStateSlot("uses_left", SsaType.Int, C(1, false), ExposedAsAmount: true, ResetAtTurnEnd: true)]));
            }),

            Atk("Omnislice", "万向斩", "Omnislice", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(8, 11)), C(1, false), DamageProps.Powered, DealtResult: cnt),
                new DealDamageOp(new TargetExpr.AllOtherEnemies(((TargetExpr.SelectedEnemy)tgt).EnemyVar), V(cnt), C(1, false), DamageProps.Unpowered))),

            Pwr("Panache", "神气制胜", "Panache", 0, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("card_played", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new ReadStateOp("countdown", cur),
                    new AddIntOp(V(cur), C(-1, false), next),
                    new CompareIntOp(V(next), CompareOp.LessOrEqual, C(0, false), cond),
                    new IfOp(cond,
                        SsaRegion.FromOps(new WriteStateOp("countdown", C(5, false)), new DealDamageOp(AllEnemies, C(Amount(10, 14)), C(1, false), DamageProps.Unpowered)),
                        SsaRegion.FromOps(new WriteStateOp("countdown", V(next))))),
                    StateSlots: [new("countdown", SsaType.Int, C(5, false), ExposedAsAmount: true, ResetAtTurnEnd: true)]))),

            Skl("PanicButton", "应急按钮", "Panic Button", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(30, 40)), DamageProps.Powered),
                VanillaOp("no_block_from_cards", 2)), [CardKeyword.Exhaust]),

            Pwr("PrepTime", "准备时间", "Prep Time", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ModifyPowerOp(Player, "vigor", C(Amount(4, 6)))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Production", "生产制造", "Production", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainResourceOp("energy", C(Amount(2, 3)))), [CardKeyword.Exhaust]),

            Skl("Prolong", "延伸", "Prolong", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new QueryStatOp(Player, "block", cnt),
                new ModifyPowerOp(Player, "block_next_turn", V(cnt))), upgraded ? [] : [CardKeyword.Exhaust]),

            Pwr("Prowess", "非凡技艺", "Prowess", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "strength", C(Amount(1, 2))),
                new ModifyPowerOp(Player, "dexterity", C(Amount(1, 2))))),

            Skl("Purity", "净化", "Purity", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Hand, SelectionMode.UpTo, C(Amount(3, 5)), "any", sel),
                new ExhaustCardsOp(sel)), [CardKeyword.Retain, CardKeyword.Exhaust]),

            Atk("Rend", "撕碎", "Rend", 1, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryStatOp(tgt, "target_unique_debuffs", st),
                new RatioScaleOp(st, Amount(5, 8), 1, scaled),
                new AddIntOp(C(Amount(10, 12)), V(scaled), sum),
                new DealDamageOp(tgt, V(sum), C(1, false), DamageProps.Powered))),

            Skl("Restlessness", "心神不宁", "Restlessness", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "any", bag),
                new CountBagOp(bag, cnt),
                new CompareIntOp(V(cnt), CompareOp.Equal, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(
                    new DrawCardsOp(C(Amount(2, 3))),
                    new GainResourceOp("energy", C(Amount(2, 3)))))), [CardKeyword.Retain]),

            Pwr("RollingBoulder", "滚石", "Rolling Boulder", 3, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ReadStateOp("dmg", cur),
                    new DealDamageOp(AllEnemies, V(cur), C(1, false), DamageProps.Unpowered),
                    new AddIntOp(V(cur), C(5, false), next),
                    new WriteStateOp("dmg", V(next))),
                    StateSlots: [new("dmg", SsaType.Int, C(Amount(5, 10)), ExposedAsAmount: true)]))),

            Atk("Salvo", "箭雨", "Salvo", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(10, 14)), C(1, false), DamageProps.Powered),
                new ApplyRuleOp("retain_hand_this_turn"))),

            Skl("Scrawl", "潦草急就", "Scrawl", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new QueryStatOp(Player, "hand_space", cnt),
                new DrawCardsOp(V(cnt))), upgraded ? [CardKeyword.Exhaust, CardKeyword.Retain] : [CardKeyword.Exhaust]),

            Skl("SecretTechnique", "秘密技法", "Secret Technique", 0, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Draw, SelectionMode.Exact, C(1, false), "skill", sel),
                new MoveCardsOp(sel, ZoneId.Hand, ZoneId.Draw)), upgraded ? [] : [CardKeyword.Exhaust]),

            Skl("SecretWeapon", "秘密武器", "Secret Weapon", 0, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Draw, SelectionMode.Exact, C(1, false), "attack", sel),
                new MoveCardsOp(sel, ZoneId.Hand, ZoneId.Draw)), upgraded ? [] : [CardKeyword.Exhaust]),

            Atk("SeekerStrike", "探寻打击", "Seeker Strike", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(9, 12)), C(1, false), DamageProps.Powered),
                new SampleZoneOp(ZoneId.Draw, C(3, false), "any", bag),
                new SelectFromBagOp(bag, C(1, false), sel),
                new MoveCardsOp(sel, ZoneId.Hand, ZoneId.Draw))),

            Skl("Shockwave", "震荡波", "Shockwave", 2, CardRarity.Uncommon, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new ModifyPowerOp(AllEnemies, "weak", C(Amount(3, 5))),
                new ModifyPowerOp(AllEnemies, "vulnerable", C(Amount(3, 5)))), [CardKeyword.Exhaust]),

            Skl("Splash", "飞溅", "Splash", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new SamplePoolOp("other_character_pool", C(3, false), "attack", toks, Upgraded: upgraded),
                new SelectFromBagOp(toks, C(1, false), sel, CanSkip: true),
                new ModifyCardOp(sel, CardModKind.MakeFree, C(0, false), CardModLifetime.ThisTurn),
                new MoveCardsOp(sel, ZoneId.Hand))),

            Pwr("Stratagem", "计策", "Stratagem", Amount(1, 0), CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("draw_pile_shuffled", EventLifetime.Combat, SsaRegion.FromOps(
                    new SelectCardsOp(ZoneId.Draw, SelectionMode.Exact, C(1, false), "any", sel),
                    new MoveCardsOp(sel, ZoneId.Hand, ZoneId.Draw)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("TheBomb", "炸弹", "The Bomb", 2, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new OnEventOp("turn_end", EventLifetime.Combat, SsaRegion.FromOps(
                    new ReadStateOp("countdown", cur),
                    new AddIntOp(V(cur), C(-1, false), next),
                    new WriteStateOp("countdown", V(next)),
                    new CompareIntOp(V(next), CompareOp.LessOrEqual, C(0, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(
                        new DealDamageOp(AllEnemies, C(Amount(40, 50)), C(1, false), DamageProps.Unpowered),
                        new RemoveSelfPowerOp()))),
                    StateSlots: [new("countdown", SsaType.Int, C(3, false), ExposedAsAmount: true)]))),

            Skl("TheGambit", "孤注一掷", "The Gambit", 0, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(50, 75)), DamageProps.Powered),
                new ApplyRuleOp("colorless_die_on_unblocked_attack"))),

            Skl("ThinkingAhead", "深谋远虑", "Thinking Ahead", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(2)),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new MoveCardsOp(sel, ZoneId.Draw, ZoneId.Hand, ZoneEdge.Top)), upgraded ? [] : [CardKeyword.Exhaust]),

            Atk("ThrummingHatchet", "无休手斧", "Thrumming Hatchet", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(11, 14)), C(1, false), DamageProps.Powered),
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new MoveCardsOp(SelfCard, ZoneId.Hand),
                    new RemoveSelfPowerOp())))),

            Skl("UltimateDefend", "究极防御", "Ultimate Defend", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(11, 15)), DamageProps.Powered))),

            Atk("UltimateStrike", "究极打击", "Ultimate Strike", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(14, 20)), C(1, false), DamageProps.Powered))),

            Atk("Volley", "连射", "Volley", 0, CardRarity.Uncommon, TargetMode.RandomEnemy, _ => SsaRegion.FromOps(
                new DealDamageOp(RandomEnemy, C(Amount(10, 14)), new IntExpr.XParam("energy"), DamageProps.Powered)), hasCostX: true)
        ];
    }
}
