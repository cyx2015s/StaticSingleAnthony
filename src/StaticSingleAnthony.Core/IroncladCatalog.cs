using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Complete 85-card native Ironclad catalog lowered cleanly into StaticSingleAnthony SSA IR.
/// Eliminates legacy single-use template atoms by expressing all 85 cards over orthogonal primitives.
/// </summary>
public static class IroncladCatalog
{
    private static readonly TargetExpr Player = new TargetExpr.PlayerSelf();
    private static readonly TargetExpr RandomEnemy = new TargetExpr.RandomEnemy();
    private static readonly TargetExpr AllEnemies = new TargetExpr.AllEnemies(new("%all_enemies", SsaType.EnemyGroup));
    private static readonly SsaValue SelfCard = new("%self", SsaType.CardRef);

    private static IntExpr C(int value, bool upgradable = true) => new IntExpr.Const(value, upgradable);
    private static IntExpr V(SsaValue val) => new IntExpr.Var(val);
    private static SsaValue Val(string name, SsaType type) => new(name, type);

    private static SsaCard MakeCard(
        string id,
        string zh,
        string en,
        int cost,
        CardType type,
        CardRarity rarity,
        TargetMode target,
        Func<TargetExpr, SsaRegion> buildBody,
        CardKeyword[]? keywords = null,
        bool hasCostX = false,
        SsaRegion? passives = null)
    {
        var shell = new CardShell($"Ironclad/{id}", zh, en, cost, type, target, rarity, keywords ?? [], [], HasEnergyCostX: hasCostX);
        var env = SsaCard.DefaultEnvironment(target);
        var tgtExpr = target == TargetMode.SingleEnemy
            ? (TargetExpr)new TargetExpr.SelectedEnemy(env.First(v => v.Name == "%target"))
            : RandomEnemy;
        return new SsaCard(shell, env, SsaPrelude.FromShell(shell), passives ?? SsaRegion.FromOps(), buildBody(tgtExpr));
    }

    private static SsaCard MakeStrike(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> buildBody, CardKeyword[]? keywords = null, bool hasCostX = false, SsaRegion? passives = null) =>
        MakeCard(id, zh, en, cost, CardType.Attack, rarity, target, buildBody, keywords, hasCostX, passives);

    private static SsaCard MakeSkill(string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> buildBody, CardKeyword[]? keywords = null, bool hasCostX = false, SsaRegion? passives = null) =>
        MakeCard(id, zh, en, cost, CardType.Skill, rarity, target, buildBody, keywords, hasCostX, passives);

    private static SsaCard MakePower(string id, string zh, string en, int cost, CardRarity rarity,
        Func<SsaRegion> buildBody) =>
        MakeCard(id, zh, en, cost, CardType.Power, rarity, TargetMode.Other, _ => buildBody());

    public static IReadOnlyList<(SsaCard Base, SsaCard Upgraded)> BuildReviewedUpgradePairs(IEnumerable<SsaCard> cards)
    {
        var pairs = new List<(SsaCard, SsaCard)>();
        foreach (var card in cards)
        {
            SsaCard? upgraded = card.Shell.Id switch
            {
                "Ironclad/Aggression" => card with
                {
                    Shell = card.Shell with { Keywords = [.. card.Shell.Keywords, CardKeyword.Innate] }
                },
                "Ironclad/Anger" => RewriteBody(card, op => op is DealDamageOp damage ? damage with { Amount = C(8) } : op),
                "Ironclad/Armaments" => RewriteBody(card, op => op is SelectCardsOp select ? select with { Mode = SelectionMode.All } : op),
                "Ironclad/AshenStrike" => RewriteBody(card, op => op is RatioScaleOp ratio ? ratio with { Multiplier = 4 } : op),
                "Ironclad/Barricade" when SsaPrelude.TryRewriteFixedEnergyCost(card, _ => 2, out var barCheaper) => barCheaper,
                "Ironclad/Bash" => RewriteBody(card, op => op switch
                {
                    DealDamageOp dmg => dmg with { Amount = C(10) },
                    ModifyPowerOp pwr => pwr with { Amount = C(3) },
                    _ => op
                }),
                "Ironclad/BattleTrance" => RewriteBody(card, op => op is DrawCardsOp draw ? draw with { Count = C(4) } : op),
                "Ironclad/Bloodletting" => RewriteBody(card, op => op is GainResourceOp gain ? gain with { Amount = C(3) } : op),
                "Ironclad/BodySlam" when SsaPrelude.TryRewriteFixedEnergyCost(card, _ => 0, out var slamCheaper) => slamCheaper,
                "Ironclad/BurningPact" => RewriteBody(card, op => op is DrawCardsOp draw ? draw with { Count = C(3) } : op),
                "Ironclad/Corruption" when SsaPrelude.TryRewriteFixedEnergyCost(card, _ => 2, out var corrCheaper) => corrCheaper,
                "Ironclad/DarkEmbrace" when SsaPrelude.TryRewriteFixedEnergyCost(card, _ => 1, out var deCheaper) => deCheaper,
                "Ironclad/DefendIronclad" => RewriteBody(card, op => op is GainBlockOp blk ? blk with { Amount = C(8) } : op),
                "Ironclad/PommelStrike" => RewriteBody(card, op => op switch
                {
                    DealDamageOp dmg => dmg with { Amount = C(10) },
                    DrawCardsOp draw => draw with { Count = C(2) },
                    _ => op
                }),
                "Ironclad/StrikeIronclad" => RewriteBody(card, op => op is DealDamageOp dmg ? dmg with { Amount = C(9) } : op),
                "Ironclad/SwordBoomerang" => RewriteBody(card, op => op is DealDamageOp dmg ? dmg with { Hits = C(4) } : op),
                "Ironclad/TrueGrit" => RewriteBody(card, op => op switch
                {
                    GainBlockOp blk => blk with { Amount = C(9) },
                    SampleZoneOp sz => new SelectCardsOp(sz.Zone, SelectionMode.Exact, C(1, false), sz.PredicateId, sz.Result),
                    _ => op
                }),
                _ => null
            };
            if (upgraded is not null) pairs.Add((card, upgraded));
        }
        return pairs;

        static SsaCard RewriteBody(SsaCard card, Func<SsaOp, SsaOp> rewrite) =>
            card with { Body = card.Body with { Operations = card.Body.Operations.Select(rewrite).ToArray() } };
    }

    public static IReadOnlyList<SsaCard> BuildAll()
    {
        SsaValue aggCard = Val("%agg_atk", SsaType.CardBag);
        SsaValue cp = Val("%cp", SsaType.CardBag);
        SsaValue sel = Val("%sel", SsaType.CardBag);
        SsaValue bag = Val("%bag", SsaType.CardBag);
        SsaValue exh = Val("%exh", SsaType.CardBag);
        SsaValue cnt = Val("%cnt", SsaType.Int);
        SsaValue scaled = Val("%scaled", SsaType.Int);
        SsaValue sum = Val("%sum", SsaType.Int);
        SsaValue blk = Val("%blk", SsaType.Int);
        SsaValue vuln = Val("%vuln", SsaType.Int);
        SsaValue str = Val("%str", SsaType.Int);
        SsaValue cond = Val("%cond", SsaType.Bool);
        SsaValue evCard = Val("%ev_card", SsaType.CardRef);
        SsaValue evActor = Val("%ev_actor", SsaType.Actor);
        SsaValue item = Val("%it", SsaType.CardRef);
        SsaValue rnd = Val("%rnd", SsaType.CardBag);
        SsaValue top = Val("%top", SsaType.CardBag);
        SsaValue kills = Val("%kills", SsaType.Int);
        SsaValue gen = Val("%gen", SsaType.CardBag);
        SsaValue baseDmg = Val("%base_dmg", SsaType.Int);
        SsaValue slotAmt = Val("%slot_amt", SsaType.Int);
        SsaValue chkPred = Val("%chk_pred", SsaType.Bool);
        SsaValue rem = Val("%rem", SsaType.Int);
        SsaValue nextRem = Val("%next_rem", SsaType.Int);
        SsaValue doneCond = Val("%done", SsaType.Bool);

        OnEventOp GuardCardEvent(
            string eventId,
            EventLifetime lifetime,
            string predicateId,
            SsaOp[] thenOps,
            ZoneId? requiredSelfZone = null,
            PowerAlgebraKind algebra = PowerAlgebraKind.InstancedStateful,
            PowerStateSlot[]? stateSlots = null) =>
            new(
                eventId,
                lifetime,
                SsaRegion.WithParams([evCard],
                    new CheckCardOp(evCard, predicateId, chkPred),
                    new IfOp(chkPred, SsaRegion.FromOps(thenOps))),
                RequiredSelfZone: requiredSelfZone,
                Algebra: algebra,
                StateSlots: stateSlots);

        return
        [
            // 01. Aggression
            MakePower("Aggression", "好勇斗狠", "Aggression", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("before_turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ReadStateOp("amt", slotAmt),
                    new SampleZoneOp(ZoneId.Discard, V(slotAmt), "attack", aggCard),
                    new ForEachOp(aggCard, new SsaRegion([Val("%agg_one", SsaType.CardRef)],
                    [
                        new MoveCardsOp(Val("%agg_one", SsaType.CardRef), ZoneId.Hand, ZoneId.Discard),
                        new UpgradeCardsOp(Val("%agg_one", SsaType.CardRef))
                    ]))),
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots: [new PowerStateSlot("amt", SsaType.Int, C(1, false), ExposedAsAmount: true)]))),

            // 02. Anger
            MakeStrike("Anger", "愤怒", "Anger", 0, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(6), C(1), DamageProps.Powered),
                new CloneCardOp(SelfCard, C(1), cp),
                new MoveCardsOp(cp, ZoneId.Discard))),

            // 03. Armaments
            MakeSkill("Armaments", "武装", "Armaments", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(5), DamageProps.Powered),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "upgradable", sel),
                new UpgradeCardsOp(sel))),

            // 04. AshenStrike
            MakeStrike("AshenStrike", "灰烬打击", "Ashen Strike", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Exhaust, "any", bag),
                new CountBagOp(bag, cnt),
                new RatioScaleOp(cnt, 3, 1, scaled),
                new AddIntOp(C(6), V(scaled), sum),
                new DealDamageOp(tgt, V(sum), C(1), DamageProps.Powered))),

            // 05. Barricade
            MakePower("Barricade", "壁垒", "Barricade", 3, CardRarity.Rare, () => SsaRegion.FromOps(
                new ApplyRuleOp("retain_block_between_turns"))),

            // 06. Bash
            MakeStrike("Bash", "痛击", "Bash", 2, CardRarity.Basic, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(8), C(1), DamageProps.Powered),
                new ModifyPowerOp(tgt, "vulnerable", C(2)))),

            // 07. BattleTrance
            MakeSkill("BattleTrance", "战斗专注", "Battle Trance", 0, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new DrawCardsOp(C(3)),
                new TurnActionLimitOp(TurnActionKind.CardDraw, C(0, false), EventLifetime.ThisTurn))),

            // 08. BloodWall
            MakeSkill("BloodWall", "血墙", "Blood Wall", 2, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new SpendResourceOp("hp", C(2)),
                new GainBlockOp(Player, C(16), DamageProps.Powered))),

            // 09. Bloodletting
            MakeSkill("Bloodletting", "放血", "Bloodletting", 0, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new SpendResourceOp("hp", C(3)),
                new GainResourceOp("energy", C(2)))),

            // 10. Bludgeon
            MakeStrike("Bludgeon", "重锤", "Bludgeon", 3, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(32), C(1), DamageProps.Powered))),

            // 11. BodySlam
            MakeStrike("BodySlam", "全身撞击", "Body Slam", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryStatOp(Player, "block", blk),
                new DealDamageOp(tgt, V(blk), C(1), DamageProps.Powered))),

            // 12. Brand
            MakeSkill("Brand", "烙印", "Brand", 0, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new SpendResourceOp("hp", C(1, false)),
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new ExhaustCardsOp(sel),
                new ModifyPowerOp(Player, "strength", C(1)))),

            // 13. Break
            MakeStrike("Break", "破击", "Break", 1, CardRarity.Ancient, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(20), C(1), DamageProps.Powered),
                new ModifyPowerOp(tgt, "vulnerable", C(5)))),

            // 14. Breakthrough
            MakeStrike("Breakthrough", "突破", "Breakthrough", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new SpendResourceOp("hp", C(1, false)),
                new DealDamageOp(AllEnemies, C(9), C(1), DamageProps.Powered))),

            // 15. Bully
            MakeStrike("Bully", "欺凌", "Bully", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryPowerOp(tgt, "vulnerable", vuln),
                new RatioScaleOp(vuln, 2, 1, scaled),
                new AddIntOp(C(4), V(scaled), sum),
                new DealDamageOp(tgt, V(sum), C(1), DamageProps.Powered))),

            // 16. BurningPact
            MakeSkill("BurningPact", "燃烧契约", "Burning Pact", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, C(1, false), "any", sel),
                new ExhaustCardsOp(sel),
                new DrawCardsOp(C(2)))),

            // 17. Cascade
            MakeSkill("Cascade", "倾泻", "Cascade", -1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new PeekZoneOp(ZoneId.Draw, ZoneEdge.Top, V(SsaPrelude.EnergyXValue), top),
                new AutoPlayOp(top)), hasCostX: true),

            // 18. Cinder
            MakeStrike("Cinder", "余烬", "Cinder", 2, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(18), C(1), DamageProps.Powered),
                new SampleZoneOp(ZoneId.Hand, C(1, false), "any", rnd),
                new ExhaustCardsOp(rnd))),

            // 19. Colossus
            MakeSkill("Colossus", "巨像", "Colossus", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(4), DamageProps.Powered),
                new DamageMultiplierRuleOp(DamageSide.Incoming, "vulnerable", C(-50, false), EventLifetime.UntilEnemyTurnEnd))),

            // 20. Conflagration
            MakeStrike("Conflagration", "焚烧", "Conflagration", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(2), C(4), DamageProps.Powered))),

            // 21. Corruption
            MakePower("Corruption", "腐化", "Corruption", 3, CardRarity.Ancient, () => SsaRegion.FromOps(
                new ModifyCardCostRuleOp("skill", C(0, false), EventLifetime.Combat),
                GuardCardEvent("card_played", EventLifetime.Combat, "skill", [new ExhaustCardsOp(evCard)]))),

            // 22. CrimsonMantle
            MakePower("CrimsonMantle", "绯红披风", "Crimson Mantle", 1, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ReadStateOp("amt", slotAmt),
                    new SpendResourceOp("hp", C(1, false)),
                    new GainBlockOp(Player, V(slotAmt), DamageProps.Powered)),
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots: [new PowerStateSlot("amt", SsaType.Int, C(7), ExposedAsAmount: true)]))),

            // 23. Cruelty
            MakePower("Cruelty", "残酷", "Cruelty", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new DamageMultiplierRuleOp(DamageSide.Outgoing, "vulnerable", C(25), EventLifetime.Combat))),

            // 24. DarkEmbrace
            MakePower("DarkEmbrace", "黑暗之拥", "Dark Embrace", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("card_exhausted", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new ReadStateOp("amt", slotAmt),
                    new DrawCardsOp(V(slotAmt))),
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots: [new PowerStateSlot("amt", SsaType.Int, C(1), ExposedAsAmount: true)]))),

            // 25. DefendIronclad
            MakeSkill("DefendIronclad", "防御", "Defend", 1, CardRarity.Basic, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(5), DamageProps.Powered))),

            // 26. DemonForm
            MakePower("DemonForm", "恶魔形态", "Demon Form", 3, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ReadStateOp("amt", slotAmt),
                    new ModifyPowerOp(Player, "strength", V(slotAmt))),
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots: [new PowerStateSlot("amt", SsaType.Int, C(3), ExposedAsAmount: true)]))),

            // 27. Dismantle
            MakeStrike("Dismantle", "拆卸", "Dismantle", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt =>
            {
                var t1 = Val("%t1", SsaType.Int);
                var f0 = Val("%f0", SsaType.Int);
                var bonusHits = Val("%bonus_hits", SsaType.Int);
                return SsaRegion.FromOps(
                    new QueryPowerOp(tgt, "vulnerable", vuln),
                    new CompareIntOp(V(vuln), CompareOp.GreaterThan, C(0, false), cond),
                    new IfOp(cond,
                        Then: SsaRegion.FromOps(new AddIntOp(C(1, false), C(0, false), t1), new YieldOp(t1)),
                        Else: SsaRegion.FromOps(new AddIntOp(C(0, false), C(0, false), f0), new YieldOp(f0)),
                        Result: bonusHits),
                    new AddIntOp(C(1, false), V(bonusHits), cnt),
                    new DealDamageOp(tgt, C(8), V(cnt), DamageProps.Powered));
            }),

            // 28. Dominate
            MakeSkill("Dominate", "主宰", "Dominate", 1, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new ModifyPowerOp(tgt, "vulnerable", C(1)),
                new QueryPowerOp(tgt, "vulnerable", vuln),
                new ModifyPowerOp(Player, "strength", V(vuln))), [CardKeyword.Exhaust]),

            // 29. DrumOfBattle
            MakeSkill("DrumOfBattle", "战鼓", "Drum of Battle", 1, CardRarity.Uncommon, TargetMode.Other,
                _ => SsaRegion.FromOps(new DrawCardsOp(C(2))),
                passives: SsaRegion.FromOps(
                    new OnEventOp("self_exhausted", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                        new GainResourceOp("energy", C(2)))))),

            // 30. EvilEye
            MakeSkill("EvilEye", "邪眼", "Evil Eye", 1, CardRarity.Uncommon, TargetMode.Other, _ =>
            {
                var t1 = Val("%t1", SsaType.Int);
                var f0 = Val("%f0", SsaType.Int);
                var bonus = Val("%bonus_blk", SsaType.Int);
                var totalCnt = Val("%blk_cnt", SsaType.Int);
                return SsaRegion.FromOps(
                    new QueryCounterOp("cards_exhausted_this_turn", cnt),
                    new CompareIntOp(V(cnt), CompareOp.GreaterThan, C(0, false), cond),
                    new IfOp(cond,
                        Then: SsaRegion.FromOps(new AddIntOp(C(1, false), C(0, false), t1), new YieldOp(t1)),
                        Else: SsaRegion.FromOps(new AddIntOp(C(0, false), C(0, false), f0), new YieldOp(f0)),
                        Result: bonus),
                    new AddIntOp(C(1, false), V(bonus), totalCnt),
                    new RepeatOp(V(totalCnt), SsaRegion.FromOps(new GainBlockOp(Player, C(8), DamageProps.Powered))));
            }),

            // 31. ExpectAFight
            MakeSkill("ExpectAFight", "跃跃欲试", "Expect a Fight", 3, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(15), DamageProps.Powered),
                new FilterZoneOp(ZoneId.Hand, "attack", bag),
                new ModifyCardOp(bag, CardModKind.CostDelta, C(-1, false), CardModLifetime.Combat))),

            // 32. Feed
            MakeStrike("Feed", "狂宴", "Feed", 1, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(10), C(1), DamageProps.Powered, FatalCountResult: kills),
                new CompareIntOp(V(kills), CompareOp.GreaterThan, C(0), cond),
                new IfOp(cond, SsaRegion.FromOps(new GainResourceOp("max_hp", C(3))))), [CardKeyword.Exhaust]),

            // 33. FeelNoPain
            MakePower("FeelNoPain", "无惧疼痛", "Feel No Pain", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("card_exhausted", EventLifetime.Combat, SsaRegion.WithParams([evCard],
                    new ReadStateOp("amt", slotAmt),
                    new GainBlockOp(Player, V(slotAmt), DamageProps.Powered)),
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots: [new PowerStateSlot("amt", SsaType.Int, C(3), ExposedAsAmount: true)]))),

            // 34. FiendFire
            MakeStrike("FiendFire", "恶魔之焰", "Fiend Fire", 2, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "any", bag),
                new ExhaustCardsOp(bag, exh),
                new ForEachOp(exh, SsaRegion.WithParams([item],
                    new DealDamageOp(tgt, C(7), C(1), DamageProps.Powered)))), [CardKeyword.Exhaust]),

            // 35. FightMe
            MakeStrike("FightMe", "与我一战！", "Fight Me", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(5), C(2), DamageProps.Powered),
                new ModifyPowerOp(Player, "strength", C(3)),
                new ModifyPowerOp(tgt, "strength", C(1, false)))),

            // 36. FlameBarrier
            MakeSkill("FlameBarrier", "火焰屏障", "Flame Barrier", 2, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(12), DamageProps.Powered),
                new OnEventOp("attack_received", EventLifetime.ThisTurn, SsaRegion.WithParams([evActor],
                    new DealDamageOp(new TargetExpr.BoundActor(evActor), C(4), C(1), DamageProps.Unpowered))))),

            // 37. ForgottenRitual
            MakeSkill("ForgottenRitual", "被遗忘的仪式", "Forgotten Ritual", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new QueryCounterOp("cards_exhausted_this_turn", cnt),
                new CompareIntOp(V(cnt), CompareOp.GreaterThan, C(0, false), cond),
                new IfOp(cond, SsaRegion.FromOps(new GainResourceOp("energy", C(3))))), [CardKeyword.Exhaust]),

            // 38. Havoc
            MakeSkill("Havoc", "破灭", "Havoc", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new PeekZoneOp(ZoneId.Draw, ZoneEdge.Top, C(1, false), top),
                new AutoPlayOp(top),
                new ExhaustCardsOp(top))),

            // 39. Headbutt
            MakeStrike("Headbutt", "头槌", "Headbutt", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(9), C(1), DamageProps.Powered),
                new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, C(1, false), "any", sel),
                new MoveCardsOp(sel, ZoneId.Draw, ZoneId.Discard, ZoneEdge.Top))),

            // 40. Hellraiser
            MakePower("Hellraiser", "地狱狂徒", "Hellraiser", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                GuardCardEvent("card_drawn", EventLifetime.Combat, "strike", [new AutoPlayOp(evCard)]))),

            // 41. Hemokinesis
            MakeStrike("Hemokinesis", "御血术", "Hemokinesis", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new SpendResourceOp("hp", C(2, false)),
                new DealDamageOp(tgt, C(15), C(1), DamageProps.Powered))),

            // 42. HowlFromBeyond
            MakeStrike("HowlFromBeyond", "彼岸咆哮", "Howl from Beyond", 3, CardRarity.Uncommon, TargetMode.Other,
                _ => SsaRegion.FromOps(new DealDamageOp(AllEnemies, C(18), C(1), DamageProps.Powered)),
                passives: SsaRegion.FromOps(
                    new OnEventOp("turn_end", EventLifetime.WhileInZone, SsaRegion.FromOps(new AutoPlayOp(SelfCard)),
                        RequiredSelfZone: ZoneId.Exhaust))),

            // 43. Impervious
            MakeSkill("Impervious", "岿然不动", "Impervious", 2, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(30), DamageProps.Powered)), [CardKeyword.Exhaust]),

            // 44. InfernalBlade
            MakeSkill("InfernalBlade", "地狱之刃", "Infernal Blade", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new SamplePoolOp("current_character_pool", C(1, false), "attack", gen),
                new ModifyCardOp(gen, CardModKind.SetCost, C(0, false), CardModLifetime.ThisTurn),
                new MoveCardsOp(gen, ZoneId.Hand)), [CardKeyword.Exhaust]),

            // 45. Inferno
            MakePower("Inferno", "狱火", "Inferno", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ReadStateOp("hp_amt", slotAmt),
                    new SpendResourceOp("hp", V(slotAmt))),
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots: [new PowerStateSlot("hp_amt", SsaType.Int, C(1, false))]),
                new OnEventOp("owner_hp_lost_during_turn", EventLifetime.Combat, SsaRegion.FromOps(
                    new ReadStateOp("dmg", slotAmt),
                    new DealDamageOp(AllEnemies, V(slotAmt), C(1), DamageProps.Unpowered)),
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots: [new PowerStateSlot("dmg", SsaType.Int, C(6), ExposedAsAmount: true)]))),

            // 46. Inflame
            MakePower("Inflame", "燃烧", "Inflame", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "strength", C(2)))),

            // 47. IronWave
            MakeStrike("IronWave", "铁斩波", "Iron Wave", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new GainBlockOp(Player, C(5), DamageProps.Powered),
                new DealDamageOp(tgt, C(5), C(1), DamageProps.Powered))),

            // 48. Juggernaut
            MakePower("Juggernaut", "势不可当", "Juggernaut", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("block_gained", EventLifetime.Combat, SsaRegion.FromOps(
                    new DealDamageOp(RandomEnemy, C(6), C(1), DamageProps.Unpowered))))),

            // 49. Juggling
            MakePower("Juggling", "杂耍", "Juggling", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                GuardCardEvent("card_played", EventLifetime.Combat, "attack", [
                    new QueryCounterOp("attacks_played_this_turn", cnt),
                    new CompareIntOp(V(cnt), CompareOp.Equal, C(3, false), cond),
                    new IfOp(cond, SsaRegion.FromOps(
                        new ReadStateOp("copies", slotAmt),
                        new CloneCardOp(evCard, V(slotAmt), cp),
                        new MoveCardsOp(cp, ZoneId.Hand)))
                ], algebra: PowerAlgebraKind.AdditiveGroup,
                   stateSlots: [new PowerStateSlot("copies", SsaType.Int, C(1, false), ExposedAsAmount: true)]))),

            // 50. Mangle
            MakeStrike("Mangle", "凌虐", "Mangle", 3, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(20), C(1), DamageProps.Powered),
                new ModifyPowerOp(tgt, "strength_loss_this_turn", C(10)))),

            // 51. MoltenFist
            MakeStrike("MoltenFist", "熔融之拳", "Molten Fist", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(10), C(1), DamageProps.Powered),
                new QueryPowerOp(tgt, "vulnerable", vuln),
                new ModifyPowerOp(tgt, "vulnerable", V(vuln))), [CardKeyword.Exhaust]),

            // 52. NotYet
            MakeSkill("NotYet", "时候未到", "Not Yet", 2, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainResourceOp("hp", C(10))), [CardKeyword.Exhaust]),

            // 53. Offering
            MakeSkill("Offering", "祭品", "Offering", 0, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new SpendResourceOp("hp", C(6)),
                new GainResourceOp("energy", C(2)),
                new DrawCardsOp(C(3))), [CardKeyword.Exhaust]),

            // 54. OneTwoPunch
            MakeSkill("OneTwoPunch", "连环拳", "One-Two Punch", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                GuardCardEvent("card_played", EventLifetime.ThisTurn, "attack", [
                    new ReadStateOp("rem", rem),
                    new AddIntOp(V(rem), C(-1, false), nextRem),
                    new CompareIntOp(V(nextRem), CompareOp.LessOrEqual, C(0, false), doneCond),
                    new IfOp(doneCond,
                        Then: SsaRegion.FromOps(new RemoveSelfPowerOp()),
                        Else: SsaRegion.FromOps(new WriteStateOp("rem", V(nextRem)))),
                    new ReplayCardOp(evCard, C(1, false))
                ], algebra: PowerAlgebraKind.AdditiveGroup,
                   stateSlots: [new PowerStateSlot("rem", SsaType.Int, C(1), ExposedAsAmount: true)]))),

            // 55. PactsEnd
            MakeStrike("PactsEnd", "契约终结", "Pact's End", 0, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Exhaust, "any", bag),
                new CountBagOp(bag, cnt),
                new CompareIntOp(V(cnt), CompareOp.GreaterOrEqual, C(3), cond),
                new IfOp(cond, SsaRegion.FromOps(new DealDamageOp(AllEnemies, C(18), C(1), DamageProps.Powered))))),

            // 56. PerfectedStrike
            MakeStrike("PerfectedStrike", "完美打击", "Perfected Strike", 2, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("cards_with_strike_tag_or_name", cnt),
                new RatioScaleOp(cnt, 2, 1, scaled),
                new AddIntOp(C(6), V(scaled), sum),
                new DealDamageOp(tgt, V(sum), C(1), DamageProps.Powered))),

            // 57. Pillage
            MakeStrike("Pillage", "劫掠", "Pillage", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(6), C(1), DamageProps.Powered),
                new DrawUntilOp("non_attack"))),

            // 58. PommelStrike
            MakeStrike("PommelStrike", "剑柄打击", "Pommel Strike", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(9), C(1), DamageProps.Powered),
                new DrawCardsOp(C(1)))),

            // 59. PrimalForce
            MakeSkill("PrimalForce", "原始力量", "Primal Force", 0, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "attack", bag),
                new TransformCardsOp(bag, "giant_rock"))),

            // 60. Pyre
            MakePower("Pyre", "薪火之源", "Pyre", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new OnEventOp("turn_start", EventLifetime.Combat, SsaRegion.FromOps(
                    new ReadStateOp("amt", slotAmt),
                    new GainResourceOp("energy", V(slotAmt))),
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots: [new PowerStateSlot("amt", SsaType.Int, C(1), ExposedAsAmount: true)]))),

            // 61. Rage
            MakeSkill("Rage", "狂怒", "Rage", 0, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                GuardCardEvent("card_played", EventLifetime.ThisTurn, "attack", [
                    new ReadStateOp("amt", slotAmt),
                    new GainBlockOp(Player, V(slotAmt), DamageProps.Powered)
                ], algebra: PowerAlgebraKind.AdditiveGroup,
                   stateSlots: [new PowerStateSlot("amt", SsaType.Int, C(3), ExposedAsAmount: true)]))),

            // 62. Rampage
            MakeStrike("Rampage", "暴走", "Rampage", 1, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(10), C(1), DamageProps.Powered),
                new ModifyCardOp(SelfCard, CardModKind.DamageDelta, C(5), CardModLifetime.Combat))),

            // 63. Rupture
            MakePower("Rupture", "撕裂", "Rupture", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("owner_hp_lost_during_turn", EventLifetime.Combat, SsaRegion.FromOps(
                    new ReadStateOp("amt", slotAmt),
                    new ModifyPowerOp(Player, "strength", V(slotAmt))),
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots: [new PowerStateSlot("amt", SsaType.Int, C(1), ExposedAsAmount: true)]))),

            // 64. SecondWind
            MakeSkill("SecondWind", "重振精神", "Second Wind", 1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "non_attack", bag),
                new ExhaustCardsOp(bag, exh),
                new ForEachOp(exh, SsaRegion.WithParams([item],
                    new GainBlockOp(Player, C(5), DamageProps.Powered))))),

            // 65. SetupStrike
            MakeStrike("SetupStrike", "预备打击", "Setup Strike", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(7), C(1), DamageProps.Powered),
                new ModifyPowerOp(Player, "strength_this_turn", C(3)))),

            // 66. ShrugItOff
            MakeSkill("ShrugItOff", "耸肩无视", "Shrug It Off", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(8), DamageProps.Powered),
                new DrawCardsOp(C(1)))),

            // 67. Spite
            MakeStrike("Spite", "怨恨", "Spite", 0, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt =>
            {
                var t1 = Val("%st1", SsaType.Int);
                var f0 = Val("%sf0", SsaType.Int);
                var extra = Val("%extra_hits", SsaType.Int);
                return SsaRegion.FromOps(
                    new QueryCounterOp("hp_loss_events_this_turn", cnt),
                    new CompareIntOp(V(cnt), CompareOp.GreaterThan, C(0), cond),
                    new IfOp(cond,
                        Then: SsaRegion.FromOps(new AddIntOp(C(1, false), C(0, false), t1), new YieldOp(t1)),
                        Else: SsaRegion.FromOps(new AddIntOp(C(0, false), C(0, false), f0), new YieldOp(f0)),
                        Result: extra),
                    new AddIntOp(C(1, false), V(extra), sum),
                    new DealDamageOp(tgt, C(5), V(sum), DamageProps.Powered));
            }),

            // 68. Stampede
            MakePower("Stampede", "惊逃", "Stampede", 2, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("turn_end", EventLifetime.Combat, SsaRegion.FromOps(
                    new SampleZoneOp(ZoneId.Hand, C(1, false), "attack", rnd),
                    new AutoPlayOp(rnd))))),

            // 69. Stoke
            MakeSkill("Stoke", "添柴", "Stoke", 1, CardRarity.Rare, TargetMode.Other, _ => SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "any", bag),
                new ExhaustCardsOp(bag, exh),
                new CountBagOp(exh, cnt),
                new SamplePoolOp("current_character_pool", V(cnt), "any", gen),
                new MoveCardsOp(gen, ZoneId.Hand))),

            // 70. Stomp
            MakeStrike("Stomp", "踩踏", "Stomp", 3, CardRarity.Uncommon, TargetMode.Other,
                _ => SsaRegion.FromOps(new DealDamageOp(AllEnemies, C(12), C(1), DamageProps.Powered)),
                passives: SsaRegion.FromOps(
                    GuardCardEvent("card_played", EventLifetime.Combat, "attack", [
                        new ModifyCardOp(SelfCard, CardModKind.CostDelta, C(-1), CardModLifetime.ThisTurn)
                    ]))),

            // 71. StoneArmor
            MakePower("StoneArmor", "岩石铠甲", "Stone Armor", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new ModifyPowerOp(Player, "plating", C(4)))),

            // 72. StrikeIronclad
            MakeStrike("StrikeIronclad", "打击", "Strike", 1, CardRarity.Basic, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(6), C(1), DamageProps.Powered))),

            // 73. SwordBoomerang
            MakeStrike("SwordBoomerang", "飞剑回旋镖", "Sword Boomerang", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(RandomEnemy, C(3), C(3), DamageProps.Powered))),

            // 74. Taunt
            MakeSkill("Taunt", "挑衅", "Taunt", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new GainBlockOp(Player, C(6), DamageProps.Powered),
                new ModifyPowerOp(tgt, "vulnerable", C(1)))),

            // 75. TearAsunder
            MakeStrike("TearAsunder", "扯碎", "Tear Asunder", 2, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new QueryCounterOp("hp_loss_events_combat", cnt),
                new AddIntOp(C(1, false), V(cnt), sum),
                new DealDamageOp(tgt, C(5), V(sum), DamageProps.Powered))),

            // 76. Thrash
            MakeStrike("Thrash", "痛殴", "Thrash", 1, CardRarity.Rare, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(4), C(2), DamageProps.Powered),
                new SampleZoneOp(ZoneId.Hand, C(1, false), "attack", rnd),
                new ExhaustCardsOp(rnd, exh),
                new ForEachOp(exh, SsaRegion.WithParams([item],
                    new QueryStatOp(new TargetExpr.BoundCard(item), "base_damage", baseDmg),
                    new ModifyCardOp(SelfCard, CardModKind.DamageDelta, V(baseDmg), CardModLifetime.Combat))))),

            // 77. Thunderclap
            MakeStrike("Thunderclap", "闪电霹雳", "Thunderclap", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(4), C(1), DamageProps.Powered),
                new ModifyPowerOp(AllEnemies, "vulnerable", C(1)))),

            // 78. Tremble
            MakeSkill("Tremble", "战栗", "Tremble", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new ModifyPowerOp(tgt, "vulnerable", C(3))), [CardKeyword.Exhaust]),

            // 79. TrueGrit
            MakeSkill("TrueGrit", "坚毅", "True Grit", 1, CardRarity.Common, TargetMode.Other, _ => SsaRegion.FromOps(
                new GainBlockOp(Player, C(7), DamageProps.Powered),
                new SampleZoneOp(ZoneId.Hand, C(1, false), "any", rnd),
                new ExhaustCardsOp(rnd))),

            // 80. TwinStrike
            MakeStrike("TwinStrike", "双重打击", "Twin Strike", 1, CardRarity.Common, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(5), C(2), DamageProps.Powered))),

            // 81. Unmovable
            MakePower("Unmovable", "坚定不移", "Unmovable", 2, CardRarity.Rare, () => SsaRegion.FromOps(
                new TurnCardMultiplierOp(CombatStatKind.Block, "gains_block", C(100, false), C(1, false), EventLifetime.Combat))),

            // 82. Unrelenting
            MakeStrike("Unrelenting", "无情猛攻", "Unrelenting", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(14), C(1), DamageProps.Powered),
                new ModifyCardCostRuleOp("attack", C(0, false), EventLifetime.Combat, MaxCount: C(1)))),

            // 83. Uppercut
            MakeStrike("Uppercut", "上勾拳", "Uppercut", 2, CardRarity.Uncommon, TargetMode.SingleEnemy, tgt => SsaRegion.FromOps(
                new DealDamageOp(tgt, C(13), C(1), DamageProps.Powered),
                new ModifyPowerOp(tgt, "weak", C(1)),
                new ModifyPowerOp(tgt, "vulnerable", C(1)))),

            // 84. Vicious
            MakePower("Vicious", "凶恶", "Vicious", 1, CardRarity.Uncommon, () => SsaRegion.FromOps(
                new OnEventOp("vulnerable_applied", EventLifetime.Combat, SsaRegion.FromOps(
                    new ReadStateOp("amt", slotAmt),
                    new DrawCardsOp(V(slotAmt))),
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots: [new PowerStateSlot("amt", SsaType.Int, C(1), ExposedAsAmount: true)]))),

            // 85. Whirlwind
            MakeStrike("Whirlwind", "旋风斩", "Whirlwind", -1, CardRarity.Uncommon, TargetMode.Other, _ => SsaRegion.FromOps(
                new DealDamageOp(AllEnemies, C(5), V(SsaPrelude.EnergyXValue), DamageProps.Powered)), hasCostX: true),
        ];
    }
}
