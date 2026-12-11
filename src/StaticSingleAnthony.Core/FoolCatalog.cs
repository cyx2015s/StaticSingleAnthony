using StaticSingleAnthony.IR;
using static StaticSingleAnthony.Core.VanillaCatalogBuilder;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Complete 85-card singleplayer Fool (愚者) catalog lowered into StaticSingleAnthony SSA IR.
/// </summary>
public static class FoolCatalog
{
    private const string Pfx = "Fool";

    private static SsaCard Atk(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> body, CardKeyword[]? kw = null, string[]? customKw = null,
        bool hasCostX = false, SsaRegion? passives = null) =>
        MakeAttack(Pfx, id, zh, en, cost, rarity, target, body, kw, customKw, hasCostX: hasCostX, passives: passives);

    private static SsaCard Skl(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> body, CardKeyword[]? kw = null, string[]? customKw = null,
        bool hasCostX = false, SsaRegion? passives = null) =>
        MakeSkill(Pfx, id, zh, en, cost, rarity, target, body, kw, customKw, hasCostX: hasCostX, passives: passives);

    private static SsaCard Pwr(string id, string zh, string en, int cost, CardRarity rarity,
        Func<SsaRegion> body, CardKeyword[]? kw = null) =>
        MakePower(Pfx, id, zh, en, cost, rarity, body, kw);

    private static SsaCard ShootAtk(string id, string zh, string en, int cost, CardRarity rarity,
        Func<TargetExpr, SsaRegion> body, CardKeyword[]? kw = null, bool hasCostX = false) =>
        Atk(id, zh, en, cost, rarity, TargetMode.SingleEnemy, body, kw, ["shoot"], hasCostX: hasCostX);

    public static IReadOnlyList<SsaCard> BuildAll() => BuildAll(upgraded: false);

    public static IReadOnlyList<SsaCard> BuildAll(bool upgraded)
    {
        int Amount(int normal, int improved) => upgraded ? improved : normal;

        SsaValue bag = Val("%bag", SsaType.CardBag);
        SsaValue sel = Val("%sel", SsaType.CardBag);
        SsaValue exh = Val("%exh", SsaType.CardBag);
        SsaValue toks = Val("%toks", SsaType.CardBag);
        SsaValue toks2 = Val("%toks2", SsaType.CardBag);
        SsaValue cnt = Val("%cnt", SsaType.Int);
        SsaValue scaled = Val("%scaled", SsaType.Int);
        SsaValue sum = Val("%sum", SsaType.Int);
        SsaValue kills = Val("%kills", SsaType.Int);
        SsaValue imp = Val("%imp", SsaType.Int);
        SsaValue cond = Val("%cond", SsaType.Bool);
        SsaValue it = Val("%it", SsaType.CardRef);
        SsaValue evCard = Val("%ev_card", SsaType.CardRef);

        return
        [
            Pwr("AllIsWell", "万事无忧", "All Is Well", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("sadness_generated", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainBlockOp(Player, C(Amount(4, 6)), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("Anguish", "苦闷", "Anguish", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("sadness_generated_combat", cnt),
                new RatioScaleOp(cnt, Amount(6, 8), 1, scaled),
                new AddIntOp(C(Amount(6, 8)), V(scaled), sum),
                new DealDamageOp(tgt, V(sum), C(1, false), DamageProps.Powered))),

            Pwr("Archery", "箭术", "Archery", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ModifyPowerOp(Player, "aim", C(Amount(6, 8)))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("ArrowStab", "箭矢戳击", "Arrow Stab", 2, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(14, 17)), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(Player, "aim", C(Amount(6, 8))))),

            ShootAtk("BlossomShot", "绽放射击", "Blossom Shot", 2, CardRarity.Uncommon, tgt =>
            {
                var dealt = Val("%dealt", SsaType.Int);
                return SsaRegion.FromOps(
                    ShootArrowCustomOpHandler.Create(tgt, Amount(14, 18), 1, 1,
                        SsaRegion.FromOps(new ModifyPowerOp(Player, "stretch", V(dealt))), dealtResult: dealt));
            }),

            Skl("BlotOutTheSky", "遮天蔽日", "Blot out the Sky", Amount(1, 0), CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new SamplePoolOp("current_character_pool", C(1, false), "shoot", bag),
                new ModifyCardOp(bag, CardModKind.MakeFree, C(0, false), CardModLifetime.ThisTurn),
                new MoveCardsOp(bag, ZoneId.Hand)), [CardKeyword.Exhaust]),

            Skl("Bounce", "弹跳", "Bounce", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "stretch", C(Amount(8, 11))),
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new MoveCardsOp(SelfCard, ZoneId.Hand),
                    new RemoveSelfPowerOp()), Algebra: PowerAlgebraKind.InstancedStateful))),

            Atk("BowSmack", "持弓猛击", "Bow Smack", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(8, 11)), C(1, false), DamageProps.Powered),
                new QueryPowerOp(tgt, "impaled", imp),
                new CompareIntOp(V(imp), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new GainResourceOp("energy", C(1, false)))))),

            Skl("Brace", "绷紧", "Brace", -1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new RepeatOp(new IntExpr.XParam("energy"), SsaRegion.FromOps(
                    new ModifyPowerOp(Player, "aim", C(Amount(8, 11)))))), hasCostX: true),

            Skl("BrightenUp", "活跃气氛", "Brighten Up", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new InstantiateTokenOp("sadness", null, false, C(2, false), toks),
                new MoveCardsOp(toks, ZoneId.Hand),
                new InstantiateTokenOp("joy", null, false, C(Amount(2, 3)), toks2),
                new MoveCardsOp(toks2, ZoneId.Hand)), [CardKeyword.Exhaust]),

            Skl("ChoBarbs", "啾 尖刺", "Cho Barbs", 1, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(8, 10)), DamageProps.Powered),
                new ModifyPowerOp(Player, "thorns_this_turn", C(Amount(2, 3)))), customKw: ["cho"]),

            Skl("ChoChorus", "啾 副歌", "Cho Chorus", 2, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(10, 14)), DamageProps.Powered),
                new FilterZoneOp(ZoneId.Hand, "wah_or_ki", bag),
                new AutoPlayOp(bag)), customKw: ["cho"]),

            Skl("ChoFirm", "啾 坚定", "Cho Firm", 1, CardRarity.Common, TargetMode.Self, _ =>
            {
                var t1 = Val("%t1", SsaType.Int);
                var f0 = Val("%f0", SsaType.Int);
                var bonus = Val("%bonus_blk", SsaType.Int);
                var totalCnt = Val("%blk_cnt", SsaType.Int);
                return SsaRegion.FromOps(
                    new QueryStatOp(Player, "has_any_arrow", cnt),
                    new CompareIntOp(V(cnt), CompareOp.GreaterThan, C(0, false), cond),
                    new IfOp(cond,
                        Then: SsaRegion.FromOps(new AddIntOp(C(1, false), C(0, false), t1), new YieldOp(t1)),
                        Else: SsaRegion.FromOps(new AddIntOp(C(0, false), C(0, false), f0), new YieldOp(f0)),
                        Result: bonus),
                    new AddIntOp(C(1, false), V(bonus), totalCnt),
                    new RepeatOp(V(totalCnt), SsaRegion.FromOps(new GainBlockOp(Player, C(Amount(5, 7)), DamageProps.Powered))));
            }, customKw: ["cho"]),

            Skl("ChoKi", "啾 叽", "Cho Ki", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(8, 11)), DamageProps.Powered),
                VanillaOp("fool_reclaim_spent_stretch")), customKw: ["cho", "ki"]),

            Skl("ChoLimbs", "啾 四肢", "Cho Limbs", 2, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(5, 7)), DamageProps.Powered),
                new GainBlockOp(Player, C(Amount(5, 7)), DamageProps.Powered)), customKw: ["cho"],
                passives: SsaRegion.FromOps(
                    new QueryStatOp(Player, "has_wah_or_ki", cnt),
                    new CompareIntOp(V(cnt), CompareOp.GreaterThan, C(0, false), cond),
                    new ConditionalCostModOp(cond, C(-2, false)))),

            Skl("ChoReady", "啾 就绪", "Cho Ready", 1, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(7, 9)), DamageProps.Powered),
                new ModifyPowerOp(Player, "aim", C(Amount(3, 4)))), customKw: ["cho"]),

            Atk("Coda", "终曲", "Coda", 6, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(45, 60)), C(1, false), DamageProps.Powered)),
                passives: SsaRegion.FromOps(
                    new QueryCounterOp("held_melodies", cnt),
                    new RatioScaleOp(cnt, 2, 1, scaled, UpgradableMultiplier: false, UpgradableDivisor: false),
                    new SubIntOp(C(0, false), V(scaled), sum),
                    new CompareIntOp(V(cnt), CompareOp.GreaterThan, C(0, false), cond),
                    new ConditionalCostModOp(cond, V(sum)))),

            Skl("DeepStretch", "深度拉伸", "Deep Stretch", 1, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "stretch", C(Amount(7, 10))),
                new DrawCardsOp(C(1, false)))),

            Skl("DefendFool", "防御", "Defend", 1, CardRarity.Basic, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(5, 8)), DamageProps.Powered))),

            Atk("DislikeYou", "不喜欢你", "Dislike You", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(8, 9)), C(1, false), DamageProps.Powered),
                VanillaOp("fool_enemy_shoot_dmg_up", Amount(50, 75), target: tgt))),

            ShootAtk("DivineShot", "神力射击", "Divine Shot", 0, CardRarity.Ancient, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, Amount(40, 50))), [CardKeyword.Retain]),

            Pwr("Ecstasy", "狂喜", "Ecstasy", Amount(2, 1), CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new SampleZoneOp(ZoneId.Hand, C(1, false), "sadness", bag),
                    new TransformCardsOp(bag, "joy")), Algebra: PowerAlgebraKind.InstancedStateful))),

            Skl("Encore", "安可", "Encore", 0, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainResourceOp("energy", C(1, false)),
                new DrawCardsOp(C(Amount(2, 3))),
                new TurnActionLimitOp(TurnActionKind.CardPlay, C(1, false), EventLifetime.ThisTurn))),

            Pwr("Ennui", "倦怠", "Ennui", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new InstantiateTokenOp("sadness", null, false, C(1, false), toks),
                    new MoveCardsOp(toks, ZoneId.Hand),
                    new DrawCardsOp(C(Amount(2, 3)))), Algebra: PowerAlgebraKind.InstancedStateful))),

            Atk("EpicRetrieval", "取箭神技", "Epic Retrieval", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(16, 21)), C(1, false), DamageProps.Powered),
                VanillaOp("fool_if_dislodged_energy", Amount(3, 4)))),

            Pwr("ExplosiveArrows", "爆炸箭矢", "Explosive Arrows", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("enemy_impaled", EventLifetime.Combat, SsaRegion.FromOps(
                    new DealDamageOp(AllEnemies, C(Amount(8, 11)), C(1, false), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Florescence", "怒放", "Florescence", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new InstantiateTokenOp("the_shot", null, upgraded, C(1, false), toks),
                new TransformCardsOp(sel, "", TargetCardOrBag: toks))),

            ShootAtk("FoolishShot", "愚蠢射击", "Foolish Shot", 1, CardRarity.Basic, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, Amount(15, 20)))),

            Skl("Growth", "生长", "Growth", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(9, 12)), DamageProps.Powered),
                new SampleZoneOp(ZoneId.Hand, C(1, false), "sadness", bag),
                new TransformCardsOp(bag, "", TargetCardOrBag: SelfCard))),

            Skl("HarmonicShield", "和声之盾", "Harmonic Shield", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new QueryCounterOp("held_melodies", cnt),
                new AddIntOp(C(1, false), V(cnt), sum),
                new RepeatOp(V(sum), SsaRegion.FromOps(new GainBlockOp(Player, C(Amount(5, 7)), DamageProps.Powered))))),

            ShootAtk("HeavyShot", "沉重射击", "Heavy Shot", 2, CardRarity.Uncommon, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, Amount(16, 17)),
                VanillaOp("fool_aim_multiplier", Amount(3, 4)))),

            Pwr("HiddenRoots", "潜伏根系", "Hidden Roots", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ModifyPowerOp(Player, "stretch", C(Amount(3, 4)))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            ShootAtk("HobblingShot", "蹒跚射击", "Hobbling Shot", 1, CardRarity.Uncommon, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, Amount(12, 14), 1, 1, SsaRegion.FromOps(
                    new ModifyPowerOp(tgt, "weak", C(Amount(1, 2))),
                    new ModifyPowerOp(tgt, "vulnerable", C(Amount(1, 2))))))),

            Pwr("Honing", "磨砺", "Honing", Amount(3, 2), CardRarity.Rare, () => SsaRegion.FromOps(
                VanillaOp("fool_arrows_double_damage"))),

            Skl("Jest", "说笑", "Jest", 2, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(15, 19)), DamageProps.Powered),
                new InstantiateTokenOp("sadness", null, false, C(1, false), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Skl("KiChant", "叽 唱诵", "Ki Chant", 1, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                VanillaOp("fool_scry_choose_discard", Amount(3, 4))), customKw: ["ki"]),

            Atk("KiHop", "叽 跳跃", "Ki Hop", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(7, 8)), C(1, false), DamageProps.Powered),
                new QueryPowerOp(tgt, "impaled", imp),
                new CompareIntOp(V(imp), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new DrawCardsOp(C(Amount(2, 3)))))), customKw: ["ki"]),

            Skl("KiRest", "叽 休止符", "Ki Rest", 2, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "energy_next_turn", C(Amount(4, 5))),
                new QueryStatOp(Player, "has_wah_or_cho", cnt),
                new CompareIntOp(V(cnt), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new ApplyRuleOp("retain_hand_this_turn")))), customKw: ["ki"]),

            Skl("KiVerse", "叽 诗句", "Ki Verse", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                GuardCardEvent("card_played", EventLifetime.Combat, "wah_or_cho",
                [
                    new ReadStateOp("remaining_plays", cnt),
                    new AddIntOp(V(cnt), C(-1, false), sum),
                    new WriteStateOp("remaining_plays", V(sum)),
                    new ReplayCardOp(evCard, C(1, false)),
                    new CompareIntOp(V(sum), CompareOp.LessOrEqual, C(0, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(new RemoveSelfPowerOp()))
                ],
                algebra: PowerAlgebraKind.AdditiveGroup,
                stateSlots: [new PowerStateSlot("remaining_plays", SsaType.Int, C(Amount(1, 2)), ExposedAsAmount: true)])
                with { ExcludeArmingPlay = false }), customKw: ["ki"]),

            Atk("KiWhip", "叽 长鞭", "Ki Whip", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(5, 6)), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(Player, "energy_next_turn", C(Amount(2, 3)))), customKw: ["ki"]),

            Skl("LockedIn", "凝神", "Locked In", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Draw, SelectionMode.Exact, C(1, false), "shoot", sel),
                new MoveCardsOp(sel, ZoneId.Hand, ZoneId.Draw)), kw: upgraded ? [] : [CardKeyword.Exhaust]),

            Pwr("LostLute", "失落鲁特琴", "Lost Lute", Amount(3, 2), CardRarity.Ancient, () => SsaRegion.FromOps(
                new OnEventOp("melody_gained", EventLifetime.Combat, SsaRegion.FromOps(
                    new PeekZoneOp(ZoneId.Draw, ZoneEdge.Top, C(1, false), bag),
                    new AutoPlayOp(bag)), Algebra: PowerAlgebraKind.InstancedStateful))),

            Pwr("Lullaby", "摇篮曲", "Lullaby", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("all_melodies_collected", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainBlockOp(Player, C(Amount(16, 20)), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            ShootAtk("MelodicShot", "旋律射击", "Melodic Shot", 1, CardRarity.Rare, tgt => SsaRegion.FromOps(
                new QueryCounterOp("held_melodies", cnt),
                new AddIntOp(C(1, false), V(cnt), sum),
                ShootArrowCustomOpHandler.Create(tgt, Amount(12, 14), V(sum)))),

            Pwr("Motif", "曲中意", "Motif", Amount(2, 1), CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("melody_gained", EventLifetime.Combat, SsaRegion.FromOps(
                    new DrawCardsOp(C(1, false))), Algebra: PowerAlgebraKind.InstancedStateful))),

            Atk("MourningBlow", "悲痛一击", "Mourning Blow", 0, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(10, 15)), C(1, false), DamageProps.Powered),
                new TransformCardsOp(SelfCard, "sadness", TransformedResult: toks),
                new MoveCardsOp(toks, ZoneId.Hand, ZoneId.Play))),

            Pwr("MythicForm", "神话形态", "Mythic Form", 3, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new SamplePoolOp("tarot_pool", C(1, false), "any", bag),
                    new MoveCardsOp(bag, ZoneId.Hand)), Algebra: PowerAlgebraKind.InstancedStateful)), upgraded ? [] : [CardKeyword.Ethereal]),

            Atk("Nail", "钉住", "Nail", 2, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryPowerOp(tgt, "impaled", imp),
                new CompareIntOp(V(imp), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(
                    new DealDamageOp(tgt, C(Amount(25, 30)), C(1, false), DamageProps.Powered),
                    new ModifyPowerOp(tgt, "weak", C(Amount(2, 3))),
                    new ModifyPowerOp(tgt, "vulnerable", C(Amount(2, 3))))))),

            Skl("Nock", "搭箭", "Nock", 0, CardRarity.Common, TargetMode.Self, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "aim", C(Amount(5, 7))))),

            Skl("Optimism", "乐观", "Optimism", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "sadness", bag),
                new ExhaustCardsOp(bag, exh),
                new ForEachOp(exh, SsaRegion.WithParams([it],
                    new DrawCardsOp(C(Amount(1, 2)))))), []),

            Atk("PunchOfJoy", "喜悦之拳", "Punch of Joy", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(14, 16)), C(1, false), DamageProps.Powered),
                new SampleZoneOp(ZoneId.Hand, C(Amount(1, 2)), "sadness", bag),
                new TransformCardsOp(bag, "joy"))),

            ShootAtk("QuickShot", "快速射击", "Quick Shot", 0, CardRarity.Common, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, Amount(10, 13)))),

            Skl("Quietus", "寂灭", "Quietus", 1, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                VanillaOp("fool_next_shot_bonus_mult", Amount(2, 3))), [CardKeyword.Exhaust]),

            Pwr("Quiver", "箭袋", "Quiver", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new GainResourceOp("arrow_slot", C(1, false))), kw: upgraded ? [CardKeyword.Innate] : []),

            ShootAtk("RainShot", "散雨射击", "Rain Shot", 1, CardRarity.Common, tgt =>
            {
                var dealt = Val("%dealt", SsaType.Int);
                return SsaRegion.FromOps(
                    ShootArrowCustomOpHandler.Create(tgt, Amount(12, 15),
                        followUp: SsaRegion.FromOps(new DealDamageOp(new TargetExpr.AllOtherEnemies(((TargetExpr.SelectedEnemy)tgt).EnemyVar), V(dealt), C(1, false), DamageProps.Unpowered)),
                        dealtResult: dealt));
            }),

            Skl("Recall", "召回", "Recall", 0, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryPowerOp(tgt, "impaled", imp),
                new CompareIntOp(V(imp), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(DislodgeArrowsCustomOpHandler.Create(tgt)))), upgraded ? [CardKeyword.Retain] : [CardKeyword.Exhaust, CardKeyword.Retain]),

            ShootAtk("RepeatShot", "重复射击", "Repeat Shot", -1, CardRarity.Rare, tgt => SsaRegion.FromOps(
                new RepeatOp(new IntExpr.XParam("energy"), SsaRegion.FromOps(
                    ShootArrowCustomOpHandler.Create(tgt, Amount(13, 16))))), hasCostX: true),

            Atk("RhythmStrike", "节奏打击", "Rhythm Strike", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("held_melodies", cnt),
                new AddIntOp(C(1, false), V(cnt), sum),
                new DealDamageOp(tgt, C(Amount(4, 5)), V(sum), DamageProps.Powered))),

            Skl("Rummage", "翻找", "Rummage", 1, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(Amount(3, 4))),
                new InstantiateTokenOp("sadness", null, false, C(1, false), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Pwr("SerratedArrows", "锯齿箭矢", "Serrated Arrows", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new DamageMultiplierRuleOp(DamageSide.Outgoing, "impaled", C(Amount(50, 75)), EventLifetime.Combat))),

            Skl("ShowOff", "炫技", "Show Off", 0, CardRarity.Rare, TargetMode.Self, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "aim", C(5)),
                VanillaOp("next_shot_kill_grants_run_aim", Amount(3, 4))), [CardKeyword.Exhaust]),

            Pwr("Simpleton", "傻瓜", "Simpleton", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_end", EventLifetime.Combat, SsaRegion.FromOps(
                    VanillaOp("fool_autoplay_lowest_hand", Amount(1, 2))), Algebra: PowerAlgebraKind.InstancedStateful))),

            ShootAtk("SkyShot", "天空射击", "Sky Shot", 1, CardRarity.Rare, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, Amount(30, 40))), [CardKeyword.Exhaust, CardKeyword.Innate]),

            Pwr("SongPath", "歌之道", "Song Path", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("melody_cho_gained", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainBlockOp(Player, C(Amount(4, 6)), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("SorrowfulStrike", "哀伤打击", "Sorrowful Strike", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(13, 17)), C(1, false), DamageProps.Powered),
                new InstantiateTokenOp("sadness", null, false, C(1, false), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Skl("SteadyCadence", "平稳韵律", "Steady Cadence", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new QueryCounterOp("held_melodies", cnt),
                new DrawCardsOp(V(cnt)),
                VanillaOp("lose_all_melodies")), kw: upgraded ? [] : [CardKeyword.Exhaust]),

            Atk("StrikeFool", "打击", "Strike", 1, CardRarity.Basic, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(6, 9)), C(1, false), DamageProps.Powered))),

            Atk("Timber", "大树将倾", "Timber", 3, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(22, 27)), C(1, false), DamageProps.Powered, FatalCountResult: kills),
                new CompareIntOp(V(kills), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new DealDamageOp(AllEnemies, C(Amount(30, 35)), C(1, false), DamageProps.Unpowered))))),

            ShootAtk("TrickShot", "花样射击", "Trick Shot", 1, CardRarity.Uncommon, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, Amount(13, 15), 1, 1,
                    SsaRegion.FromOps(new DrawCardsOp(C(Amount(2, 3))))))),

            Pwr("Tune", "调音", "Tune", 2, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("melody_ki_gained", EventLifetime.Combat, SsaRegion.FromOps(
                    new ModifyPowerOp(Player, "aim", C(Amount(8, 11)))), Algebra: PowerAlgebraKind.InstancedStateful))),

            ShootAtk("TwinShot", "双重射击", "Twin Shot", 1, CardRarity.Common, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, Amount(8, 11), hits: 2))),

            Skl("Uproot", "连根拔起", "Uproot", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryPowerOp(tgt, "impaled", imp),
                new CompareIntOp(V(imp), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(DislodgeArrowsCustomOpHandler.Create(tgt, SsaRegion.FromOps(
                    new ModifyPowerOp(tgt, "vulnerable", C(Amount(3, 4))))))))),

            Pwr("ViolentChord", "暴力和弦", "Violent Chord", 0, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("melody_wah_gained", EventLifetime.Combat, SsaRegion.FromOps(
                    new DealDamageOp(RandomEnemy, C(Amount(7, 9)), C(1, false), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Vitriol", "刻薄", "Vitriol", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new ModifyPowerOp(tgt, "weak", C(Amount(2, 3))),
                new InstantiateTokenOp("sadness", null, false, C(2, false), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Atk("WahBlast", "哇 爆破", "Wah Blast", 2, CardRarity.Uncommon, TargetMode.AllEnemies, _ =>
            {
                var t1 = Val("%t1", SsaType.Int);
                var f0 = Val("%f0", SsaType.Int);
                var bonusHits = Val("%bonus_hits", SsaType.Int);
                var totalHits = Val("%total_hits", SsaType.Int);
                return SsaRegion.FromOps(
                    new QueryStatOp(Player, "has_cho_or_ki", cnt),
                    new CompareIntOp(V(cnt), CompareOp.GreaterThan, C(0, false), cond),
                    new IfOp(cond,
                        Then: SsaRegion.FromOps(new AddIntOp(C(1, false), C(0, false), t1), new YieldOp(t1)),
                        Else: SsaRegion.FromOps(new AddIntOp(C(0, false), C(0, false), f0), new YieldOp(f0)),
                        Result: bonusHits),
                    new AddIntOp(C(1, false), V(bonusHits), totalHits),
                    new DealDamageOp(AllEnemies, C(Amount(14, 18)), V(totalHits), DamageProps.Powered));
            }, customKw: ["wah"]),

            Atk("WahCho", "哇 啾", "Wah Cho", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(3, 5)), DamageProps.Powered),
                new DealDamageOp(tgt, C(Amount(3, 5)), C(1, false), DamageProps.Powered)), customKw: ["wah", "cho"]),

            Atk("WahChoKi", "哇 啾 叽", "Wah Cho Ki", 2, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(8, 10)), C(1, false), DamageProps.Powered),
                new GainBlockOp(Player, C(Amount(8, 10)), DamageProps.Powered),
                new DrawCardsOp(C(Amount(1, 2)))), customKw: ["wah", "cho", "ki"]),

            Atk("WahHammer", "哇 战锤", "Wah Hammer", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(9, 11)), C(1, false), DamageProps.Powered),
                VanillaOp("fool_double_if_impaled")), customKw: ["wah"]),

            Atk("WahKi", "哇 叽", "Wah Ki", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(3, 4)), C(2, false), DamageProps.Powered),
                new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, C(1, false), "any", sel),
                new MoveCardsOp(sel, ZoneId.Draw, ZoneId.Discard, ZoneEdge.Top)), customKw: ["wah", "ki"]),

            Atk("WahSweep", "哇 横扫", "Wah Sweep", 1, CardRarity.Common, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(Amount(8, 11)), C(1, false), DamageProps.Powered)), customKw: ["wah"]),

            Atk("WahSymphony", "哇 交响乐", "Wah Symphony", 2, CardRarity.Rare, TargetMode.AllEnemies, _ => SsaRegion.FromOps(
                new QueryCounterOp("deck_cho_or_ki_count", cnt),
                new RatioScaleOp(cnt, Amount(4, 6), 1, scaled),
                new AddIntOp(C(6, false), V(scaled), sum),
                new DealDamageOp(AllEnemies, V(sum), C(1, false), DamageProps.Powered)), customKw: ["wah"]),

            Atk("WahTouch", "哇 触碰", "Wah Touch", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(Amount(6, 8)), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(tgt, "vulnerable", C(Amount(1, 2)))), customKw: ["wah"]),

            Skl("WhistlingArrows", "呼哨箭矢", "Whistling Arrows", 0, CardRarity.Uncommon, TargetMode.Self, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(Amount(3, 4)), DamageProps.Powered)),
                passives: SsaRegion.FromOps(
                    new OnEventOp("arrow_shot", EventLifetime.WhileInZone, SsaRegion.FromOps(
                        new MoveCardsOp(SelfCard, ZoneId.Hand, ZoneId.Discard)),
                        RequiredSelfZone: ZoneId.Discard,
                        Algebra: PowerAlgebraKind.InstancedStateful))),

            Skl("Wrest", "拧下", "Wrest", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryPowerOp(tgt, "impaled", imp),
                new CompareIntOp(V(imp), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(DislodgeArrowsCustomOpHandler.Create(tgt, SsaRegion.FromOps(
                    new DrawCardsOp(C(Amount(2, 3))))))))),

            Pwr("Yah", "呀！", "Yah!", Amount(1, 0), CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("arrow_dislodged", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainResourceOp("energy", C(1))), Algebra: PowerAlgebraKind.InstancedStateful)))
        ];
    }
}
