using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using StaticSingleAnthony.Runtime;

var registry = SsaExtensionRegistry.CreateWithBuiltIns();
var costModel = new SsaCostModel(registry);
var printer = new SsaPrettyPrinter(registry);
var upgrader = new SsaUpgradeRewriter(registry, costModel);

var passed = 0;
var failed = 0;

void Assert(bool condition, string message)
{
    if (!condition)
    {
        failed++;
        Console.WriteLine($"[FAIL] {message}");
    }
    else
    {
        passed++;
    }
}

void AssertValid(SsaCard card, string label)
{
    var res = SsaValidator.Validate(card);
    Assert(res.IsValid, $"{label} validation failed: {string.Join("; ", res.Errors)}");
}

Console.WriteLine("=== 1. Native Card SSA Lowering & Bilingual Rendering ===");

var envPlayer = new TargetExpr.PlayerSelf();
var pAll = new SsaValue("%all_enemies", SsaType.EnemyGroup);
var envAll = new TargetExpr.AllEnemies(pAll);

// 1.1 BodySlam (no fake 0-damage anchor!)
{
    var env = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
    var blk = new SsaValue("%blk", SsaType.Int);
    var bodySlam = new SsaCard(
        new CardShell("Ironclad/BodySlam", "全身撞击", "Body Slam", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
        env,
        SsaRegion.FromOps(
            new QueryStatOp(envPlayer, "block", blk),
            new DealDamageOp(new TargetExpr.SelectedEnemy(env.First(v => v.Name == "%target")), new IntExpr.Var(blk), new IntExpr.Const(1), DamageProps.Powered)));
    AssertValid(bodySlam, "BodySlam");
    var zh = printer.RenderChinese(bodySlam);
    var en = printer.RenderEnglish(bodySlam);
    Assert(zh == "造成等同于当前格挡的伤害。", $"BodySlam ZH unexpected: {zh}");
    Assert(en == "Deal damage equal to your current Block.", $"BodySlam EN unexpected: {en}");
    Console.WriteLine($"[BodySlam] ZH: {zh} | EN: {en}");
}

// 1.2 Armaments (2-step SSA upgrade: SelectCards(Exact 1) -> SelectCards(All))
{
    var env = SsaCard.DefaultEnvironment(TargetMode.Other);
    var bag = new SsaValue("%chosen", SsaType.CardBag);
    var armaments = new SsaCard(
        new CardShell("Ironclad/Armaments", "武装", "Armaments", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        env,
        SsaRegion.FromOps(
            new GainBlockOp(envPlayer, new IntExpr.Const(5), DamageProps.Powered),
            new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", bag),
            new UpgradeCardsOp(bag)));
    AssertValid(armaments, "Armaments");
    var candidates = upgrader.GenerateCandidates(armaments);
    var widen = candidates.FirstOrDefault(c => c.RewriteKind == "WidenSelectToAll");
    Assert(widen is not null, "Armaments upgrade should produce WidenSelectToAll candidate.");
    if (widen is not null)
    {
        var upZh = printer.RenderChinese(widen.UpgradedCard);
        var upEn = printer.RenderEnglish(widen.UpgradedCard);
        Assert(upZh.Contains("升级手牌中的所有牌。", StringComparison.Ordinal), $"Armaments+ ZH unexpected: {upZh}");
        Assert(upEn.Contains("Upgrade ALL cards in your Hand.", StringComparison.Ordinal), $"Armaments+ EN unexpected: {upEn}");
        Console.WriteLine($"[Armaments+] (+{widen.EfficiencyGain:F0}) ZH: {upZh.Replace("\n", " / ")} | EN: {upEn.Replace("\n", " / ")}");
    }
}

// 1.3 Gold Ratio Scaling Card ("per 10 Gold, deal 1 damage" -> "per 7 Gold, deal 1" OR "per 10 Gold, deal 2")
{
    var env = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
    var gold = new SsaValue("%gold", SsaType.Int);
    var scaled = new SsaValue("%scaled", SsaType.Int);
    var goldStrike = new SsaCard(
        new CardShell("Custom/GoldStrike", "镀金打击", "Gilded Strike", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Uncommon, [], []),
        env,
        SsaRegion.FromOps(
            new QueryResourceOp(envPlayer, "gold", gold),
            new RatioScaleOp(gold, Multiplier: 1, Divisor: 10, scaled),
            new DealDamageOp(new TargetExpr.SelectedEnemy(env.First(v => v.Name == "%target")), new IntExpr.Var(scaled), new IntExpr.Const(1), DamageProps.Powered)));
    AssertValid(goldStrike, "GoldStrike");
    var candidates = upgrader.GenerateCandidates(goldStrike);
    var divTighten = candidates.FirstOrDefault(c => c.RewriteKind == "TightenRatioDivisor");
    var multRaise = candidates.FirstOrDefault(c => c.RewriteKind == "RaiseRatioMultiplier");
    Assert(divTighten is not null, "GoldStrike should allow tightening divisor (10 -> 7).");
    Assert(multRaise is not null, "GoldStrike should allow raising multiplier (1 -> 2).");
    if (divTighten is not null && multRaise is not null)
    {
        Console.WriteLine($"[GoldStrike base] {printer.RenderChinese(goldStrike)}");
        Console.WriteLine($"[GoldStrike+ div]  (+{divTighten.EfficiencyGain:F1}) {printer.RenderChinese(divTighten.UpgradedCard)}");
        Console.WriteLine($"[GoldStrike+ mult] (+{multRaise.EfficiencyGain:F1}) {printer.RenderChinese(multRaise.UpgradedCard)}");
    }
}

// 1.4 Keyword upgrades (Remove Exhaust / Ethereal, Add Retain)
{
    var env = SsaCard.DefaultEnvironment(TargetMode.Other);
    var exhaustSkill = new SsaCard(
        new CardShell("Test/TempShield", "临时护盾", "Temp Shield", 2, CardType.Skill, TargetMode.Other, CardRarity.Uncommon,
            [CardKeyword.Exhaust, CardKeyword.Ethereal], []),
        env,
        SsaRegion.FromOps(new GainBlockOp(envPlayer, new IntExpr.Const(14), DamageProps.Powered)));
    AssertValid(exhaustSkill, "TempShield");
    var kws = upgrader.GenerateCandidates(exhaustSkill);
    Assert(kws.Any(c => c.RewriteKind == "RemoveKeyword" && c.Description == "-Exhaust"), "Should offer -Exhaust upgrade.");
    Assert(kws.Any(c => c.RewriteKind == "RemoveKeyword" && c.Description == "-Ethereal"), "Should offer -Ethereal upgrade.");
    Assert(kws.Any(c => c.RewriteKind == "AddKeyword" && c.Description == "+Innate"), "Should offer +Innate upgrade.");
}

// 1.5 Hailstorm / Juggling / Tempest / HowlFromBeyond
{
    var envPower = SsaCard.DefaultEnvironment(TargetMode.Other);
    var frostCond = new SsaValue("%has_frost", SsaType.Bool);
    var hailstorm = new SsaCard(
        new CardShell("Defect/Hailstorm", "冰雹风暴", "Hailstorm", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
        envPower,
        SsaRegion.FromOps(new OnEventOp("turn_end", EventLifetime.Combat, SsaRegion.FromOps(
            new HasOrbOp(envPlayer, "frost", frostCond),
            new IfOp(frostCond, SsaRegion.FromOps(
                new DealDamageOp(envAll, new IntExpr.Const(6), new IntExpr.Const(1), DamageProps.Unpowered)))))));
    AssertValid(hailstorm, "Hailstorm");
    Console.WriteLine($"[Hailstorm] {printer.RenderChinese(hailstorm)}");

    var evCard = new SsaValue("%ev_card", SsaType.CardRef);
    var copyBag = new SsaValue("%copy", SsaType.CardBag);
    var juggling = new SsaCard(
        new CardShell("Ironclad/Juggling", "杂耍", "Juggling", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
        envPower,
        SsaRegion.FromOps(new OnEventOp("attack_played", EventLifetime.Combat,
            SsaRegion.WithParams([evCard],
                new CloneCardOp(evCard, new IntExpr.Const(1), copyBag),
                new MoveCardsOp(copyBag, ZoneId.Hand)),
            NthPerTurn: new IntExpr.Const(3))));
    AssertValid(juggling, "Juggling");
    Console.WriteLine($"[Juggling] {printer.RenderChinese(juggling)}");

    var envX = SsaCard.DefaultEnvironment(TargetMode.Other);
    var xVar = SsaPrelude.EnergyXValue;
    var tempest = new SsaCard(
        new CardShell("Defect/Tempest", "暴风雨", "Tempest", -1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], [], HasEnergyCostX: true),
        envX,
        SsaRegion.FromOps(new RepeatOp(new IntExpr.Var(xVar), SsaRegion.FromOps(
            new ChannelOrbOp("lightning", new IntExpr.Const(1))))));
    AssertValid(tempest, "Tempest");
    Assert(printer.RenderChinese(tempest) == "生成X个闪电充能球。", "Tempest ZH render check.");

    var howl = new SsaCard(
        new CardShell("Ironclad/HowlFromBeyond", "彼岸咆哮", "Howl From Beyond", 3, CardType.Attack, TargetMode.Other, CardRarity.Uncommon, [], []),
        envPower,
        SsaRegion.FromOps(
            new DealDamageOp(envAll, new IntExpr.Const(18), new IntExpr.Const(1), DamageProps.Powered),
            new OnEventOp("turn_end", EventLifetime.WhileInZone, SsaRegion.FromOps(
                new AutoPlayOp(envPower.First(v => v.Name == "%self"))), RequiredSelfZone: ZoneId.Exhaust)));
    AssertValid(howl, "HowlFromBeyond");
    Console.WriteLine($"[HowlFromBeyond] {printer.RenderChinese(howl).Replace("\n", " / ")}");
}

Console.WriteLine("\n=== 2. Static Validator Negative Tests ===");
{
    // 2.1 Dangling %ev_card outside OnEvent
    var env = SsaCard.DefaultEnvironment(TargetMode.Other);
    var bad1 = new SsaCard(
        new CardShell("Bad/Dangling", "悬空引用", "Dangling", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        env,
        SsaRegion.FromOps(new CloneCardOp(new SsaValue("%ev_card", SsaType.CardRef), new IntExpr.Const(1), new SsaValue("%out", SsaType.CardBag))));
    var v1 = SsaValidator.Validate(bad1);
    Assert(!v1.IsValid, "Validator must reject dangling %ev_card.");
    Console.WriteLine($"[Blocked Dangling] {v1.Errors[0]}");

    // 2.2 Capturing immediate %target inside deferred OnEvent
    var envT = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
    var bad2 = new SsaCard(
        new CardShell("Bad/DeferredTarget", "跨回合目标泄漏", "Deferred Target", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
        envT,
        SsaRegion.FromOps(new OnEventOp("turn_end", EventLifetime.Combat, SsaRegion.FromOps(
            new DealDamageOp(new TargetExpr.SelectedEnemy(envT.First(v => v.Name == "%target")), new IntExpr.Const(5), new IntExpr.Const(1), DamageProps.Unpowered)))));
    var v2 = SsaValidator.Validate(bad2);
    Assert(!v2.IsValid, "Validator must reject immediate %target captured in deferred OnEvent.");
    Console.WriteLine($"[Blocked CrossTurn Target] {v2.Errors[0]}");
}

Console.WriteLine("\n=== 3. Third-Party Mod Integration (LexNinja / 东尼蕾忍) ===");
{
    // Register LexNinja primitives cleanly via open registries — ZERO Harmony patches, ZERO 1284-variant explosion!
    registry.RegisterResource(new("lexkela", "蕾克拉", "LexKela", ValuePerPoint: 430, ExpectedPoolAmount: 3.0));
    registry.RegisterToken(new("lan_blade", "岚刀", "Arashi Blade", "Arashi Blades", BaseValue: 540, UpgradedValue: 740, IsAttack: true, CanTargetEnemy: true));
    registry.RegisterToken(new("menggu_banana", "内蒙古区的大香蕉", "Inner Mongolian Banana", "Inner Mongolian Bananas", BaseValue: 1300, UpgradedValue: 1950));
    registry.RegisterPredicate(new("blade_school", "刀系忍术", "Bladejutsu", 0.30));
    registry.RegisterPredicate(new("hand_school", "手系忍术", "Handjutsu", 0.25));
    registry.RegisterEvent(new("blade_played", "每当你打出一张刀系忍术时", "Whenever you play a Bladejutsu",
        [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 3.5, ExpectedTriggersThisTurn: 1.2));
    registry.RegisterEvent(new("ninjutsu_played", "每当你打出一张忍术牌时", "Whenever you play a Ninjutsu card",
        [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 4.5, ExpectedTriggersThisTurn: 1.5));
    registry.RegisterCustomKeyword(new("lexninja:science", "科学忍具", "Science Tool", MinEnergyCost: 3, EfficiencyAdjustment: 150.0));
    registry.RegisterSnippet(new ConditionalResourceGuardSnippet(
        "lexninja", "ninjutsu", "lexkela", "忍术", "Ninjutsu",
        minSynthAmount: 1, maxSynthAmount: 2));

    var env = SsaCard.DefaultEnvironment(TargetMode.Other);

    // 3.1 啊彗星/暗秽星 native If/Else in SSA (no PairedAlternative hack!)
    var kelaVal = new SsaValue("%kela", SsaType.Int);
    var kelaGate = new SsaValue("%kela_gt_2", SsaType.Bool);
    var comet = new SsaCard(
        new CardShell("LexNinja/Comet", "啊彗星", "Comet", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        env,
        SsaRegion.FromOps(
            new QueryResourceOp(envPlayer, "lexkela", kelaVal),
            new CompareIntOp(new IntExpr.Var(kelaVal), CompareOp.GreaterThan, new IntExpr.Const(2), kelaGate),
            new IfOp(kelaGate,
                Then: SsaRegion.FromOps(
                    new SpendResourceOp("lexkela", new IntExpr.Const(1)),
                    new GainResourceOp("energy", new IntExpr.Const(1))),
                Else: SsaRegion.FromOps(
                    new GainResourceOp("lexkela", new IntExpr.Const(2))))));
    AssertValid(comet, "LexNinja/Comet");
    Console.WriteLine($"[LexNinja Comet] ZH: {printer.RenderChinese(comet)}");
    Console.WriteLine($"[LexNinja Comet] EN: {printer.RenderEnglish(comet)}");

    // 3.2 往事如烟手 FilterZone -> ExhaustCards -> ForEach (no LexExhaustLedger / LexExhaustLoopBridgePatch!)
    var discBag = new SsaValue("%discard_cards", SsaType.CardBag);
    var exOut = new SsaValue("%exhausted", SsaType.CardBag);
    var loopItem = new SsaValue("%it", SsaType.CardRef);
    var pastGone = new SsaCard(
        new CardShell("LexNinja/PastHasGoneHand", "往事如烟手", "Past Gone Hand", 2, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []),
        env,
        SsaRegion.FromOps(
            new FilterZoneOp(ZoneId.Discard, "any", discBag),
            new ExhaustCardsOp(discBag, exOut),
            new ForEachOp(exOut, SsaRegion.WithParams([loopItem],
                new GainBlockOp(envPlayer, new IntExpr.Const(4), DamageProps.Powered),
                new GainResourceOp("lexkela", new IntExpr.Const(1))))));
    AssertValid(pastGone, "LexNinja/PastHasGoneHand");
    Console.WriteLine($"[LexNinja PastGone] ZH: {printer.RenderChinese(pastGone)}");

    // 3.3 Parametric Token + Cross-Mod Event Synthesis (synthesizing 12 mixed cards!)
    var synth = new SsaSynthesizer(registry, costModel, seed: 20261124);
    var types = new[] { CardType.Attack, CardType.Skill, CardType.Power };
    for (var i = 0; i < 12; i++)
    {
        var c = synth.SynthesizeValidCard(types[i % 3], CardRarity.Uncommon, cost: 1);
        AssertValid(c, $"Synth#{i}");
        var upgs = upgrader.GenerateCandidates(c);
        Assert(upgs.Count > 0, $"Synthesized card #{i} should have at least one valid efficiency-raising upgrade.");
        if (c.Shell.CustomKeywords.Contains("lexninja:science"))
            Assert(c.Shell.Cost >= 3, "Science keyword MinEnergyCost constraint must hold at generation time.");
        Console.WriteLine($"[Synth#{i + 1:D2} {c.Shell.Type}/{c.Shell.Cost}费] {printer.RenderChinese(c).Replace("\n", " / ")}");
    }
}

Console.WriteLine("\n=== 4. Full 60-Card Pool Generation (PCFG Prior + Budget Reconciliation) ===");
{
    var poolSynth = new SsaSynthesizer(registry, costModel, seed: 777);
    var shellPlan = new List<(CardRarity, CardType, int)>();
    for (var i = 0; i < 60; i++)
    {
        var rarity = i < 24 ? CardRarity.Common : i < 46 ? CardRarity.Uncommon : CardRarity.Rare;
        var type = (i % 5) switch
        {
            0 or 1 => CardType.Attack,
            2 or 3 => CardType.Skill,
            _ => CardType.Power
        };
        var cost = rarity == CardRarity.Common ? (i % 2) : (i % 3);
        shellPlan.Add((rarity, type, cost));
    }

    var report = poolSynth.GeneratePool(shellPlan, balanced: true);
    Assert(report.Entries.Count == 60, $"Pool should generate 60 cards, got {report.Entries.Count}.");
    Assert(report.UniqueSignaturesCount == 60, $"All 60 pool cards must be structurally unique, got {report.UniqueSignaturesCount}.");
    Assert(report.InBudgetCount >= 45, $"Expected high budget compliance (>=45/60), got {report.InBudgetCount}/60.");
    Assert(report.TokenProducerCounts.ContainsKey("lan_blade") || report.TokenProducerCounts.ContainsKey("menggu_banana") || report.TokenProducerCounts.ContainsKey("shiv"),
        "Token slots should be sampled naturally across built-in and LexNinja tokens.");
    Console.WriteLine($"Pool 60/60 generated | InBudget: {report.InBudgetCount}/60 | Unique: {report.UniqueSignaturesCount}");
    Console.WriteLine("Patterns: " + string.Join(", ", report.PatternCounts.Select(kv => $"{kv.Key}={kv.Value}")));
    Console.WriteLine("Tokens: " + string.Join(", ", report.TokenProducerCounts.Select(kv => $"{kv.Key}={kv.Value}")));
}

Console.WriteLine("\n=== 5. MockCombatState Runtime Execution (Closures, Ninjutsu N, Ninjutsu X) ===");
{
    var interp = new SsaInterpreter(registry);

    // 5.1 BodySlam with Vulnerable & real DealtResult capture
    {
        var combat = new MockCombatState();
        var enemy = new MockActor("JawWorm", 50, 50);
        enemy.Powers["vulnerable"] = 2; // 1.5x damage
        combat.Enemies.Add(enemy);
        combat.Player.Actor.Block = 10;

        var env = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
        var blk = new SsaValue("%blk", SsaType.Int);
        var dealt = new SsaValue("%dealt", SsaType.Int);
        var bodySlamGain = new SsaCard(
            new CardShell("Test/BodySlamFeedback", "盾击回血盾", "Shield Feedback", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
            env,
            SsaRegion.FromOps(
                new QueryStatOp(envPlayer, "block", blk),
                new DealDamageOp(new TargetExpr.SelectedEnemy(env.First(v => v.Name == "%target")),
                    new IntExpr.Var(blk), new IntExpr.Const(1), DamageProps.Powered, DealtResult: dealt),
                new GainBlockOp(envPlayer, new IntExpr.Var(dealt), DamageProps.Powered)));
        AssertValid(bodySlamGain, "BodySlamFeedback");

        var card = new MockCardInstance(bodySlamGain);
        combat.Player.Hand.Add(card);
        interp.PlayCard(combat, card, enemy);
        // 10 * 1.5 = 15 actual damage dealt -> gained +15 Block (10 -> 25)!
        Assert(enemy.Hp == 35, $"JawWorm HP expected 35 after 15 damage, got {enemy.Hp}.");
        Assert(combat.Player.Actor.Block == 25, $"Player Block expected 25 (10 + 15 dealt), got {combat.Player.Actor.Block}.");
    }

    // 5.2 Hailstorm (OnEvent turn_end + HasOrb + If) & Juggling (nth=3 attack + ExcludeArmingPlay)
    {
        var combat = new MockCombatState();
        var enemy = new MockActor("Cultist", 40, 40);
        combat.Enemies.Add(enemy);

        var envP = SsaCard.DefaultEnvironment(TargetMode.Other);
        var frost = new SsaValue("%has_frost", SsaType.Bool);
        var hailstorm = new SsaCard(
            new CardShell("Defect/Hailstorm", "冰雹风暴", "Hailstorm", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
            envP,
            SsaRegion.FromOps(new OnEventOp("turn_end", EventLifetime.Combat, SsaRegion.FromOps(
                new HasOrbOp(envPlayer, "frost", frost),
                new IfOp(frost, SsaRegion.FromOps(
                    new DealDamageOp(envAll, new IntExpr.Const(6), new IntExpr.Const(1), DamageProps.Unpowered)))))));
        var hsInst = new MockCardInstance(hailstorm);
        combat.Player.Hand.Add(hsInst);
        interp.PlayCard(combat, hsInst);

        // Turn 1: no Frost orb -> 0 damage
        interp.FireTurnEnd(combat);
        Assert(enemy.Hp == 40, $"Without Frost orb, Hailstorm should deal 0, HP={enemy.Hp}.");

        // Turn 2: channel Frost -> deals 6
        combat.Player.Orbs.Add("frost");
        interp.FireTurnStart(combat);
        interp.FireTurnEnd(combat);
        Assert(enemy.Hp == 34, $"With Frost orb, Hailstorm should deal 6, HP={enemy.Hp}.");

        // Juggling: 3rd attack cloned to Hand
        var evCard = new SsaValue("%ev_card", SsaType.CardRef);
        var copyBag = new SsaValue("%copy", SsaType.CardBag);
        var juggling = new SsaCard(
            new CardShell("Ironclad/Juggling", "杂耍", "Juggling", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
            envP,
            SsaRegion.FromOps(new OnEventOp("attack_played", EventLifetime.Combat,
                SsaRegion.WithParams([evCard],
                    new CloneCardOp(evCard, new IntExpr.Const(1), copyBag),
                    new MoveCardsOp(copyBag, ZoneId.Hand)),
                NthPerTurn: new IntExpr.Const(3))));
        var jugInst = new MockCardInstance(juggling);
        combat.Player.Hand.Add(jugInst);
        interp.PlayCard(combat, jugInst);

        var envA = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
        var strikeDef = new SsaCard(
            new CardShell("Strike", "打击", "Strike", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Basic, [], []),
            envA,
            SsaRegion.FromOps(new DealDamageOp(new TargetExpr.SelectedEnemy(envA.First(v => v.Name == "%target")),
                new IntExpr.Const(6), new IntExpr.Const(1), DamageProps.Powered)));
        combat.Player.Resources["energy"] = 3;
        for (var k = 0; k < 3; k++)
        {
            var s = new MockCardInstance(strikeDef);
            combat.Player.Hand.Add(s);
            interp.PlayCard(combat, s, enemy);
        }
        Assert(combat.Player.Hand.Count == 1 && combat.Player.Hand[0].Definition.Shell.Id == "Strike",
            $"Juggling should clone 3rd Attack into Hand (hand count={combat.Player.Hand.Count}).");
    }

    // 5.3 HowlFromBeyond (WhileInZone Exhaust -> AutoPlay self at TurnEnd)
    {
        var combat = new MockCombatState();
        var enemy = new MockActor("Louse", 50, 50);
        combat.Enemies.Add(enemy);

        var envP = SsaCard.DefaultEnvironment(TargetMode.Other);
        var howl = new SsaCard(
            new CardShell("Ironclad/HowlFromBeyond", "彼岸咆哮", "Howl From Beyond", 3, CardType.Attack, TargetMode.Other, CardRarity.Uncommon, [], []),
            envP,
            SsaRegion.FromOps(
                new DealDamageOp(envAll, new IntExpr.Const(18), new IntExpr.Const(1), DamageProps.Powered),
                new OnEventOp("turn_end", EventLifetime.WhileInZone, SsaRegion.FromOps(
                    new AutoPlayOp(envP.First(v => v.Name == "%self"))), RequiredSelfZone: ZoneId.Exhaust)));
        var howlInst = new MockCardInstance(howl);
        combat.Player.Hand.Add(howlInst);
        interp.PlayCard(combat, howlInst); // goes to Discard (18 dmg -> 32 HP)
        Assert(enemy.Hp == 32, $"Howl direct play expected 32 HP, got {enemy.Hp}.");

        // TurnEnd in Discard: should NOT auto-play!
        interp.FireTurnEnd(combat);
        Assert(enemy.Hp == 32, $"Howl in Discard should not auto-play, HP={enemy.Hp}.");

        // Exhaust it, then TurnEnd: MUST auto-play from Exhaust!
        combat.MoveCard(howlInst, ZoneId.Exhaust);
        interp.FireTurnStart(combat);
        interp.FireTurnEnd(combat);
        Assert(enemy.Hp == 14, $"Howl in Exhaust must auto-play at TurnEnd (32 - 18 = 14), HP={enemy.Hp}.");
    }

    // 5.4 PastHasGoneHand (FilterZone(Discard) -> ExhaustCards -> ForEach)
    {
        var combat = new MockCombatState();
        var env = SsaCard.DefaultEnvironment(TargetMode.Other);
        var discBag = new SsaValue("%discard_cards", SsaType.CardBag);
        var exOut = new SsaValue("%exhausted", SsaType.CardBag);
        var loopItem = new SsaValue("%it", SsaType.CardRef);
        var pastGone = new SsaCard(
            new CardShell("LexNinja/PastHasGoneHand", "往事如烟手", "Past Gone Hand", 2, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []),
            env,
            SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Discard, "any", discBag),
                new ExhaustCardsOp(discBag, exOut),
                new ForEachOp(exOut, SsaRegion.WithParams([loopItem],
                    new GainBlockOp(envPlayer, new IntExpr.Const(4), DamageProps.Powered),
                    new GainResourceOp("lexkela", new IntExpr.Const(1))))));
        for (var k = 0; k < 3; k++)
            combat.Player.Discard.Add(new MockCardInstance(pastGone, ZoneId.Discard));
        var pgInst = new MockCardInstance(pastGone);
        combat.Player.Hand.Add(pgInst);
        interp.PlayCard(combat, pgInst);
        Assert(combat.Player.Actor.Block == 12, $"PastGone expected 12 Block from 3 discard cards, got {combat.Player.Actor.Block}.");
        Assert(combat.Player.GetResource("lexkela") == 3, $"PastGone expected 3 LexKela, got {combat.Player.GetResource("lexkela")}.");
        Assert(combat.Player.Exhaust.Count == 3, $"PastGone expected 3 cards exhausted, got {combat.Player.Exhaust.Count}.");
    }

    // 5.5 Ninjutsu N expressed purely in SSA (QueryPlayFlag + If-Yield + TrySpendResource)
    //     Rule: Playable even if LexKela < N; AutoPlay or Replay ALWAYS satisfies and spends 0 LexKela!
    {
        var env = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
        var isAuto = new SsaValue("%is_auto", SsaType.Bool);
        var isRep = new SsaValue("%is_rep", SsaType.Bool);
        var isFree = new SsaValue("%is_free", SsaType.Bool);
        var tTrue = new SsaValue("%t_true", SsaType.Bool);
        var paidOk = new SsaValue("%paid_ok", SsaType.Bool);
        var gate = new SsaValue("%ninjutsu_gate", SsaType.Bool);
        var targetEnemy = new TargetExpr.SelectedEnemy(env.First(v => v.Name == "%target"));

        var pureNinjutsuCard = new SsaCard(
            new CardShell("LexNinja/PureNinjutsu2", "纯SSA忍术2斩", "Pure SSA Ninjutsu 2", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
            env,
            SsaRegion.FromOps(
                new DealDamageOp(targetEnemy, new IntExpr.Const(5), new IntExpr.Const(1), DamageProps.Powered),
                new QueryPlayFlagOp(PlayFlag.IsAutoPlay, isAuto),
                new QueryPlayFlagOp(PlayFlag.IsReplay, isRep),
                new BoolCombineOp(BoolOpKind.Or, isAuto, isRep, isFree),
                new IfOp(isFree,
                    Then: SsaRegion.FromOps(
                        new BoolConstOp(true, tTrue),
                        new YieldOp(tTrue)),
                    Else: SsaRegion.FromOps(
                        new TrySpendResourceOp("lexkela", new IntExpr.Const(2), paidOk),
                        new YieldOp(paidOk)),
                    Result: gate),
                new IfOp(gate, Then: SsaRegion.FromOps(
                    new DealDamageOp(targetEnemy, new IntExpr.Const(10), new IntExpr.Const(1), DamageProps.Powered)))));
        AssertValid(pureNinjutsuCard, "PureNinjutsu2");
        Console.WriteLine($"[Pure SSA Ninjutsu2] {printer.RenderChinese(pureNinjutsuCard)}");

        var combat = new MockCombatState();
        var enemy = new MockActor("Dummy", 200, 200);
        combat.Enemies.Add(enemy);

        // Case A: Normal play with LexKela=3 -> pays 2 (leaves 1), deals 5 + 10 = 15
        combat.Player.Resources["lexkela"] = 3;
        var cardInst = new MockCardInstance(pureNinjutsuCard);
        combat.Player.Hand.Add(cardInst);
        interp.PlayCard(combat, cardInst, enemy, PlayMode.Normal);
        Assert(enemy.Hp == 185 && combat.Player.GetResource("lexkela") == 1,
            $"Pure Ninjutsu Case A failed: HP={enemy.Hp}, kela={combat.Player.GetResource("lexkela")}.");

        // Case B: Normal play with LexKela=1 (< 2) -> still playable! Deals only 5, LexKela untouched (1)
        combat.MoveCard(cardInst, ZoneId.Hand);
        interp.PlayCard(combat, cardInst, enemy, PlayMode.Normal);
        Assert(enemy.Hp == 180 && combat.Player.GetResource("lexkela") == 1,
            $"Pure Ninjutsu Case B failed: HP={enemy.Hp}, kela={combat.Player.GetResource("lexkela")}.");

        // Case C: AutoPlay with LexKela=0 -> MUST satisfy Ninjutsu & deal 5 + 10 = 15 while spending 0!
        combat.Player.Resources["lexkela"] = 0;
        interp.PlayCard(combat, cardInst, enemy, PlayMode.AutoPlay);
        Assert(enemy.Hp == 165 && combat.Player.GetResource("lexkela") == 0,
            $"Pure Ninjutsu Case C (AutoPlay) failed: HP={enemy.Hp}, kela={combat.Player.GetResource("lexkela")}.");

        // Case D: Replay with LexKela=2 -> bypasses & does NOT spend the 2 LexKela, deals 15!
        combat.Player.Resources["lexkela"] = 2;
        interp.PlayCard(combat, cardInst, enemy, PlayMode.Replay);
        Assert(enemy.Hp == 150 && combat.Player.GetResource("lexkela") == 2,
            $"Pure Ninjutsu Case D (Replay) failed: HP={enemy.Hp}, kela={combat.Player.GetResource("lexkela")}.");
    }

    // 5.6 Ninjutsu X via fair PrePlayCostSpec + IResourceXModifier (Chemical X +2) + Science Post-Play (-1 LexKela)
    {
        var prePlay = new PrePlayCostSpec("ninjutsu_x", "lexkela", PrePlayCostKind.SpendAllX,
            BoundActivatedVar: "%nx_ok", BoundAmountVar: "%x_kela",
            BypassOnAutoPlay: true, BypassOnReplay: true, InheritBoundValuesOnReplay: true);
        var env = SsaCard.DefaultEnvironment(TargetMode.Other, prePlayCosts: [prePlay]);
        var xKela = env.First(v => v.Name == "%x_kela");
        var ninjutsuXCard = new SsaCard(
            new CardShell("LexNinja/HolyLittleStorm", "哈利路小旋风", "Holy Little Storm", 3, CardType.Attack, TargetMode.Other, CardRarity.Rare,
                [], ["lexninja:science"], PrePlayCosts: [prePlay]),
            env,
            SsaRegion.FromOps(
                new DealDamageOp(new TargetExpr.RandomEnemy(), new IntExpr.Const(6), new IntExpr.Var(xKela), DamageProps.Powered)));
        AssertValid(ninjutsuXCard, "HolyLittleStorm");

        var combat = new MockCombatState();
        combat.ResourceXModifiers.Add(new ChemicalXMock());
        combat.PostPlayHooks.Add(new SciencePostPlayMock());
        var enemy = new MockActor("Boss", 200, 200);
        combat.Enemies.Add(enemy);
        combat.Player.Resources["lexkela"] = 3;
        combat.Player.Resources["energy"] = 3;

        var inst = new MockCardInstance(ninjutsuXCard);
        combat.Player.Hand.Add(inst);
        // Normal play: PrePlay sees LexKela=3 -> spends 3 -> Chemical X +2 -> %x_kela = 5 -> 5*6 = 30 damage!
        // Science runs AFTER body, sees 0 left (stays 0).
        var snapshot = interp.PlayCard(combat, inst, mode: PlayMode.Normal);
        Assert(enemy.Hp == 170 && combat.Player.GetResource("lexkela") == 0,
            $"Ninjutsu X normal play failed: HP={enemy.Hp}, kela={combat.Player.GetResource("lexkela")}.");

        // Replay of the same play: inherits %x_kela = 5 from snapshot -> deals another 30 damage without re-spending!
        interp.PlayCard(combat, inst, mode: PlayMode.Replay, inheritedPrePlay: snapshot);
        Assert(enemy.Hp == 140, $"Ninjutsu X replay expected 140 HP, got {enemy.Hp}.");
    }
}

Console.WriteLine("\n=== 6. Prelude ABI, Ordered Body Snippets & 9 New Ironclad SsaOps ===");
{
    var interp = new SsaInterpreter(registry);

    // 6.1 Prelude Fixed Cost A vs X-Cost Pattern Matching + Stomp/Unrelenting mutation
    {
        var combat = new MockCombatState();
        var enemy = new MockActor("Nob", 100, 100);
        combat.Enemies.Add(enemy);

        var env = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
        var tgt = new TargetExpr.SelectedEnemy(env.First(v => v.Name == "%target"));
        var strike2 = new SsaCard(
            new CardShell("Test/HeavyStrike", "重击", "Heavy Strike", 2, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
            env,
            SsaRegion.FromOps(new DealDamageOp(tgt, new IntExpr.Const(14), new IntExpr.Const(1), DamageProps.Powered)));
        AssertValid(strike2, "HeavyStrikePrelude");

        // Verify Prelude CanPlay enforces Energy >= 2 for Normal, bypasses for AutoPlay/Replay
        combat.Player.Resources["energy"] = 1;
        var sInst = new MockCardInstance(strike2);
        combat.Player.Hand.Add(sInst);
        Assert(!interp.CanPlay(combat, sInst, PlayMode.Normal), "Prelude CanPlay should reject 2-cost card at 1 Energy.");
        Assert(interp.CanPlay(combat, sInst, PlayMode.AutoPlay), "Prelude CanPlay should allow AutoPlay at 1 Energy.");

        // Whirlwind (X-cost) must NOT match fixed-cost rewrite, while HeavyStrike (cost=2) matches cleanly!
        var whirlwind = new SsaCard(
            new CardShell("Ironclad/Whirlwind", "旋风斩", "Whirlwind", -1, CardType.Attack, TargetMode.Other, CardRarity.Uncommon, [], [], HasEnergyCostX: true),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps(new DealDamageOp(envAll, new IntExpr.Const(5), new IntExpr.Var(SsaPrelude.EnergyXValue), DamageProps.Powered)));
        AssertValid(whirlwind, "Whirlwind");

        Assert(SsaPrelude.TryMatchFixedEnergyCost(strike2.Prelude, out var matchedCost) && matchedCost == 2,
            "HeavyStrike Prelude must pattern-match fixed cost A=2.");
        Assert(!SsaPrelude.TryMatchFixedEnergyCost(whirlwind.Prelude, out _),
            "Whirlwind X-cost Prelude must NOT match fixed-cost Const(A) pattern.");
        Assert(!SsaPrelude.TryRewriteFixedEnergyCost(whirlwind, c => c - 1, out _),
            "Rewriting fixed cost must leave Whirlwind X-cost untouched.");
        Assert(!upgrader.GenerateCandidates(whirlwind).Any(u => u.RewriteKind == "ReduceCost"),
            "UpgradeRewriter ReduceCost must automatically spare X-cost cards.");

        // Stomp (cost 3 -> reduce %self Prelude cost by 1 whenever an Attack is played) + FilterZone Hand cost discount (-1 ThisTurn)
        combat.Player.Resources["energy"] = 3;
        var stompEnv = SsaCard.DefaultEnvironment(TargetMode.Other);
        var stompSelf = stompEnv.First(v => v.Name == "%self");
        var stomp = new SsaCard(
            new CardShell("Ironclad/Stomp", "踩踏", "Stomp", 3, CardType.Attack, TargetMode.Other, CardRarity.Uncommon, [], []),
            stompEnv,
            SsaRegion.FromOps(
                new DealDamageOp(envAll, new IntExpr.Const(12), new IntExpr.Const(1), DamageProps.Powered),
                new OnEventOp("attack_played", EventLifetime.Combat, SsaRegion.FromOps(
                    new ModifyCardOp(stompSelf, CardModKind.CostDelta, new IntExpr.Const(-1), CardModLifetime.Combat)))));
        AssertValid(stomp, "Stomp");
        var stompInst = new MockCardInstance(stomp);
        combat.Player.Hand.Add(stompInst);
        interp.PlayCard(combat, stompInst); // spends 3 energy -> moves to Discard, arms Stomp listener

        var freePing = new SsaCard(
            new CardShell("Test/Ping", "零费刺", "Ping", 0, CardType.Attack, TargetMode.Other, CardRarity.Common, [], []),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps(new DealDamageOp(envAll, new IntExpr.Const(2), new IntExpr.Const(1), DamageProps.Powered)));
        var pingInst = new MockCardInstance(freePing);
        combat.Player.Hand.Add(pingInst);
        interp.PlayCard(combat, pingInst);
        Assert(SsaPrelude.GetDisplayEnergyCost(stompInst.CurrentCardDefinition) == 2,
            $"Stomp should pattern-match its own Prelude cost from 3 -> 2, got {SsaPrelude.GetDisplayEnergyCost(stompInst.CurrentCardDefinition)}.");

        // Now play a hand-attack cost-reduction skill (CostDelta=-1, ThisTurn) -> reduces HeavyStrike AND Whirlwind (X unaffected!)
        var wwInst = new MockCardInstance(whirlwind);
        combat.Player.Hand.Add(wwInst);
        var discountBag = new SsaValue("%hand_atks", SsaType.CardBag);
        var enlighten = new SsaCard(
            new CardShell("Test/AttackDiscount", "战意降费", "Attack Discount", 0, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "attack", discountBag),
                new ModifyCardOp(discountBag, CardModKind.CostDelta, new IntExpr.Const(-1), CardModLifetime.ThisTurn)));
        AssertValid(enlighten, "AttackDiscount");
        combat.Player.Resources["energy"] = 1;
        Assert(!interp.CanPlay(combat, sInst, PlayMode.Normal), "Before discount, HeavyStrike (cost 2) should be unplayable at 1 Energy.");
        interp.PlayCard(combat, new MockCardInstance(enlighten));
        Assert(SsaPrelude.GetDisplayEnergyCost(sInst.CurrentCardDefinition) == 1,
            $"HeavyStrike Prelude cost should drop 2 -> 1, got {SsaPrelude.GetDisplayEnergyCost(sInst.CurrentCardDefinition)}.");
        Assert(SsaPrelude.GetDisplayEnergyCost(wwInst.CurrentCardDefinition) == -1 && SsaPrelude.HasEnergyCostX(wwInst.CurrentCardDefinition.Prelude),
            "Whirlwind X-cost Prelude must stay X (-1) when CostDelta=-1 runs across Hand attacks.");
        Assert(interp.CanPlay(combat, sInst, PlayMode.Normal), "After discount, HeavyStrike (cost 1) should now be playable at 1 Energy.");
        interp.PlayCard(combat, sInst, enemy, PlayMode.Normal);
        Assert(combat.Player.GetResource("energy") == 0, $"Playing cost-reduced HeavyStrike should spend 1 Energy, left={combat.Player.GetResource("energy")}.");
        interp.FireTurnEnd(combat);
        Assert(SsaPrelude.GetDisplayEnergyCost(sInst.CurrentCardDefinition) == 2,
            "TurnEnd should clear ThisTurn Prelude override back to Cost 2.");
    }

    // 6.2 LexNinja Ninjutsu N as Ordered Body Snippet (Front vs Back) + LowerAll Equivalence + Upgrade Rewrite
    {
        var env = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
        var tgt = new TargetExpr.SelectedEnemy(env.First(v => v.Name == "%target"));
        CallSnippetOp MakeNinjutsu(int n, params SsaOp[] guarded) => new(
            "lexninja", "ninjutsu",
            new Dictionary<string, IntExpr>(StringComparer.Ordinal) { ["amount"] = new IntExpr.Const(n) },
            new Dictionary<string, SsaValue>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["resource"] = "lexkela" },
            new Dictionary<string, SsaRegion>(StringComparer.Ordinal) { ["body"] = SsaRegion.FromOps(guarded) });

        var frontFirst = new SsaCard(
            new CardShell("LexNinja/SnipFront", "先忍术斩", "Ninjutsu First", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
            env,
            SsaRegion.FromOps(
                MakeNinjutsu(2, new DealDamageOp(tgt, new IntExpr.Const(10), new IntExpr.Const(1), DamageProps.Powered)),
                new DealDamageOp(tgt, new IntExpr.Const(5), new IntExpr.Const(1), DamageProps.Powered)));
        AssertValid(frontFirst, "SnipFront");
        var frontZh = printer.RenderChinese(frontFirst);
        Assert(frontZh.StartsWith("忍术2：造成10点伤害", StringComparison.Ordinal), $"Unexpected front snippet text: {frontZh}");

        // Snippet upgrade candidate lowers threshold 2 -> 1
        var snipUpg = upgrader.GenerateCandidates(frontFirst).FirstOrDefault(u => u.RewriteKind == "ReduceSnippetThreshold");
        Assert(snipUpg is not null, "Snippet should participate in UpgradeRewriter (ninjutsu 2 -> 1).");

        // LowerToSsa expands CallSnippetOp into pure primitive SSA that validates & executes identically
        var lowered = SsaSnippetLowering.LowerAll(frontFirst, registry);
        AssertValid(lowered, "SnipFrontLowered");
        Assert(!lowered.Body.Operations.OfType<CallSnippetOp>().Any(), "LowerAll must expand all CallSnippetOp nodes.");

        var c1 = new MockCombatState();
        var e1 = new MockActor("Cultist", 100, 100);
        c1.Enemies.Add(e1);
        c1.Player.Resources["lexkela"] = 3;
        var c2 = new MockCombatState();
        var e2 = new MockActor("Cultist", 100, 100);
        c2.Enemies.Add(e2);
        c2.Player.Resources["lexkela"] = 3;

        interp.PlayCard(c1, new MockCardInstance(frontFirst), e1);
        interp.PlayCard(c2, new MockCardInstance(lowered), e2);
        Assert(e1.Hp == 85 && e2.Hp == 85 && c1.Player.GetResource("lexkela") == 1 && c2.Player.GetResource("lexkela") == 1,
            $"Snippet runtime vs LowerAll mismatch: e1={e1.Hp}, e2={e2.Hp}, k1={c1.Player.GetResource("lexkela")}, k2={c2.Player.GetResource("lexkela")}.");

        // Also test sequential side-effect preservation (e.g. "残及": GainBlock(8); LoseDex(1); GainBlock(8) => 8 + 7 = 15, NOT 16 or 14!)
        var canJi = new SsaCard(
            new CardShell("Chaos/CanJi", "残及", "Crippled", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps(
                new GainBlockOp(envPlayer, new IntExpr.Const(8), DamageProps.Powered),
                new ModifyPowerOp(envPlayer, "dexterity", new IntExpr.Const(-1)),
                new GainBlockOp(envPlayer, new IntExpr.Const(8), DamageProps.Powered)));
        AssertValid(canJi, "CanJi");
        var cjCombat = new MockCombatState();
        interp.PlayCard(cjCombat, new MockCardInstance(canJi));
        Assert(cjCombat.Player.Actor.Block == 15, $"CanJi must NOT fold GainBlock across Dexterity-1: expected 15 Block, got {cjCombat.Player.Actor.Block}.");
    }

    // 6.3 End-to-End Runtime Tests for All 9 New Ironclad Generic SsaOps
    {
        registry.RegisterToken(new("giant_rock", "巨石", "Giant Rock", "Giant Rocks", BaseValue: 700, UpgradedValue: 950, IsAttack: true));

        // 1) AddIntOp + QueryPowerOp (Bully: 4 + 2 * enemy Vulnerable)
        var bullyEnv = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
        var bTarget = new TargetExpr.SelectedEnemy(bullyEnv.First(v => v.Name == "%target"));
        var vStacks = new SsaValue("%vuln", SsaType.Int);
        var vBonus = new SsaValue("%bonus", SsaType.Int);
        var bullyDmg = new SsaValue("%total_dmg", SsaType.Int);
        var bully = new SsaCard(
            new CardShell("Ironclad/Bully", "欺凌", "Bully", 0, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Uncommon, [], []),
            bullyEnv,
            SsaRegion.FromOps(
                new QueryPowerOp(bTarget, "vulnerable", vStacks),
                new RatioScaleOp(vStacks, 2, 1, vBonus),
                new AddIntOp(new IntExpr.Const(4), new IntExpr.Var(vBonus), bullyDmg),
                new DealDamageOp(bTarget, new IntExpr.Var(bullyDmg), new IntExpr.Const(1), DamageProps.Powered)));
        AssertValid(bully, "Bully");
        var bullyUpg = upgrader.GenerateCandidates(bully).FirstOrDefault(u => u.RewriteKind == "BoostAddBase");
        Assert(bullyUpg is not null, "AddIntOp constant base should be upgradeable (Bully 4 -> 6).");

        var combat = new MockCombatState();
        var dummy = new MockActor("Hexaghost", 200, 200);
        dummy.Powers["vulnerable"] = 3; // base = 4 + 6 = 10 -> *1.5 = 15 damage
        combat.Enemies.Add(dummy);
        interp.PlayCard(combat, new MockCardInstance(bully), dummy);
        Assert(dummy.Hp == 185, $"Bully expected 15 dmg (4 + 3*2 = 10 * 1.5), HP={dummy.Hp}.");

        // 2) AddIntOp + QueryCounterOp (TearAsunder after Bloodletting HP loss + EvilEye after Exhaust)
        var blEnv = SsaCard.DefaultEnvironment(TargetMode.Other);
        var bloodletting = new SsaCard(
            new CardShell("Ironclad/Bloodletting", "放血", "Bloodletting", 0, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
            blEnv,
            SsaRegion.FromOps(new SpendResourceOp("hp", new IntExpr.Const(3)), new GainResourceOp("energy", new IntExpr.Const(2))));
        interp.PlayCard(combat, new MockCardInstance(bloodletting));
        interp.PlayCard(combat, new MockCardInstance(bloodletting));
        var taEnv = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
        var taTarget = new TargetExpr.SelectedEnemy(taEnv.First(v => v.Name == "%target"));
        var hpLossCnt = new SsaValue("%hp_cnt", SsaType.Int);
        var taHits = new SsaValue("%hits", SsaType.Int);
        var tearAsunder = new SsaCard(
            new CardShell("Ironclad/TearAsunder", "扯碎", "Tear Asunder", 2, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Rare, [], []),
            taEnv,
            SsaRegion.FromOps(
                new QueryCounterOp("hp_loss_events_combat", hpLossCnt),
                new AddIntOp(new IntExpr.Const(1), new IntExpr.Var(hpLossCnt), taHits),
                new DealDamageOp(taTarget, new IntExpr.Const(5), new IntExpr.Var(taHits), DamageProps.Powered)));
        AssertValid(tearAsunder, "TearAsunder");
        // 3 hits * floor(5 * 1.5) = 3 * 7 = 21 dmg
        interp.PlayCard(combat, new MockCardInstance(tearAsunder), dummy);
        Assert(dummy.Hp == 164, $"TearAsunder expected 21 dmg (3 hits * 7), HP={dummy.Hp}.");

        // 3) SampleZoneOp + QueryStatOp(BoundCard, "base_damage") + ModifyCardOp (Thrash)
        var thrEnv = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
        var thrTarget = new TargetExpr.SelectedEnemy(thrEnv.First(v => v.Name == "%target"));
        var thrSelf = thrEnv.First(v => v.Name == "%self");
        var rndAtk = new SsaValue("%rnd_atk", SsaType.CardBag);
        var exAtk = new SsaValue("%ex_atk", SsaType.CardBag);
        var exDmg = new SsaValue("%ex_dmg", SsaType.Int);
        var thrItem = new SsaValue("%it", SsaType.CardRef);
        var thrash = new SsaCard(
            new CardShell("Ironclad/Thrash", "痛殴", "Thrash", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Rare, [], []),
            thrEnv,
            SsaRegion.FromOps(
                new DealDamageOp(thrTarget, new IntExpr.Const(4), new IntExpr.Const(2), DamageProps.Powered),
                new SampleZoneOp(ZoneId.Hand, new IntExpr.Const(1), "attack", rndAtk),
                new ExhaustCardsOp(rndAtk, exAtk),
                new ForEachOp(exAtk, SsaRegion.WithParams([thrItem],
                    new QueryStatOp(new TargetExpr.BoundCard(thrItem), "base_damage", exDmg),
                    new ModifyCardOp(thrSelf, CardModKind.DamageDelta, new IntExpr.Var(exDmg), CardModLifetime.Combat)))));
        AssertValid(thrash, "Thrash");
        var thrInst = new MockCardInstance(thrash);
        combat.Player.Hand.Add(thrInst);
        combat.Player.Hand.Add(new MockCardInstance(bully)); // dummy attack with Const base damage=0? Add a 10-dmg attack instead:
        var sampleAtk = new SsaCard(
            new CardShell("Test/TenStrike", "十斩", "Ten Strike", 1, CardType.Attack, TargetMode.Other, CardRarity.Common, [], []),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps(new DealDamageOp(envAll, new IntExpr.Const(10), new IntExpr.Const(1), DamageProps.Powered)));
        combat.Player.Hand.RemoveAt(combat.Player.Hand.Count - 1);
        combat.Player.Hand.Add(new MockCardInstance(sampleAtk));
        combat.Player.Resources["energy"] = 3;
        interp.PlayCard(combat, thrInst, dummy); // deals 2*floor(4*1.5)=12 -> 152, exhausts TenStrike (+10 base damage to Thrash -> 14x2!)
        Assert(dummy.Hp == 152 && combat.CardsExhaustedThisTurn == 1, $"Thrash first play failed: HP={dummy.Hp}, exh={combat.CardsExhaustedThisTurn}.");
        combat.MoveCard(thrInst, ZoneId.Hand);
        interp.PlayCard(combat, thrInst, dummy); // now 14 base * 1.5 = 21 per hit * 2 = 42 -> 110!
        Assert(dummy.Hp == 110, $"Thrash second play expected +10 base damage (42 total -> HP 110), got {dummy.Hp}.");

        // 4) PeekZoneOp (Havoc), DrawUntilOp (Pillage), TransformCardsOp (PrimalForce), ReplayCardOp (OneTwoPunch)
        var havEnv = SsaCard.DefaultEnvironment(TargetMode.Other);
        var topBag = new SsaValue("%top", SsaType.CardBag);
        var havoc = new SsaCard(
            new CardShell("Ironclad/Havoc", "破灭", "Havoc", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
            havEnv,
            SsaRegion.FromOps(
                new PeekZoneOp(ZoneId.Draw, ZoneEdge.Top, new IntExpr.Const(1), topBag),
                new AutoPlayOp(topBag),
                new ExhaustCardsOp(topBag)));
        AssertValid(havoc, "Havoc");
        combat.Player.Draw.Add(new MockCardInstance(sampleAtk, ZoneId.Draw));
        interp.PlayCard(combat, new MockCardInstance(havoc)); // AutoPlays TenStrike (floor(10*1.5)=15 -> HP 95) and exhausts it!
        Assert(dummy.Hp == 95 && combat.Player.Exhaust.Count == 2, $"Havoc failed: HP={dummy.Hp}, exhCount={combat.Player.Exhaust.Count}.");

        var pilEnv = SsaCard.DefaultEnvironment(TargetMode.Other);
        var pillage = new SsaCard(
            new CardShell("Ironclad/Pillage", "劫掠", "Pillage", 0, CardType.Attack, TargetMode.Other, CardRarity.Uncommon, [], []),
            pilEnv,
            SsaRegion.FromOps(
                new DealDamageOp(envAll, new IntExpr.Const(6), new IntExpr.Const(1), DamageProps.Powered),
                new DrawUntilOp("non_attack")));
        AssertValid(pillage, "Pillage");
        combat.Player.Draw.Clear();
        combat.Player.Discard.Clear();
        combat.Player.Hand.Clear();
        combat.Player.Draw.Add(new MockCardInstance(sampleAtk, ZoneId.Draw));
        var skillCard = new MockCardInstance(bloodletting, ZoneId.Draw);
        combat.Player.Draw.Add(skillCard);
        combat.Player.Draw.Add(new MockCardInstance(sampleAtk, ZoneId.Draw));
        interp.PlayCard(combat, new MockCardInstance(pillage)); // 9 dmg -> HP 86; draws Attack then Skill (stops!)
        Assert(dummy.Hp == 86 && combat.Player.Hand.Count == 2 && combat.Player.Draw.Count == 1,
            $"Pillage failed: HP={dummy.Hp}, hand={combat.Player.Hand.Count}, draw={combat.Player.Draw.Count}.");

        var pfEnv = SsaCard.DefaultEnvironment(TargetMode.Other);
        var handAtks = new SsaValue("%atks", SsaType.CardBag);
        var primalForce = new SsaCard(
            new CardShell("Ironclad/PrimalForce", "原始力量", "Primal Force", 0, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []),
            pfEnv,
            SsaRegion.FromOps(
                new FilterZoneOp(ZoneId.Hand, "attack", handAtks),
                new TransformCardsOp(handAtks, "giant_rock")));
        AssertValid(primalForce, "PrimalForce");
        interp.PlayCard(combat, new MockCardInstance(primalForce));
        Assert(combat.Player.Hand.Count(c => c.CurrentCardDefinition.Shell.Id == "tok_giant_rock") == 1,
            "PrimalForce should transform the 1 Attack in Hand into giant_rock.");

        var otpEnv = SsaCard.DefaultEnvironment(TargetMode.Other);
        var otpEv = new SsaValue("%ev_atk", SsaType.CardRef);
        var oneTwoPunch = new SsaCard(
            new CardShell("Ironclad/OneTwoPunch", "连环拳", "One-Two Punch", 0, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []),
            otpEnv,
            SsaRegion.FromOps(
                new OnEventOp("attack_played", EventLifetime.ThisTurn,
                    SsaRegion.WithParams([otpEv], new ReplayCardOp(otpEv, new IntExpr.Const(1))),
                    MaxTriggers: 1)));
        AssertValid(oneTwoPunch, "OneTwoPunch");
        interp.PlayCard(combat, new MockCardInstance(oneTwoPunch));
        var atk2 = new MockCardInstance(sampleAtk); // 10 base * 1.5 = 15 dmg
        combat.Player.Hand.Add(atk2);
        combat.Player.Resources["energy"] = 3;
        interp.PlayCard(combat, atk2); // Normal play (15) + OneTwoPunch Replay (15) = 30 dmg -> 86 - 30 = 56!
        Assert(dummy.Hp == 56, $"OneTwoPunch replay expected HP 56, got {dummy.Hp}.");
    }
}

Console.WriteLine("\n=== 7. Full 85-Card Ironclad Catalog + Watcher/Silent/Void Stress Tests ===");
{
    var ironclad = IroncladCatalog.BuildAll();
    Assert(ironclad.Count == 85, $"Ironclad catalog must contain all 85 cards, got {ironclad.Count}.");

    var sigs = new HashSet<string>(StringComparer.Ordinal);
    var upgradableCount = 0;
    foreach (var card in ironclad)
    {
        AssertValid(card, card.Shell.Id);
        sigs.Add(SsaCanonicalizer.StructuralSignature(card));
        var eval = costModel.Evaluate(card);
        Assert(!double.IsNaN(eval.EfficiencyScore) && !double.IsInfinity(eval.EfficiencyScore),
            $"CostModel produced invalid score for {card.Shell.Id}.");
        var zh = printer.RenderChinese(card);
        var en = printer.RenderEnglish(card);
        Assert(!string.IsNullOrWhiteSpace(zh) && !string.IsNullOrWhiteSpace(en),
            $"PrettyPrinter produced empty text for {card.Shell.Id}.");
        if (upgrader.GenerateCandidates(card).Count > 0)
            upgradableCount++;
    }
    Assert(sigs.Count == 85, $"Expected 85 unique Ironclad SSA canonical signatures, got {sigs.Count}.");
    Assert(upgradableCount == 85, $"Expected all 85 Ironclad cards to have at least one valid upgrade candidate, got {upgradableCount}/85.");
    Console.WriteLine($"Ironclad 85/85 Validated | Unique Signatures: {sigs.Count}/85 | Upgradable: {upgradableCount}/85");

    // 7.2 Cross-Character & Hard-Mechanic Verification:
    // (a) Watcher: Deus Ex Machina (Passives: OnSelfDrawn -> 2 (or 3+) Miracles -> Exhaust self)
    // (b) Colorless/Curse: Void (Passives: OnSelfDrawn -> Spend 1 Energy, Unplayable, Ethereal)
    // (c) Silent: Grand Finale (Prelude: Draw Pile must be empty -> 50 AoE)
    // (d) Ironclad Runtime: Barricade + Unmovable + BattleTrance + Feed + Corruption + DrumOfBattle + Stomp + Hellraiser
    var interp = new SsaInterpreter(registry);
    var envOther = SsaCard.DefaultEnvironment(TargetMode.Other);
    var mirBag = new SsaValue("%mir", SsaType.CardBag);
    var selfRef = envOther.First(v => v.Name == "%self");
    var deus = new SsaCard(
        new CardShell("Watcher/DeusExMachina", "机械将神", "Deus Ex Machina", 0, CardType.Skill, TargetMode.Other, CardRarity.Rare,
            [CardKeyword.Unplayable], []),
        envOther,
        SsaPrelude.FromShell(new CardShell("Watcher/DeusExMachina", "机械将神", "Deus Ex Machina", 0, CardType.Skill, TargetMode.Other, CardRarity.Rare, [CardKeyword.Unplayable], [])),
        SsaRegion.FromOps(
            new OnEventOp("self_drawn", EventLifetime.Combat, SsaRegion.WithParams([new SsaValue("%ev_self", SsaType.CardRef)],
                new InstantiateTokenOp("miracle", null, false, new IntExpr.Const(2), mirBag),
                new MoveCardsOp(mirBag, ZoneId.Hand),
                new ExhaustCardsOp(selfRef)))),
        SsaRegion.FromOps());
    AssertValid(deus, "DeusExMachina");
    var deusUpg = upgrader.GenerateCandidates(deus).FirstOrDefault(u => u.RewriteKind == "BoostTokenCount");
    Assert(deusUpg is not null, "Deus Ex Machina Passives should upgrade 2 Miracles -> 3 Miracles.");

    var voidCard = new SsaCard(
        new CardShell("Status/Void", "虚空", "Void", 0, CardType.Skill, TargetMode.Other, CardRarity.Common,
            [CardKeyword.Unplayable, CardKeyword.Ethereal], []),
        envOther,
        SsaPrelude.FromShell(new CardShell("Status/Void", "虚空", "Void", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [CardKeyword.Unplayable, CardKeyword.Ethereal], [])),
        SsaRegion.FromOps(
            new OnEventOp("self_drawn", EventLifetime.Combat, SsaRegion.WithParams([new SsaValue("%ev_void", SsaType.CardRef)],
                new SpendResourceOp("energy", new IntExpr.Const(1))))),
        SsaRegion.FromOps());
    AssertValid(voidCard, "Void");

    var gfShell = new CardShell("Silent/GrandFinale", "华丽收场", "Grand Finale", 0, CardType.Attack, TargetMode.Other, CardRarity.Rare, [], []);
    var gfDrawBag = new SsaValue("%pre_draw", SsaType.CardBag);
    var gfDrawCnt = new SsaValue("%pre_draw_cnt", SsaType.Int);
    var gfDrawEmpty = new SsaValue("%pre_draw_empty", SsaType.Bool);
    var grandFinale = new SsaCard(
        gfShell,
        envOther,
        SsaPrelude.WithExtraGuard(gfShell,
            new FilterZoneOp(ZoneId.Draw, "any", gfDrawBag),
            new CountBagOp(gfDrawBag, gfDrawCnt),
            new CompareIntOp(new IntExpr.Var(gfDrawCnt), CompareOp.Equal, new IntExpr.Const(0), gfDrawEmpty),
            new RequireGateOp(gfDrawEmpty)),
        SsaRegion.FromOps(
            new DealDamageOp(envAll, new IntExpr.Const(50), new IntExpr.Const(1), DamageProps.Powered)));
    AssertValid(grandFinale, "GrandFinale");

    // Simulate DeusExMachina + Void + GrandFinale in combat!
    {
        var combat = new MockCombatState();
        var boss = new MockActor("TimeEater", 300, 300);
        combat.Enemies.Add(boss);
        combat.Player.Resources["energy"] = 3;

        var deusInst = new MockCardInstance(deus, ZoneId.Draw);
        var voidInst = new MockCardInstance(voidCard, ZoneId.Draw);
        var gfInst = new MockCardInstance(grandFinale, ZoneId.Hand);
        interp.AddCardToZone(combat, deusInst, ZoneId.Draw);
        interp.AddCardToZone(combat, voidInst, ZoneId.Draw);
        interp.AddCardToZone(combat, gfInst, ZoneId.Hand);

        // Draw Pile has 2 cards -> Grand Finale is unplayable; Unplayable Deus is also unplayable!
        Assert(!interp.CanPlay(combat, gfInst), "Grand Finale must be unplayable when Draw pile is non-empty.");
        Assert(!interp.CanPlay(combat, deusInst), "Deus Ex Machina must be unplayable (Unplayable keyword).");

        // Draw #1 (Deus Ex Machina): spawns 2 Miracles in Hand and exhausts Deus!
        var draw2 = new SsaCard(
            new CardShell("Test/Draw1", "抽一", "Draw1", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
            envOther, SsaRegion.FromOps(new DrawCardsOp(new IntExpr.Const(1))));
        interp.PlayCard(combat, new MockCardInstance(draw2));
        Assert(combat.Player.Hand.Count(c => c.CurrentCardDefinition.Shell.Id == "tok_miracle") == 2
            && combat.Player.Exhaust.Contains(deusInst),
            $"Deus Ex Machina draw failed: miracles={combat.Player.Hand.Count(c => c.CurrentCardDefinition.Shell.Id == "tok_miracle")}, inExhaust={combat.Player.Exhaust.Contains(deusInst)}.");

        // Draw #2 (Void): spends 1 Energy (3 -> 2)!
        interp.PlayCard(combat, new MockCardInstance(draw2));
        Assert(combat.Player.GetResource("energy") == 2 && combat.Player.Draw.Count == 0,
            $"Void draw should lose 1 Energy (3 -> 2) and empty Draw, energy={combat.Player.GetResource("energy")}, draw={combat.Player.Draw.Count}.");

        // Now Draw pile is empty -> Grand Finale becomes playable and deals 50 AoE!
        Assert(interp.CanPlay(combat, gfInst), "Grand Finale must become playable once Draw pile is empty.");
        interp.PlayCard(combat, gfInst);
        Assert(boss.Hp == 250, $"Grand Finale expected 250 HP, got {boss.Hp}.");
        var gfText = printer.RenderChinese(grandFinale);
        Assert(gfText.Contains("只有当", StringComparison.Ordinal) && gfText.Contains("抽牌堆", StringComparison.Ordinal),
            $"Grand Finale Prelude guard text expected, got: {gfText}");
        Console.WriteLine($"[DeusExMachina+] {printer.RenderChinese(deusUpg!.UpgradedCard).Replace("\n", " / ")}");
        Console.WriteLine($"[GrandFinale] {gfText.Replace("\n", " / ")}");
    }

    // Ironclad runtime combo verification (Barricade + Unmovable + Corruption + DarkEmbrace + DrumOfBattle + Feed + Hellraiser + BattleTrance + Stomp Passive)
    {
        var map = ironclad.ToDictionary(c => c.Shell.Id.Replace("Ironclad/", "", StringComparison.Ordinal), StringComparer.Ordinal);
        var combat = new MockCombatState();
        var enemy = new MockActor("GremlinNob", 80, 80);
        combat.Enemies.Add(enemy);
        combat.Player.Resources["energy"] = 10;

        // Play Barricade + Unmovable + DarkEmbrace + Hellraiser
        interp.PlayCard(combat, new MockCardInstance(map["Barricade"]));
        interp.PlayCard(combat, new MockCardInstance(map["Unmovable"]));
        interp.PlayCard(combat, new MockCardInstance(map["DarkEmbrace"]));
        interp.PlayCard(combat, new MockCardInstance(map["Hellraiser"]));

        // Defend (5) -> doubled to 10 by Unmovable -> survives TurnStart due to Barricade!
        interp.PlayCard(combat, new MockCardInstance(map["DefendIronclad"]));
        Assert(combat.Player.Actor.Block == 10, $"Unmovable expected 10 Block, got {combat.Player.Actor.Block}.");
        interp.FireTurnStart(combat);
        Assert(combat.Player.Actor.Block == 10, $"Barricade expected 10 Block kept at TurnStart, got {combat.Player.Actor.Block}.");

        // DrumOfBattle Passive: put DrumOfBattle & Impervious in Hand, play BurningPact selecting DrumOfBattle -> gains +2 Energy + DarkEmbrace Draw 1!
        combat.Player.Resources["energy"] = 1;
        var drumInst = new MockCardInstance(map["DrumOfBattle"], ZoneId.Hand);
        var bpInst = new MockCardInstance(map["BurningPact"], ZoneId.Hand);
        var strikeInDraw = new MockCardInstance(map["StrikeIronclad"], ZoneId.Draw);
        var stompInHand = new MockCardInstance(map["Stomp"], ZoneId.Hand);
        interp.AddCardToZone(combat, drumInst, ZoneId.Hand);
        interp.AddCardToZone(combat, bpInst, ZoneId.Hand);
        interp.AddCardToZone(combat, stompInHand, ZoneId.Hand);
        interp.AddCardToZone(combat, strikeInDraw, ZoneId.Draw); // BattleTrance / DarkEmbrace draws Strike -> Hellraiser auto-plays it (6 dmg)!
        combat.SelectionPolicy = (pool, cnt) => pool.Take(cnt).ToList(); // selects DrumOfBattle first!
        interp.PlayCard(combat, bpInst); // costs 1 (0 left), DrumOfBattle self_exhausted -> +2 Energy -> draws Strike (Hellraiser auto-plays 6 dmg -> 74) + 2 from BurningPact!
        Assert(combat.Player.GetResource("energy") == 2 && enemy.Hp == 74,
            $"DrumOfBattle+Hellraiser combo failed: energy={combat.Player.GetResource("energy")}, enemyHp={enemy.Hp}.");

        // Stomp Passive saw Strike auto-played -> cost dropped 3 -> 2!
        Assert(SsaPrelude.GetDisplayEnergyCost(stompInHand.CurrentCardDefinition) == 2,
            $"Stomp Passive should drop cost 3 -> 2 when Strike auto-played, got {SsaPrelude.GetDisplayEnergyCost(stompInHand.CurrentCardDefinition)}.");

        // Corruption + BattleTrance + Feed lethal kill
        combat.Player.Resources["energy"] = 4;
        interp.PlayCard(combat, new MockCardInstance(map["Corruption"])); // 3 cost -> 1 left
        var impInst = new MockCardInstance(map["Impervious"], ZoneId.Hand); // normally 2 cost, now 0 under Corruption!
        interp.PlayCard(combat, impInst);
        Assert(combat.Player.GetResource("energy") == 1 && impInst.CurrentZone == ZoneId.Exhaust,
            $"Corruption failed: energy={combat.Player.GetResource("energy")}, impZone={impInst.CurrentZone}.");

        var btInst = new MockCardInstance(map["BattleTrance"], ZoneId.Hand);
        interp.PlayCard(combat, btInst);
        var preDrawHand = combat.Player.Hand.Count;
        combat.Player.Draw.Add(new MockCardInstance(map["StrikeIronclad"], ZoneId.Draw));
        interp.PlayCard(combat, new MockCardInstance(map["ShrugItOff"])); // blocked from drawing!
        Assert(combat.Player.Hand.Count == preDrawHand, "BattleTrance must block additional draws this turn.");

        enemy.Hp = 8; // Feed lethal!
        var maxBefore = combat.Player.Actor.MaxHp;
        interp.PlayCard(combat, new MockCardInstance(map["Feed"]), enemy);
        Assert(!enemy.IsAlive && combat.Player.Actor.MaxHp == maxBefore + 3,
            $"Feed fatal should grant +3 MaxHP (before={maxBefore}, after={combat.Player.Actor.MaxHp}).");
    }

    // 7.3 Ironclad-calibrated 60-card synthesized pool driven directly by IroncladCatalog ASTs!
    {
        var icSynth = new SsaSynthesizer(registry, costModel, seed: 20261125);
        var icPlan = new List<(CardRarity, CardType, int)>();
        for (var i = 0; i < 60; i++)
        {
            var rarity = i < 24 ? CardRarity.Common : i < 46 ? CardRarity.Uncommon : CardRarity.Rare;
            var type = (i % 5) switch { 0 or 1 => CardType.Attack, 2 or 3 => CardType.Skill, _ => CardType.Power };
            var cost = rarity == CardRarity.Common ? (i % 2) : (i % 3);
            icPlan.Add((rarity, type, cost));
        }
        var icReport = icSynth.GeneratePoolFromCards(icPlan, ironclad, balanced: true);
        Assert(icReport.Entries.Count == 60 && icReport.UniqueSignaturesCount == 60 && icReport.InBudgetCount >= 48,
            $"Ironclad-prior pool quality gate failed: count={icReport.Entries.Count}, uniq={icReport.UniqueSignaturesCount}, budget={icReport.InBudgetCount}.");
        Console.WriteLine($"Ironclad-Driven Pool 60/60 | InBudget: {icReport.InBudgetCount}/60 | Patterns: {string.Join(", ", icReport.PatternCounts.Select(kv => $"{kv.Key}={kv.Value}"))}");
    }
}

Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
if (args.Contains("--dump-pool"))
{
    Console.WriteLine("\n=== 8. Detailed SSA IR Dump of 12 Ironclad+LexNinja Synthesized Cards ===");
    var dumpSynth = new SsaSynthesizer(registry, costModel, seed: 20261124);
    var dumpPlan = new List<(CardRarity, CardType, int)>
    {
        (CardRarity.Common, CardType.Attack, 1),
        (CardRarity.Common, CardType.Skill, 1),
        (CardRarity.Common, CardType.Attack, 0),
        (CardRarity.Uncommon, CardType.Skill, 1),
        (CardRarity.Uncommon, CardType.Power, 1),
        (CardRarity.Uncommon, CardType.Attack, 2),
        (CardRarity.Uncommon, CardType.Skill, 0),
        (CardRarity.Uncommon, CardType.Power, 2),
        (CardRarity.Rare, CardType.Attack, 2),
        (CardRarity.Rare, CardType.Skill, 1),
        (CardRarity.Rare, CardType.Power, 2),
        (CardRarity.Ancient, CardType.Attack, 1),
    };
    var dumpReport = dumpSynth.GeneratePoolFromCards(dumpPlan, IroncladCatalog.BuildAll(), balanced: true);
    for (var i = 0; i < dumpReport.Entries.Count; i++)
    {
        var e = dumpReport.Entries[i];
        var sh = e.BaseCard.Shell;
        var topUpg = upgrader.GenerateCandidates(e.BaseCard).FirstOrDefault();
        Console.WriteLine($"\n--- Card #{i + 1:D2}: {sh.Rarity} {sh.Type} | Cost={SsaPrelude.GetDisplayEnergyCost(e.BaseCard)} | Target={sh.Target} | Pattern={e.Pattern} | Val={e.BaseEvaluation.EffectValue:F0} (Target [{e.TargetBudget.Min:F0}, {e.TargetBudget.Max:F0}]) | CustomKw=[{string.Join(',', sh.CustomKeywords)}] ---");
        Console.WriteLine($"    IR  : {SsaCanonicalizer.StructuralSignature(e.BaseCard)}");
        Console.WriteLine($"    Desc: {printer.RenderChinese(e.BaseCard).Replace("\n", " / ")}");
        Console.WriteLine($"    Upg : [{topUpg?.RewriteKind}: {topUpg?.Description} | Cost={SsaPrelude.GetDisplayEnergyCost(e.UpgradedCard)}] {printer.RenderChinese(e.UpgradedCard).Replace("\n", " / ")}");
    }
}
Environment.ExitCode = failed == 0 ? 0 : 1;

file sealed class ChemicalXMock : IResourceXModifier
{
    public int ModifyX(string resourceId, int baseValue, MockPlayer player, MockCardInstance card) =>
        baseValue + 2;
}

file sealed class SciencePostPlayMock : IPostPlayLifecycleHook
{
    public void OnAfterCardPlayed(MockCombatState state, MockCardInstance card, PlayMode mode)
    {
        if (card.Definition.Shell.CustomKeywords.Contains("lexninja:science")
            && state.Player.GetResource("lexkela") >= 1)
        {
            state.Player.AddResource("lexkela", -1);
        }
    }
}
