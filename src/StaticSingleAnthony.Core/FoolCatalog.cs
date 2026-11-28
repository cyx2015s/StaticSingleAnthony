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

    public static IReadOnlyList<SsaCard> BuildAll()
    {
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
                    new GainBlockOp(Player, C(4), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("Anguish", "苦闷", "Anguish", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("sadness_generated_combat", cnt),
                new RatioScaleOp(cnt, 6, 1, scaled),
                new AddIntOp(C(6, false), V(scaled), sum),
                new DealDamageOp(tgt, V(sum), C(1, false), DamageProps.Powered))),

            Pwr("Archery", "箭术", "Archery", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ModifyPowerOp(Player, "aim", C(6))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("ArrowStab", "箭矢戳击", "Arrow Stab", 2, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(13), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(Player, "aim", C(6)))),

            ShootAtk("BlossomShot", "绽放射击", "Blossom Shot", 2, CardRarity.Uncommon, tgt =>
            {
                var dealt = Val("%dealt", SsaType.Int);
                return SsaRegion.FromOps(
                    ShootArrowCustomOpHandler.Create(tgt, 11, 1, 1,
                        SsaRegion.FromOps(new ModifyPowerOp(Player, "stretch", V(dealt))), dealtResult: dealt));
            }),

            Skl("BlotOutTheSky", "遮天蔽日", "Blot out the Sky", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new SamplePoolOp("current_character_pool", C(1, false), "shoot", bag),
                new ModifyCardOp(bag, CardModKind.SetCost, C(0, false), CardModLifetime.ThisTurn),
                new MoveCardsOp(bag, ZoneId.Hand)), [CardKeyword.Exhaust]),

            Skl("Bounce", "弹跳", "Bounce", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "stretch", C(8)),
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new MoveCardsOp(SelfCard, ZoneId.Hand, ZoneId.Discard),
                    new RemoveSelfPowerOp()), Algebra: PowerAlgebraKind.InstancedStateful))),

            Atk("BowSmack", "持弓猛击", "Bow Smack", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(8), C(1, false), DamageProps.Powered),
                new QueryPowerOp(tgt, "impaled", imp),
                new CompareIntOp(V(imp), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new GainResourceOp("energy", C(1, false)))))),

            Skl("Brace", "绷紧", "Brace", -1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new RepeatOp(new IntExpr.XParam("energy"), SsaRegion.FromOps(
                    new ModifyPowerOp(Player, "aim", C(8))))), hasCostX: true),

            Skl("BrightenUp", "活跃气氛", "Brighten Up", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new InstantiateTokenOp("sadness", null, false, C(2, false), toks),
                new MoveCardsOp(toks, ZoneId.Hand),
                new InstantiateTokenOp("joy", null, false, C(2), toks2),
                new MoveCardsOp(toks2, ZoneId.Hand)), [CardKeyword.Exhaust]),

            Skl("ChoBarbs", "啾 尖刺", "Cho Barbs", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(8), DamageProps.Powered),
                new ModifyPowerOp(Player, "thorns_this_turn", C(2))), customKw: ["cho"]),

            Skl("ChoChorus", "啾 副歌", "Cho Chorus", 3, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(14), DamageProps.Powered),
                new FilterZoneOp(ZoneId.Hand, "wah_or_ki", bag),
                new AutoPlayOp(bag)), customKw: ["cho"]),

            Skl("ChoFirm", "啾 坚定", "Cho Firm", 1, CardRarity.Common, TargetMode.Other, _ =>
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
                    new RepeatOp(V(totalCnt), SsaRegion.FromOps(new GainBlockOp(Player, C(5), DamageProps.Powered))));
            }, customKw: ["cho"]),

            Skl("ChoKi", "啾 叽", "Cho Ki", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(8), DamageProps.Powered),
                VanillaOp("fool_reclaim_spent_stretch")), customKw: ["cho", "ki"]),

            Skl("ChoLimbs", "啾 四肢", "Cho Limbs", 2, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(5), DamageProps.Powered),
                new GainBlockOp(Player, C(5), DamageProps.Powered)), customKw: ["cho"],
                passives: SsaRegion.FromOps(new OnEventOp("melody_gained", EventLifetime.Combat, SsaRegion.FromOps(
                    new QueryStatOp(Player, "has_wah_or_ki", cnt),
                    new CompareIntOp(V(cnt), CompareOp.GreaterThan, C(0, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(new ModifyCardOp(SelfCard, CardModKind.CostDelta, C(-2, false), CardModLifetime.ThisTurn))))))),

            Skl("ChoReady", "啾 就绪", "Cho Ready", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(7), DamageProps.Powered),
                new ModifyPowerOp(Player, "aim", C(3))), customKw: ["cho"]),

            Atk("Coda", "终曲", "Coda", 6, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(40), C(1, false), DamageProps.Powered),
                new QueryCounterOp("melodies_played_this_turn", cnt),
                new RatioScaleOp(cnt, 2, 1, scaled, UpgradableMultiplier: false, UpgradableDivisor: false),
                new SubIntOp(C(0, false), V(scaled), sum),
                new ModifyCardOp(SelfCard, CardModKind.CostDelta, V(sum), CardModLifetime.ThisTurn))),

            Skl("DeepStretch", "深度拉伸", "Deep Stretch", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "stretch", C(7)),
                new DrawCardsOp(C(1, false)))),

            Skl("DefendFool", "防御", "Defend", 1, CardRarity.Basic, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(5), DamageProps.Powered))),

            Atk("DislikeYou", "不喜欢你", "Dislike You", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(8), C(1, false), DamageProps.Powered),
                VanillaOp("fool_enemy_shoot_dmg_up", 50, target: tgt))),

            ShootAtk("DivineShot", "神力射击", "Divine Shot", 0, CardRarity.Ancient, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, 40)), kw: [CardKeyword.Retain]),

            Pwr("Ecstasy", "狂喜", "Ecstasy", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new SampleZoneOp(ZoneId.Hand, C(1, false), "sadness", bag),
                    new TransformCardsOp(bag, "joy")), Algebra: PowerAlgebraKind.InstancedStateful))),

            Skl("Encore", "安可", "Encore", 0, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("energy", C(1, false)),
                new DrawCardsOp(C(2)),
                new TurnActionLimitOp(TurnActionKind.CardPlay, C(1, false), EventLifetime.ThisTurn))),

            Pwr("Ennui", "倦怠", "Ennui", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new InstantiateTokenOp("sadness", null, false, C(1, false), toks),
                    new MoveCardsOp(toks, ZoneId.Hand),
                    new DrawCardsOp(C(2))), Algebra: PowerAlgebraKind.InstancedStateful))),

            Atk("EpicRetrieval", "取箭神技", "Epic Retrieval", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(15), C(1, false), DamageProps.Powered),
                VanillaOp("fool_if_dislodged_energy", 3))),

            Pwr("ExplosiveArrows", "爆炸箭矢", "Explosive Arrows", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("enemy_impaled", EventLifetime.Combat, SsaRegion.FromOps(
                    new DealDamageOp(AllEnemies, C(8), C(1, false), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Florescence", "怒放", "Florescence", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new TransformCardsOp(sel, "the_shot"))),

            ShootAtk("FoolishShot", "愚蠢射击", "Foolish Shot", 1, CardRarity.Basic, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, 15))),

            Skl("Growth", "生长", "Growth", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(8), DamageProps.Powered),
                new SampleZoneOp(ZoneId.Hand, C(1, false), "sadness", bag),
                new TransformCardsOp(bag, "", TargetCardOrBag: SelfCard))),

            Skl("HarmonicShield", "和声之盾", "Harmonic Shield", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new QueryCounterOp("melodies_played_this_turn", cnt),
                new RatioScaleOp(cnt, 4, 1, scaled),
                new AddIntOp(C(4), V(scaled), sum),
                new GainBlockOp(Player, V(sum), DamageProps.Powered))),

            ShootAtk("HeavyShot", "沉重射击", "Heavy Shot", 2, CardRarity.Uncommon, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, 16),
                VanillaOp("fool_aim_multiplier", 3))),

            Pwr("HiddenRoots", "潜伏根系", "Hidden Roots", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ModifyPowerOp(Player, "stretch", C(3))), Algebra: PowerAlgebraKind.AdditiveGroup))),

            ShootAtk("HobblingShot", "蹒跚射击", "Hobbling Shot", 1, CardRarity.Uncommon, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, 13, 1, 1, SsaRegion.FromOps(
                    new ModifyPowerOp(tgt, "weak", C(1)),
                    new ModifyPowerOp(tgt, "vulnerable", C(1)))))),

            Pwr("Honing", "磨砺", "Honing", 3, CardRarity.Rare, () => SsaRegion.FromOps(
                VanillaOp("fool_arrows_double_damage"))),

            Skl("Jest", "说笑", "Jest", 2, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(15), DamageProps.Powered),
                new InstantiateTokenOp("sadness", null, false, C(1, false), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Skl("KiChant", "叽 唱诵", "Ki Chant", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                VanillaOp("fool_scry_choose_discard", 3)), customKw: ["ki"]),

            Atk("KiHop", "叽 跳跃", "Ki Hop", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(7), C(1, false), DamageProps.Powered),
                new QueryPowerOp(tgt, "impaled", imp),
                new CompareIntOp(V(imp), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new DrawCardsOp(C(2))))), customKw: ["ki"]),

            Skl("KiRest", "叽 休止符", "Ki Rest", 2, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "energy_next_turn", C(4)),
                new QueryStatOp(Player, "has_wah_or_cho", cnt),
                new CompareIntOp(V(cnt), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new ApplyRuleOp("retain_hand_this_turn")))), customKw: ["ki"]),

            Skl("KiVerse", "叽 诗句", "Ki Verse", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                GuardCardEvent("card_played", EventLifetime.ThisTurn, "wah_or_cho",
                [
                    new ReadStateOp("uses_left", cnt),
                    new CompareIntOp(V(cnt), CompareOp.GreaterThan, C(0, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(
                        new AddIntOp(V(cnt), C(-1, false), sum),
                        new WriteStateOp("uses_left", V(sum)),
                        new ReplayCardOp(evCard, C(1, false))))
                ],
                algebra: PowerAlgebraKind.AdditiveGroup,
                stateSlots: [new PowerStateSlot("uses_left", SsaType.Int, C(1, false), ExposedAsAmount: true)])), customKw: ["ki"]),

            Atk("KiWhip", "叽 长鞭", "Ki Whip", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(5), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(Player, "energy_next_turn", C(2))), customKw: ["ki"]),

            Skl("LockedIn", "凝神", "Locked In", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Draw, SelectionMode.Exact, C(1, false), "shoot", sel),
                new MoveCardsOp(sel, ZoneId.Hand, ZoneId.Draw))),

            Pwr("LostLute", "失落鲁特琴", "Lost Lute", 3, CardRarity.Ancient, () => SsaRegion.FromOps(
                new OnEventOp("melody_gained", EventLifetime.Combat, SsaRegion.FromOps(
                    new PeekZoneOp(ZoneId.Draw, ZoneEdge.Top, C(1, false), bag),
                    new AutoPlayOp(bag)), Algebra: PowerAlgebraKind.InstancedStateful))),

            Pwr("Lullaby", "摇篮曲", "Lullaby", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("all_melodies_collected", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainBlockOp(Player, C(12), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            ShootAtk("MelodicShot", "旋律射击", "Melodic Shot", 1, CardRarity.Rare, tgt => SsaRegion.FromOps(
                new QueryCounterOp("melodies_played_this_turn", cnt),
                new AddIntOp(C(1, false), V(cnt), sum),
                ShootArrowCustomOpHandler.Create(tgt, 12, V(sum)))),

            Pwr("Motif", "曲中意", "Motif", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("melody_gained", EventLifetime.Combat, SsaRegion.FromOps(
                    new DrawCardsOp(C(1, false))), Algebra: PowerAlgebraKind.InstancedStateful))),

            Atk("MourningBlow", "悲痛一击", "Mourning Blow", 0, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(10), C(1, false), DamageProps.Powered),
                new TransformCardsOp(SelfCard, "sadness", TransformedResult: toks),
                new MoveCardsOp(toks, ZoneId.Hand, ZoneId.Play))),

            Pwr("MythicForm", "神话形态", "Mythic Form", 3, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new SamplePoolOp("tarot_pool", C(1, false), "any", bag),
                    new MoveCardsOp(bag, ZoneId.Hand)), Algebra: PowerAlgebraKind.InstancedStateful)), [CardKeyword.Ethereal]),

            Atk("Nail", "钉住", "Nail", 2, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryPowerOp(tgt, "impaled", imp),
                new CompareIntOp(V(imp), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(
                    new DealDamageOp(tgt, C(20), C(1, false), DamageProps.Powered),
                    new ModifyPowerOp(tgt, "weak", C(2)),
                    new ModifyPowerOp(tgt, "vulnerable", C(2)))))),

            Skl("Nock", "搭箭", "Nock", 0, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "aim", C(5)))),

            Skl("Optimism", "乐观", "Optimism", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "sadness", bag),
                new ExhaustCardsOp(bag, exh),
                new ForEachOp(exh, SsaRegion.WithParams([it],
                    new DrawCardsOp(C(1, false))))), [CardKeyword.Exhaust]),

            Atk("PunchOfJoy", "喜悦之拳", "Punch of Joy", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(14), C(1, false), DamageProps.Powered),
                new SampleZoneOp(ZoneId.Hand, C(1), "sadness", bag),
                new TransformCardsOp(bag, "joy"))),

            ShootAtk("QuickShot", "快速射击", "Quick Shot", 0, CardRarity.Common, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, 10))),

            Skl("Quietus", "寂灭", "Quietus", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                VanillaOp("fool_next_shot_bonus_mult", 2)), [CardKeyword.Exhaust]),

            Pwr("Quiver", "箭袋", "Quiver", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new GainResourceOp("arrow_slot", C(1, false)))),

            ShootAtk("RainShot", "散雨射击", "Rain Shot", 1, CardRarity.Common, tgt =>
            {
                var dealt = Val("%dealt", SsaType.Int);
                return SsaRegion.FromOps(
                    ShootArrowCustomOpHandler.Create(tgt, 12,
                        followUp: SsaRegion.FromOps(new DealDamageOp(new TargetExpr.AllOtherEnemies(((TargetExpr.SelectedEnemy)tgt).EnemyVar), V(dealt), C(1, false), DamageProps.Unpowered)),
                        dealtResult: dealt));
            }),

            Skl("Recall", "召回", "Recall", 0, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryPowerOp(tgt, "impaled", imp),
                new CompareIntOp(V(imp), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(DislodgeArrowsCustomOpHandler.Create(tgt)))),
                [CardKeyword.Exhaust, CardKeyword.Retain]),

            ShootAtk("RepeatShot", "重复射击", "Repeat Shot", -1, CardRarity.Rare, tgt => SsaRegion.FromOps(
                new RepeatOp(new IntExpr.XParam("energy"), SsaRegion.FromOps(
                    ShootArrowCustomOpHandler.Create(tgt, 13)))), hasCostX: true),

            Atk("RhythmStrike", "节奏打击", "Rhythm Strike", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("melodies_played_this_turn", cnt),
                new AddIntOp(C(1, false), V(cnt), sum),
                new DealDamageOp(tgt, C(4), V(sum), DamageProps.Powered))),

            Skl("Rummage", "翻找", "Rummage", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(3)),
                new InstantiateTokenOp("sadness", null, false, C(1, false), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Pwr("SerratedArrows", "锯齿箭矢", "Serrated Arrows", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new DamageMultiplierRuleOp(DamageSide.Outgoing, "impaled", C(50), EventLifetime.Combat))),

            Skl("ShowOff", "炫技", "Show Off", 0, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "aim", C(5)),
                VanillaOp("fool_show_off_scaling", 2)), [CardKeyword.Exhaust]),

            Pwr("Simpleton", "傻瓜", "Simpleton", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_end", EventLifetime.Combat, SsaRegion.FromOps(
                    VanillaOp("fool_autoplay_lowest_hand", 1)), Algebra: PowerAlgebraKind.InstancedStateful))),

            ShootAtk("SkyShot", "天空射击", "Sky Shot", 1, CardRarity.Rare, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, 30)), [CardKeyword.Exhaust, CardKeyword.Innate]),

            Pwr("SongPath", "歌之道", "Song Path", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("melody_cho_gained", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainBlockOp(Player, C(4), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Atk("SorrowfulStrike", "哀伤打击", "Sorrowful Strike", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(13), C(1, false), DamageProps.Powered),
                new InstantiateTokenOp("sadness", null, false, C(1, false), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Atk("SteadyCadence", "平稳韵律", "Steady Cadence", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(10), C(1, false), DamageProps.Powered),
                new QueryCounterOp("melodies_played_this_turn", cnt),
                new DrawCardsOp(V(cnt)))),

            Atk("StrikeFool", "打击", "Strike", 1, CardRarity.Basic, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(6), C(1, false), DamageProps.Powered))),

            Atk("Timber", "大树将倾", "Timber", 3, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(20), C(1, false), DamageProps.Powered, FatalCountResult: kills),
                new CompareIntOp(V(kills), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new DealDamageOp(AllEnemies, C(30), C(1, false), DamageProps.Unpowered))))),

            ShootAtk("TrickShot", "花样射击", "Trick Shot", 1, CardRarity.Uncommon, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, 12, 1, 1,
                    SsaRegion.FromOps(new DrawCardsOp(C(2)))))),

            Pwr("Tune", "调音", "Tune", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("melody_ki_gained", EventLifetime.Combat, SsaRegion.FromOps(
                    new SampleZoneOp(ZoneId.Hand, C(1), "any", bag),
                    new UpgradeCardsOp(bag)), Algebra: PowerAlgebraKind.InstancedStateful))),

            ShootAtk("TwinShot", "双重射击", "Twin Shot", 1, CardRarity.Common, tgt => SsaRegion.FromOps(
                ShootArrowCustomOpHandler.Create(tgt, 7, hits: 2))),

            Skl("Uproot", "连根拔起", "Uproot", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryPowerOp(tgt, "impaled", imp),
                new CompareIntOp(V(imp), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(DislodgeArrowsCustomOpHandler.Create(tgt, SsaRegion.FromOps(
                    new ModifyPowerOp(tgt, "vulnerable", C(3)))))))),

            Pwr("ViolentChord", "暴力和弦", "Violent Chord", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("melody_wah_gained", EventLifetime.Combat, SsaRegion.FromOps(
                    new DealDamageOp(AllEnemies, C(7), C(1, false), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup))),

            Skl("Vitriol", "刻薄", "Vitriol", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new ModifyPowerOp(tgt, "weak", C(2)),
                new InstantiateTokenOp("sadness", null, false, C(2, false), toks),
                new MoveCardsOp(toks, ZoneId.Hand))),

            Atk("WahBlast", "哇 爆破", "Wah Blast", 2, CardRarity.Uncommon, TargetMode.Other, _ =>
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
                    new DealDamageOp(AllEnemies, C(14), V(totalHits), DamageProps.Powered));
            }, customKw: ["wah"]),

            Atk("WahCho", "哇 啾", "Wah Cho", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new GainBlockOp(Player, C(3), DamageProps.Powered),
                new DealDamageOp(tgt, C(3), C(1, false), DamageProps.Powered)), customKw: ["wah", "cho"]),

            Atk("WahChoKi", "哇 啾 叽", "Wah Cho Ki", 2, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(8), C(1, false), DamageProps.Powered),
                new GainBlockOp(Player, C(8), DamageProps.Powered),
                new DrawCardsOp(C(1))), customKw: ["wah", "cho", "ki"]),

            Atk("WahHammer", "哇 战锤", "Wah Hammer", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(9), C(1, false), DamageProps.Powered),
                VanillaOp("fool_double_if_impaled")), customKw: ["wah"]),

            Atk("WahKi", "哇 叽", "Wah Ki", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(3), C(2, false), DamageProps.Powered),
                new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, C(1, false), "any", sel),
                new MoveCardsOp(sel, ZoneId.Draw, ZoneId.Discard, ZoneEdge.Top)), customKw: ["wah", "ki"]),

            Atk("WahSweep", "哇 横扫", "Wah Sweep", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(8), C(1, false), DamageProps.Powered)), customKw: ["wah"]),

            Atk("WahSymphony", "哇 交响乐", "Wah Symphony", 2, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new QueryCounterOp("deck_cho_or_ki_count", cnt),
                new RatioScaleOp(cnt, 4, 1, scaled),
                new AddIntOp(C(6, false), V(scaled), sum),
                new DealDamageOp(AllEnemies, V(sum), C(1, false), DamageProps.Powered)), customKw: ["wah"]),

            Atk("WahTouch", "哇 触碰", "Wah Touch", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(6), C(1, false), DamageProps.Powered),
                new ModifyPowerOp(tgt, "vulnerable", C(1))), customKw: ["wah"]),

            Skl("WhistlingArrows", "呼哨箭矢", "Whistling Arrows", 0, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(3), DamageProps.Powered)),
                passives: SsaRegion.FromOps(
                    new OnEventOp("arrow_shot", EventLifetime.WhileInZone, SsaRegion.FromOps(
                        new MoveCardsOp(SelfCard, ZoneId.Hand, ZoneId.Discard)),
                        RequiredSelfZone: ZoneId.Discard,
                        Algebra: PowerAlgebraKind.InstancedStateful))),

            Skl("Wrest", "拧下", "Wrest", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryPowerOp(tgt, "impaled", imp),
                new CompareIntOp(V(imp), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(DislodgeArrowsCustomOpHandler.Create(tgt, SsaRegion.FromOps(
                    new DrawCardsOp(C(2)))))))),

            Pwr("Yah", "呀！", "Yah!", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("first_arrow_dislodged", EventLifetime.Combat, SsaRegion.FromOps(
                    new GainResourceOp("energy", C(1))), Algebra: PowerAlgebraKind.InstancedStateful)))
        ];
    }
}
