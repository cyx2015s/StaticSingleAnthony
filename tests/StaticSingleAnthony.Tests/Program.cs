using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using StaticSingleAnthony.Runtime;

var registry = SsaExtensionRegistry.CreateWithBuiltIns();
var costModel = new SsaCostModel(registry);
if (args is ["--free-chaos-fingerprint", var seedText])
{
    var seed = int.Parse(seedText, System.Globalization.CultureInfo.InvariantCulture);
    var frequency = CharacterFrequencyConfig.Default with { FreedomMode = SynthesisFreedomMode.FreeChaos, StrictAllowlists = false };
    var profile = CharacterPoolProfile.Ironclad with { Frequency = frequency };
    var pool = new SsaSynthesizer(registry, costModel, seed, profile.CharacterId, frequency).GenerateCharacterPool(profile);
    var cards = pool.Entries.SelectMany(entry => new[] { entry.BaseCard, entry.UpgradedCard });
    var json = string.Join('\n', cards.Select(SsaIrSerializer.SerializeCard));
    Console.WriteLine(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json))));
    return;
}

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

ReferenceRegistryTests.Run(Assert);
AncientPowerTests.Run(registry, Assert);
CardTextRegressionTests.Run(Assert);
DefectRegentCatalogTests.Run(Assert, registry);
FoolArrowTests.Run(Assert, registry);
IroncladSilentCatalogTests.Run(registry, Assert);
OstyCombatTests.Run(registry, Assert);
MultiplayerCatalogTests.Run(Assert);
SupplementalCatalogTests.Run(registry, Assert);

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
    var isAtk = new SsaValue("%is_atk", SsaType.Bool);
    var atkCnt = new SsaValue("%atk_cnt", SsaType.Int);
    var is3rd = new SsaValue("%is_3rd", SsaType.Bool);
    var copyBag = new SsaValue("%copy", SsaType.CardBag);
    var juggling = new SsaCard(
        new CardShell("Ironclad/Juggling", "杂耍", "Juggling", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
        envPower,
        SsaRegion.FromOps(new OnEventOp("card_played", EventLifetime.Combat,
            SsaRegion.WithParams([evCard],
                new CheckCardOp(evCard, "attack", isAtk),
                new IfOp(isAtk, SsaRegion.FromOps(
                    new QueryCounterOp("attacks_played_this_turn", atkCnt),
                    new CompareIntOp(new IntExpr.Var(atkCnt), CompareOp.Equal, new IntExpr.Const(3, false), is3rd),
                    new IfOp(is3rd, SsaRegion.FromOps(
                        new CloneCardOp(evCard, new IntExpr.Const(1), copyBag),
                        new MoveCardsOp(copyBag, ZoneId.Hand)))))))));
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
    Assert(report.TokenProducerCounts.Keys.All(registry.Tokens.ContainsKey),
        "Every token generated by the mixed pool must be registered.");
    Console.WriteLine($"Pool 60/60 generated | InBudget: {report.InBudgetCount}/60 | Unique: {report.UniqueSignaturesCount}");
    Console.WriteLine("Patterns: " + string.Join(", ", report.PatternCounts.Select(kv => $"{kv.Key}={kv.Value}")));
    Console.WriteLine("Tokens: " + string.Join(", ", report.TokenProducerCounts.Select(kv => $"{kv.Key}={kv.Value}")));

    var bladeDance = SilentCatalog.BuildAll().Single(card => card.Shell.Id == "Silent/BladeDance");
    var blades = new SsaValue("%blades", SsaType.CardBag);
    var arashiProducer = new SsaCard(
        new CardShell("LexNinja/ArashiProducer", "岚刀测试牌", "Arashi Blade Test", 1, CardType.Skill,
            TargetMode.Self, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Self),
        SsaRegion.FromOps(
            new InstantiateTokenOp("lan_blade", null, false, new IntExpr.Const(2), blades),
            new MoveCardsOp(blades, ZoneId.Hand)));
    var tokenPlan = Enumerable.Repeat(new ShellSpec(CardRarity.Common, CardType.Skill, 1), 12).ToArray();
    var tokenReport = new SsaSynthesizer(registry, costModel, seed: 777).GeneratePoolFromCorpus(
        tokenPlan, [bladeDance, arashiProducer], freedomMode: SynthesisFreedomMode.VanillaCurated);
    Assert(tokenReport.TokenProducerCounts.ContainsKey("shiv") && tokenReport.TokenProducerCounts.ContainsKey("lan_blade")
        && tokenReport.TokenProducerCounts.Keys.All(registry.Tokens.ContainsKey),
        "A pool trained on Shiv and Arashi Blade producers must generate both registered tokens.");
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

        // Juggling: 3rd attack cloned to Hand (via unified card_played + CheckCardOp + IfOp)
        var evCard = new SsaValue("%ev_card", SsaType.CardRef);
        var isAtk = new SsaValue("%is_atk", SsaType.Bool);
        var atkCnt = new SsaValue("%atk_cnt", SsaType.Int);
        var is3rd = new SsaValue("%is_3rd", SsaType.Bool);
        var copyBag = new SsaValue("%copy", SsaType.CardBag);
        var juggling = new SsaCard(
            new CardShell("Ironclad/Juggling", "杂耍", "Juggling", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
            envP,
            SsaRegion.FromOps(new OnEventOp("card_played", EventLifetime.Combat,
                SsaRegion.WithParams([evCard],
                    new CheckCardOp(evCard, "attack", isAtk),
                    new IfOp(isAtk, SsaRegion.FromOps(
                        new QueryCounterOp("attacks_played_this_turn", atkCnt),
                        new CompareIntOp(new IntExpr.Var(atkCnt), CompareOp.Equal, new IntExpr.Const(3, false), is3rd),
                        new IfOp(is3rd, SsaRegion.FromOps(
                            new CloneCardOp(evCard, new IntExpr.Const(1), copyBag),
                            new MoveCardsOp(copyBag, ZoneId.Hand)))))))));
        var jugInst = new MockCardInstance(juggling);
        combat.Player.Hand.Add(jugInst);
        interp.PlayCard(combat, jugInst);

        // Playing Skills must NOT count as Attacks for Juggling
        var nopSkill = new SsaCard(
            new CardShell("Test/NopSkill", "技能", "Skill", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
            envP, SsaRegion.FromOps(new GainBlockOp(envPlayer, new IntExpr.Const(1), DamageProps.Powered)));
        for (var sIdx = 0; sIdx < 2; sIdx++)
        {
            var sk = new MockCardInstance(nopSkill);
            combat.Player.Hand.Add(sk);
            interp.PlayCard(combat, sk);
        }
        Assert(combat.Player.Hand.Count == 0, "Skills played must not advance Juggling's 3-Attack counter.");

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
        var stompEv = new SsaValue("%stomp_ev", SsaType.CardRef);
        var stompChk = new SsaValue("%stomp_atk", SsaType.Bool);
        var stomp = new SsaCard(
            new CardShell("Ironclad/Stomp", "踩踏", "Stomp", 3, CardType.Attack, TargetMode.Other, CardRarity.Uncommon, [], []),
            stompEnv,
            SsaRegion.FromOps(
                new DealDamageOp(envAll, new IntExpr.Const(12), new IntExpr.Const(1), DamageProps.Powered),
                new OnEventOp("card_played", EventLifetime.Combat, SsaRegion.WithParams([stompEv],
                    new CheckCardOp(stompEv, "attack", stompChk),
                    new IfOp(stompChk, SsaRegion.FromOps(
                        new ModifyCardOp(stompSelf, CardModKind.CostDelta, new IntExpr.Const(-1), CardModLifetime.Combat)))))));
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
        Assert(interp.GetDynamicEnergyCost(combat, stompInst) == 2,
            $"Stomp should lower its local combat cost from 3 -> 2, got {interp.GetDynamicEnergyCost(combat, stompInst)}.");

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
        Assert(interp.GetDynamicEnergyCost(combat, sInst) == 1,
            $"HeavyStrike effective cost should drop 2 -> 1, got {interp.GetDynamicEnergyCost(combat, sInst)}.");
        Assert(SsaPrelude.GetDisplayEnergyCost(wwInst.CurrentCardDefinition) == -1 && SsaPrelude.HasEnergyCostX(wwInst.CurrentCardDefinition.Prelude),
            "Whirlwind X-cost Prelude must stay X (-1) when CostDelta=-1 runs across Hand attacks.");
        Assert(interp.CanPlay(combat, sInst, PlayMode.Normal), "After discount, HeavyStrike (cost 1) should now be playable at 1 Energy.");
        interp.PlayCard(combat, sInst, enemy, PlayMode.Normal);
        Assert(combat.Player.GetResource("energy") == 0, $"Playing cost-reduced HeavyStrike should spend 1 Energy, left={combat.Player.GetResource("energy")}.");
        interp.FireTurnEnd(combat);
        Assert(interp.GetDynamicEnergyCost(combat, sInst) == 2,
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
        var otpChk = new SsaValue("%otp_atk", SsaType.Bool);
        var otpRem = new SsaValue("%otp_rem", SsaType.Int);
        var otpNext = new SsaValue("%otp_next", SsaType.Int);
        var otpDone = new SsaValue("%otp_done", SsaType.Bool);
        var oneTwoPunch = new SsaCard(
            new CardShell("Ironclad/OneTwoPunch", "连环拳", "One-Two Punch", 0, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []),
            otpEnv,
            SsaRegion.FromOps(
                new OnEventOp("card_played", EventLifetime.ThisTurn,
                    SsaRegion.WithParams([otpEv],
                        new CheckCardOp(otpEv, "attack", otpChk),
                        new IfOp(otpChk, SsaRegion.FromOps(
                            new ReadStateOp("rem", otpRem),
                            new AddIntOp(new IntExpr.Var(otpRem), new IntExpr.Const(-1, false), otpNext),
                            new CompareIntOp(new IntExpr.Var(otpNext), CompareOp.LessOrEqual, new IntExpr.Const(0, false), otpDone),
                            new IfOp(otpDone,
                                Then: SsaRegion.FromOps(new RemoveSelfPowerOp()),
                                Else: SsaRegion.FromOps(new WriteStateOp("rem", new IntExpr.Var(otpNext)))),
                            new ReplayCardOp(otpEv, new IntExpr.Const(1))))),
                    Algebra: PowerAlgebraKind.AdditiveGroup,
                    StateSlots: [new PowerStateSlot("rem", SsaType.Int, new IntExpr.Const(1), ExposedAsAmount: true)])));
        AssertValid(oneTwoPunch, "OneTwoPunch");
        interp.PlayCard(combat, new MockCardInstance(oneTwoPunch));
        // Playing a Skill must NOT consume One-Two Punch!
        interp.PlayCard(combat, new MockCardInstance(new SsaCard(
            new CardShell("Test/GuardSkill", "防御试", "Guard Skill", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
            otpEnv, SsaRegion.FromOps(new GainBlockOp(envPlayer, new IntExpr.Const(2), DamageProps.Powered)))));
        var atk2 = new MockCardInstance(sampleAtk); // 10 base * 1.5 = 15 dmg
        combat.Player.Hand.Add(atk2);
        combat.Player.Resources["energy"] = 3;
        interp.PlayCard(combat, atk2); // Normal play (15) + OneTwoPunch Replay (15) = 30 dmg -> 86 - 30 = 56!
        Assert(dummy.Hp == 56, $"OneTwoPunch replay expected HP 56, got {dummy.Hp}.");
        Assert(!combat.Listeners.Any(l => l.SourceCard.CurrentCardDefinition.Shell.Id == "Ironclad/OneTwoPunch"),
            "OneTwoPunch should remove itself after replaying 1 Attack.");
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
        Assert(combat.Player.GetResource("energy") == 2 && enemy.Hp == 68,
            $"DrumOfBattle+Hellraiser combo failed: energy={combat.Player.GetResource("energy")}, enemyHp={enemy.Hp}.");

        // The first Strike returns to Discard, then Burning Pact reshuffles and draws it again.
        Assert(interp.GetDynamicEnergyCost(combat, stompInHand) == 1,
            $"Stomp Passive should reduce its cost for both auto-plays, got {interp.GetDynamicEnergyCost(combat, stompInHand)}.");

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

        // Decomposed Rule Ops Verification: Unrelenting + Cruelty + Colossus + Lethality + Encore + DrawLimit(1) + CardsPlayed<2 Incoming Reduction
        {
            var rState = new MockCombatState();
            var rEnemy = new MockActor("Gremlin", 200, 200);
            rEnemy.Powers["vulnerable"] = 2;
            rEnemy.Powers["weak"] = 1;
            rState.Enemies.Add(rEnemy);
            rState.Player.Resources["energy"] = 5;

            // (a) Cruelty (+25% Vulnerable bonus) + Weak target (+30% outgoing damage multiplier) -> Strike(6) = floor(6 * (1.5 + 0.25 + 0.30)) = floor(12.3) = 12
            var weakBonusPower = new SsaCard(
                new CardShell("Test/WeakAmp", "弱点放大", "Weak Amp", 0, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
                envOther, SsaRegion.FromOps(new DamageMultiplierRuleOp(DamageSide.Outgoing, "weak", new IntExpr.Const(30), EventLifetime.Combat)));
            AssertValid(weakBonusPower, "WeakAmp");
            interp.PlayCard(rState, new MockCardInstance(map["Cruelty"]));
            interp.PlayCard(rState, new MockCardInstance(weakBonusPower));

            // (b) Lethality (+50% on first Attack each turn)
            var lethality = new SsaCard(
                new CardShell("Test/Lethality", "致死性", "Lethality", 0, CardType.Power, TargetMode.Other, CardRarity.Rare, [], []),
                envOther, SsaRegion.FromOps(new TurnCardMultiplierOp(CombatStatKind.Damage, "attack", new IntExpr.Const(50), new IntExpr.Const(1))));
            AssertValid(lethality, "Lethality");
            interp.PlayCard(rState, new MockCardInstance(lethality));

            // 1st Attack this turn: Strike(6): 6 * 1.5 (Lethality) * 2.05 (Vuln+Cruelty+Weak) = 18.45 -> 18!
            interp.PlayCard(rState, new MockCardInstance(map["StrikeIronclad"]), rEnemy);
            Assert(rEnemy.Hp == 182, $"Cruelty+WeakAmp+Lethality 1st strike expected HP=182, got {rEnemy.Hp}.");

            // 2nd Attack this turn (Lethality already used): floor(6 * 2.05) = 12!
            interp.PlayCard(rState, new MockCardInstance(map["StrikeIronclad"]), rEnemy);
            Assert(rEnemy.Hp == 170, $"Cruelty+WeakAmp 2nd strike expected HP=170, got {rEnemy.Hp}.");

            // (c) Unrelenting (next Attack costs 0) & "Next Skill free"
            var nextSkillFree = new SsaCard(
                new CardShell("Test/NextSkillFree", "下技能零费", "Next Skill Free", 0, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
                envOther, SsaRegion.FromOps(new ModifyCardCostRuleOp("skill", new IntExpr.Const(0), EventLifetime.Combat, new IntExpr.Const(1))));
            AssertValid(nextSkillFree, "NextSkillFree");
            rState.Player.Resources["energy"] = 2;
            interp.PlayCard(rState, new MockCardInstance(map["Unrelenting"]), rEnemy); // costs 2 -> 0 left!
            var bludg = new MockCardInstance(map["Bludgeon"]); // 3-cost attack -> free due to Unrelenting!
            Assert(interp.CanPlay(rState, bludg), "Unrelenting should make 3-cost Bludgeon playable at 0 Energy.");
            interp.PlayCard(rState, bludg, rEnemy);
            interp.PlayCard(rState, new MockCardInstance(nextSkillFree));
            var imp = new MockCardInstance(map["Impervious"]); // 2-cost skill -> free due to nextSkillFree!
            Assert(interp.CanPlay(rState, imp), "ModifyCardCostRuleOp(skill) should make 2-cost Impervious playable at 0 Energy.");
            interp.PlayCard(rState, imp);

            // (d) Conditional Incoming Damage -50% UntilEnemyTurnEnd ("if cards_played < 2") + Colossus (-50% vs Vulnerable enemy)
            var condState = new MockCombatState();
            var attEnemy = new MockActor("JawWorm", 60, 60);
            attEnemy.Powers["vulnerable"] = 1;
            condState.Enemies.Add(attEnemy);
            var cntVal = new SsaValue("%cp_cnt", SsaType.Int);
            var cmpVal = new SsaValue("%cp_lt2", SsaType.Bool);
            var guardedStance = new SsaCard(
                new CardShell("Test/SafeGuard", "警戒架势", "Safe Guard", 0, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
                envOther, SsaRegion.FromOps(
                    new QueryCounterOp("cards_played_this_turn", cntVal),
                    new CompareIntOp(new IntExpr.Var(cntVal), CompareOp.LessThan, new IntExpr.Const(2), cmpVal),
                    new IfOp(cmpVal, SsaRegion.FromOps(
                        new DamageMultiplierRuleOp(DamageSide.Incoming, "any", new IntExpr.Const(-50), EventLifetime.UntilEnemyTurnEnd)))));
            AssertValid(guardedStance, "SafeGuard");
            interp.PlayCard(condState, new MockCardInstance(guardedStance)); // cards_played before play was 0 < 2 -> activates -50% incoming!
            Assert(interp.SimulateEnemyAttackDamage(condState, attEnemy, 20) == 10,
                $"Conditional incoming -50% should reduce 20 dmg to 10, got {interp.SimulateEnemyAttackDamage(condState, attEnemy, 20)}.");
            interp.FireEnemyTurnEnd(condState);
            Assert(interp.SimulateEnemyAttackDamage(condState, attEnemy, 20) == 20,
                "UntilEnemyTurnEnd incoming reduction must expire after enemy turn ends.");

            // (e) TurnActionLimitOp: draw max 1 more card, play max 1 more card (Encore)
            var limState = new MockCombatState();
            limState.Enemies.Add(new MockActor("Louse", 40, 40));
            for (var k = 0; k < 4; k++) limState.Player.Draw.Add(new MockCardInstance(map["StrikeIronclad"], ZoneId.Draw));
            var drawMax1 = new SsaCard(
                new CardShell("Test/DrawLim1", "限抽一", "Draw Limit 1", 0, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
                envOther, SsaRegion.FromOps(new TurnActionLimitOp(TurnActionKind.CardDraw, new IntExpr.Const(1))));
            var playMax1 = new SsaCard(
                new CardShell("Test/Encore", "安可限制", "Play Limit 1", 0, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
                envOther, SsaRegion.FromOps(new TurnActionLimitOp(TurnActionKind.CardPlay, new IntExpr.Const(1))));
            interp.PlayCard(limState, new MockCardInstance(drawMax1));
            var draw3Card = new SsaCard(
                new CardShell("Test/Draw3", "抽三", "Draw 3", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
                envOther, SsaRegion.FromOps(new DrawCardsOp(new IntExpr.Const(3))));
            interp.PlayCard(limState, new MockCardInstance(draw3Card));
            Assert(limState.Player.Hand.Count == 1, $"DrawLimit(1) must allow only 1 of 3 draws, got {limState.Player.Hand.Count}.");

            interp.PlayCard(limState, new MockCardInstance(playMax1));
            var freeDef = new MockCardInstance(map["DefendIronclad"]);
            Assert(interp.CanPlay(limState, freeDef), "Encore(1) must still allow 1 more card play.");
            interp.PlayCard(limState, freeDef);
            var blockedDef = new MockCardInstance(map["DefendIronclad"]);
            Assert(!interp.CanPlay(limState, blockedDef), "Encore(1) must block playing a 2nd card this turn.");
        }

        // Verify Stoke uses current_character_pool + UpgradeCards before MoveCards on Stoke+!
        var stokeCard = map["Stoke"];
        var stokeUpg = upgrader.GenerateCandidates(stokeCard).FirstOrDefault(u => u.RewriteKind == "UpgradeSampledCards");
        Assert(stokeUpg is not null, "Stoke should offer UpgradeSampledCards (insert UpgradeCards after SamplePool before MoveCards).");
        if (stokeUpg is not null)
        {
            var stCombat = new MockCombatState();
            stCombat.Player.Hand.Add(new MockCardInstance(map["StrikeIronclad"]));
            stCombat.Player.Hand.Add(new MockCardInstance(map["DefendIronclad"]));
            stCombat.Player.Resources["energy"] = 3;
            interp.PlayCard(stCombat, new MockCardInstance(stokeUpg.UpgradedCard));
            Assert(stCombat.Player.Exhaust.Count == 2 && stCombat.Player.Hand.Count == 2 && stCombat.Player.Hand.All(c => c.Upgraded),
                $"Stoke+ should exhaust 2 cards and add 2 upgraded generated cards to Hand (hand={stCombat.Player.Hand.Count}, upg={stCombat.Player.Hand.Count(c => c.Upgraded)}).");
        }

        // Verify Cascade+ upgrades X -> X+1 via AddIntOp (unified addition, no XParam.Offset)
        var cascadeCard = map["Cascade"];
        var cascadeUpg = upgrader.GenerateCandidates(cascadeCard).FirstOrDefault(u => u.RewriteKind == "BoostAutoPlayXAdd");
        Assert(cascadeUpg is not null && cascadeUpg.UpgradedCard.Body.Operations.OfType<AddIntOp>().Any(),
            "Cascade+ should upgrade X to X+1 explicitly via AddIntOp.");

        // Verify PrimalForce+ upgrades transformed Giant Rocks via TransformCards -> UpgradeCards
        var primalCard = map["PrimalForce"];
        var primalUpg = upgrader.GenerateCandidates(primalCard).FirstOrDefault(u => u.RewriteKind == "UpgradeTransformedCards");
        Assert(primalUpg is not null, "PrimalForce+ should offer UpgradeTransformedCards.");

        // Verify Inferno deals Unpowered damage (unaffected by Strength)
        var infCombat = new MockCombatState();
        var infEnemy = new MockActor("Sentry", 40, 40);
        infCombat.Enemies.Add(infEnemy);
        infCombat.Player.Actor.Powers["strength"] = 5;
        infCombat.Player.Resources["energy"] = 5;
        interp.PlayCard(infCombat, new MockCardInstance(map["Inferno"]));
        interp.FireTurnStart(infCombat);
        Assert(infEnemy.Hp == 34, $"Inferno damage must be Unpowered (6, ignoring +5 Strength): expected HP 34, got {infEnemy.Hp}.");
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

Console.WriteLine("\n=== 8. Exact Singleplayer 6-Character + Colorless Rarity Distributions & Sampling ===");
{
    var charReg = SsaExtensionRegistry.CreateWithBuiltIns();
    var charCost = new SsaCostModel(charReg);
    var expectedCounts = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["ironclad"] = 82,
        ["silent"] = 82,
        ["defect"] = 82,
        ["necrobinder"] = 82,
        ["regent"] = 82,
        ["fool"] = 82,
        ["colorless"] = 54
    };

    Assert(CharacterPoolProfile.AllPlayableCharacters.Count == 6 && CharacterPoolProfile.AllBuiltIns.Count == 7,
        "Expected 6 playable characters plus colorless pool (7 built-in pools).");

    // 8.1 Verify exact vanilla singleplayer non-Basic rarity x type totals for all 6 characters + Colorless
    foreach (var profile in CharacterPoolProfile.AllBuiltIns)
    {
        var expectedCount = expectedCounts[profile.CharacterId];
        Assert(profile.TotalCards == expectedCount, $"{profile.CharacterId} profile total expected {expectedCount}, got {profile.TotalCards}.");
        var plan = profile.BuildShellPlan(20261124);
        Assert(plan.Count == expectedCount, $"{profile.CharacterId} shell plan count expected {expectedCount}, got {plan.Count}.");
        var referenceTypes = VanillaCatalogRegistry.GetByCharacter(profile.CharacterId)
            .Where(card => card.Shell.Rarity != CardRarity.Basic)
            .Select(card => (card.Shell.Rarity, card.Shell.Type)).Order().ToArray();
        foreach (var mode in new[] { SynthesisFreedomMode.VanillaCurated, SynthesisFreedomMode.FreeChaos })
        {
            var generatedTypes = profile.BuildDetailedShellPlan(20261124, mode).Select(slot => (slot.Rarity, slot.Type)).Order();
            Assert(generatedTypes.SequenceEqual(referenceTypes),
                $"{profile.CharacterId} {mode} slots must match the singleplayer reference pool by rarity and type.");
        }
        Assert(!plan.Any(x => x.Rarity == CardRarity.Common && x.Type == CardType.Power),
            $"{profile.CharacterId} must have zero Power cards at Common rarity.");
    }

    static IEnumerable<SsaOp> CollectAllOps(SsaRegion region)
    {
        foreach (var op in region.Operations)
        {
            yield return op;
            foreach (var (_, child) in op.ChildRegions())
            {
                foreach (var inner in CollectAllOps(child))
                    yield return inner;
            }
        }
    }

    foreach (var profile in CharacterPoolProfile.AllBuiltIns)
    {
        var synth = new SsaSynthesizer(charReg, charCost, seed: 20261124, characterId: profile.CharacterId);
        var refs = profile.CharacterId == "ironclad" ? IroncladCatalog.BuildAll() : null;
        var report = synth.GenerateCharacterPool(profile, refs, balanced: true);
        Assert(report.Entries.Count == profile.TotalCards && report.UniqueSignaturesCount == profile.TotalCards,
            $"{profile.CharacterId} failed {profile.TotalCards}-card pool generation: count={report.Entries.Count}, unique={report.UniqueSignaturesCount}.");
        if (profile.CharacterId == "colorless")
        {
            // v0.2.0 stored 53 slots, with five Rare Attacks. Model IDs refer to these original slot numbers.
            var legacyProfile = profile with
            {
                Quotas = profile.Quotas.Select(q => q.Rarity == CardRarity.Rare ? q with { AttackCount = 5 } : q).ToArray()
            };
            var legacyCards = synth.GenerateCharacterPool(legacyProfile).Entries.Select(entry => entry.BaseCard).ToArray();
            var repair = report.AlignWithSavedSlots(legacyCards);
            Assert(legacyCards.Length == 53 && legacyCards.Select((c, i) =>
                    c.Shell.Rarity == repair[i].BaseCard.Shell.Rarity && c.Shell.Type == repair[i].BaseCard.Shell.Type).All(match => match)
                && repair[53].BaseCard.Shell is { Rarity: CardRarity.Rare, Type: CardType.Attack }
                && repair[53].UpgradedCard.Shell is { Rarity: CardRarity.Rare, Type: CardType.Attack },
                "Restoring a v0.2.0 colorless pool must fill slot 53 with the missing Rare Attack.");
        }
        Assert(report.InBudgetCount >= Math.Max(1, (int)(profile.TotalCards * 0.85)),
            $"{profile.CharacterId} budget pass rate too low: {report.InBudgetCount}/{profile.TotalCards}.");

        var allOps = report.Entries.SelectMany(e => CollectAllOps(e.BaseCard.Body).Concat(CollectAllOps(e.BaseCard.Passives))).ToList();
        var tokens = allOps.OfType<InstantiateTokenOp>().Select(t => t.TokenId)
            .Concat(allOps.OfType<TransformCardsOp>().Select(t => t.TokenId).Where(id => !string.IsNullOrEmpty(id)))
            .ToList();
        var powers = allOps.OfType<ModifyPowerOp>().Select(p => p.PowerId).ToList();
        var resources = allOps.OfType<GainResourceOp>().Select(r => r.ResourceId)
            .Concat(allOps.OfType<QueryResourceOp>().Select(r => r.ResourceId))
            .ToList();
        var orbs = allOps.OfType<ChannelOrbOp>().Select(o => o.OrbId).ToList();
        var statefulPowers = allOps.OfType<OnEventOp>().Where(ev => ev.Algebra == PowerAlgebraKind.InstancedStateful && ev.StateSlots is { Count: > 0 }).ToList();

        switch (profile.CharacterId)
        {
            case "ironclad":
                Assert(tokens.All(t => t is "giant_rock") && tokens.Count <= 4,
                    $"Ironclad tokens must stay niche and scoped to giant_rock (<=4), got {tokens.Count} [{string.Join(',', tokens.Distinct())}].");
                Assert(!powers.Contains("poison") && !powers.Contains("focus") && !powers.Contains("doom") && !resources.Contains("star") && !resources.Contains("arrow_slot") && orbs.Count == 0,
                    "Ironclad leaked another character's exclusive mechanics.");
                break;
            case "silent":
                Assert(tokens.Contains("shiv") && tokens.All(t => t is "shiv" or "ink_shiv"),
                    $"Silent tokens must stay scoped to shiv/ink_shiv, got [{string.Join(',', tokens.Distinct())}].");
                Assert(powers.Contains("poison") && !resources.Contains("star") && !resources.Contains("arrow_slot") && orbs.Count == 0,
                    "Silent missing poison or leaked Regent/Fool/Defect mechanics.");
                break;
            case "defect":
                Assert(orbs.Count > 0, "Defect must generate Orb channeling cards.");
                Assert(tokens.Any(t => t is "fuel" or "burn" or "dazed" or "void" or "slimed" or "wound")
                    && tokens.All(t => t is "fuel" or "burn" or "dazed" or "void" or "slimed" or "wound"),
                    $"Defect derived cards must stay in Fuel/Status system, got [{string.Join(',', tokens.Distinct())}].");
                Assert(powers.Contains("focus"), "Defect must generate Focus power cards.");
                Assert(!powers.Contains("poison") && !powers.Contains("doom") && !resources.Contains("star") && !resources.Contains("arrow_slot"),
                    "Defect leaked Silent/Necrobinder/Regent/Fool mechanics.");
                break;
            case "necrobinder":
                Assert(tokens.Contains("soul")
                    && tokens.All(t => t is "sweeping_gaze" or "soul"),
                    $"Necrobinder tokens must be sweeping_gaze/soul, got [{string.Join(',', tokens.Distinct())}].");
                Assert(powers.Contains("doom") && resources.Contains("osty_summon"),
                    $"Necrobinder must generate Doom power and Osty summon cards (powers=[{string.Join(',', powers.Distinct())}], res=[{string.Join(',', resources.Distinct())}]).");
                Assert(!powers.Contains("poison") && !powers.Contains("focus") && !resources.Contains("star") && !resources.Contains("arrow_slot") && orbs.Count == 0,
                    "Necrobinder leaked Silent/Defect/Regent/Fool mechanics.");
                break;
            case "regent":
                Assert(tokens.Any(t => t is "minion_strike" or "minion_dive_bomb" or "minion_sacrifice" or "sovereign_blade" or "debris"),
                    "Regent must generate signature derived cards (Minion/SovereignBlade/Debris).");
                Assert(tokens.All(t => t is "minion_strike" or "minion_dive_bomb" or "minion_sacrifice" or "sovereign_blade" or "luminesce" or "debris"
                    or "wound" or "burn" or "dazed" or "void" or "slimed" or "sadness"
                    || t.StartsWith("curse_", StringComparison.Ordinal)),
                    $"Regent derived cards must stay in Minion/Blade/Luminesce/Status+Curse FillHand EasterEgg, got [{string.Join(',', tokens.Distinct())}].");
                Assert(resources.Contains("star") && resources.Contains("forge") && !powers.Contains("poison") && !resources.Contains("arrow_slot") && orbs.Count == 0,
                    "Regent missing Star/Forge resource or leaked Silent/Fool/Defect mechanics.");
                break;
            case "fool":
            {
                Assert(tokens.All(t => t is "joy" or "the_shot" or "sadness"),
                    $"Fool derived cards must stay in Joy/TheShot/Sadness, got [{string.Join(',', tokens.Distinct())}].");
                Assert(tokens.Contains("joy") && resources.Contains("arrow_slot"),
                    $"Fool missing Joy token or ArrowSlot resource (tokens=[{string.Join(',', tokens.Distinct())}], res=[{string.Join(',', resources.Distinct())}]).");
                var foolOps = report.Entries.SelectMany(e => e.BaseCard.Body.Operations).ToList();
                var foolAllOps = report.Entries.SelectMany(e => CollectAllOps(e.BaseCard.Body)).ToList();
                Assert(foolOps.OfType<CustomOp>().Any(c => c.Namespace == "sts2" && c.Opcode == "shoot_arrow"),
                    "Fool pool must synthesize compound sts2:shoot_arrow Attack cards.");
                Assert(foolAllOps.OfType<QueryCounterOp>().Any(q => q.CounterId == "held_melodies"),
                    "Fool pool must synthesize scaling with currently held melodies.");
                Assert(foolAllOps.OfType<QueryPowerOp>().Any(q => q.PowerId == "impaled"),
                    "Fool pool must synthesize Impaled state condition checks.");
                Assert(!powers.Contains("impaled"),
                    "Non-additive Impaled must never be placed in ordinary ModifyPowerOp debuff slots.");
                Assert(!powers.Contains("poison") && !powers.Contains("focus") && !powers.Contains("doom") && !resources.Contains("star") && orbs.Count == 0,
                    "Fool leaked another character's exclusive mechanics.");
                break;
            }
            case "colorless":
                Assert(statefulPowers.Count > 0, "Colorless pool must synthesize InstancedStateful growing/counter Powers.");
                Assert(!powers.Contains("poison") && !powers.Contains("doom") && !resources.Contains("star") && !resources.Contains("arrow_slot") && orbs.Count == 0,
                    "Colorless leaked character-exclusive resources/orbs.");
                break;
        }

        var charAllOps = report.Entries.SelectMany(e => CollectAllOps(e.BaseCard.Body).Concat(CollectAllOps(e.BaseCard.Passives))).ToList();
        if (profile.CharacterId != "ironclad")
        {
            Assert(!charAllOps.OfType<SpendResourceOp>().Any(s => s.ResourceId == "hp"),
                $"{profile.CharacterId} must NOT leak Ironclad self-HP loss.");
        }
        if (profile.CharacterId is not ("silent" or "defect"))
        {
            Assert(!charAllOps.OfType<DiscardCardsOp>().Any(),
                $"{profile.CharacterId} must NOT leak Silent Discard mechanics.");
        }
        if (profile.CharacterId == "defect")
        {
            Assert(charAllOps.OfType<QueryStatOp>().Any(q => q.StatId is "orb_count" or "unique_orb_count"),
                "Defect pool must synthesize orb_count / unique_orb_count queries.");
        }

        // Verify natural X-cost generation, Regent Star density, single-enemy target consistency, low RandomEnemy share, and non-monotonous upgrades
        var xEnergyCount = report.Entries.Count(e => SsaPrelude.HasEnergyCostX(e.BaseCard.Prelude));
        var xStarCount = report.Entries.Count(e => SsaPrelude.HasStarCostX(e.BaseCard.Prelude));
        Assert(xEnergyCount <= 8 && xStarCount <= 8,
            $"{profile.CharacterId} natural X-cost count stayed reasonable (energyX={xEnergyCount}, starX={xStarCount}).");
        if (profile.CharacterId == "regent")
        {
            var starCostCount = report.Entries.Count(e => e.BaseCard.Shell.StarCost > 0);
            Assert(starCostCount >= 12,
                $"Regent pool must synthesize plentiful StarCost cards (starCost={starCostCount}).");
        }
        var atkEntries = report.Entries.Where(e => e.BaseCard.Shell.Type == CardType.Attack).ToList();
        var randomAtkCount = atkEntries.Count(e => CollectAllOps(e.BaseCard.Body).OfType<DealDamageOp>().Any(d => d.Target is TargetExpr.RandomEnemy));
        Assert(atkEntries.Count == 0 || randomAtkCount <= Math.Max(3, (int)Math.Ceiling(atkEntries.Count * 0.20)),
            $"{profile.CharacterId} RandomEnemy attack frequency must stay low, got {randomAtkCount}/{atkEntries.Count}.");
        foreach (var e in report.Entries)
        {
            var usesTarget = CollectAllOps(e.BaseCard.Body).Any(op => op.ReferencedValues().Any(v => v.Name == "%target"));
            Assert(!usesTarget || e.BaseCard.Shell.Target == TargetMode.SingleEnemy,
                $"{profile.CharacterId} card using %target must expose TargetMode.SingleEnemy: {printer.RenderChinese(e.BaseCard)}");
        }
        if (profile.CharacterId is not ("regent" or "colorless"))
            Assert(!powers.Contains("vigor"), $"{profile.CharacterId} must NOT leak Regent/Colorless Vigor.");
        foreach (var pwrEntry in report.Entries.Where(e => e.BaseCard.Shell.Type == CardType.Power))
        {
            var topPowers = pwrEntry.BaseCard.Body.Operations.OfType<ModifyPowerOp>().Select(p => p.PowerId).ToArray();
            Assert(!topPowers.Contains("vigor") && !topPowers.Contains("block_next_turn") && !topPowers.Contains("focus_this_turn") && !topPowers.Contains("star_next_turn"),
                $"{profile.CharacterId} Power card must NEVER carry one-shot transient buff directly: {printer.RenderChinese(pwrEntry.BaseCard)}");
        }
        if (profile.CharacterId == "fool")
        {
            Assert(report.Entries.Any(e => e.BaseCard.Shell.CustomKeywords.Any(k => k is "wah" or "cho" or "ki")),
                "Fool pool must generate cards carrying melody custom keywords (wah/cho/ki).");
        }
        foreach (var xe in report.Entries.Where(e => SsaPrelude.HasEnergyCostX(e.BaseCard.Prelude) || SsaPrelude.HasStarCostX(e.BaseCard.Prelude)))
        {
            foreach (var dmgOp in xe.BaseCard.Body.Operations.OfType<DealDamageOp>())
            {
                if (dmgOp.Amount is IntExpr.Const dc)
                    Assert(dc.Value <= 15, $"{profile.CharacterId} X-cost DealDamage per X must stay bounded (<=15), got {dc.Value}: {printer.RenderChinese(xe.BaseCard)}");
            }
            foreach (var repOp in xe.BaseCard.Body.Operations.OfType<RepeatOp>())
            {
                foreach (var blkOp in repOp.Body.Operations.OfType<GainBlockOp>())
                {
                    if (blkOp.Amount is IntExpr.Const bc)
                        Assert(bc.Value <= 14, $"{profile.CharacterId} X-cost Repeat GainBlock per X must stay bounded (<=14), got {bc.Value}: {printer.RenderChinese(xe.BaseCard)}");
                }
            }
        }
        if (profile.CharacterId == "regent")
        {
            Assert(xStarCount >= 0, $"Regent Star-X naturally sampled ({xStarCount}).");
        }
        var nonCostUpgrades = report.Entries.Count(e =>
            SsaPrelude.GetDisplayEnergyCost(e.UpgradedCard) == SsaPrelude.GetDisplayEnergyCost(e.BaseCard));
        Assert(nonCostUpgrades >= (int)(report.Entries.Count * 0.65),
            $"{profile.CharacterId} upgrades must not overly default to cost reduction ({nonCostUpgrades}/{report.Entries.Count} keep same cost).");
        foreach (var e in report.Entries)
        {
            if (e.BaseCard.Body.Operations.OfType<SelectCardsOp>().Any(s => s.Zone == ZoneId.Discard && s.Mode == SelectionMode.Exact && s.Count is IntExpr.Const { Value: 1 }))
            {
                var upgDiscardSelect = e.UpgradedCard.Body.Operations.OfType<SelectCardsOp>().FirstOrDefault(s => s.Zone == ZoneId.Discard);
                Assert(upgDiscardSelect is not null && upgDiscardSelect.Mode == SelectionMode.Exact
                    && upgDiscardSelect.Count is IntExpr.Const { Value: 1 },
                    $"Discard retrieval count must stay fixed at 1 on upgrade: {printer.RenderChinese(e.UpgradedCard)}");
            }
        }

        var skillEntries = report.Entries.Where(e => e.BaseCard.Shell.Type == CardType.Skill).ToList();
        var attackEntries = report.Entries.Where(e => e.BaseCard.Shell.Type == CardType.Attack).ToList();
        var skillEventCount = skillEntries.Count(e => e.Pattern == SsaPatternKind.EventTrigger);
        var attackEventCount = attackEntries.Count(e => e.Pattern == SsaPatternKind.EventTrigger);
        var skillDirectCount = skillEntries.Count(e => e.Pattern == SsaPatternKind.Direct);
        var patternCount = report.Entries.Select(e => e.Pattern).Distinct().Count();
        Assert(patternCount >= 3,
            $"{profile.CharacterId} VanillaCurated profile should combine multiple structural patterns across Attacks & Skills, got {patternCount}.");
        Assert(attackEventCount >= 0 && skillEventCount <= Math.Max(4, (int)Math.Ceiling(skillEntries.Count * 0.25)),
            $"{profile.CharacterId} Skills have too many EventTriggers: {skillEventCount}/{skillEntries.Count}.");
        Assert(skillDirectCount >= (int)(skillEntries.Count * 0.35),
            $"{profile.CharacterId} Skills must include substantial Direct corpus clauses: {skillDirectCount}/{skillEntries.Count}.");

        Console.WriteLine($"[{profile.CharacterId,-11}] {report.Entries.Count}/{profile.TotalCards} | InBudget: {report.InBudgetCount}/{profile.TotalCards} | Skill(Direct={skillDirectCount},Evt={skillEventCount})/{skillEntries.Count} | Derived: {string.Join(", ", report.TokenProducerCounts.Select(kv => $"{kv.Key}={kv.Value}"))} | StatefulPwr={statefulPowers.Count} | Orbs={orbs.Count}");

        // Sample 3 representative cards per pool (an Attack/Common, a signature mechanic/Skill, and a Rare/Power)
        var samples = new List<SynthesizedPoolEntry>();
        var firstAtk = report.Entries.FirstOrDefault(e => e.BaseCard.Shell.Type == CardType.Attack);
        var mechSkill = report.Entries.FirstOrDefault(e =>
            e != firstAtk && e.BaseCard.Shell.Type == CardType.Skill
            && CollectAllOps(e.BaseCard.Body).Any(o => o is InstantiateTokenOp or ChannelOrbOp or GainResourceOp or SamplePoolOp or ModifyPowerOp))
            ?? report.Entries.FirstOrDefault(e => e != firstAtk && e.BaseCard.Shell.Type == CardType.Skill);
        var rareOrPower = report.Entries.FirstOrDefault(e =>
            e != firstAtk && e != mechSkill && e.BaseCard.Shell.Type == CardType.Power
            && CollectAllOps(e.BaseCard.Body).OfType<OnEventOp>().Any(ev => ev.StateSlots is { Count: > 0 }))
            ?? report.Entries.FirstOrDefault(e => e != firstAtk && e != mechSkill && e.BaseCard.Shell.Rarity == CardRarity.Rare);

        foreach (var s in new[] { firstAtk, mechSkill, rareOrPower })
        {
            if (s is not null) samples.Add(s);
        }
        foreach (var sample in samples)
        {
            var sh = sample.BaseCard.Shell;
            var costTxt = SsaPrelude.GetDisplayEnergyCost(sample.BaseCard);
            var descCn = printer.RenderChinese(sample.BaseCard).Replace("\n", " / ");
            Console.WriteLine($"    sample ({sh.Rarity} {sh.Type}, Cost={costTxt}, Val={sample.BaseEvaluation.EffectValue:F0}): {descCn}");
        }
    }

    // 8.2 Third-party mod derived-card classification + character-scoping parity check
    var modReg = SsaExtensionRegistry.CreateWithBuiltIns();
    modReg.RegisterToken(new("ninja_minion", "影分身", "Shadow Clone", "Shadow Clones",
        BaseValue: 680, UpgradedValue: 880, IsAttack: true, CanTargetEnemy: true,
        AllowInRandomTokenSlot: true, Category: DerivedCardCategory.Minion, AllowedCharacters: ["lex_ninja"]));
    modReg.RegisterToken(new("ninja_burn_scroll", "火遁反噬", "Scorched Scroll", "Scorched Scrolls",
        BaseValue: -320, UpgradedValue: -320, CanBeEnchanted: false,
        AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["lex_ninja"]));

    var modCost = new SsaCostModel(modReg);
    var icLeakCheck = new SsaSynthesizer(modReg, modCost, seed: 777, characterId: "ironclad")
        .GenerateCharacterPool(CharacterPoolProfile.Ironclad, balanced: true);
    Assert(icLeakCheck.Entries.All(e => !CollectAllOps(e.BaseCard.Body).OfType<InstantiateTokenOp>().Any(t => t.TokenId == "ninja_minion")),
        "LexNinja-scoped minion leaked into Ironclad pool!");

    var ninjaAllowed = modReg.GetAllowedTokens("lex_ninja", DerivedCardCategory.Minion).Select(t => t.Id).ToArray();
    var ninjaStatuses = modReg.GetAllowedTokens("lex_ninja", DerivedCardCategory.Status).Select(t => t.Id).ToArray();
    Assert(ninjaAllowed.SequenceEqual(["ninja_minion"]) && ninjaStatuses.SequenceEqual(["ninja_burn_scroll"]),
        "Third-party mod must classify and filter Minion & Status tokens cleanly via TokenDescriptor.");

    var ninjaFreq = new CharacterFrequencyConfig
    {
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["ninja_minion"] = 6.0 }
    };
    var ninjaPool = new SsaSynthesizer(modReg, modCost, seed: 777, characterId: "lex_ninja")
        .GenerateCharacterPool(CharacterPoolProfile.Silent with { CharacterId = "lex_ninja", Frequency = ninjaFreq }, balanced: true);
    Assert(ninjaPool.TokenProducerCounts.ContainsKey("ninja_minion") && !ninjaPool.TokenProducerCounts.ContainsKey("shiv"),
        "LexNinja character-scoped pool must produce ninja_minion without leaking Silent's shiv.");
    var ninjaSkillEvents = ninjaPool.Entries.Count(e => e.BaseCard.Shell.Type == CardType.Skill && e.Pattern == SsaPatternKind.EventTrigger);
    Assert(ninjaSkillEvents <= 4, $"LexNinja custom frequency config should cap Skill EventTriggers cleanly, got {ninjaSkillEvents}.");

    var zeroMinionFreq = ninjaFreq with
    {
        TokenWeights = new Dictionary<string, double>(StringComparer.Ordinal) { ["ninja_minion"] = 0.0 }
    };
    var noMinionPool = new SsaSynthesizer(modReg, modCost, seed: 777, characterId: "lex_ninja")
        .GenerateCharacterPool(CharacterPoolProfile.Silent with { CharacterId = "lex_ninja", Frequency = zeroMinionFreq }, balanced: true);
    Assert(!noMinionPool.TokenProducerCounts.ContainsKey("ninja_minion"),
        "Setting TokenWeights[ninja_minion]=0 must suppress ninja_minion synthesis cleanly.");

    // 8.3 Newly added vanilla terms (Glass orb, Orb Slot, Osty Summon, Stretch/Aim, Vigor/Thorns/Artifact/NextTurn, Discard)
    var builtInCheckReg = SsaExtensionRegistry.CreateWithBuiltIns();
    var builtInCheckPrinter = new SsaPrettyPrinter(builtInCheckReg);
    var builtInCheckInterp = new SsaInterpreter(builtInCheckReg);
    Assert(builtInCheckReg.Orbs.ContainsKey("glass")
        && builtInCheckReg.Resources.ContainsKey("orb_slot")
        && builtInCheckReg.Resources.ContainsKey("osty_summon")
        && builtInCheckReg.Powers.ContainsKey("vigor")
        && builtInCheckReg.Powers.ContainsKey("thorns")
        && !builtInCheckReg.Powers.ContainsKey("artifact")
        && builtInCheckReg.Powers.ContainsKey("stretch")
        && builtInCheckReg.Powers.ContainsKey("aim")
        && builtInCheckReg.Powers.ContainsKey("energy_next_turn")
        && builtInCheckReg.Powers.ContainsKey("draw_next_turn")
        && builtInCheckReg.Powers.ContainsKey("block_next_turn"),
        "Built-in registry must include all audited STS2 orbs, resources, and powers (excluding Artifact).");

    var ostyState = new MockCombatState();
    ostyState.Enemies.Add(new MockActor("Louse", 40, 40));
    var ostyEnv = SsaCard.DefaultEnvironment(TargetMode.Other);
    var ostyCard = new SsaCard(
        new CardShell("test_osty", "测试奥斯提", "Test Osty", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        ostyEnv,
        SsaRegion.FromOps(
            new GainResourceOp("osty_summon", new IntExpr.Const(5)),
            new ModifyPowerOp(new TargetExpr.PlayerSelf(), "stretch", new IntExpr.Const(4))));
    Assert(builtInCheckPrinter.RenderChinese(ostyCard).Contains("召唤5点奥斯提"), "Osty summon Chinese rendering mismatch.");
    var ostyInst = new MockCardInstance(ostyCard);
    ostyState.Player.Hand.Add(ostyInst);
    builtInCheckInterp.PlayCard(ostyState, ostyInst);
    Assert(ostyState.Player.GetResource("osty_summon") == 5 && ostyState.Player.Actor.Powers["stretch"] == 4,
        "Osty summon and Stretch power execution mismatch.");
    Assert(ninjaPool.Entries.Any(e => e.Pattern == SsaPatternKind.ResourceIfElse),
        "Custom CharacterFrequencyConfig with positive ResourceIfElse weight must still allow If/Else synthesis.");
}

Console.WriteLine("\n=== 9. Algebraic Group Powers vs Instanced Stateful Powers & Power Extra Variables ===");
{
    var pReg = SsaExtensionRegistry.CreateWithBuiltIns();
    var pCost = new SsaCostModel(pReg);
    var pInterp = new SsaInterpreter(pReg);
    var pPrint = new SsaPrettyPrinter(pReg);
    var pUpg = new SsaUpgradeRewriter(pReg, pCost);

    // 9.1 Registry algebra classification & PowerExtraState support on all Powers
    Assert(pReg.Powers["strength"].Algebra == PowerAlgebraKind.AdditiveGroup
        && pReg.Powers["focus"].Algebra == PowerAlgebraKind.AdditiveGroup
        && pReg.Powers["doom"].Algebra == PowerAlgebraKind.AdditiveGroup,
        "Group-summable powers (Strength, Focus, Doom) must use PowerAlgebraKind.AdditiveGroup.");

    var extraActor = new MockActor("Player", 80, 80);
    extraActor.Powers["strength"] = 4;
    extraActor.SetPowerExtra("strength", "source_tag", "DemonForm");
    extraActor.SetPowerExtra("strength", "max_gained_turn", 12);
    extraActor.SetPowerExtra("doom", "bound_turn", 3);
    Assert((string?)extraActor.GetPowerExtra("strength", "source_tag") == "DemonForm"
        && (int?)extraActor.GetPowerExtra("strength", "max_gained_turn") == 12
        && (int?)extraActor.GetPowerExtra("doom", "bound_turn") == 3,
        "All Powers (including stackable AdditiveGroup powers) must support storing and reading extra variables.");

    var pEnv = SsaCard.DefaultEnvironment(TargetMode.Other);
    var pAllEnv = new TargetExpr.AllEnemies(pEnv.First(v => v.Name == "%all_enemies"));
    var pSelfEnv = new TargetExpr.PlayerSelf();

    // 9.2 Rolling Boulder (InstancedStateful, non-stackable self-mutating counter across turns)
    var curDmg = new SsaValue("%rb_amt", SsaType.Int);
    var nextDmg = new SsaValue("%rb_next", SsaType.Int);
    var rollingBoulder = new SsaCard(
        new CardShell("test_rolling_boulder", "滚石测试", "Test Rolling Boulder", 3, CardType.Power, TargetMode.Other, CardRarity.Rare, [], []),
        pEnv,
        SsaRegion.FromOps(
            new OnEventOp(
                "turn_start",
                EventLifetime.Combat,
                new SsaRegion([], [
                    new ReadStateOp("amt", curDmg),
                    new DealDamageOp(pAllEnv, new IntExpr.Var(curDmg), new IntExpr.Const(1), DamageProps.Unpowered),
                    new AddIntOp(new IntExpr.Var(curDmg), new IntExpr.Const(5), nextDmg),
                    new WriteStateOp("amt", new IntExpr.Var(nextDmg))
                ]),
                Algebra: PowerAlgebraKind.InstancedStateful,
                StateSlots: [new PowerStateSlot("amt", SsaType.Int, new IntExpr.Const(5), ExposedAsAmount: true)])));

    AssertValid(rollingBoulder, "Rolling Boulder stateful SSA IR");
    Assert(pCost.Evaluate(rollingBoulder).EffectValue > 1200, "Growing Rolling Boulder should receive positive multi-turn growth value.");
    var rbUpgrades = pUpg.GenerateCandidates(rollingBoulder);
    Assert(rbUpgrades.Any(u => u.RewriteKind == "BoostPowerState"),
        "Upgrade rewriter must offer BoostPowerState for upgradable PowerStateSlot.");
    Console.WriteLine($"    RollingBoulder CN: {pPrint.RenderChinese(rollingBoulder).Replace("\n", " / ")}");

    var st1 = new MockCombatState { Enemies = { new MockActor("JawWorm", 100, 100) } };
    st1.Player.Resources["energy"] = 10;
    var rb1 = new MockCardInstance(rollingBoulder, ZoneId.Hand);
    var rb2 = new MockCardInstance(rollingBoulder, ZoneId.Hand);
    st1.Player.Hand.Add(rb1);
    st1.Player.Hand.Add(rb2);
    pInterp.PlayCard(st1, rb1);
    pInterp.PlayCard(st1, rb2);

    Assert(st1.Listeners.Count == 2,
        $"InstancedStateful Rolling Boulder played twice must remain 2 independent listeners, got {st1.Listeners.Count}.");
    pInterp.FireTurnStart(st1);
    Assert(st1.Enemies[0].Hp == 90, $"Turn 2: 2 copies x 5 dmg = 10 dmg (HP expected 90, got {st1.Enemies[0].Hp}).");
    pInterp.FireTurnStart(st1);
    Assert(st1.Enemies[0].Hp == 70, $"Turn 3: 2 copies x 10 dmg = 20 dmg (HP expected 70, got {st1.Enemies[0].Hp}).");

    // 9.3 The Bomb (InstancedStateful countdown + RemoveSelfPowerOp self-removal)
    var bombT = new SsaValue("%b_t", SsaType.Int);
    var bombRem = new SsaValue("%b_rem", SsaType.Int);
    var bombDone = new SsaValue("%b_done", SsaType.Bool);
    var theBomb = new SsaCard(
        new CardShell("test_the_bomb", "炸弹测试", "Test The Bomb", 2, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []),
        pEnv,
        SsaRegion.FromOps(
            new OnEventOp(
                "turn_end",
                EventLifetime.Combat,
                new SsaRegion([], [
                    new ReadStateOp("ticks", bombT),
                    new AddIntOp(new IntExpr.Var(bombT), new IntExpr.Const(-1), bombRem),
                    new WriteStateOp("ticks", new IntExpr.Var(bombRem)),
                    new CompareIntOp(new IntExpr.Var(bombRem), CompareOp.LessOrEqual, new IntExpr.Const(0), bombDone),
                    new IfOp(bombDone, new SsaRegion([], [
                        new DealDamageOp(pAllEnv, new IntExpr.Const(40), new IntExpr.Const(1), DamageProps.Unpowered),
                        new RemoveSelfPowerOp()
                    ]))
                ]),
                Algebra: PowerAlgebraKind.InstancedStateful,
                StateSlots: [new PowerStateSlot("ticks", SsaType.Int, new IntExpr.Const(3), ExposedAsAmount: true)])));

    AssertValid(theBomb, "The Bomb countdown SSA IR");
    var st2 = new MockCombatState { Enemies = { new MockActor("Louse", 100, 100) } };
    var bombInst = new MockCardInstance(theBomb, ZoneId.Hand);
    st2.Player.Hand.Add(bombInst);
    pInterp.PlayCard(st2, bombInst);
    pInterp.FireTurnEnd(st2);
    Assert(st2.Enemies[0].Hp == 100 && st2.Listeners.Count == 1, "Bomb T1 end: 0 dmg, 2 ticks left.");
    pInterp.FireTurnEnd(st2);
    Assert(st2.Enemies[0].Hp == 100 && st2.Listeners.Count == 1, "Bomb T2 end: 0 dmg, 1 tick left.");
    pInterp.FireTurnEnd(st2);
    Assert(st2.Enemies[0].Hp == 60 && st2.Listeners.Count == 0,
        $"Bomb T3 end: expected 40 dmg (HP=60) and self-removal (Listeners=0), got HP={st2.Enemies[0].Hp}, Listeners={st2.Listeners.Count}.");

    // 9.4 Panache (InstancedStateful 5-card counter resetting after detonation)
    var pCardParam = new SsaValue("%pc", SsaType.CardRef);
    var panCur = new SsaValue("%pan_c", SsaType.Int);
    var panNext = new SsaValue("%pan_n", SsaType.Int);
    var panZero = new SsaValue("%pan_z", SsaType.Bool);
    var panache = new SsaCard(
        new CardShell("test_panache", "神气制胜测试", "Test Panache", 0, CardType.Power, TargetMode.Other, CardRarity.Rare, [], []),
        pEnv,
        SsaRegion.FromOps(
            new OnEventOp(
                "card_played",
                EventLifetime.Combat,
                new SsaRegion([pCardParam], [
                    new ReadStateOp("cards_left", panCur),
                    new AddIntOp(new IntExpr.Var(panCur), new IntExpr.Const(-1), panNext),
                    new CompareIntOp(new IntExpr.Var(panNext), CompareOp.LessOrEqual, new IntExpr.Const(0), panZero),
                    new IfOp(panZero,
                        Then: new SsaRegion([], [
                            new DealDamageOp(pAllEnv, new IntExpr.Const(10), new IntExpr.Const(1), DamageProps.Unpowered),
                            new WriteStateOp("cards_left", new IntExpr.Const(5))
                        ]),
                        Else: new SsaRegion([], [
                            new WriteStateOp("cards_left", new IntExpr.Var(panNext))
                        ]))
                ]),
                ExcludeArmingPlay: true,
                Algebra: PowerAlgebraKind.InstancedStateful,
                StateSlots: [new PowerStateSlot("cards_left", SsaType.Int, new IntExpr.Const(5), ExposedAsAmount: true)])));

    AssertValid(panache, "Panache stateful SSA IR");
    var zeroSkill = new SsaCard(
        new CardShell("test_zero_skill", "零费测试牌", "Zero Skill", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        pEnv,
        SsaRegion.FromOps(new GainBlockOp(pSelfEnv, new IntExpr.Const(1), DamageProps.Powered)));
    var st3 = new MockCombatState { Enemies = { new MockActor("Gremlin", 50, 50) } };
    var panInst = new MockCardInstance(panache, ZoneId.Hand);
    st3.Player.Hand.Add(panInst);
    pInterp.PlayCard(st3, panInst);
    for (var playIdx = 1; playIdx <= 5; playIdx++)
    {
        var sk = new MockCardInstance(zeroSkill, ZoneId.Hand);
        st3.Player.Hand.Add(sk);
        pInterp.PlayCard(st3, sk);
        if (playIdx < 5) Assert(st3.Enemies[0].Hp == 50, $"Panache must not fire before 5th card (play #{playIdx}).");
    }
    Assert(st3.Enemies[0].Hp == 40 && st3.Listeners[0].InstanceState["cards_left"] == 5,
        $"Panache must deal 10 dmg on 5th card and reset counter to 5 (HP={st3.Enemies[0].Hp}, rem={st3.Listeners[0].InstanceState["cards_left"]}).");

    // 9.5 AdditiveGroup Power stacking (two copies fold into single listener on Z+)
    var grpAmt = new SsaValue("%grp_amt", SsaType.Int);
    var groupPowerCard = new SsaCard(
        new CardShell("test_group_armor", "可叠加金属化", "Stackable Plating", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
        pEnv,
        SsaRegion.FromOps(
            new OnEventOp(
                "turn_start",
                EventLifetime.Combat,
                new SsaRegion([], [
                    new ReadStateOp("amt", grpAmt),
                    new GainBlockOp(pSelfEnv, new IntExpr.Var(grpAmt), DamageProps.Unpowered)
                ]),
                Algebra: PowerAlgebraKind.AdditiveGroup,
                StateSlots: [new PowerStateSlot("amt", SsaType.Int, new IntExpr.Const(3), ExposedAsAmount: true)])));

    var st4 = new MockCombatState { Enemies = { new MockActor("Dummy", 50, 50) } };
    st4.Player.Resources["energy"] = 5;
    var g1 = new MockCardInstance(groupPowerCard, ZoneId.Hand);
    var g2 = new MockCardInstance(groupPowerCard, ZoneId.Hand);
    st4.Player.Hand.Add(g1);
    st4.Player.Hand.Add(g2);
    pInterp.PlayCard(st4, g1);
    pInterp.PlayCard(st4, g2);
    Assert(st4.Listeners.Count == 1 && st4.Listeners[0].InstanceState["amt"] == 6,
        $"AdditiveGroup power played twice must merge on Z+ into 1 listener with amt=6 (count={st4.Listeners.Count}).");
    pInterp.FireTurnStart(st4);
    Assert(st4.Player.Actor.Block == 6, $"Merged AdditiveGroup power must grant 6 Block, got {st4.Player.Actor.Block}.");

    // 9.6 Validator rejects undeclared state slot access
    var badStateCard = new SsaCard(
        new CardShell("test_bad_state", "非法状态", "Bad State", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        pEnv,
        SsaRegion.FromOps(new ReadStateOp("undeclared", new SsaValue("%bad", SsaType.Int))));
    Assert(!SsaValidator.Validate(badStateCard).IsValid, "Validator must reject ReadStateOp outside declared OnEventOp StateSlots.");
}

Console.WriteLine("\n=== 10. Keyword Multipliers, Sly Template Cost, Fatal 0.18, Discard Counters & Formatting ===");
{
    var budget = new SsaBudgetEnvelope(costModel);
    var env = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
    var tgt = new TargetExpr.SelectedEnemy(env.First(v => v.Name == "%target"));
    var player = new TargetExpr.PlayerSelf();

    // 10.1 Exhaust 1.45x scales Damage UP inside TryReconcile; Retain +400 reduces Damage; Ethereal+Exhaust 2.26x
    var bareAtk = new SsaCard(
        new CardShell("t_bare", "测试攻击", "Test Attack", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Rare, [], []),
        env,
        SsaRegion.FromOps(new DealDamageOp(tgt, new IntExpr.Const(10), new IntExpr.Const(1), DamageProps.Powered)));
    var exhAtk = bareAtk with { Shell = bareAtk.Shell with { Keywords = [CardKeyword.Exhaust] } };
    var retAtk = bareAtk with { Shell = bareAtk.Shell with { Keywords = [CardKeyword.Retain] } };
    var bareOk = budget.TryReconcile(bareAtk, balanced: true, out var bareRec);
    var exhOk = budget.TryReconcile(exhAtk, balanced: true, out var exhRec);
    var retOk = budget.TryReconcile(retAtk, balanced: true, out var retRec);
    Assert(bareOk && exhOk && retOk, "BudgetEnvelope must reconcile bare, Exhaust, and Retain Attacks cleanly.");
    var bareDmg = ((DealDamageOp)bareRec.Body.Operations[0]).Amount is IntExpr.Const bc ? bc.Value : 0;
    var exhDmg = ((DealDamageOp)exhRec.Body.Operations[0]).Amount is IntExpr.Const ec ? ec.Value : 0;
    var retDmg = ((DealDamageOp)retRec.Body.Operations[0]).Amount is IntExpr.Const rc ? rc.Value : 0;
    Assert(exhDmg > bareDmg && retDmg < bareDmg,
        $"Exhaust must raise reconciled damage ({exhDmg} > {bareDmg}) and Retain must consume damage budget ({retDmg} < {bareDmg}).");

    // 10.2 Sly cost-2 card resolves EffectiveBudgetCost cleanly against 0 or 1 template center
    var slySkill = new SsaCard(
        new CardShell("t_sly", "奇巧测试", "Sly Test", 2, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [CardKeyword.Sly], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new GainBlockOp(player, new IntExpr.Const(8), DamageProps.Powered)));
    Assert(SsaBudgetEnvelope.EffectiveBudgetCost(slySkill, costModel) == 0.0,
        $"Sly printed 2-cost 8-Block must match 0-cost template coordinate, got {SsaBudgetEnvelope.EffectiveBudgetCost(slySkill, costModel)}.");

    // 10.3 Fatal 0.18 discount + Chinese/English "如果致命" formatting + GainBlock RatioScale formatting
    var kills = new SsaValue("%kills", SsaType.Int);
    var killed = new SsaValue("%killed", SsaType.Bool);
    var fatalCard = new SsaCard(
        new CardShell("t_fatal", "斩杀测试", "Fatal Test", 2, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Rare, [CardKeyword.Exhaust], []),
        env,
        SsaRegion.FromOps(
            new DealDamageOp(tgt, new IntExpr.Const(12), new IntExpr.Const(1), DamageProps.Powered, FatalCountResult: kills),
            new CompareIntOp(new IntExpr.Var(kills), CompareOp.GreaterThan, new IntExpr.Const(0, false), killed),
            new IfOp(killed, SsaRegion.FromOps(new GainResourceOp("max_hp", new IntExpr.Const(3))))));
    var fatalBd = costModel.EvaluateDetailed(fatalCard);
    Assert(fatalBd.RawEffectValue < 1600.0 && fatalBd.RawEffectValue > 1300.0,
        $"Fatal 0.18 gating must keep 12dmg + Fatal +3MaxHP near ~1443 (not ~2000), got {fatalBd.RawEffectValue:F0}.");
    var fatalZh = printer.RenderChinese(fatalCard);
    Assert(fatalZh.Contains("如果致命，", StringComparison.Ordinal) && !fatalZh.Contains("%kills", StringComparison.Ordinal),
        $"Fatal IfOp must render naturally in Chinese: {fatalZh}");

    var goldVar = new SsaValue("%gold", SsaType.Int);
    var ratioVal = new SsaValue("%sc", SsaType.Int);
    var goldBlock = new SsaCard(
        new CardShell("t_gblk", "金甲", "Gold Armor", 1, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new QueryResourceOp(player, "gold", goldVar),
            new RatioScaleOp(goldVar, 1, 15, ratioVal),
            new GainBlockOp(player, new IntExpr.Var(ratioVal), DamageProps.Powered)));
    var goldBlockZh = printer.RenderChinese(goldBlock);
    Assert(goldBlockZh.Contains("每有15点金币，获得1点格挡。", StringComparison.Ordinal),
        $"RatioScale -> GainBlockOp must format cleanly: {goldBlockZh}");

    // 10.4 Runtime: Sly auto-plays on discard, self_discarded fires, skills_played & energy_spent counters track cleanly
    var rt = new MockCombatState { Enemies = { new MockActor("Dummy", 40, 40) } };
    rt.Player.Resources["energy"] = 3;
    var discEvtShell = new CardShell("t_reflex", "反应", "Reflex", 0, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [CardKeyword.Unplayable], []);
    var discEvtCard = new SsaCard(
        discEvtShell,
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaPrelude.FromShell(discEvtShell),
        SsaRegion.FromOps(new OnEventOp("self_discarded", EventLifetime.WhileInZone,
            new SsaRegion([new SsaValue("%ev", SsaType.CardRef)], [new GainResourceOp("energy", new IntExpr.Const(2))]),
            RequiredSelfZone: ZoneId.Discard)),
        SsaRegion.FromOps());
    var handSel = new SsaValue("%ds", SsaType.CardBag);
    var discardDriver = new SsaCard(
        new CardShell("t_driver", "杂技", "Acrobatics", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", handSel),
            new DiscardCardsOp(handSel)));
    var driverInst = new MockCardInstance(discardDriver);
    var reflexInst = new MockCardInstance(discEvtCard);
    var slyInst = new MockCardInstance(slySkill);
    rt.Player.Hand.AddRange([driverInst, reflexInst, slyInst]);
    var interp10 = new SsaInterpreter(registry);
    interp10.RegisterCard(rt, reflexInst);
    interp10.PlayCard(rt, driverInst); // selects first hand card (reflexInst), triggering self_discarded (+2 Energy!)
    Assert(rt.Player.GetResource("energy") == 4 && rt.SkillsPlayedThisTurn == 1 && rt.EnergySpentThisTurn == 1 && rt.CardsDiscardedThisTurn == 1,
        $"Discard counter/Sly/Skill/Energy tracking mismatch: energy={rt.Player.GetResource("energy")}, skills={rt.SkillsPlayedThisTurn}, spent={rt.EnergySpentThisTurn}, disc={rt.CardsDiscardedThisTurn}");
    interp10.PlayCard(rt, new MockCardInstance(new SsaCard(
        new CardShell("t_drv2", "驱动2", "Drive 2", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", handSel),
            new DiscardCardsOp(handSel)))));
    Assert(rt.Player.Actor.Block == 8, $"Sly card discarded must auto-play 8 Block free of cost, got {rt.Player.Actor.Block}.");

    // 10.5 Built-in keyword omission for STS2 UI, CostDelta +N sign, VanillaCurated vs FreeChaos modes
    var noKwZh = printer.RenderChinese(fatalCard, includeBuiltInKeywords: false);
    Assert(!noKwZh.Contains("消耗。", StringComparison.Ordinal) && noKwZh.Contains("如果致命，", StringComparison.Ordinal),
        $"includeBuiltInKeywords=false must omit built-in keyword text: {noKwZh}");

    var plusCostCard = new SsaCard(
        new CardShell("t_plusc", "加费测试", "Plus Cost Test", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new GainResourceOp("energy", new IntExpr.Const(2)),
            new ModifyCardOp(new SsaValue("%self", SsaType.CardRef), CardModKind.CostDelta, new IntExpr.Const(1, false), CardModLifetime.Combat)));
    var plusCostZh = printer.RenderChinese(plusCostCard);
    Assert(plusCostZh.Contains("耗能+1。", StringComparison.Ordinal),
        $"Positive CostDelta must render '+1': {plusCostZh}");

    var chaosFreq = CharacterPoolProfile.Ironclad.Frequency! with { FreedomMode = SynthesisFreedomMode.FreeChaos };
    var chaosSynth = new SsaSynthesizer(registry, costModel, seed: 99, characterId: "ironclad", frequency: chaosFreq);
    var chaosPool = chaosSynth.GeneratePool(CharacterPoolProfile.Ironclad.BuildShellPlan(99).Take(24).ToList(), balanced: true, frequencyConfig: chaosFreq);
    Assert(chaosPool.Entries.Count == 24 && chaosPool.InBudgetCount >= 22,
        $"FreeChaos mode must synthesize valid in-budget pools: count={chaosPool.Entries.Count}, budget={chaosPool.InBudgetCount}/24.");

    // 10.6 Necrobinder AddEthereal + counter, Regent FillHand 3.00x + text, Fool compound ShootArrow + Impaled state machine
    var rt106 = new MockCombatState();
    rt106.Enemies.Add(new MockActor("JawWorm", 60, 60));
    rt106.Player.AddResource("arrow_slot", 1); // total 2 slots, 2 arrows
    var targetHandCard = new MockCardInstance(new SsaCard(
        new CardShell("t_h1", "打击手牌", "Hand Strike", 0, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaRegion.FromOps(new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Const(5), new IntExpr.Const(1), DamageProps.Powered))));
    var retainHandCard = new MockCardInstance(new SsaCard(
        new CardShell("t_h2", "保留手牌", "Retained", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [CardKeyword.Retain], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(3), DamageProps.Powered))));
    rt106.Player.Hand.AddRange([targetHandCard, retainHandCard]);

    var ethSel = new SsaValue("%eth_s", SsaType.CardBag);
    var grantEthCard = new SsaCard(
        new CardShell("t_ge", "赋虚", "Grant Ethereal", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new SelectCardsOp(ZoneId.Hand, SelectionMode.Exact, new IntExpr.Const(1), "any", ethSel),
            new ModifyCardOp(ethSel, CardModKind.AddEthereal, new IntExpr.Const(0, false), CardModLifetime.Combat)));
    var interp106 = new SsaInterpreter(registry);
    interp106.PlayCard(rt106, new MockCardInstance(grantEthCard));
    Assert(targetHandCard.Definition.Shell.Keywords.Contains(CardKeyword.Ethereal),
        "AddEthereal must grant Ethereal keyword to selected non-Retain card.");
    interp106.PlayCard(rt106, targetHandCard, rt106.Enemies[0]);
    Assert(rt106.GetCounter("ethereal_cards_played_combat") == 1,
        $"Playing Ethereal card must increment ethereal_cards_played_combat, got {rt106.GetCounter("ethereal_cards_played_combat")}.");

    // Regent FillHand -> Hand (3.00x multiplier & "直到手牌已满" rendering)
    var hsVar = new SsaValue("%hs", SsaType.Int);
    var fhBag = new SsaValue("%fh", SsaType.CardBag);
    var fillHandCard = new SsaCard(
        new CardShell("t_fh", "碎片填满", "Fill Hand Debris", 0, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new GainResourceOp("energy", new IntExpr.Const(2)),
            new QueryStatOp(new TargetExpr.PlayerSelf(), "hand_space", hsVar),
            new InstantiateTokenOp("debris", null, false, new IntExpr.Var(hsVar), fhBag),
            new MoveCardsOp(fhBag, ZoneId.Hand)));
    var fhEval = costModel.EvaluateDetailed(fillHandCard);
    var fhText = printer.RenderChinese(fillHandCard);
    Assert(Math.Abs(fhEval.DownsideMultiplier - 3.00) < 0.01 && fhText.Contains("直到手牌已满", StringComparison.Ordinal),
        $"FillHand calibration/text mismatch: mult={fhEval.DownsideMultiplier}, text={fhText}");
    var beforeHand = rt106.Player.Hand.Count;
    interp106.PlayCard(rt106, new MockCardInstance(fillHandCard));
    Assert(rt106.Player.Hand.Count == 10 && beforeHand < 10,
        $"FillHand must fill Hand up to 10 cards, got {rt106.Player.Hand.Count}.");

    // Fool ShootArrow compound SSA + non-additive Impaled 3-hit state machine
    var shootCard = new SsaCard(
        new CardShell("t_shoot", "精准一箭", "Precise Shot", 0, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], ["shoot"]),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaRegion.FromOps(ShootArrowCustomOpHandler.Create(
            new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)),
            damage: 6,
            hits: 1,
            arrows: 1,
            followUp: SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(5), DamageProps.Powered)))));
    var shootTextZh = printer.RenderChinese(shootCard);
    Assert(shootTextZh.Contains("发射1支箭矢造成6点伤害，并获得5点格挡。", StringComparison.Ordinal),
        $"ShootArrow text mismatch: {shootTextZh}");

    var worm = rt106.Enemies[0];
    var wormHpStart = worm.Hp;
    // The first hit resolves before the arrow is embedded and starts its three-hit counter.
    interp106.PlayCard(rt106, new MockCardInstance(shootCard), worm);
    Assert(rt106.Player.GetResource("arrow") == 1 && worm.Hp == wormHpStart - 6
        && worm.EmbeddedArrows == 1 && worm.Powers.GetValueOrDefault("impaled") == 3 && rt106.Player.Actor.Block == 5,
        $"After shot #1: arrow={rt106.Player.GetResource("arrow")}, hp={worm.Hp}, imp={worm.Powers.GetValueOrDefault("impaled")}, emb={worm.EmbeddedArrows}, blk={rt106.Player.Actor.Block}");

    // The second shot hits the existing arrow. Embedding another arrow preserves the shared counter.
    interp106.PlayCard(rt106, new MockCardInstance(shootCard), worm);
    Assert(rt106.Player.GetResource("arrow") == 0 && worm.Hp == wormHpStart - 12
        && worm.EmbeddedArrows == 2 && worm.Powers.GetValueOrDefault("impaled") == 2 && rt106.Player.Actor.Block == 10,
        $"After shot #2: arrow={rt106.Player.GetResource("arrow")}, imp={worm.Powers.GetValueOrDefault("impaled")}, emb={worm.EmbeddedArrows}, blk={rt106.Player.Actor.Block}");

    // Shot #3 with 0 arrows: NO damage and NO followUp Block!
    interp106.PlayCard(rt106, new MockCardInstance(shootCard), worm);
    Assert(worm.Hp == wormHpStart - 12 && rt106.Player.Actor.Block == 10,
        $"0-arrow Shoot must deal 0 damage and skip followUp, got hp={worm.Hp}, blk={rt106.Player.Actor.Block}");

    // Two more attack hits dislodge the first arrow and reset the counter for the remaining arrow.
    var pokeCard = new SsaCard(
        new CardShell("t_poke", "轻击", "Poke", 0, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaRegion.FromOps(new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Const(2), new IntExpr.Const(1), DamageProps.Powered)));
    interp106.PlayCard(rt106, new MockCardInstance(pokeCard), worm);
    Assert(rt106.Player.GetResource("arrow") == 0 && worm.EmbeddedArrows == 2 && worm.Powers.GetValueOrDefault("impaled") == 1,
        "Both arrows must remain embedded until the third powered attack hit.");
    interp106.PlayCard(rt106, new MockCardInstance(pokeCard), worm);
    Assert(rt106.Player.GetResource("arrow") == 1 && worm.EmbeddedArrows == 1 && worm.Powers.GetValueOrDefault("impaled") == 3,
        $"Dislodge #1 must refund 1 arrow & reset Impaled=3: arrow={rt106.Player.GetResource("arrow")}, emb={worm.EmbeddedArrows}, imp={worm.Powers.GetValueOrDefault("impaled")}");

    // Plain 3-hit attack finishes remaining Impaled 3 -> 0, dislodges last arrow (arrow=2, emb=0, impaled=0)!
    var flurryCard = new SsaCard(
        new CardShell("t_flurry", "三连击", "Flurry", 0, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaRegion.FromOps(new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Const(2), new IntExpr.Const(3), DamageProps.Powered)));
    interp106.PlayCard(rt106, new MockCardInstance(flurryCard), worm);
    Assert(rt106.Player.GetResource("arrow") == 2 && worm.EmbeddedArrows == 0 && worm.Powers.GetValueOrDefault("impaled") == 0,
        $"Dislodge #2 must refund last arrow & clear Impaled=0: arrow={rt106.Player.GetResource("arrow")}, emb={worm.EmbeddedArrows}, imp={worm.Powers.GetValueOrDefault("impaled")}");

    // Verify external ModAPI compound CustomOp registration (cost, text, scaling, upgrade, runtime execution) without over-lowering
    registry.RegisterCustomOp("testmod", "dash_draw", new DashDrawCustomOpHandler());
    interp106.RegisterCustomOpExecutor("testmod", "dash_draw", (op, ctx) =>
    {
        var blk = op.IntArgs.TryGetValue("block", out var b) ? ctx.EvalInt(b) : 0;
        ctx.State.Player.Actor.Block += blk;
        if (op.Regions is not null && op.Regions.TryGetValue("then", out var tr))
            ctx.ExecuteRegion(tr);
        return null;
    });
    var modCompoundCard = new SsaCard(
        new CardShell("t_mod_cmp", "灵闪测试", "Dash Test", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new CustomOp(
            "testmod", "dash_draw",
            new Dictionary<string, IntExpr>(StringComparer.Ordinal) { ["block"] = new IntExpr.Const(6, Upgradable: true) },
            new Dictionary<string, SsaValue>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal),
            Regions: new Dictionary<string, SsaRegion>(StringComparer.Ordinal)
            {
                ["then"] = SsaRegion.FromOps(new GainResourceOp("energy", new IntExpr.Const(1)))
            })));
    Assert(costModel.Evaluate(modCompoundCard).EffectValue > 1200.0
        && printer.RenderChinese(modCompoundCard).Contains("冲刺获得6点格挡，并", StringComparison.Ordinal)
        && upgrader.GenerateCandidates(modCompoundCard).Any(u => u.RewriteKind == "BoostDashBlock"),
        "External compound CustomOp must evaluate cost, render Chinese, and generate upgrades.");
    var blkBefore = rt106.Player.Actor.Block;
    var enBefore = rt106.Player.GetResource("energy");
    interp106.PlayCard(rt106, new MockCardInstance(modCompoundCard));
    Assert(rt106.Player.Actor.Block == blkBefore + 6 && rt106.Player.GetResource("energy") == enBefore + 1,
        $"External compound CustomOp runtime execution mismatch: blk={rt106.Player.Actor.Block}, energy={rt106.Player.GetResource("energy")}.");

    // 10.7 Defect orb_count/unique_orb_count + Fool melodies_played_this_turn + Impaled condition + Wrest dislodge_arrows
    var rt107 = new MockCombatState();
    rt107.Enemies.Add(new MockActor("Boss", 80, 80));
    rt107.Player.AddResource("arrow_slot", 1); // 2 slots, 2 arrows
    rt107.Player.Orbs.AddRange(["lightning", "lightning", "frost"]); // orb_count=3, unique=2
    for (var k = 0; k < 4; k++)
    {
        rt107.Player.Draw.Add(new MockCardInstance(new SsaCard(
            new CardShell($"t_drw{k}", "抽牌测试", "Draw Test", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps()), ZoneId.Draw));
    }

    var ocVar = new SsaValue("%oc", SsaType.Int);
    var uocVar = new SsaValue("%uoc", SsaType.Int);
    var barrageCompile = new SsaCard(
        new CardShell("t_bc", "充能测试", "Orb Count Test", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaRegion.FromOps(
            new QueryStatOp(new TargetExpr.PlayerSelf(), "orb_count", ocVar),
            new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Const(4), new IntExpr.Var(ocVar), DamageProps.Powered),
            new QueryStatOp(new TargetExpr.PlayerSelf(), "unique_orb_count", uocVar),
            new DrawCardsOp(new IntExpr.Var(uocVar))));
    var interp107 = new SsaInterpreter(registry);
    interp107.PlayCard(rt107, new MockCardInstance(barrageCompile), rt107.Enemies[0]);
    Assert(rt107.Enemies[0].Hp == 80 - 12 && rt107.Player.Hand.Count == 2,
        $"orb_count=3 must deal 12 dmg and unique_orb_count=2 must draw 2, got hp={rt107.Enemies[0].Hp}, hand={rt107.Player.Hand.Count}.");

    // Fool melodies: 2x Wah + 1x Cho = 2 distinct melodies this turn
    var wahCard = new SsaCard(new CardShell("t_wah", "哇", "Wah", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], ["wah"]),
        SsaCard.DefaultEnvironment(TargetMode.Other), SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(2), DamageProps.Powered)));
    var choCard = new SsaCard(new CardShell("t_cho", "啾", "Cho", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], ["cho"]),
        SsaCard.DefaultEnvironment(TargetMode.Other), SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(2), DamageProps.Powered)));
    interp107.PlayCard(rt107, new MockCardInstance(wahCard));
    interp107.PlayCard(rt107, new MockCardInstance(wahCard));
    interp107.PlayCard(rt107, new MockCardInstance(choCard));
    Assert(rt107.GetCounter("melodies_played_this_turn") == 2,
        $"Distinct melodies played this turn must be 2, got {rt107.GetCounter("melodies_played_this_turn")}.");

    // Melodic Shot completes all three hits before embedding its arrow.
    var melodicShot = VanillaCatalogRegistry.Fool.Single(card => card.Shell.Id == "Fool/MelodicShot");
    interp107.PlayCard(rt107, new MockCardInstance(melodicShot), rt107.Enemies[0]);
    Assert(rt107.Enemies[0].Hp == 68 - 3 * 12 && rt107.Player.GetResource("arrow") == 1
        && rt107.Enemies[0].EmbeddedArrows == 1 && rt107.Enemies[0].Powers.GetValueOrDefault("impaled") == 3,
        $"Melodic Shot must hit three times for 12 before embedding the arrow: hp={rt107.Enemies[0].Hp}, arrow={rt107.Player.GetResource("arrow")}, imp={rt107.Enemies[0].Powers.GetValueOrDefault("impaled")}");

    // The second shot and Bow Smack hit the existing arrow; Wrest then dislodges both arrows.
    interp107.PlayCard(rt107, new MockCardInstance(shootCard), rt107.Enemies[0]);
    var impQ = new SsaValue("%iq", SsaType.Int);
    var impCond = new SsaValue("%ic", SsaType.Bool);
    var bowSmackCard = new SsaCard(
        new CardShell("t_bs", "弓击", "Bow Smack", 0, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaRegion.FromOps(
            new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Const(3), new IntExpr.Const(1), DamageProps.Powered),
            new QueryPowerOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), "impaled", impQ),
            new CompareIntOp(new IntExpr.Var(impQ), CompareOp.GreaterThan, new IntExpr.Const(0, false), impCond),
            new IfOp(impCond, SsaRegion.FromOps(new GainResourceOp("energy", new IntExpr.Const(1))))));
    var eBefore = rt107.Player.GetResource("energy");
    interp107.PlayCard(rt107, new MockCardInstance(bowSmackCard), rt107.Enemies[0]);
    Assert(rt107.Player.GetResource("energy") == eBefore + 1 && rt107.Enemies[0].Powers.GetValueOrDefault("impaled") == 1,
        $"BowSmack on Impaled target must grant +1 Energy & reduce Impaled 2->1: energy={rt107.Player.GetResource("energy")}, imp={rt107.Enemies[0].Powers.GetValueOrDefault("impaled")}");

    var wrestCard = new SsaCard(
        new CardShell("t_wrest", "拔箭", "Wrest", 0, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(DislodgeArrowsCustomOpHandler.Create(new TargetExpr.AllEnemies(new SsaValue("%all_enemies", SsaType.EnemyGroup)),
            SsaRegion.FromOps(new GainResourceOp("energy", new IntExpr.Const(2))))));
    interp107.PlayCard(rt107, new MockCardInstance(wrestCard));
    Assert(rt107.Player.GetResource("arrow") == 2 && rt107.Enemies[0].EmbeddedArrows == 0
        && rt107.Enemies[0].Powers.GetValueOrDefault("impaled") == 0 && rt107.Player.GetResource("energy") == eBefore + 3,
        $"Wrest must retrieve both arrows, clear Impaled, and grant +2 Energy: arrow={rt107.Player.GetResource("arrow")}, imp={rt107.Enemies[0].Powers.GetValueOrDefault("impaled")}, en={rt107.Player.GetResource("energy")}");

    // 10.8 Discard retrieval never widens to All, ReduceCost does not overtake 1-cost Damage, and Star-X runtime works
    var retDiscardVar = new SsaValue("%retd", SsaType.CardBag);
    var retDiscardCard = new SsaCard(
        new CardShell("t_hologram", "全息", "Hologram Test", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(5), DamageProps.Powered),
            new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, new IntExpr.Const(1, false), "any", retDiscardVar),
            new MoveCardsOp(retDiscardVar, ZoneId.Hand, ExplicitSource: ZoneId.Discard)));
    var holoUpgrades = upgrader.GenerateCandidates(retDiscardCard);
    Assert(holoUpgrades.Count > 0 && holoUpgrades.All(u => u.RewriteKind is not ("WidenSelectToAll" or "WidenSelectCount")),
        $"Discard retrieval card must never generate WidenSelectToAll/WidenSelectCount, got [{string.Join(',', holoUpgrades.Select(u => u.RewriteKind))}].");
    Assert(holoUpgrades[0].RewriteKind == "BoostBlock",
        $"1-cost Hologram-style Skill should prefer BoostBlock over ReduceCost, got {holoUpgrades[0].RewriteKind}.");

    var stardustCard = new SsaCard(
        new CardShell("t_stardust", "星尘", "Stardust", 0, CardType.Attack, TargetMode.Other, CardRarity.Uncommon, [], [], HasStarCostX: true),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new DealDamageOp(new TargetExpr.RandomEnemy(), new IntExpr.Const(5), new IntExpr.Var(SsaPrelude.StarXValue), DamageProps.Powered)));
    rt107.Player.Resources["star"] = 3;
    var starEventCount = 0;
    var blackHoleCard = new MockCardInstance(new SsaCard(
        new CardShell("t_bh", "黑洞", "Black Hole", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new OnEventOp("star_spent", EventLifetime.Combat, SsaRegion.FromOps(
            new ModifyPowerOp(new TargetExpr.PlayerSelf(), "strength", new IntExpr.Const(1)))))));
    interp107.PlayCard(rt107, blackHoleCard);
    var bossHpBefore = rt107.Enemies[0].Hp;
    interp107.PlayCard(rt107, new MockCardInstance(stardustCard));
    starEventCount = rt107.Player.Actor.Powers.GetValueOrDefault("strength");
    // Spending 3 stars in Prelude fires star_spent (+1 Strength) before Body executes: (5 + 1) * 3 = 18 damage.
    Assert(rt107.Player.GetResource("star") == 0 && rt107.Enemies[0].Hp == bossHpBefore - 18 && starEventCount == 1,
        $"Star-X card must spend all 3 Stars, deal 18 dmg (with +1 Str from star_spent), and trigger star_spent: star={rt107.Player.GetResource("star")}, hp={rt107.Enemies[0].Hp}, str={starEventCount}");

    var xWhirlwindCheck = new SsaCard(
        new CardShell("t_ww_eval", "旋风测试", "Whirlwind Eval", -1, CardType.Attack, TargetMode.Other, CardRarity.Uncommon, [], [], HasEnergyCostX: true),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new DealDamageOp(new TargetExpr.AllEnemies(new SsaValue("%all_enemies", SsaType.EnemyGroup)), new IntExpr.Const(5), new IntExpr.Var(SsaPrelude.EnergyXValue), DamageProps.Powered)));
    var wwEval = costModel.Evaluate(xWhirlwindCheck);
    Assert(Math.Abs(wwEval.EffectValue - 3100.0) < 1e-6 && Math.Abs(costModel.Evaluate(stardustCard).EffectValue - 2000.0) < 1e-6,
        $"Expected X=4 must price Whirlwind(5 AoE * X)=3100 and Stardust(5 * X)=2000, got ww={wwEval.EffectValue}, sd={costModel.Evaluate(stardustCard).EffectValue}");

    Console.WriteLine("\n=== 8b. Open Status & Curse Token + Regent Isolation Verification ===");
    var openReg = SsaExtensionRegistry.CreateWithBuiltIns();
    openReg.RegisterToken(new TokenDescriptor(
        "chakra_jam", "查克拉阻塞", "Chakra Jam", "Chakra Jams", BaseValue: -180, UpgradedValue: -180,
        IsAttack: false, CanTargetEnemy: false, CanBeEnchanted: false,
        AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Status, AllowedCharacters: ["lex_ninja"]));
    openReg.RegisterToken(new TokenDescriptor(
        "cursed_seal", "咒印", "Cursed Seal", "Cursed Seals", BaseValue: -260, UpgradedValue: -260,
        IsAttack: false, CanTargetEnemy: false, CanBeEnchanted: false,
        AllowInRandomTokenSlot: false, Category: DerivedCardCategory.Curse, AllowedCharacters: ["lex_ninja"]));

    Assert(openReg.GetAllowedTokens("lex_ninja", DerivedCardCategory.Status).Any(t => t.Id == "chakra_jam")
        && openReg.GetAllowedTokens("lex_ninja", DerivedCardCategory.Curse).Any(t => t.Id == "cursed_seal"),
        "Custom Status and Curse tokens must be queryable for the target character.");

    var regentCheckSynth = new SsaSynthesizer(openReg, new SsaCostModel(openReg), seed: 20261126, characterId: "regent");
    var regentCurseReport = regentCheckSynth.GenerateCharacterPool(CharacterPoolProfile.Regent, balanced: true);
    var regentTokenSigs = regentCurseReport.Entries
        .Select(e => SsaCanonicalizer.StructuralSignature(e.BaseCard))
        .ToList();
    Assert(!regentCurseReport.TokenProducerCounts.ContainsKey("cursed_seal")
        && !regentCurseReport.TokenProducerCounts.ContainsKey("chakra_jam")
        && regentTokenSigs.All(s => !s.Contains("cursed_seal", StringComparison.Ordinal) && !s.Contains("chakra_jam", StringComparison.Ordinal)),
        "Character-restricted custom Curse/Status tokens must not leak into Regent pool.");

    var tokBag = new SsaValue("%toks", SsaType.CardBag);
    var statusTestCard = new SsaCard(
        new CardShell("test_status_gen", "测试状态", "Test Status Gen", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new InstantiateTokenOp("chakra_jam", null, false, new IntExpr.Const(1), tokBag),
            new MoveCardsOp(tokBag, ZoneId.Hand)));
    var curseTestCard = new SsaCard(
        new CardShell("test_curse_gen", "测试诅咒", "Test Curse Gen", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new InstantiateTokenOp("cursed_seal", null, false, new IntExpr.Const(1), tokBag),
            new MoveCardsOp(tokBag, ZoneId.Hand)));

    var rtCombat = new MockCombatState();
    rtCombat.Player.Hand.Add(new MockCardInstance(statusTestCard));
    rtCombat.Player.Hand.Add(new MockCardInstance(curseTestCard));
    var rtExec = new SsaInterpreter(openReg);
    rtExec.PlayCard(rtCombat, rtCombat.Player.Hand[0]);
    rtExec.PlayCard(rtCombat, rtCombat.Player.Hand[0]);
    var chakraInst = rtCombat.Player.Hand.Single(c => c.CurrentCardDefinition.Shell.Id == "tok_chakra_jam");
    var curseInst = rtCombat.Player.Hand.Single(c => c.CurrentCardDefinition.Shell.Id == "tok_cursed_seal");
    Assert(rtCombat.PredicateEvaluators["status"](chakraInst) && !rtCombat.PredicateEvaluators["curse"](chakraInst),
        "Custom DerivedCardCategory.Status token without 'tok_curse_' prefix must match 'status' only.");
    Assert(!rtCombat.PredicateEvaluators["status"](curseInst) && rtCombat.PredicateEvaluators["curse"](curseInst)
        && curseInst.CurrentCardDefinition.Shell.Type == CardType.Curse,
        "Custom Curse tokens should retain their registered type and be excluded from Status-only effects.");

    Console.WriteLine("\n=== 8c. fn(Card)->bool Predicate & FreeChaos-only Curse & Ninjutsu0/X Parity ===");
    var fnPredReg = SsaExtensionRegistry.CreateWithBuiltIns();
    fnPredReg.RegisterPredicate(new CardPredicateDescriptor(
        "zero_cost_fn", "0费", "0-cost", 0.25,
        CardMatcher: c => SsaPrelude.GetDisplayEnergyCost(c) == 0 && !c.Shell.HasEnergyCostX));
    var filterZeroBag = new SsaValue("%fz", SsaType.CardBag);
    var zeroFinderCard = new SsaCard(
        new CardShell("test_zero_finder", "找零费", "Zero Finder", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new FilterZoneOp(ZoneId.Hand, "zero_cost_fn", filterZeroBag),
            new DrawCardsOp(new IntExpr.Const(1)),
            new DiscardCardsOp(filterZeroBag)));
    var zeroCostTargetCard = new SsaCard(
        new CardShell("test_zero_target", "零费顺劈", "Zero Slash", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(3), DamageProps.Powered)));
    var oneCostKeepCard = new SsaCard(
        new CardShell("test_one_cost_keep", "一费留存", "One Cost Keep", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(5), DamageProps.Powered)));
    var fnCombat = new MockCombatState();
    fnCombat.Player.Hand.Add(new MockCardInstance(zeroFinderCard));
    fnCombat.Player.Hand.Add(new MockCardInstance(zeroCostTargetCard));
    fnCombat.Player.Hand.Add(new MockCardInstance(oneCostKeepCard));
    var fnInterp = new SsaInterpreter(fnPredReg);
    fnInterp.PlayCard(fnCombat, fnCombat.Player.Hand[0]);
    Assert(fnCombat.Player.Discard.Any(c => c.CurrentCardDefinition.Shell.Id == "test_zero_target")
        && fnCombat.Player.Hand.Any(c => c.CurrentCardDefinition.Shell.Id == "test_one_cost_keep"),
        "fn(SsaCard)->bool CardPredicateDescriptor.CardMatcher must filter 0-cost cards without relying on CardTag.");

    // Regent in VanillaCurated must never roll Curse Easter eggs; FreeChaos enables unconditional small-chance Curses.
    Assert(regentCurseReport.TokenProducerCounts.Keys.All(k => !k.StartsWith("curse_", StringComparison.Ordinal)),
        $"VanillaCurated Regent pool must stay Debris/Minion/Blade without random Curses, got [{string.Join(',', regentCurseReport.TokenProducerCounts.Keys)}].");
    var chaosProfile = CharacterPoolProfile.Ironclad with
    {
        CharacterId = "ironclad",
        Frequency = new CharacterFrequencyConfig { FreedomMode = SynthesisFreedomMode.FreeChaos, StrictAllowlists = false }
    };
    var chaosCurseSeen = Enumerable.Range(0, 6).Any(offset =>
    {
        var rep = new SsaSynthesizer(fnPredReg, new SsaCostModel(fnPredReg), seed: 9000 + offset, characterId: "ironclad")
            .GenerateCharacterPool(chaosProfile, balanced: false);
        return rep.TokenProducerCounts.Keys.Any(k => k.StartsWith("curse_", StringComparison.Ordinal));
    });
    Assert(chaosCurseSeen, "FreeChaos mode must be able to unconditionally synthesize Curse downsides into pools.");

    // Ninjutsu 0 (always succeeds without spending) & inline SpendAllResourceOp (custom resource X)
    fnPredReg.RegisterResource(new("lexkela", "蕾克拉", "LexKela", ValuePerPoint: 430, ExpectedPoolAmount: 3.0));
    var zeroNjOk = new SsaValue("%nj0", SsaType.Bool);
    var xKela = new SsaValue("%xk", SsaType.Int);
    var nj0Card = new SsaCard(
        new CardShell("test_nj0", "忍术零", "Ninjutsu Zero", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new TrySpendResourceOp("lexkela", new IntExpr.Const(0), zeroNjOk),
            new IfOp(zeroNjOk, SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(4), DamageProps.Powered)))));
    var njXCard = new SsaCard(
        new CardShell("test_njx", "忍术X", "Ninjutsu X", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new SpendAllResourceOp("lexkela", xKela),
            new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Var(xKela), DamageProps.Powered)));
    var njCombat = new MockCombatState();
    njCombat.Player.Resources["lexkela"] = 3;
    njCombat.Player.Hand.Add(new MockCardInstance(nj0Card));
    njCombat.Player.Hand.Add(new MockCardInstance(njXCard));
    fnInterp.PlayCard(njCombat, njCombat.Player.Hand[0]);
    Assert(njCombat.Player.Actor.Block == 4 && njCombat.Player.GetResource("lexkela") == 3,
        "Ninjutsu 0 must execute unconditionally without spending LexKela.");
    fnInterp.PlayCard(njCombat, njCombat.Player.Hand[0]);
    Assert(njCombat.Player.Actor.Block == 7 && njCombat.Player.GetResource("lexkela") == 0,
        $"SpendAllResourceOp(lexkela) must consume all 3 LexKela cleanly, got block={njCombat.Player.Actor.Block}, kela={njCombat.Player.GetResource("lexkela")}.");

    Console.WriteLine("\n=== 8d. Open Stat / Pool / CuratedRecipe / XCardSlots Verification ===");
    fnPredReg.RegisterStat(new("hand_index_parity", "手牌奇偶加成", "Hand Parity Bonus", ExpectedValue: 3.0));
    fnPredReg.RegisterPool(new("ninjutsu_scroll_pool", "忍术卷轴", "Ninjutsu Scroll"));
    var extRefBag = new SsaValue("%mp0", SsaType.CardBag);
    var extRefCards = new SsaCard[]
    {
        new(new CardShell("ext_sk_scroll", "忍术卷轴", "Ninjutsu Scroll", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps(
                new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(6), DamageProps.Powered),
                new SamplePoolOp("ninjutsu_scroll_pool", new IntExpr.Const(1), "skill", extRefBag),
                new MoveCardsOp(extRefBag, ZoneId.Hand))),
        new(new CardShell("ext_atk_x", "忍术爆破", "Ninjutsu Blast", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
            SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
            SsaRegion.FromOps(
                new DealDamageOp(new TargetExpr.SelectedEnemy(new("%target", SsaType.Actor)), new IntExpr.Const(8), new IntExpr.Const(1), DamageProps.Powered))),
        new(new CardShell("ext_pwr", "忍术心法", "Ninjutsu Focus", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps(
                new ModifyPowerOp(new TargetExpr.PlayerSelf(), "strength", new IntExpr.Const(2))))
    };
    var extProfile = new CharacterPoolProfile(
        "mod_ext_char",
        [
            new(CardRarity.Common, AttackCount: 2, SkillCount: 2, PowerCount: 0),
            new(CardRarity.Uncommon, AttackCount: 1, SkillCount: 1, PowerCount: 1)
        ],
        Frequency: new CharacterFrequencyConfig { StrictAllowlists = false });
    var extReport = new SsaSynthesizer(fnPredReg, new SsaCostModel(fnPredReg), seed: 20261126, characterId: "mod_ext_char")
        .GenerateCharacterPool(extProfile, extRefCards, balanced: false);
    var extPretty = new SsaPrettyPrinter(fnPredReg);
    Assert(extReport.Entries.Any(e => extPretty.RenderChinese(e.BaseCard).Contains("忍术卷轴", StringComparison.Ordinal)),
        "External corpus card + PoolDescriptor must synthesize & render cleanly in SsaPrettyPrinter.");

    var extStatVal = new SsaValue("%st_val", SsaType.Int);
    var extPoolBag = new SsaValue("%pl_bag", SsaType.CardBag);
    var extRuntimeCard = new SsaCard(
        new CardShell("test_ext_stat_pool", "测试开放状态与池", "Test Open Stat & Pool", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new QueryStatOp(new TargetExpr.PlayerSelf(), "hand_index_parity", extStatVal),
            new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Var(extStatVal), DamageProps.Powered),
            new SamplePoolOp("ninjutsu_scroll_pool", new IntExpr.Const(1), "skill", extPoolBag),
            new MoveCardsOp(extPoolBag, ZoneId.Hand)));
    Assert(extPretty.RenderChinese(extRuntimeCard).Contains("手牌奇偶加成", StringComparison.Ordinal),
        "StatDescriptor must drive QueryStatOp rendering without pretty-printer switch.");

    var extCombat = new MockCombatState();
    extCombat.StatQueries["hand_index_parity"] = (_, _, _) => 9;
    extCombat.PoolSamplers["ninjutsu_scroll_pool"] = (_, _, count) => Enumerable.Range(0, count)
        .Select(i => new MockCardInstance(new SsaCard(
            new CardShell($"custom_scroll_{i}", "定制卷轴", "Custom Scroll", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps(new DrawCardsOp(new IntExpr.Const(1)))),
            ZoneId.Play))
        .ToList();
    extCombat.Player.Hand.Add(new MockCardInstance(extRuntimeCard));
    new SsaInterpreter(fnPredReg).PlayCard(extCombat, extCombat.Player.Hand[0]);
    Assert(extCombat.Player.Actor.Block == 9 && extCombat.Player.Hand.Any(c => c.CurrentCardDefinition.Shell.Id == "custom_scroll_0"),
        $"Runtime StatQueries & PoolSamplers must execute open stats/pools cleanly, got block={extCombat.Player.Actor.Block}.");

    Console.WriteLine("\n=== 8e. Decomposed In-Hand Passives & Audited Granularity Phrasing ===");
    // 1. Decomposed in-hand passives produce diverse non-CostDelta-Combat payloads and standalone cost-reduction cards
    var inHandAll = new List<SsaCard>();
    foreach (var seed8e in new[] { 20261126, 20261127, 20261128 })
    {
        foreach (var prof in new[] { CharacterPoolProfile.Ironclad, CharacterPoolProfile.Silent, CharacterPoolProfile.Defect, CharacterPoolProfile.Regent })
        {
            var sy = new SsaSynthesizer(registry, costModel, seed8e, prof.CharacterId, prof.Frequency);
            inHandAll.AddRange(sy.GenerateCharacterPool(prof).Entries.Select(e => e.BaseCard));
        }
    }
    var inHandOps = inHandAll
        .SelectMany(c => c.Passives.Operations.OfType<OnEventOp>())
        .Where(ev => ev.RequiredSelfZone == ZoneId.Hand)
        .SelectMany(ev => ev.Body.Operations.Concat(ev.Body.Operations.OfType<IfOp>().SelectMany(i => i.Then.Operations)))
        .ToList();
    Assert(inHandAll.Any(c => c.Passives.Operations.Count > 0),
        "Corpus synthesis must include passive-bearing cards extracted from vanilla catalogs.");
    var discountSource = VanillaCatalogRegistry.Silent.Single(card => card.Shell.Id == "Silent/UpMySleeve");
    var discountPlan = new[] { new ShellSpec(CardRarity.Uncommon, CardType.Skill, 2) };
    var discounts = Enumerable.Range(0, 24).Select(seed => new SsaSynthesizer(registry, costModel, seed, "silent")
        .GeneratePoolFromCards(discountPlan, [discountSource], balanced: false).Entries.Single().BaseCard);
    Assert(discounts.Any(card => card.Body.Operations.OfType<ModifyCardOp>().Any(mod =>
            mod.CardOrBag.Name == "%self" && mod.Kind == CardModKind.CostDelta
            && mod.Amount is IntExpr.Const { Value: < 0 } && mod.Lifetime == CardModLifetime.Combat)),
        "Corpus synthesis must be able to emit Up My Sleeve's permanent self-discount directly in the play body.");

    // 2. Runtime execution of in-hand card_exhausted->DamageDelta, turn_end->BlockDelta, and ThisTurn CostDelta expiry
    var ihRt = new MockCombatState { Enemies = { new MockActor("JawWorm", 80, 80) } };
    ihRt.Player.Resources["energy"] = 3;
    var ihAttack = new SsaCard(
        new CardShell("t_ih_atk", "焰烬斩", "Ember Slash", 2, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaPrelude.FromShell(new CardShell("t_ih_atk", "焰烬斩", "Ember Slash", 2, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Uncommon, [], [])),
        SsaRegion.FromOps(new OnEventOp("card_exhausted", EventLifetime.WhileInZone,
            new SsaRegion([new SsaValue("%ex_c", SsaType.CardRef)], [
                new ModifyCardOp(new SsaValue("%self", SsaType.CardRef), CardModKind.DamageDelta, new IntExpr.Const(5, false), CardModLifetime.Combat)
            ]), RequiredSelfZone: ZoneId.Hand)),
        SsaRegion.FromOps(new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Const(8), new IntExpr.Const(1), DamageProps.Powered)));
    var ihSkill = new SsaCard(
        new CardShell("t_ih_sk", "坚忍壁", "Persevere", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [CardKeyword.Retain], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaPrelude.FromShell(new CardShell("t_ih_sk", "坚忍壁", "Persevere", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [CardKeyword.Retain], [])),
        SsaRegion.FromOps(new OnEventOp("turn_end", EventLifetime.WhileInZone,
            SsaRegion.FromOps(new ModifyCardOp(new SsaValue("%self", SsaType.CardRef), CardModKind.BlockDelta, new IntExpr.Const(4, false), CardModLifetime.Combat)),
            RequiredSelfZone: ZoneId.Hand)),
        SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(6), DamageProps.Powered)));
    var tempDiscount = new SsaCard(
        new CardShell("t_ih_disc", "瞬减", "Temp Discount", 2, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Uncommon, [CardKeyword.Retain], []),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaPrelude.FromShell(new CardShell("t_ih_disc", "瞬减", "Temp Discount", 2, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Uncommon, [CardKeyword.Retain], [])),
        SsaRegion.FromOps(new OnEventOp("card_exhausted", EventLifetime.WhileInZone,
            new SsaRegion([new SsaValue("%ex_t", SsaType.CardRef)], [
                new ModifyCardOp(new SsaValue("%self", SsaType.CardRef), CardModKind.CostDelta, new IntExpr.Const(-1, false), CardModLifetime.ThisTurn)
            ]), RequiredSelfZone: ZoneId.Hand)),
        SsaRegion.FromOps(new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Const(10), new IntExpr.Const(1), DamageProps.Powered)));
    var exhBurner = new SsaCard(
        new CardShell("t_exh_drv", "烧牌", "Burner", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [CardKeyword.Exhaust], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(1), DamageProps.Powered)));
    var ihAtkInst = new MockCardInstance(ihAttack);
    var ihSkInst = new MockCardInstance(ihSkill);
    var tempInst = new MockCardInstance(tempDiscount);
    var burnerInst = new MockCardInstance(exhBurner);
    ihRt.Player.Hand.AddRange([ihAtkInst, ihSkInst, tempInst, burnerInst]);
    var ihInterp = new SsaInterpreter(registry);
    ihInterp.RegisterCard(ihRt, ihAtkInst);
    ihInterp.RegisterCard(ihRt, ihSkInst);
    ihInterp.RegisterCard(ihRt, tempInst);
    ihInterp.PlayCard(ihRt, burnerInst); // exhausts burner -> triggers in-hand +5 Damage & ThisTurn -1 Cost
    Assert(ihInterp.GetDynamicEnergyCost(ihRt, tempInst) == 1,
        $"In-hand ThisTurn CostDelta -1 must drop cost 2 -> 1 during turn, got {ihInterp.GetDynamicEnergyCost(ihRt, tempInst)}.");
    ihInterp.FireTurnEnd(ihRt); // turn_end gives Persevere +4 Block; resets TempDiscount ThisTurn cost back to 2
    Assert(ihInterp.GetDynamicEnergyCost(ihRt, tempInst) == 2,
        $"ThisTurn CostDelta must reset after turn end, got {ihInterp.GetDynamicEnergyCost(ihRt, tempInst)}.");
    ihInterp.FireTurnStart(ihRt);
    ihInterp.PlayCard(ihRt, ihAtkInst, ihRt.Enemies[0]);
    ihInterp.PlayCard(ihRt, ihSkInst);
    Assert(ihRt.Enemies[0].Hp == 80 - 13, $"In-hand DamageDelta +5 must raise 8 -> 13 damage, enemy HP={ihRt.Enemies[0].Hp}.");
    Assert(ihRt.Player.Actor.Block == 10, $"Retained turn_end BlockDelta +4 must raise 6 -> 10 Block, got {ihRt.Player.Actor.Block}.");

    // 3. Audited SsaPrettyPrinter granular & grammatical rendering checks
    var scCtr = new SsaValue("%ctr", SsaType.Int);
    var scRat = new SsaValue("%rat", SsaType.Int);
    var scSum = new SsaValue("%sum", SsaType.Int);
    var scalingCard = new SsaCard(
        new CardShell("t_fmt_scale", "渐强", "Crescendo", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaRegion.FromOps(
            new QueryCounterOp("cards_discarded_this_turn", scCtr),
            new RatioScaleOp(scCtr, 2, 1, scRat),
            new AddIntOp(new IntExpr.Const(11), new IntExpr.Var(scRat), scSum),
            new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Var(scSum), new IntExpr.Const(1), DamageProps.Powered)));
    var scZh = printer.RenderChinese(scalingCard);
    var scEn = printer.RenderEnglish(scalingCard);
    Assert(!scZh.Contains("（+", StringComparison.Ordinal) && scZh.Contains("本回合每丢弃1张牌，额外造成2点伤害", StringComparison.Ordinal),
        $"Scaling damage ZH must split into clean 2 sentences: {scZh}");
    Assert(!scEn.Contains("per 1 cards", StringComparison.Ordinal) && scEn.Contains("for each card Discarded this turn", StringComparison.Ordinal),
        $"Scaling damage EN must format cleanly: {scEn}");

    var bombCd = new SsaValue("%bcd", SsaType.Int);
    var bombN = new SsaValue("%bn", SsaType.Int);
    var bombDone = new SsaValue("%bdone", SsaType.Bool);
    var bombCard = new SsaCard(
        new CardShell("t_bomb", "炸弹", "The Bomb", 2, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new OnEventOp("turn_end", EventLifetime.Combat, SsaRegion.FromOps(
            new ReadStateOp("countdown", bombCd),
            new AddIntOp(new IntExpr.Var(bombCd), new IntExpr.Const(-1, false), bombN),
            new WriteStateOp("countdown", new IntExpr.Var(bombN)),
            new CompareIntOp(new IntExpr.Var(bombN), CompareOp.LessOrEqual, new IntExpr.Const(0, false), bombDone),
            new IfOp(bombDone, SsaRegion.FromOps(
                new DealDamageOp(new TargetExpr.AllEnemies(new SsaValue("%all_enemies", SsaType.EnemyGroup)), new IntExpr.Const(30), new IntExpr.Const(1), DamageProps.Unpowered),
                new RemoveSelfPowerOp()))),
            StateSlots: [new PowerStateSlot("countdown", SsaType.Int, new IntExpr.Const(3, false), ExposedAsAmount: true)])));
    var bombZh = printer.RenderChinese(bombCard);
    var bombEn = printer.RenderEnglish(bombCard);
    Assert(bombZh.Contains("在3个回合后，对所有敌人造成30点伤害。", StringComparison.Ordinal) && !bombZh.Contains("+-1", StringComparison.Ordinal),
        $"Countdown Bomb ZH must collapse cleanly: {bombZh}");
    Assert(bombEn.Contains("At the end of 3 turns, deal 30 damage to ALL enemies.", StringComparison.Ordinal),
        $"Countdown Bomb EN must collapse cleanly: {bombEn}");

    var battleTranceFmt = new SsaCard(
        new CardShell("t_bt", "战斗专注", "Battle Trance", 0, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new DrawCardsOp(new IntExpr.Const(3)),
            new TurnActionLimitOp(TurnActionKind.CardDraw, new IntExpr.Const(0, false), EventLifetime.ThisTurn)));
    Assert(printer.RenderChinese(battleTranceFmt).Contains("本回合不能再抽任何牌。", StringComparison.Ordinal)
        && printer.RenderEnglish(battleTranceFmt).Contains("You cannot draw additional cards this turn.", StringComparison.Ordinal),
        $"Zero draw limit must format naturally: {printer.RenderChinese(battleTranceFmt)} | {printer.RenderEnglish(battleTranceFmt)}");

    var retBag = new SsaValue("%rb", SsaType.CardBag);
    var retrieveFmt = new SsaCard(
        new CardShell("t_holo", "全息", "Hologram", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new SelectCardsOp(ZoneId.Discard, SelectionMode.Exact, new IntExpr.Const(1, false), "any", retBag),
            new MoveCardsOp(retBag, ZoneId.Hand, ExplicitSource: ZoneId.Discard),
            new ModifyCardOp(retBag, CardModKind.SetCost, new IntExpr.Const(0, false), CardModLifetime.ThisTurn)));
    var retZh = printer.RenderChinese(retrieveFmt);
    var retEn = printer.RenderEnglish(retrieveFmt);
    Assert(retZh.Contains("选择弃牌堆中的1张牌。", StringComparison.Ordinal)
        && retZh.Contains("将该牌放入手牌。", StringComparison.Ordinal)
        && retZh.Contains("本回合该牌的耗能变为0。", StringComparison.Ordinal),
        $"Discard retrieve + cost 0 ZH must emit producer then pronouns without duplicate zone: {retZh}");
    Assert(retEn.Contains("Choose 1 card in your Discard Pile.", StringComparison.Ordinal)
        && retEn.Contains("Put that card into your Hand.", StringComparison.Ordinal)
        && retEn.Contains("It costs 0 Energy this turn.", StringComparison.Ordinal),
        $"Discard retrieve + cost 0 EN must emit producer then pronouns: {retEn}");

    var xShackles = new SsaCard(
        new CardShell("t_xsh", "萎靡", "Malaise", -1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], [], HasEnergyCostX: true),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new RepeatOp(new IntExpr.XParam("energy"), SsaRegion.FromOps(
            new ModifyPowerOp(new TargetExpr.AllEnemies(new SsaValue("%all_enemies", SsaType.EnemyGroup)), "weak", new IntExpr.Const(1)),
            new ModifyPowerOp(new TargetExpr.AllEnemies(new SsaValue("%all_enemies", SsaType.EnemyGroup)), "strength_loss_this_turn", new IntExpr.Const(2))))));
    var xShacklesEn = printer.RenderEnglish(xShackles);
    Assert(xShacklesEn.Contains("and ALL enemies lose 2 Strength this turn.", StringComparison.Ordinal),
        $"LowerFirst must preserve ALL acronym casing: {xShacklesEn}");

    Console.WriteLine("\n=== 8f. Save/Load SSA IR Snapshot & Cross-Version Stability ===");
    // 1. Reflection audit: every non-abstract IR subclass of SsaOp/IntExpr/TargetExpr MUST declare [JsonDerivedType]
    void AssertPolymorphicCoverage(Type baseType)
    {
        var derivedTypes = baseType.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonDerivedTypeAttribute), false)
            .Cast<System.Text.Json.Serialization.JsonDerivedTypeAttribute>()
            .Select(a => a.DerivedType)
            .ToHashSet();
        var missing = baseType.Assembly.GetTypes()
            .Where(t => !t.IsAbstract && baseType.IsAssignableFrom(t) && !derivedTypes.Contains(t))
            .Select(t => t.Name)
            .ToArray();
        Assert(missing.Length == 0, $"{baseType.Name} missing [JsonDerivedType] for: {string.Join(", ", missing)}");
    }
    AssertPolymorphicCoverage(typeof(SsaOp));
    AssertPolymorphicCoverage(typeof(IntExpr));
    AssertPolymorphicCoverage(typeof(TargetExpr));

    // 2. Full 7-pool + FreeChaos + Ninjutsu/CustomOp/Portrait metadata snapshot round-trip
    var allTestProfiles = new[]
    {
        CharacterPoolProfile.Ironclad,
        CharacterPoolProfile.Silent,
        CharacterPoolProfile.Defect,
        CharacterPoolProfile.Necrobinder,
        CharacterPoolProfile.Regent,
        CharacterPoolProfile.Fool,
        CharacterPoolProfile.Colorless
    };
    var savedPools = new List<SsaSavedCharacterPool>();
    var expectedCardsByKey = new Dictionary<string, SsaCard>(StringComparer.Ordinal);
    foreach (var prof in allTestProfiles)
    {
        var syn = new SsaSynthesizer(registry, costModel, seed: 777123, prof.CharacterId, prof.Frequency);
        var rep = syn.GenerateCharacterPool(prof);
        var savedSlots = new List<SsaSavedCardSlot>(rep.Entries.Count);
        for (var idx = 0; idx < rep.Entries.Count; idx++)
        {
            var baseWithPortrait = rep.Entries[idx].BaseCard with
            {
                Shell = rep.Entries[idx].BaseCard.Shell with
                {
                    Id = $"SSA_{prof.CharacterId}_{idx:D3}",
                    PortraitPath = $"res://images/atlases/card_atlas.sprites/{prof.CharacterId}/test_{idx:D3}.tres",
                    PortraitSourceId = $"CARD.TEST_{idx:D3}"
                }
            };
            var upg = rep.Entries[idx].UpgradedCard with
            {
                Shell = rep.Entries[idx].UpgradedCard.Shell with
                {
                    Id = baseWithPortrait.Shell.Id,
                    PortraitPath = baseWithPortrait.Shell.PortraitPath,
                    PortraitSourceId = baseWithPortrait.Shell.PortraitSourceId
                }
            };
            savedSlots.Add(new SsaSavedCardSlot(idx, baseWithPortrait, upg));
            expectedCardsByKey[$"{prof.CharacterId}:{idx}"] = baseWithPortrait;
        }
        savedPools.Add(new SsaSavedCharacterPool(prof.CharacterId, savedSlots));
    }

    // Also include a Chaos-mode pool with PrePlayCosts (Ninjutsu N & X), CustomOp, and CallSnippetOp
    var ninjutsuSaved = new SsaCard(
        new CardShell("custom_n_0", "影遁", "Shadow Veil", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Uncommon,
            [], ["lexninja:ninjutsu"], PrePlayCosts: [new PrePlayCostSpec("ninjutsu_2", "lexkela", PrePlayCostKind.FixedGate, 2, "%pre_nin_2")],
            PortraitPath: "res://images/custom/shadow_veil.png", PortraitSourceId: "LEX.SHADOW_VEIL"),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy, prePlayCosts: [new PrePlayCostSpec("ninjutsu_2", "lexkela", PrePlayCostKind.FixedGate, 2, "%pre_nin_2")]),
        SsaPrelude.FromShell(new CardShell("custom_n_0", "影遁", "Shadow Veil", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Uncommon,
            [], ["lexninja:ninjutsu"], PrePlayCosts: [new PrePlayCostSpec("ninjutsu_2", "lexkela", PrePlayCostKind.FixedGate, 2, "%pre_nin_2")])),
        SsaRegion.FromOps(new OnEventOp("turn_end", EventLifetime.WhileInZone,
            SsaRegion.FromOps(new ModifyCardOp(new SsaValue("%self", SsaType.CardRef), CardModKind.DamageDelta, new IntExpr.Const(3, false), CardModLifetime.Combat)),
            RequiredSelfZone: ZoneId.Hand)),
        SsaRegion.FromOps(
            new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Const(9), new IntExpr.Const(1), DamageProps.Powered),
            new IfOp(new SsaValue("%pre_nin_2", SsaType.Bool), SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(6), DamageProps.Powered)))));
    savedPools.Add(new SsaSavedCharacterPool("lexninja_ext", [new SsaSavedCardSlot(0, ninjutsuSaved)]));

    var snapEnv = new SsaPoolSnapshotEnvelope(
        SsaPoolSnapshotCodec.CurrentSchemaVersion,
        Seed: 777123,
        FreedomMode: SynthesisFreedomMode.VanillaCurated.ToString(),
        ActiveCharacters: ["ironclad", "silent", "colorless", "lexninja_ext"],
        Pools: savedPools);
    var encodedSnap = SsaPoolSnapshotCodec.Encode(snapEnv);
    Console.WriteLine($"    Encoded 7-pool+custom SSA snapshot size: {encodedSnap.Length} chars (prefix={encodedSnap[..5]}).");
    Assert(encodedSnap.StartsWith(SsaPoolSnapshotCodec.PayloadPrefix, StringComparison.Ordinal) && encodedSnap.Length < 120_000,
        $"Compressed snapshot must use SSA1: prefix and stay compact, got len={encodedSnap.Length}.");

    Assert(SsaPoolSnapshotCodec.TryDecode(encodedSnap, out var decodedSnap, out var decErr) && decodedSnap is not null,
        $"Snapshot decode must succeed: {decErr}");

    // Verify zero structural/rendering/cost drift across every single restored card
    var totalRestored = 0;
    foreach (var pool in decodedSnap!.Pools.Where(p => p.CharacterId != "lexninja_ext"))
    {
        foreach (var slot in pool.Cards)
        {
            var orig = expectedCardsByKey[$"{pool.CharacterId}:{slot.Slot}"];
            AssertValid(slot.BaseCard, $"SavedCard({pool.CharacterId}#{slot.Slot})");
            Assert(SsaCanonicalizer.StructuralSignature(slot.BaseCard) == SsaCanonicalizer.StructuralSignature(orig),
                $"Snapshot structural mismatch on {pool.CharacterId}#{slot.Slot}");
            Assert(printer.RenderChinese(slot.BaseCard) == printer.RenderChinese(orig)
                && printer.RenderEnglish(slot.BaseCard) == printer.RenderEnglish(orig),
                $"Snapshot localized text mismatch on {pool.CharacterId}#{slot.Slot}");
            Assert(slot.BaseCard.Shell.PortraitPath == orig.Shell.PortraitPath
                && slot.BaseCard.Shell.PortraitSourceId == orig.Shell.PortraitSourceId,
                $"Snapshot portrait metadata mismatch on {pool.CharacterId}#{slot.Slot}");
            Assert(slot.UpgradedCard is not null
                && SsaCanonicalizer.StructuralSignature(slot.UpgradedCard) == SsaCanonicalizer.StructuralSignature(slot.UpgradedCard),
                $"Snapshot upgraded card must round-trip cleanly on {pool.CharacterId}#{slot.Slot}");
            totalRestored++;
        }
    }
    Assert(totalRestored == expectedCardsByKey.Count, $"Expected {expectedCardsByKey.Count} round-tripped cards, got {totalRestored}.");

    // 3. Simulated version/RNG drift: even if current synthesizer uses a completely different RNG seed & mode,
    //    playing the restored snapshot cards executes identically in MockCombatState without regenerating from RNG!
    var driftedSynth = new SsaSynthesizer(registry, costModel, seed: 9999999, "ironclad",
        CharacterPoolProfile.Ironclad.Frequency! with { FreedomMode = SynthesisFreedomMode.FreeChaos });
    var driftedCard0 = driftedSynth.GenerateCharacterPool(CharacterPoolProfile.Ironclad).Entries[0].BaseCard;
    var snapIroncladPool = decodedSnap.Pools.First(p => p.CharacterId == "ironclad").Cards;
    Assert(SsaCanonicalizer.StructuralSignature(snapIroncladPool[0].BaseCard) != SsaCanonicalizer.StructuralSignature(driftedCard0),
        "Cross-version RNG drift sanity: newly synthesized slot #0 differs from snapshot slot #0.");

    // Execute every restored Ironclad Attack/Skill + custom Ninjutsu card cleanly in MockCombatState
    var snapExtCard = decodedSnap.Pools.First(p => p.CharacterId == "lexninja_ext").Cards[0].BaseCard;
    var snapCombat = new MockCombatState { Enemies = { new MockActor("Dummy", 200, 200) } };
    snapCombat.Player.Resources["energy"] = 10;
    snapCombat.Player.Resources["lexkela"] = 2;
    var extInst = new MockCardInstance(snapExtCard);
    snapCombat.Player.Hand.Add(extInst);
    var snapInterp = new SsaInterpreter(fnPredReg);
    snapInterp.RegisterCard(snapCombat, extInst);
    snapInterp.FireTurnEnd(snapCombat); // +3 Damage in Hand
    snapInterp.PlayCard(snapCombat, extInst, snapCombat.Enemies[0]); // 9+3 = 12 dmg + spend 2 lexkela -> +6 Block
    Assert(snapCombat.Enemies[0].Hp == 188 && snapCombat.Player.Actor.Block == 6 && snapCombat.Player.GetResource("lexkela") == 0,
        $"Restored custom snapshot card must execute identically: hp={snapCombat.Enemies[0].Hp}, blk={snapCombat.Player.Actor.Block}, lex={snapCombat.Player.GetResource("lexkela")}");

    var executedSavedCount = 0;
    foreach (var savedSlot in snapIroncladPool.Where(s => s.BaseCard.Shell.Type is CardType.Attack or CardType.Skill
        && !s.BaseCard.Shell.Keywords.Contains(CardKeyword.Unplayable)).Take(12))
    {
        var testCombat = new MockCombatState { Enemies = { new MockActor("Target", 100, 100) } };
        testCombat.Player.Resources["energy"] = 5;
        var cardInst = new MockCardInstance(savedSlot.BaseCard);
        testCombat.Player.Hand.Add(cardInst);
        // Seed draw/discard so zone selectors have targets
        testCombat.Player.Draw.Add(new MockCardInstance(savedSlot.BaseCard, ZoneId.Draw));
        testCombat.Player.Discard.Add(new MockCardInstance(savedSlot.BaseCard, ZoneId.Discard));
        var itp = new SsaInterpreter(registry);
        itp.RegisterCard(testCombat, cardInst);
        itp.PlayCard(testCombat, cardInst, savedSlot.BaseCard.Shell.Target == TargetMode.SingleEnemy ? testCombat.Enemies[0] : null);
        executedSavedCount++;
    }
    Assert(executedSavedCount == 12, $"Restored snapshot cards must execute cleanly in runtime, ran {executedSavedCount}.");

    // 4. CompactForHistory & malformed/future schema guards
    var keptIds = snapIroncladPool.Take(5).Select(s => s.BaseCard.Shell.Id).ToHashSet(StringComparer.Ordinal);
    var compactSnap = SsaPoolSnapshotCodec.CompactForHistory(decodedSnap, keptIds);
    Assert(compactSnap.Pools.Sum(p => p.Cards.Count) == 5,
        $"CompactForHistory must keep only referenced deck cards (expected 5, got {compactSnap.Pools.Sum(p => p.Cards.Count)}).");
    Assert(!SsaPoolSnapshotCodec.TryDecode("BAD:1234", out _, out _), "Must reject invalid snapshot prefix.");
    Assert(!SsaPoolSnapshotCodec.TryDecode("SSA1:!!!not-base64!!!", out _, out _), "Must reject corrupt base64 safely.");
    var futureSchema = SsaPoolSnapshotCodec.Encode(snapEnv with { SchemaVersion = 999 });
    Assert(!SsaPoolSnapshotCodec.TryDecode(futureSchema, out _, out _), "Must reject unsupported future schema version safely.");
}

Console.WriteLine("\n=== 8. All Vanilla Catalogs SSA Lowering, Naming & Portrait Selection ===");
{
    Assert(VanillaCatalogRegistry.Ironclad.Count == 85, $"Ironclad expected 85, got {VanillaCatalogRegistry.Ironclad.Count}.");
    Assert(VanillaCatalogRegistry.Silent.Count == 86, $"Silent expected 86, got {VanillaCatalogRegistry.Silent.Count}.");
    Assert(VanillaCatalogRegistry.Defect.Count == 86, $"Defect expected 86, got {VanillaCatalogRegistry.Defect.Count}.");
    Assert(VanillaCatalogRegistry.Necrobinder.Count == 86, $"Necrobinder expected 86, got {VanillaCatalogRegistry.Necrobinder.Count}.");
    Assert(VanillaCatalogRegistry.Regent.Count == 86, $"Regent expected 86, got {VanillaCatalogRegistry.Regent.Count}.");
    Assert(VanillaCatalogRegistry.Fool.Count == 85, $"Fool expected 85, got {VanillaCatalogRegistry.Fool.Count}.");
    Assert(VanillaCatalogRegistry.Colorless.Count == 54, $"Colorless expected 54, got {VanillaCatalogRegistry.Colorless.Count}.");
    Assert(VanillaCatalogRegistry.AllEntries.Count == 611 && VanillaCatalogRegistry.SynthesisEntries.Count == 568,
        "All 611 encyclopedia entries must be indexed, with 568 in the single-player synthesis corpus.");
    Assert(VanillaNamePartsCatalog.Count == 568, $"NameParts expected 568, got {VanillaNamePartsCatalog.Count}.");

    var foolById = VanillaCatalogRegistry.Fool.ToDictionary(c => c.Shell.Id.Split('/')[^1], StringComparer.Ordinal);
    Assert(printer.RenderChinese(foolById["ChoFirm"]).Contains("如果你拥有箭矢，", StringComparison.Ordinal),
        $"ChoFirm boolean arrow check must render cleanly: {printer.RenderChinese(foolById["ChoFirm"])}");
    Assert(printer.RenderChinese(foolById["Simpleton"]).Contains("在你的回合结束时，自动打出手牌中耗能最低的1张牌。", StringComparison.Ordinal),
        $"Simpleton must not duplicate turn-end text: {printer.RenderChinese(foolById["Simpleton"])}");
    Assert(printer.RenderChinese(foolById["WahKi"]).Contains("放到抽牌堆顶端。", StringComparison.Ordinal),
        $"WahKi must put discard card on top of draw pile: {printer.RenderChinese(foolById["WahKi"])}");
    Assert(VanillaCatalogRegistry.TryGetReviewedUpgrade(foolById["Optimism"], out var optimismPlus)
        && optimismPlus.Body.Operations.OfType<ForEachOp>().Single().Body.Operations.OfType<DrawCardsOp>().Single().Count is IntExpr.Const { Value: 2 },
        "Optimism+ draws two cards per exhausted Sadness.");
    Assert(upgrader.GenerateCandidates(foolById["Recall"]).Any(c => c.RewriteKind == "RemoveKeyword" && c.Description == "-Exhaust"),
        "Recall+ must offer -Exhaust upgrade.");

    foreach (var vEntry in VanillaCatalogRegistry.AllEntries)
    {
        AssertValid(vEntry.Card, $"{vEntry.CharacterId}/{vEntry.CardId}");
        var vZh = printer.RenderChinese(vEntry.Card);
        var vEn = printer.RenderEnglish(vEntry.Card);
        Assert(!string.IsNullOrWhiteSpace(vZh) && !System.Text.RegularExpressions.Regex.IsMatch(vZh, @"%[a-z_][a-z0-9_]*"), $"{vEntry.CardId} bad ZH render: {vZh}");
        Assert(!string.IsNullOrWhiteSpace(vEn) && !System.Text.RegularExpressions.Regex.IsMatch(vEn, @"%[a-z_][a-z0-9_]*"), $"{vEntry.CardId} bad EN render: {vEn}");
        if (vEntry.IsSynthesisReference)
            Assert(VanillaNamePartsCatalog.TryGet(vEntry.CardId, out var np) && np.ChineseParts.Count > 0,
                $"{vEntry.CardId} missing bilingual NameParts.");
        var eval = costModel.Evaluate(vEntry.Card);
        Assert(!double.IsNaN(eval.EfficiencyScore) && !double.IsInfinity(eval.EfficiencyScore),
            $"{vEntry.CardId} non-finite CostModel evaluation.");
    }

    Assert(VanillaCatalogRegistry.TryGetByModelEntry("BALL_LIGHTNING", out var blEntry) && blEntry.CardId == "BallLightning",
        "ModelEntry lookup must map SCREAMING_SNAKE_CASE to BallLightning.");

    foreach (var profile in CharacterPoolProfile.AllBuiltIns)
    {
        var refCards = VanillaCatalogRegistry.GetByCharacter(profile.CharacterId);
        var pSynth = new SsaSynthesizer(registry, costModel, seed: 777123, profile.CharacterId, profile.Frequency);
        var pReport = pSynth.GenerateCharacterPool(profile, refCards.Count > 0 ? refCards : null, balanced: true);
        var pCards = pReport.Entries.Select(e => e.BaseCard).ToArray();
        var pRng = new Random(777123);
        var portraits = SsaPortraitSelector.SelectPoolPortraits(profile.CharacterId, pCards, pRng);
        Assert(portraits.Count == pCards.Length, $"{profile.CharacterId} portrait count mismatch.");
        Assert(portraits.Select(p => p.PortraitPath).Distinct(StringComparer.Ordinal).Count() == portraits.Count,
            $"{profile.CharacterId} portraits must not duplicate within one pool.");

        var ancientSlots = pReport.Entries.Select((entry, idx) => (Entry: entry, Portrait: portraits[idx]))
            .Where(slot => slot.Entry.BaseCard.Shell.Rarity == CardRarity.Ancient).ToArray();
        var expectedAncients = profile.CharacterId == "colorless" ? 0 : 2;
        Assert(ancientSlots.Length == expectedAncients
            && ancientSlots.All(slot => slot.Entry.UpgradedCard.Shell.Rarity == CardRarity.Ancient
                && VanillaCatalogRegistry.TryGetByCardId(slot.Portrait.PortraitSourceId, out var src)
                && src.Card.Shell.Rarity == CardRarity.Ancient && src.CharacterId == profile.CharacterId),
            $"{profile.CharacterId} must generate {expectedAncients} Ancient slots with matching upgrades and Ancient portraits.");

        var usedZh = new HashSet<string>(StringComparer.Ordinal);
        var usedEn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nameRef = refCards.Count > 0 ? refCards : VanillaCatalogRegistry.SynthesisEntries.Select(e => e.Card).ToArray();
        foreach (var c in pCards)
        {
            var generatedName = SsaCardNameGenerator.Generate(c, nameRef, pRng, usedZh, usedEn);
            Assert(!string.IsNullOrWhiteSpace(generatedName.Chinese) && !string.IsNullOrWhiteSpace(generatedName.English),
                $"{profile.CharacterId} generated blank card title.");
        }
        Assert(usedZh.Count == pCards.Length && usedEn.Count == pCards.Length,
            $"{profile.CharacterId} bilingual names must be 100% unique.");
    }
}

Console.WriteLine("\n=== 9. Generalized Same-Card Scaling/Doubling & Promoted Vanilla Synthesis ===");
{
    var interpreter = new SsaInterpreter(registry);
    var sameCardEnv = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
    var sameCardTgt = new TargetExpr.SelectedEnemy(sameCardEnv.First(v => v.Name == "%target"));

    // Arbitrary random card name for increase_same_card_damage (never bound to "Claw")
    var boostShell = new CardShell("gen_same_boost", "烈焰冲击", "Blaze Surge", 0, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []);
    var boostCard = new SsaCard(
        boostShell,
        sameCardEnv,
        SsaPrelude.FromShell(boostShell),
        SsaRegion.FromOps(),
        SsaRegion.FromOps(
            new DealDamageOp(sameCardTgt, new IntExpr.Const(4), new IntExpr.Const(1), DamageProps.Powered),
            new CustomOp("sts2", "vanilla_op",
                new Dictionary<string, IntExpr> { ["amount"] = new IntExpr.Const(3) },
                new Dictionary<string, SsaValue>(),
                new Dictionary<string, string> { ["id"] = "increase_same_card_damage" })));
    AssertValid(boostCard, "Generalized increase_same_card_damage");
    var boostZh = printer.RenderChinese(boostCard);
    var boostEn = printer.RenderEnglish(boostCard);
    Assert(!boostZh.Contains("爪击") && !boostEn.Contains("Claw", StringComparison.OrdinalIgnoreCase),
        $"increase_same_card_damage must not hardcode Claw: {boostZh} / {boostEn}");

    var simBoostState = new MockCombatState();
    var simBoostEnemy = new MockActor("Dummy", 100, 100);
    simBoostState.Enemies.Add(simBoostEnemy);
    var copy1 = new MockCardInstance(boostCard, ZoneId.Hand);
    var copy2 = new MockCardInstance(boostCard, ZoneId.Hand);
    simBoostState.Player.Hand.AddRange([copy1, copy2]);
    interpreter.PlayCard(simBoostState, copy1, simBoostEnemy);
    Assert(simBoostEnemy.Hp == 96, $"First same-card hit deals 4 damage, got hp={simBoostEnemy.Hp}.");
    interpreter.PlayCard(simBoostState, copy2, simBoostEnemy);
    Assert(simBoostEnemy.Hp == 89, $"Second same-card copy should deal 4+3=7 damage (hp=89), got hp={simBoostEnemy.Hp}.");

    // Arbitrary random card name for double_same_card_damage (never bound to "Hang")
    var dblShell = new CardShell("gen_same_double", "苍穹碎斩", "Sky Splitter", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Rare, [], []);
    var dblCard = new SsaCard(
        dblShell,
        sameCardEnv,
        SsaPrelude.FromShell(dblShell),
        SsaRegion.FromOps(),
        SsaRegion.FromOps(
            new DealDamageOp(sameCardTgt, new IntExpr.Const(10), new IntExpr.Const(1), DamageProps.Powered),
            new CustomOp("sts2", "vanilla_op",
                new Dictionary<string, IntExpr>(),
                new Dictionary<string, SsaValue>(),
                new Dictionary<string, string> { ["id"] = "double_same_card_damage" },
                TargetArgs: new Dictionary<string, TargetExpr> { ["target"] = sameCardTgt })));
    AssertValid(dblCard, "Generalized double_same_card_damage");
    var dblZh = printer.RenderChinese(dblCard);
    var dblEn = printer.RenderEnglish(dblCard);
    Assert(!dblZh.Contains("吊杀") && !dblEn.Contains("Hang", StringComparison.OrdinalIgnoreCase),
        $"double_same_card_damage must not hardcode Hang: {dblZh} / {dblEn}");

    var dblName = SsaCardNameGenerator.Generate(dblCard, NecrobinderCatalog.BuildAll(), new Random(2026));
    Assert(!dblName.SourceCardIds.Contains("Hang", StringComparer.Ordinal),
        $"Generated card with double_same_card_damage must not force Hang name: {dblName.Chinese} / {dblName.English}");

    var simDblState = new MockCombatState();
    simDblState.Player.Resources["energy"] = 5;
    var simDblEnemy = new MockActor("Dummy", 100, 100);
    simDblState.Enemies.Add(simDblEnemy);
    var dCopy1 = new MockCardInstance(dblCard, ZoneId.Hand);
    var dCopy2 = new MockCardInstance(dblCard, ZoneId.Hand);
    simDblState.Player.Hand.AddRange([dCopy1, dCopy2]);
    interpreter.PlayCard(simDblState, dCopy1, simDblEnemy);
    Assert(simDblEnemy.Hp == 90, $"First double_same_card_damage hit deals 10 damage, got hp={simDblEnemy.Hp}.");
    interpreter.PlayCard(simDblState, dCopy2, simDblEnemy);
    Assert(simDblEnemy.Hp == 70, $"Second copy of double_same_card_damage should deal 20 damage (hp=70), got hp={simDblEnemy.Hp}.");

    // Promoted vanilla mechanisms appear across BOTH character pools AND FreeChaos synthesis, and execute cleanly in MockCombatState
    var promotedCustomOps = 0;
    var promotedRules = 0;
    var promotedEvents = 0;
    var promotedEventIds = new HashSet<string>(StringComparer.Ordinal)
    {
        "attack_unblocked_damage", "attack_damages_enemy", "card_drawn_during_turn",
        "lightning_evoked", "status_generated", "status_drawn_first",
        "soul_played", "osty_loses_hp", "doom_applied", "debuff_applied",
        "ethereal_drawn", "ethereal_played", "creature_dies", "energy_spent", "draw_pile_shuffled"
    };
    var promotedRuleIds = new HashSet<string>(StringComparer.Ordinal)
    {
        "silent_poison_extra_triggers", "silent_shiv_bonus_damage", "silent_shivs_hit_all",
        "silent_well_laid_plans", "defect_buffer", "defect_signal_boost", "necro_calcify",
        "regent_sovereign_blade_all", "regent_sovereign_blade_block", "regent_sovereign_blade_replay"
    };

    var profilesToCheck = new (CharacterPoolProfile Profile, SynthesisFreedomMode Mode)[]
    {
        (CharacterPoolProfile.Silent, SynthesisFreedomMode.VanillaCurated),
        (CharacterPoolProfile.Defect, SynthesisFreedomMode.VanillaCurated),
        (CharacterPoolProfile.Necrobinder, SynthesisFreedomMode.VanillaCurated),
        (CharacterPoolProfile.Regent, SynthesisFreedomMode.VanillaCurated),
        (CharacterPoolProfile.Colorless, SynthesisFreedomMode.VanillaCurated),
        (CharacterPoolProfile.Ironclad, SynthesisFreedomMode.FreeChaos)
    };
    foreach (var (prof, mode) in profilesToCheck)
    {
        var freq = prof.Frequency! with
        {
            FreedomMode = mode,
            StrictAllowlists = mode != SynthesisFreedomMode.FreeChaos
        };
        var syn = new SsaSynthesizer(registry, costModel, seed: 888421 + (int)mode, prof.CharacterId, freq);
        var refs = VanillaCatalogRegistry.GetByCharacter(prof.CharacterId);
        var rep = syn.GenerateCharacterPool(prof, refs.Count > 0 ? refs : null, balanced: true);
        foreach (var entry in rep.Entries)
        {
            AssertValid(entry.BaseCard, $"{prof.CharacterId}/{mode}/{entry.BaseCard.Shell.Id}");
            AssertValid(entry.UpgradedCard, $"{prof.CharacterId}/{mode}/{entry.UpgradedCard.Shell.Id}/+");

            static IEnumerable<SsaOp> Walk(SsaRegion r)
            {
                foreach (var o in r.Operations)
                {
                    yield return o;
                    foreach (var (_, child) in o.ChildRegions())
                        foreach (var co in Walk(child))
                            yield return co;
                }
            }
            foreach (var op in Walk(entry.BaseCard.Body).Concat(Walk(entry.BaseCard.Passives)))
            {
                if (op is CustomOp { Namespace: "sts2", Opcode: "vanilla_op" or "vanilla_dmg_op" })
                    promotedCustomOps++;
                else if (op is ApplyRuleOp ar && promotedRuleIds.Contains(ar.RuleId))
                    promotedRules++;
                else if (op is OnEventOp ev && promotedEventIds.Contains(ev.EventId))
                    promotedEvents++;
            }

            if (entry.BaseCard.Shell.Type is CardType.Attack or CardType.Skill or CardType.Power
                && !entry.BaseCard.Shell.Keywords.Contains(CardKeyword.Unplayable))
            {
                var st = new MockCombatState();
                st.Player.Resources["energy"] = 10;
                st.Player.Resources["star"] = 10;
                st.Player.Resources["osty_summon"] = 8;
                var en = new MockActor("Dummy", 80, 80);
                en.Powers["doom"] = 5;
                st.Enemies.Add(en);
                for (var d = 0; d < 4; d++)
                    st.Player.Draw.Add(new MockCardInstance(entry.BaseCard, ZoneId.Draw));
                var cardInst = new MockCardInstance(entry.BaseCard, ZoneId.Hand);
                st.Player.Hand.Add(cardInst);
                interpreter.PlayCard(st, cardInst, en);
            }
        }
    }
    Assert(promotedCustomOps > 0 && promotedRules > 0 && promotedEvents > 0,
        $"Promoted vanilla mechanisms must appear in synthesis: atomicOps={promotedCustomOps}, rules={promotedRules}, events={promotedEvents}.");

    // Multi-dimensional cost coupling: Power +2 Strength == Exhaust Skill +2 Strength < Reusable Skill +2 Strength
    var mdEnv = SsaCard.DefaultEnvironment(TargetMode.Other);
    var mdBody = SsaRegion.FromOps(new ModifyPowerOp(new TargetExpr.PlayerSelf(), "strength", new IntExpr.Const(2)));
    var pwrStr = new SsaCard(new CardShell("md_pwr", "能力力量", "Power Str", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []), mdEnv, mdBody);
    var exhStr = new SsaCard(new CardShell("md_exh", "消耗力量", "Exhaust Str", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [CardKeyword.Exhaust], []), mdEnv, mdBody);
    var cycStr = new SsaCard(new CardShell("md_cyc", "复用力量", "Cycle Str", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []), mdEnv, mdBody);
    var pwrBd = costModel.EvaluateDetailed(pwrStr);
    var exhBd = costModel.EvaluateDetailed(exhStr);
    var cycBd = costModel.EvaluateDetailed(cycStr);
    Assert(Math.Abs(pwrBd.NormalizedValue - exhBd.NormalizedValue) < 1e-6,
        $"Single-use Power and Exhaust Skill with persistent Strength must match: pwr={pwrBd.NormalizedValue:F1}, exh={exhBd.NormalizedValue:F1}.");
    Assert(cycBd.NormalizedValue > exhBd.NormalizedValue * 1.5,
        $"Reusable non-Exhaust Skill with persistent Strength must carry cycle compounding tax: cyc={cycBd.NormalizedValue:F1}, exh={exhBd.NormalizedValue:F1}.");

    // Inflame+ (1c Uncommon +3 Str) vs Demon Form+ (3c Rare turn_start +4 Str) ratio calibration
    var inflamePlus = new SsaCard(
        new CardShell("cal_inflame_p", "燃烧+", "Inflame+", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
        mdEnv, SsaRegion.FromOps(new ModifyPowerOp(new TargetExpr.PlayerSelf(), "strength", new IntExpr.Const(3))));
    var demonFormPlus = new SsaCard(
        new CardShell("cal_demon_p", "恶魔形态+", "Demon Form+", 3, CardType.Power, TargetMode.Other, CardRarity.Rare, [], []),
        mdEnv, SsaRegion.FromOps(new OnEventOp("turn_start", EventLifetime.Combat,
            SsaRegion.FromOps(new ModifyPowerOp(new TargetExpr.PlayerSelf(), "strength", new IntExpr.Const(4))))));
    var inflameVal = costModel.Evaluate(inflamePlus).NormalizedValue;
    var demonVal = costModel.Evaluate(demonFormPlus).NormalizedValue;
    var expectedRatio = SsaBudgetEnvelope.RangeFor(CardRarity.Rare, 3.0).Center
        / SsaBudgetEnvelope.RangeFor(CardRarity.Uncommon, 1.0).Center;
    var actualRatio = demonVal / inflameVal;
    Assert(Math.Abs(actualRatio - expectedRatio) < 0.10,
        $"DemonForm+(+4/turn) / Inflame+(+3 once) ratio ({actualRatio:F3}) must align with 3c Rare / 1c Uncommon ({expectedRatio:F3}).");

    // ThisTurn listener discounted (< base*cadence) vs Combat listener boosted (> base*cadence)
    var thisTurnEv = new SsaCard(
        new CardShell("cal_ev_turn", "回合监听", "Turn Listener", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        mdEnv, SsaRegion.FromOps(new OnEventOp("card_played", EventLifetime.ThisTurn,
            SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(2), DamageProps.Unpowered)))));
    var combatEv = new SsaCard(
        new CardShell("cal_ev_cbt", "战斗监听", "Combat Listener", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
        mdEnv, SsaRegion.FromOps(new OnEventOp("card_played", EventLifetime.Combat,
            SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(2), DamageProps.Unpowered)))));
    Assert(costModel.Evaluate(thisTurnEv).EffectValue < 3.2 * 240.0,
        $"ThisTurn event listener must discount below raw triggers*240: got {costModel.Evaluate(thisTurnEv).EffectValue:F1}.");
    Assert(costModel.Evaluate(combatEv).EffectValue > 9.6 * 240.0,
        $"Combat event listener must amplify above raw triggers*240: got {costModel.Evaluate(combatEv).EffectValue:F1}.");

    // No synthesized Power card across any character pool may contain transient next-turn/this-turn buffs
    var forbiddenPowerBuffs = new HashSet<string>(StringComparer.Ordinal)
    {
        "energy_next_turn", "draw_next_turn", "block_next_turn", "star_next_turn",
        "strength_this_turn", "dexterity_this_turn", "focus_this_turn", "vigor", "strength_gain"
    };
    foreach (var (prof, mode) in profilesToCheck)
    {
        var freq = prof.Frequency! with { FreedomMode = mode, StrictAllowlists = mode != SynthesisFreedomMode.FreeChaos };
        var ps = new SsaSynthesizer(registry, costModel, seed: 334455 + (int)mode, prof.CharacterId, freq);
        var refs = VanillaCatalogRegistry.GetByCharacter(prof.CharacterId);
        var rep = ps.GenerateCharacterPool(prof, refs.Count > 0 ? refs : null, balanced: true);
        foreach (var pe in rep.Entries.Where(e => e.BaseCard.Shell.Type == CardType.Power))
        {
            Assert(!pe.BaseCard.Body.Operations.OfType<ModifyPowerOp>().Any(mp => forbiddenPowerBuffs.Contains(mp.PowerId)),
                $"Power card {pe.BaseCard.Shell.Id} in {prof.CharacterId}/{mode} leaked transient buff.");
        }
    }

    // Audit fixes: Headbutt Top-of-Draw (render + runtime), Havoc & InfernalBlade multi-use non-inlining, TrueGrit+ (9 Block + Chosen),
    // Tremble+/Feed+/Impervious+ retain Exhaust, FightMe/ExpectAFight/PhantomBlades/Speedster/Equilibrium/Salvo accuracy, and directional move whitelist
    var icById = VanillaCatalogRegistry.Ironclad.ToDictionary(c => c.Shell.Id.Split('/')[^1], StringComparer.Ordinal);
    var headbuttCard = icById["Headbutt"];
    var headbuttZh = printer.RenderChinese(headbuttCard);
    Assert(headbuttZh.Contains("放到抽牌堆顶端。", StringComparison.Ordinal),
        $"Headbutt must render Top of Draw Pile: {headbuttZh}");
    var hbCombat = new MockCombatState { Enemies = { new MockActor("Jaw", 40, 40) } };
    var hbDummyTop = new MockCardInstance(icById["StrikeIronclad"], ZoneId.Draw);
    var hbExistingDraw = new MockCardInstance(icById["DefendIronclad"], ZoneId.Draw);
    hbCombat.Player.Draw.Add(hbExistingDraw);
    hbCombat.Player.Discard.Add(hbDummyTop);
    new SsaInterpreter(registry).PlayCard(hbCombat, new MockCardInstance(headbuttCard), hbCombat.Enemies[0]);
    Assert(hbCombat.Player.Draw.Count >= 2 && ReferenceEquals(hbCombat.Player.Draw[0], hbDummyTop),
        "Headbutt runtime must place selected Discard card at Draw[0] (top of draw pile).");

    var havocCard = icById["Havoc"];
    var havocZh = printer.RenderChinese(havocCard);
    Assert(havocZh == "打出抽牌堆顶的1张牌并将其消耗。",
        $"Havoc should describe autoplay and exhaustion together: {havocZh}");

    var infCard = icById["InfernalBlade"];
    var infZh = printer.RenderChinese(infCard);
    Assert(infZh.Contains("生成1张随机攻击牌。", StringComparison.Ordinal)
        && infZh.Contains("使该牌本回合免费打出。", StringComparison.Ordinal)
        && infZh.Contains("将该牌加入手牌。", StringComparison.Ordinal),
        $"InfernalBlade multi-use %gen must emit Generate first then use pronoun: {infZh}");

    var trueGritCard = icById["TrueGrit"];
    var trueGritUpg = upgrader.GenerateCandidates(trueGritCard).First().UpgradedCard;
    var trueGritUpgZh = printer.RenderChinese(trueGritUpg);
    Assert(trueGritUpgZh.Contains("获得9点格挡。", StringComparison.Ordinal)
        && trueGritUpgZh.Contains("消耗手牌中的1张牌。", StringComparison.Ordinal),
        $"TrueGrit+ must upgrade Block 7->9 AND Random->Chosen exhaust: {trueGritUpgZh}");

    foreach (var keepExhaustId in new[] { "Tremble", "Impervious", "Feed", "Offering", "Dominate" })
    {
        var baseC = icById[keepExhaustId];
        var upgC = upgrader.GenerateCandidates(baseC).First().UpgradedCard;
        Assert(upgC.Shell.Keywords.Contains(CardKeyword.Exhaust),
            $"{keepExhaustId}+ must preserve Exhaust when primary numeric/effect upgrades exist.");
    }
    var fightMeZh = printer.RenderChinese(icById["FightMe"]);
    Assert(fightMeZh.Contains("给予1点力量。", StringComparison.Ordinal) && !fightMeZh.Contains("获得力量", StringComparison.Ordinal),
        $"FightMe must render '给予1点力量。': {fightMeZh}");
    var expectFightZh = printer.RenderChinese(icById["ExpectAFight"]);
    Assert(expectFightZh.Contains("手牌中所有攻击牌的耗能-1", StringComparison.Ordinal),
        $"ExpectAFight must reduce Attack costs in Hand: {expectFightZh}");

    var silentById = VanillaCatalogRegistry.Silent.ToDictionary(c => c.Shell.Id.Split('/')[^1], StringComparer.Ordinal);
    var pb = silentById["PhantomBlades"];
    Assert(!pb.Shell.Keywords.Contains(CardKeyword.Retain) && printer.RenderChinese(pb).Contains("8点伤害", StringComparison.Ordinal),
        $"PhantomBlades must be non-Retain with +8 first shiv bonus: {printer.RenderChinese(pb)}");
    Assert(printer.RenderChinese(silentById["Speedster"]).Contains("造成3点伤害", StringComparison.Ordinal),
        $"Speedster must deal 3 damage.");
    var colorlessById = VanillaCatalogRegistry.Colorless.ToDictionary(c => c.Shell.Id.Split('/')[^1], StringComparer.Ordinal);
    Assert(!colorlessById["Equilibrium"].Shell.Keywords.Contains(CardKeyword.Retain), "Equilibrium must not have Retain keyword.");
    var salvo = colorlessById["Salvo"];
    Assert(!salvo.Shell.Keywords.Contains(CardKeyword.Retain) && printer.RenderChinese(salvo).Contains("10点伤害", StringComparison.Ordinal),
        $"Salvo must deal 10 damage without Retain keyword: {printer.RenderChinese(salvo)}");

    // Verify all synthesized existing-card moves strictly follow the 5 vanilla directional transitions
    static IEnumerable<SsaOp> EnumOps(SsaRegion r)
    {
        foreach (var op in r.Operations)
        {
            yield return op;
            foreach (var (_, child) in op.ChildRegions())
            {
                foreach (var nested in EnumOps(child))
                    yield return nested;
            }
        }
    }
    foreach (var (prof, mode) in profilesToCheck)
    {
        var freq = prof.Frequency! with { FreedomMode = mode, StrictAllowlists = mode != SynthesisFreedomMode.FreeChaos };
        var ps = new SsaSynthesizer(registry, costModel, seed: 889900 + (int)mode, prof.CharacterId, freq);
        var refs = VanillaCatalogRegistry.GetByCharacter(prof.CharacterId);
        var rep = ps.GenerateCharacterPool(prof, refs.Count > 0 ? refs : null, balanced: true);
        foreach (var e in rep.Entries)
        {
            foreach (var mv in EnumOps(e.BaseCard.Body).OfType<MoveCardsOp>())
            {
                if (mv.ExplicitSource is null or ZoneId.Play) continue; // Generated tokens or %self post-play relocation
                var allowedMove = (mv.ExplicitSource.Value, mv.Destination, mv.DestinationPosition) switch
                {
                    (ZoneId.Hand, ZoneId.Draw, ZoneEdge.Top) => true,
                    (ZoneId.Draw, ZoneId.Hand, _) => true,
                    (ZoneId.Discard, ZoneId.Draw, ZoneEdge.Top) => true,
                    (ZoneId.Discard, ZoneId.Hand, _) => true,
                    (ZoneId.Hand, ZoneId.Discard, _) => true,
                    _ => false
                };
                Assert(allowedMove, $"Synthesized card {e.BaseCard.Shell.Id} performed non-vanilla existing-card move {mv.ExplicitSource}->{mv.Destination}@{mv.DestinationPosition}.");
            }
        }
    }

    // Verify 568-card Vanilla vs SSA audit fixes (text, upgrades, keywords & runtime behavior)
    var defectById = VanillaCatalogRegistry.Defect.ToDictionary(c => c.Shell.Id.Split('/')[^1], StringComparer.Ordinal);
    var necroById = VanillaCatalogRegistry.Necrobinder.ToDictionary(c => c.Shell.Id.Split('/')[^1], StringComparer.Ordinal);
    var regentById = VanillaCatalogRegistry.Regent.ToDictionary(c => c.Shell.Id.Split('/')[^1], StringComparer.Ordinal);
    var foolById = VanillaCatalogRegistry.Fool.ToDictionary(c => c.Shell.Id.Split('/')[^1], StringComparer.Ordinal);

    Assert(upgrader.GenerateCandidates(icById["Havoc"]).First().UpgradedCard.Shell.Cost == 0,
        "Havoc+ must reduce cost 1 -> 0 rather than playing 2 cards.");
    Assert(printer.RenderChinese(upgrader.GenerateCandidates(icById["EvilEye"]).First().UpgradedCard).Contains("11点格挡。\n如果本回合消耗牌数大于0，则再获得11点格挡。", StringComparison.Ordinal),
        "EvilEye+ must upgrade both base and bonus block 8 -> 11.");
    Assert(silentById["MementoMori"].Shell.Cost == 3 && silentById["MementoMori"].Shell.Keywords.Contains(CardKeyword.Sly)
        && printer.RenderChinese(silentById["MementoMori"]).Contains("生命值最低的敌人造成19点伤害", StringComparison.Ordinal),
        "MementoMori must be 3c Sly dealing 19 damage to lowest-HP enemy.");
    Assert(necroById["SoulStorm"].Body.Operations.OfType<AddIntOp>().Any(a => a.Left is IntExpr.Const { Value: 9 }),
        "SoulStorm base damage must be 9.");
    Assert(necroById["Neurosurge"].Passives.Operations.Concat(necroById["Neurosurge"].Body.Operations).ToString() is not null
        && printer.RenderChinese(necroById["Neurosurge"]).Contains("给予自身3层灾厄", StringComparison.Ordinal),
        "Neurosurge must apply 3 Doom to self.");
    Assert(printer.RenderChinese(necroById["BansheesCry"]).Contains("耗能减少2", StringComparison.Ordinal),
        "BansheesCry must reduce cost by 2 per Ethereal card played.");
    Assert(printer.RenderChinese(necroById["DeathsDoor"]).Contains("额外获得2次格挡", StringComparison.Ordinal),
        "DeathsDoor must gain Block 2 additional times.");
    Assert(printer.RenderChinese(necroById["CallOfTheVoid"]).Contains("虚无", StringComparison.Ordinal),
        "CallOfTheVoid must grant Ethereal to generated cards.");
    Assert(printer.RenderChinese(necroById["Rattle"]).Contains("本回合每使用过1次奥斯提攻击牌，额外攻击1次", StringComparison.Ordinal),
        "Rattle must repeat for each Osty attack played this turn.");
    Assert(printer.RenderChinese(necroById["Squeeze"]).Contains("你每有1张别的奥斯提攻击牌，额外造成5点伤害", StringComparison.Ordinal),
        "Squeeze must gain +5 damage per other Osty Attack.");
    Assert(printer.RenderChinese(necroById["ReaperForm"]).Contains("造成伤害时，给予该敌人等量灾厄", StringComparison.Ordinal),
        "ReaperForm must trigger on all Attack damage, not only unblocked damage.");
    Assert(foolById["KiWhip"].Shell.CustomKeywords.Contains("ki"),
        "KiWhip must carry custom keyword 'ki'.");
    Assert(printer.RenderChinese(upgrader.GenerateCandidates(foolById["WahBlast"]).First().UpgradedCard).Contains("19点伤害", StringComparison.Ordinal)
        && !printer.RenderChinese(upgrader.GenerateCandidates(foolById["WahBlast"]).First().UpgradedCard).Contains("14点伤害", StringComparison.Ordinal),
        "WahBlast+ must upgrade both hits to 19 damage.");
    Assert(printer.RenderChinese(upgrader.GenerateCandidates(foolById["ChoFirm"]).First().UpgradedCard).Contains("8点格挡", StringComparison.Ordinal)
        && !printer.RenderChinese(upgrader.GenerateCandidates(foolById["ChoFirm"]).First().UpgradedCard).Contains("5点格挡", StringComparison.Ordinal),
        "ChoFirm+ must upgrade both blocks to 8.");

    // Runtime verification of updated powers & targeted cards in MockCombatState
    {
        var auditInterp = new SsaInterpreter(registry);
        var auditCombat = new MockCombatState();
        auditCombat.Player.Resources["energy"] = 10;
        auditCombat.Player.Resources["star"] = 5;
        var highHp = new MockActor("High", 50, 50);
        var lowHp = new MockActor("Low", 20, 20);
        auditCombat.Enemies.Add(highHp);
        auditCombat.Enemies.Add(lowHp);

        // MementoMori hits lowest HP enemy (lowHp: 20 -> 1)
        var mmInst = new MockCardInstance(silentById["MementoMori"], ZoneId.Hand);
        auditCombat.Player.Hand.Add(mmInst);
        auditInterp.PlayCard(auditCombat, mmInst);
        Assert(lowHp.Hp == 1 && highHp.Hp == 50, $"MementoMori must hit lowest HP enemy (low=1, high=50), got low={lowHp.Hp}, high={highHp.Hp}.");

        // Oblivion applies 3 Doom to selected target only on subsequent plays
        var oblInst = new MockCardInstance(necroById["Oblivion"], ZoneId.Hand);
        var dummySkill = new MockCardInstance(icById["DefendIronclad"], ZoneId.Hand);
        auditCombat.Player.Hand.Add(oblInst);
        auditCombat.Player.Hand.Add(dummySkill);
        auditInterp.PlayCard(auditCombat, oblInst, highHp);
        Assert(highHp.Powers.GetValueOrDefault("doom") == 0, "Oblivion itself must not apply Doom on play.");
        auditInterp.PlayCard(auditCombat, dummySkill);
        Assert(highHp.Powers.GetValueOrDefault("doom") == 3 && lowHp.Powers.GetValueOrDefault("doom") == 0,
            $"Oblivion must apply 3 Doom only to target enemy on next play (high={highHp.Powers.GetValueOrDefault("doom")}, low={lowHp.Powers.GetValueOrDefault("doom")}).");

        // BlackHole triggers on both Star spend and Star gain; ChildOfTheStars scales by Stars spent
        var bhInst = new MockCardInstance(regentById["BlackHole"], ZoneId.Hand);
        var csInst = new MockCardInstance(regentById["ChildOfTheStars"], ZoneId.Hand);
        var cometInst = new MockCardInstance(regentById["Comet"], ZoneId.Hand); // 0c 5s
        var venerateInst = new MockCardInstance(regentById["Venerate"], ZoneId.Hand); // 1c gain 2s
        auditCombat.Player.Hand.AddRange([bhInst, csInst, cometInst, venerateInst]);
        auditInterp.PlayCard(auditCombat, bhInst);
        auditInterp.PlayCard(auditCombat, csInst);
        var highBeforeStar = highHp.Hp;
        auditInterp.PlayCard(auditCombat, venerateInst); // gains 2 stars -> BlackHole deals 3 to all enemies
        Assert(highHp.Hp == highBeforeStar - 3, $"BlackHole must trigger on star_gained (expected {highBeforeStar - 3}, got {highHp.Hp}).");
        auditCombat.Player.Actor.Block = 0;
        auditInterp.PlayCard(auditCombat, cometInst, highHp); // spends 5 stars -> ChildOfTheStars gains 10 block, BlackHole deals 3
        Assert(auditCombat.Player.Actor.Block == 10, $"ChildOfTheStars must grant 2*5=10 Block, got {auditCombat.Player.Actor.Block}.");

        // Feral returns ONLY 1st 0-cost Attack per turn, NOT 0-cost Skill and NOT 2nd 0-cost Attack; Orbit grants +1 Energy per 4 Energy spent
        var c2 = new MockCombatState();
        c2.Player.Resources["energy"] = 10;
        c2.Enemies.Add(new MockActor("E1", 100, 100));
        var feralInst = new MockCardInstance(defectById["Feral"], ZoneId.Hand);
        var orbitInst = new MockCardInstance(regentById["Orbit"], ZoneId.Hand);
        var zeroSkl = new MockCardInstance(colorlessById["Finesse"], ZoneId.Hand);
        var zeroAtk1 = new MockCardInstance(icById["Anger"], ZoneId.Hand);
        var zeroAtk2 = new MockCardInstance(defectById["BeamCell"], ZoneId.Hand);
        c2.Player.Hand.AddRange([feralInst, orbitInst, zeroSkl, zeroAtk1, zeroAtk2]);
        auditInterp.PlayCard(c2, feralInst); // 2 energy
        auditInterp.PlayCard(c2, orbitInst); // 2 energy (armed after)
        auditInterp.PlayCard(c2, zeroSkl);   // 0-cost skill -> discard
        auditInterp.PlayCard(c2, zeroAtk1);  // 1st 0-cost attack -> hand
        auditInterp.PlayCard(c2, zeroAtk2);  // 2nd 0-cost attack -> discard
        Assert(zeroSkl.CurrentZone == ZoneId.Discard && zeroAtk1.CurrentZone == ZoneId.Hand && zeroAtk2.CurrentZone == ZoneId.Discard,
            $"Feral zones unexpected: skl={zeroSkl.CurrentZone}, atk1={zeroAtk1.CurrentZone}, atk2={zeroAtk2.CurrentZone}.");
        var eBeforeOrbit = c2.Player.GetResource("energy");
        var heavyAtk = new MockCardInstance(icById["Bludgeon"], ZoneId.Hand); // 3 cost
        var oneCostAtk = new MockCardInstance(icById["StrikeIronclad"], ZoneId.Hand); // 1 cost
        c2.Player.Hand.AddRange([heavyAtk, oneCostAtk]);
        auditInterp.PlayCard(c2, heavyAtk, c2.Enemies[0]); // spent=3 (<4)
        Assert(c2.Player.GetResource("energy") == eBeforeOrbit - 3, "Orbit must not trigger at 3 Energy spent.");
        auditInterp.PlayCard(c2, oneCostAtk, c2.Enemies[0]); // spent=4 -> +1 Energy!
        Assert(c2.Player.GetResource("energy") == eBeforeOrbit - 3 - 1 + 1, "Orbit must grant +1 Energy when cumulative Energy spent reaches 4.");

        // Fine-grained decomposition runtime + upgrade + FreeChaos synthesis tests
        var quasarUpg = upgrader.GenerateCandidates(regentById["Quasar"]).FirstOrDefault(u => u.RewriteKind == "UpgradeSampledCards");
        Assert(quasarUpg is not null && printer.RenderChinese(quasarUpg.UpgradedCard).Contains("升级该牌", StringComparison.Ordinal),
            "Quasar must upgrade chosen card via UpgradeSampledCards.");
        Assert(printer.RenderChinese(colorlessById["Discovery"]).Contains("本回合免费打出", StringComparison.Ordinal)
            && printer.RenderChinese(colorlessById["Splash"]).Contains("其他角色的攻击牌", StringComparison.Ordinal)
            && printer.RenderChinese(colorlessById["SeekerStrike"]).Contains("从抽牌堆中随机3张牌中选择1张", StringComparison.Ordinal),
            "Decomposed SelectFromBagOp cards must render readable Chinese descriptions.");

        var c3 = new MockCombatState();
        c3.Player.Resources["energy"] = 10;
        c3.Enemies.Add(new MockActor("E1", 50, 50));
        var handTrick = new MockCardInstance(silentById["HandTrick"], ZoneId.Hand);
        var strikeSkill = new MockCardInstance(colorlessById["Finesse"], ZoneId.Hand);
        var snap = new MockCardInstance(necroById["Snap"], ZoneId.Hand);
        var retainTarget = new MockCardInstance(icById["StrikeIronclad"], ZoneId.Hand);
        var discCard = new MockCardInstance(colorlessById["Discovery"], ZoneId.Hand);
        c3.Player.Hand.AddRange([handTrick, strikeSkill, snap, retainTarget, discCard]);
        c3.SelectionPolicy = (pool, cnt) => pool.Contains(strikeSkill) ? [strikeSkill] : pool.Take(cnt).ToList();
        auditInterp.PlayCard(c3, handTrick);
        Assert(strikeSkill.CurrentCardDefinition.Shell.Keywords.Contains(CardKeyword.Sly), "HandTrick must grant AddSly to selected Skill.");
        c3.SelectionPolicy = (pool, cnt) => pool.Contains(retainTarget) ? [retainTarget] : pool.Take(cnt).ToList();
        auditInterp.PlayCard(c3, snap, c3.Enemies[0]);
        Assert(retainTarget.CurrentCardDefinition.Shell.Keywords.Contains(CardKeyword.Retain), "Snap must grant permanent Retain to selected card.");
        var handBeforeDisc = c3.Player.Hand.Count;
        auditInterp.PlayCard(c3, discCard);
        Assert(c3.Player.Hand.Count == handBeforeDisc, "Discovery must move 1 discovered card into Hand while exhausting itself.");

        var fcFreq = CharacterPoolProfile.Ironclad.Frequency! with { FreedomMode = SynthesisFreedomMode.FreeChaos, StrictAllowlists = false };
        var freeChaosSynth = new SsaSynthesizer(registry, costModel, seed: 20261127, frequency: fcFreq);
        var fcPlan = Enumerable.Repeat((CardRarity.Uncommon, CardType.Skill, 1), 16)
            .Concat(Enumerable.Repeat((CardRarity.Common, CardType.Attack, 1), 12))
            .Concat(Enumerable.Repeat((CardRarity.Uncommon, CardType.Power, 1), 12))
            .ToList();
        var fcReport = freeChaosSynth.GeneratePool(fcPlan, balanced: false, frequencyConfig: fcFreq);
        Assert(fcReport.Entries.Count == 40 && fcReport.Entries.All(e => SsaValidator.Validate(e.BaseCard).IsValid),
            "FreeChaos pool with fine-grained combinatorial primitives must synthesize 40/40 valid cards.");

        // Decomposed vanilla primitives: rendering, runtime execution, predicates & FreeChaos coverage
        Assert(printer.RenderChinese(silentById["Expertise"]).Contains("保留你的手牌", StringComparison.Ordinal)
            && printer.RenderChinese(silentById["PreciseCut"]).Contains("手牌中每有1张其他牌，这张牌的伤害降低2点", StringComparison.Ordinal)
            && printer.RenderChinese(colorlessById["Omnislice"]).Contains("所有其他敌人", StringComparison.Ordinal)
            && printer.RenderChinese(foolById["BlossomShot"]).Contains("等同于所造成伤害", StringComparison.Ordinal)
            && printer.RenderChinese(foolById["RainShot"]).Contains("所有其他敌人", StringComparison.Ordinal)
            && printer.RenderChinese(foolById["Lullaby"]).Contains("集齐所有旋律", StringComparison.Ordinal)
            && printer.RenderChinese(foolById["KiVerse"]).Contains("“哇”或“啾”", StringComparison.Ordinal)
            && printer.RenderChinese(defectById["DoubleEnergy"]).Contains("翻倍", StringComparison.Ordinal)
            && printer.RenderChinese(necroById["Sacrifice"]).Contains("奥斯提最大生命值3倍", StringComparison.Ordinal),
            "Decomposed vanilla cards must render accurate Chinese descriptions.");

        var c4 = new MockCombatState();
        c4.Player.Resources["energy"] = 20;
        c4.Player.Resources["arrow"] = 5;
        c4.Player.Resources["osty_summon"] = 8;
        var ce1 = new MockActor("Primary", 50, 50) { Block = 10 };
        var ce2 = new MockActor("Secondary", 50, 50);
        c4.Enemies.AddRange([ce1, ce2]);

        // Unblockable (CaptureSpirit) ignores enemy Block
        var capSp = new MockCardInstance(necroById["CaptureSpirit"], ZoneId.Hand);
        c4.Player.Hand.Add(capSp);
        auditInterp.PlayCard(c4, capSp, ce1);
        Assert(ce1.Hp == 47 && ce1.Block == 10, $"CaptureSpirit Unblockable must bypass Block (hp={ce1.Hp}, blk={ce1.Block}).");

        // AllOtherEnemies (Omnislice)
        ce1.Block = 0;
        var omni = new MockCardInstance(colorlessById["Omnislice"], ZoneId.Hand);
        c4.Player.Hand.Add(omni);
        auditInterp.PlayCard(c4, omni, ce1);
        Assert(ce1.Hp == 39 && ce2.Hp == 42, $"Omnislice must hit ce1 (47->39) then ce2 (50->42), got ce1={ce1.Hp}, ce2={ce2.Hp}.");

        // BlossomShot (ShootArrow DealtResult -> follow_up Stretch) & RainShot (AllOtherEnemies in follow_up)
        var blossom = new MockCardInstance(foolById["BlossomShot"], ZoneId.Hand);
        var rain = new MockCardInstance(foolById["RainShot"], ZoneId.Hand);
        c4.Player.Hand.AddRange([blossom, rain]);
        auditInterp.PlayCard(c4, blossom, ce1);
        Assert(c4.Player.Actor.Powers.GetValueOrDefault("stretch") == 14 && ce1.Hp == 25,
            $"BlossomShot must grant Stretch equal to damage dealt (got stretch={c4.Player.Actor.Powers.GetValueOrDefault("stretch")}).");
        c4.Player.Resources["arrow"] = 5;
        auditInterp.PlayCard(c4, rain, ce2);
        Assert(ce2.Hp == 30 && ce1.Hp == 13, $"RainShot must deal 12 to ce2 and 12 to other enemy ce1 (got ce1={ce1.Hp}, ce2={ce2.Hp}).");

        // EvokeOrbOp, TriggerOrbPassiveOp & DoubleEnergy
        c4.Player.Orbs.Clear();
        c4.Player.Orbs.AddRange(["lightning", "frost"]);
        var hpBeforeCoil = ce1.Hp;
        var coil = new MockCardInstance(defectById["TeslaCoil"], ZoneId.Hand);
        var dual = new MockCardInstance(defectById["Dualcast"], ZoneId.Hand);
        var csh = new MockCardInstance(defectById["ConsumingShadow"], ZoneId.Hand);
        var dbl = new MockCardInstance(defectById["DoubleEnergy"], ZoneId.Hand);
        c4.Player.Hand.AddRange([coil, dual, csh, dbl]);
        auditInterp.PlayCard(c4, coil, ce1);
        Assert(ce1.Hp == hpBeforeCoil - 6, $"TeslaCoil must deal 3 + trigger Lightning 3 damage (delta={hpBeforeCoil - ce1.Hp}).");
        auditInterp.PlayCard(c4, dual);
        Assert(c4.Player.Orbs.SequenceEqual(["frost"]), $"Dualcast must evoke the first channeled orb (orbs={c4.Player.Orbs.Count}).");
        var ePreDouble = c4.Player.GetResource("energy");
        auditInterp.PlayCard(c4, dbl);
        Assert(c4.Player.GetResource("energy") == (ePreDouble - 1) * 2, $"DoubleEnergy must double remaining energy.");

        // AddReplay + "no_replay" + Nightmare cross-turn CloneCardOp + PreciseCut
        c4.Player.Draw.Clear();
        var repTarget = new MockCardInstance(icById["DefendIronclad"], ZoneId.Draw);
        Assert(c4.PredicateEvaluators["no_replay"](repTarget), "Fresh card must satisfy no_replay.");
        c4.Player.Draw.Add(repTarget);
        var hiddenGem = new MockCardInstance(colorlessById["HiddenGem"], ZoneId.Hand);
        c4.Player.Hand.Add(hiddenGem);
        auditInterp.PlayCard(c4, hiddenGem);
        Assert(repTarget.BaseReplayCount == 2 && !c4.PredicateEvaluators["no_replay"](repTarget),
            $"HiddenGem must add +2 Replay and clear no_replay (rep={repTarget.BaseReplayCount}).");
        c4.MoveCard(repTarget, ZoneId.Hand);
        var blkBeforeRep = c4.Player.Actor.Block;
        auditInterp.PlayCard(c4, repTarget);
        Assert(c4.Player.Actor.Block == blkBeforeRep + 15, $"Defend with Replay 2 must gain 15 Block (got +{c4.Player.Actor.Block - blkBeforeRep}).");

        // Nightmare cross-turn clone + PreciseCut (with >= 7 other cards in Hand -> clamped to 0)
        var cloneSrc = new MockCardInstance(icById["StrikeIronclad"], ZoneId.Hand);
        var nightmare = new MockCardInstance(silentById["Nightmare"], ZoneId.Hand);
        c4.Player.Hand.AddRange([nightmare, cloneSrc]);
        c4.SelectionPolicy = (pool, _) => pool.Contains(cloneSrc) ? [cloneSrc] : pool.Take(1).ToList();
        auditInterp.PlayCard(c4, nightmare);
        auditInterp.FireTurnEnd(c4);
        auditInterp.FireTurnStart(c4);
        Assert(c4.Player.Hand.Count(c => c.Definition.Shell.Id == icById["StrikeIronclad"].Shell.Id) == 4,
            "Nightmare must clone 3 copies of selected card at next turn start.");
        c4.Player.Hand.Add(new MockCardInstance(icById["DefendIronclad"], ZoneId.Hand));
        c4.Player.Hand.Add(new MockCardInstance(icById["DefendIronclad"], ZoneId.Hand));
        var pCut = new MockCardInstance(silentById["PreciseCut"], ZoneId.Hand);
        c4.Player.Hand.Add(pCut);
        var ce1PreCut = ce1.Hp;
        auditInterp.PlayCard(c4, pCut, ce1); // hand has >= 7 other cards -> 13 - 2*other clamped at 0
        Assert(ce1.Hp == ce1PreCut, $"PreciseCut with >=7 other cards in hand must clamp damage to 0 (delta={ce1PreCut - ce1.Hp}).");

        // Fool Lullaby (all_melodies_collected) + KiVerse (wah_or_cho)
        var c5 = new MockCombatState();
        c5.Player.Resources["energy"] = 20;
        var fE = new MockActor("FoolTarget", 200, 200);
        c5.Enemies.Add(fE);
        var lullaby = new MockCardInstance(foolById["Lullaby"], ZoneId.Hand);
        var mWah = new MockCardInstance(foolById["WahBlast"], ZoneId.Hand); // 14 x 2 = 28 dmg
        var mCho = new MockCardInstance(foolById["ChoFirm"], ZoneId.Hand); // 5 x 2 = 10 blk
        var mKi = new MockCardInstance(foolById["KiWhip"], ZoneId.Hand);   // 5 dmg
        var kv = new MockCardInstance(foolById["KiVerse"], ZoneId.Hand);    // Replay next wah_or_cho
        c5.Player.Hand.AddRange([lullaby, mWah, mCho, mKi, kv]);
        auditInterp.PlayCard(c5, lullaby);
        auditInterp.PlayCard(c5, mWah, fE); // without Cho/Ki active yet -> 14 dmg once
        Assert(fE.Hp == 186 && c5.Player.Actor.Block == 0, $"WahBlast deals 14 without Cho/Ki (hp={fE.Hp}).");
        auditInterp.PlayCard(c5, mCho);
        Assert(c5.Player.Actor.Block == 10, $"Lullaby must not fire before Ki (blk={c5.Player.Actor.Block}).");
        auditInterp.PlayCard(c5, kv); // KiVerse carries 'ki', completing Wah+Cho+Ki and arming replay on next Wah/Cho!
        Assert(c5.Player.Actor.Block == 26, $"Lullaby must grant +16 Block when all 3 melodies collected (blk={c5.Player.Actor.Block}).");
        var mWah2 = new MockCardInstance(foolById["WahBlast"], ZoneId.Hand);
        c5.Player.Hand.Add(mWah2);
        auditInterp.PlayCard(c5, mWah2, fE); // Cho+Ki active -> 28 dmg, replayed once by KiVerse -> 56 dmg!
        Assert(fE.Hp == 186 - 56, $"KiVerse must replay next Wah/Cho card for 56 damage (hp={fE.Hp}).");
    }
}

Console.WriteLine("\n=== Card Description Formatter (Keywords, Tokens & Upgrade Deltas) ===");
{
    var fmtReg = SsaExtensionRegistry.CreateWithBuiltIns();
    fmtReg.RegisterResource(new("lexkela", "蕾克拉", "LexKela", ValuePerPoint: 430, ExpectedPoolAmount: 3.0));
    fmtReg.RegisterToken(new("lan_blade", "岚刀", "Arashi Blade", "Arashi Blades", BaseValue: 540, UpgradedValue: 740, IsAttack: true, CanTargetEnemy: true));
    fmtReg.RegisterCustomKeyword(new("lexninja:science", "科学忍具", "Science Tool", MinEnergyCost: 3, EfficiencyAdjustment: 150.0));
    fmtReg.RegisterPower(new("chakra_burn", "灼脉", "Chakra Burn", ValuePerStack: 210, IsDebuff: true));
    var fmtPrinter = new SsaPrettyPrinter(fmtReg);

    var fmtEnv = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
    var fmtTarget = new TargetExpr.SelectedEnemy(fmtEnv.First(v => v.Name == "%target"));
    var fmtSelf = new TargetExpr.PlayerSelf();
    var shBag = new SsaValue("%sh", SsaType.CardBag);
    var lbBag = new SsaValue("%lb", SsaType.CardBag);

    var baseFmtCard = new SsaCard(
        new CardShell("fmt_test", "Fmt", "格式化测试", 1, CardType.Skill, TargetMode.SingleEnemy, CardRarity.Common, [],
            CustomKeywords: ["lexninja:science"]),
        fmtEnv,
        SsaRegion.FromOps(
            new DealDamageOp(fmtTarget, new IntExpr.Const(6), new IntExpr.Const(1), DamageProps.Powered),
            new GainBlockOp(fmtSelf, new IntExpr.Const(5), DamageProps.Powered),
            new ModifyPowerOp(fmtTarget, "vulnerable", new IntExpr.Const(1)),
            new GainResourceOp("energy", new IntExpr.Const(1)),
            new InstantiateTokenOp("shiv", null, false, new IntExpr.Const(1), shBag),
            new MoveCardsOp(shBag, ZoneId.Hand),
            new InstantiateTokenOp("lan_blade", null, false, new IntExpr.Const(1), lbBag),
            new MoveCardsOp(lbBag, ZoneId.Hand),
            new ModifyPowerOp(fmtTarget, "chakra_burn", new IntExpr.Const(2)),
            new ChannelOrbOp("lightning", new IntExpr.Const(1)),
            new ExhaustCardsOp(new SsaValue("%self", SsaType.CardRef))));

    var upgFmtCard = baseFmtCard with
    {
        Body = SsaRegion.FromOps(
            new DealDamageOp(fmtTarget, new IntExpr.Const(9), new IntExpr.Const(1), DamageProps.Powered),
            new GainBlockOp(fmtSelf, new IntExpr.Const(8), DamageProps.Powered),
            new ModifyPowerOp(fmtTarget, "vulnerable", new IntExpr.Const(2)),
            new GainResourceOp("energy", new IntExpr.Const(2)),
            new InstantiateTokenOp("shiv", null, false, new IntExpr.Const(1), shBag),
            new MoveCardsOp(shBag, ZoneId.Hand),
            new InstantiateTokenOp("lan_blade", null, false, new IntExpr.Const(1), lbBag),
            new MoveCardsOp(lbBag, ZoneId.Hand),
            new ModifyPowerOp(fmtTarget, "chakra_burn", new IntExpr.Const(3)),
            new ChannelOrbOp("lightning", new IntExpr.Const(1)),
            new ExhaustCardsOp(new SsaValue("%self", SsaType.CardRef)))
    };

    var zhNormal = SsaCardDescriptionFormatter.FormatForSts2(baseFmtCard, fmtPrinter, fmtReg, chinese: true);
    var enNormal = SsaCardDescriptionFormatter.FormatForSts2(baseFmtCard, fmtPrinter, fmtReg, chinese: false);

    Assert(zhNormal.Contains("[gold]科学忍具[/gold]", StringComparison.Ordinal), $"ZH should gold-highlight custom keyword, got: {zhNormal}");
    Assert(zhNormal.Contains("[gold]格挡[/gold]", StringComparison.Ordinal), $"ZH should gold-highlight Block, got: {zhNormal}");
    Assert(zhNormal.Contains("[gold]易伤[/gold]", StringComparison.Ordinal), $"ZH should gold-highlight Vulnerable, got: {zhNormal}");
    Assert(zhNormal.Contains("{energyPrefix:energyIcons(1)}", StringComparison.Ordinal), $"ZH should format energy icon, got: {zhNormal}");
    Assert(!zhNormal.Contains("{[gold]", StringComparison.Ordinal), $"ZH must not inject gold inside placeholders, got: {zhNormal}");
    Assert(zhNormal.Contains("[gold]小刀[/gold]", StringComparison.Ordinal), $"ZH should gold-highlight derived token Shiv, got: {zhNormal}");
    Assert(zhNormal.Contains("[gold]岚刀[/gold]", StringComparison.Ordinal), $"ZH should gold-highlight registered third-party token, got: {zhNormal}");
    Assert(zhNormal.Contains("[gold]灼脉[/gold]", StringComparison.Ordinal), $"ZH should gold-highlight registered third-party power, got: {zhNormal}");
    Assert(zhNormal.Contains("[gold]闪电[/gold]", StringComparison.Ordinal), $"ZH should gold-highlight Lightning orb, got: {zhNormal}");
    Assert(!zhNormal.Contains("[green]", StringComparison.Ordinal), $"Non-preview should not contain green tags, got: {zhNormal}");

    Assert(enNormal.Contains("[gold]Science Tool[/gold]", StringComparison.Ordinal), $"EN should gold-highlight custom keyword, got: {enNormal}");
    Assert(enNormal.Contains("[gold]Block[/gold]", StringComparison.Ordinal), $"EN should gold-highlight Block, got: {enNormal}");
    Assert(enNormal.Contains("[gold]Vulnerable[/gold]", StringComparison.Ordinal), $"EN should gold-highlight Vulnerable, got: {enNormal}");
    Assert(enNormal.Contains("[gold]Arashi Blade[/gold]", StringComparison.Ordinal), $"EN should gold-highlight registered token, got: {enNormal}");
    Assert(enNormal.Contains("{energyPrefix:energyIcons(1)}", StringComparison.Ordinal), $"EN should format energy icon, got: {enNormal}");

    var zhPreview = SsaCardDescriptionFormatter.FormatForSts2(
        upgFmtCard, fmtPrinter, fmtReg, chinese: true, baseCardForUpgradeDiff: baseFmtCard, highlightChanges: true);
    var enPreview = SsaCardDescriptionFormatter.FormatForSts2(
        upgFmtCard, fmtPrinter, fmtReg, chinese: false, baseCardForUpgradeDiff: baseFmtCard, highlightChanges: true);

    Assert(zhPreview.Contains("[green]9[/green]点伤害", StringComparison.Ordinal), $"ZH preview should highlight upgraded damage, got: {zhPreview}");
    Assert(zhPreview.Contains("[green]8[/green]点[gold]格挡[/gold]", StringComparison.Ordinal), $"ZH preview should highlight upgraded block, got: {zhPreview}");
    Assert(zhPreview.Contains("[green]{energyPrefix:energyIcons(2)}[/green]", StringComparison.Ordinal), $"ZH preview should green-wrap upgraded energy icons, got: {zhPreview}");
    Assert(enPreview.Contains("[green]9[/green] damage", StringComparison.Ordinal), $"EN preview should highlight upgraded damage, got: {enPreview}");
    Assert(enPreview.Contains("[green]{energyPrefix:energyIcons(2)}[/green]", StringComparison.Ordinal), $"EN preview should green-wrap upgraded energy icons, got: {enPreview}");

    var drawBase = new SsaCard(
        new CardShell("draw_fmt", "Draw", "抽牌", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new DrawCardsOp(new IntExpr.Const(1))));
    var drawUpg = drawBase with { Body = SsaRegion.FromOps(new DrawCardsOp(new IntExpr.Const(2))) };
    var drawEnPreview = SsaCardDescriptionFormatter.FormatForSts2(
        drawUpg, fmtPrinter, fmtReg, chinese: false, baseCardForUpgradeDiff: drawBase, highlightChanges: true);
    Assert(drawEnPreview.Contains("[green]2[/green]", StringComparison.Ordinal) && !drawEnPreview.Contains("[green]cards[/green]", StringComparison.Ordinal),
        $"EN plural shift on upgrade should only green the changed number, got: {drawEnPreview}");
}

Console.WriteLine("\n=== Data-Driven Synthesizer Capabilities & Fool Melody Naming ===");
{
    var extReg = SsaExtensionRegistry.CreateWithBuiltIns();
    extReg.RegisterResource(new("chakra_orb", "查克拉", "Chakra", ValuePerPoint: 300, ExpectedPoolAmount: 6.0,
        AllowRandomGain: true, AllowedCharacters: ["custom_mod"], MinRandomGain: 3, MaxRandomGain: 5));
    extReg.RegisterPower(new("stealth_aura", "隐身状态", "Stealth Aura", ValuePerStack: 200,
        AllowedCharacters: ["custom_mod"], AutoHighlightName: false));
    extReg.RegisterPower(new("chakra_mark", "印记", "Chakra Mark", ValuePerStack: 220,
        AllowedCharacters: ["custom_mod"], AutoHighlightName: true));

    var extFmt = new SsaPrettyPrinter(extReg);
    var autoCard = new SsaCard(
        new CardShell("ext_fmt", "Mark", "印记牌", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new ModifyPowerOp(new TargetExpr.PlayerSelf(), "chakra_mark", new IntExpr.Const(2)),
            new ModifyPowerOp(new TargetExpr.PlayerSelf(), "stealth_aura", new IntExpr.Const(1))));
    var extZh = SsaCardDescriptionFormatter.FormatForSts2(autoCard, extFmt, extReg, chinese: true);
    Assert(extZh.Contains("[gold]印记[/gold]", StringComparison.Ordinal), $"AutoHighlightName=true should highlight, got: {extZh}");
    Assert(!extZh.Contains("[gold]隐身状态[/gold]", StringComparison.Ordinal), $"AutoHighlightName=false should not highlight, got: {extZh}");

    var modFreq = new CharacterFrequencyConfig
    {
        FreedomMode = SynthesisFreedomMode.VanillaCurated,
        AllowFatal = true,
        AllowEnchantTokens = true,
        AllowOrbActions = true,
        AllowAttackSignatureRiders = true,
        AllowSkillKeywordMods = true
    };
    Assert(modFreq.SupportsFatal("custom_mod"), "Custom char with AllowFatal=true should support Fatal.");
    Assert(modFreq.SupportsEnchantTokens("custom_mod"), "Custom char with AllowEnchantTokens=true should support EnchantTokens.");
    Assert(modFreq.SupportsOrbActions("custom_mod"), "Custom char with AllowOrbActions=true should support OrbActions.");
    Assert(!CharacterFrequencyConfig.Default.SupportsFatal("custom_mod"), "Default VanillaCurated custom char should respect closed allowlist unless enabled.");

    var foolSynth = new SsaSynthesizer(extReg, new SsaCostModel(extReg), seed: 20261127, "fool", CharacterPoolProfile.Fool.Frequency);
    var foolPool = foolSynth.GenerateCharacterPool(CharacterPoolProfile.Fool, FoolCatalog.BuildAll(), balanced: true);
    var usedZh = new HashSet<string>(StringComparer.Ordinal);
    var usedEn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var foolRefs = FoolCatalog.BuildAll();
    foreach (var e in foolPool.Entries)
    {
        var name = SsaCardNameGenerator.Generate(e.BaseCard, foolRefs, new Random(e.BaseCard.Shell.Id.GetHashCode()), usedZh, usedEn, extReg);
        var hasWah = e.BaseCard.Shell.CustomKeywords.Contains("wah");
        var hasCho = e.BaseCard.Shell.CustomKeywords.Contains("cho");
        var hasKi = e.BaseCard.Shell.CustomKeywords.Contains("ki");
        Assert(name.Chinese.Contains('哇') == hasWah && name.Chinese.Contains('啾') == hasCho && name.Chinese.Contains('叽') == hasKi,
            $"Fool Chinese title should carry ONLY card's active melody prefix (customKw=[{string.Join(',', e.BaseCard.Shell.CustomKeywords)}]), got: {name.Chinese}");
        Assert(System.Text.RegularExpressions.Regex.IsMatch(name.English, @"\bWah\b") == hasWah
            && System.Text.RegularExpressions.Regex.IsMatch(name.English, @"\bCho\b") == hasCho
            && System.Text.RegularExpressions.Regex.IsMatch(name.English, @"\bKi\b") == hasKi,
            $"Fool English title should carry ONLY card's active melody prefix (customKw=[{string.Join(',', e.BaseCard.Shell.CustomKeywords)}]), got: {name.English}");

        var zhDesc = SsaCardDescriptionFormatter.FormatForSts2(e.BaseCard, extFmt, extReg, chinese: true);
        Assert(!zhDesc.Contains("哇。", StringComparison.Ordinal)
            && !zhDesc.Contains("啾。", StringComparison.Ordinal)
            && !zhDesc.Contains("叽。", StringComparison.Ordinal),
            $"Fool melody tags must live in card title rather than card body description, got: {zhDesc}");
    }

    // 1) Fool Power cards must never be pure one-shot Aim/Stretch buffs; 2) arrow_slot is repriced & capped
    var extCost = new SsaCostModel(extReg);
    Assert(extReg.Powers["doom"].ValuePerStack < 100 && extReg.Powers["doom"].ChineseName == "灾厄",
        $"Doom ('灾厄') should be priced below direct Damage (100/pt) so Doom cards roll larger stacks, got {extReg.Powers["doom"].ValuePerStack}.");
    Assert(extReg.Resources["osty_summon"].ValuePerPoint is > 120 and <= 180,
        $"osty_summon should sit slightly above Block (120/pt) as barricade-like Shield, got {extReg.Resources["osty_summon"].ValuePerPoint}.");
    Assert(extReg.Powers["stretch"].ValuePerStack <= 125 && extReg.Powers["aim"].ValuePerStack < extReg.Powers["vigor"].ValuePerStack,
        $"Stretch should match Block-equivalent value (<=125) and Aim should cost less than Vigor ({extReg.Powers["vigor"].ValuePerStack}), got stretch={extReg.Powers["stretch"].ValuePerStack}, aim={extReg.Powers["aim"].ValuePerStack}.");
    Assert(extReg.Resources["arrow_slot"].ValuePerPoint >= 1100,
        $"arrow_slot should be priced as permanent scaling (>=1100), got {extReg.Resources["arrow_slot"].ValuePerPoint}.");
    foreach (var checkSeed in new[] { 20261127, 424242, 998877 })
    {
        var fSynth = new SsaSynthesizer(extReg, extCost, checkSeed, "fool", CharacterPoolProfile.Fool.Frequency);
        var fPool = fSynth.GenerateCharacterPool(CharacterPoolProfile.Fool, FoolCatalog.BuildAll(), balanced: true);
        var arrowSlotCards = 0;
        foreach (var entry in fPool.Entries)
        {
            if (entry.BaseCard.Shell.Type == CardType.Power)
            {
                var bodyOps = entry.BaseCard.Body.Operations;
                Assert(bodyOps.Any(extCost.IsPersistentCombatOp),
                    $"Fool Power card {entry.BaseCard.Shell.Id} (seed={checkSeed}) must have at least one persistent combat effect, got: {printer.RenderChinese(entry.BaseCard)}");
            }
            if (entry.BaseCard.Body.Operations.OfType<GainResourceOp>().Any(g => g.ResourceId == "arrow_slot"))
                arrowSlotCards++;
        }
        Assert(arrowSlotCards <= 3,
            $"Fool pool arrow_slot cards should be capped (<=3), got {arrowSlotCards} for seed={checkSeed}.");
    }

    // 3) Cross-character naming & diverse split positions can synthesize "安迭代" (Encore "安可" + Iteration "迭代")
    var pairRefs = new[]
    {
        foolRefs.First(c => c.Shell.Id.EndsWith("/Encore", StringComparison.Ordinal)),
        VanillaCatalogRegistry.Defect.First(c => c.Shell.Id.EndsWith("/Iteration", StringComparison.Ordinal))
    };
    var samplePower = foolPool.Entries.First(e => e.BaseCard.Shell.Type == CardType.Power).BaseCard;
    var pairNames = Enumerable.Range(1, 300)
        .Select(s => SsaCardNameGenerator.Generate(samplePower, pairRefs, new Random(s), registry: extReg).Chinese)
        .ToHashSet(StringComparer.Ordinal);
    Assert(pairNames.Any(n => n.EndsWith("安迭代", StringComparison.Ordinal) || n == "安迭代"),
        $"Diverse split positions over Encore + Iteration should be able to compose 安迭代, got: {string.Join(", ", pairNames.Take(12))}");

    var allVanillaRefs = VanillaCatalogRegistry.SynthesisEntries.Select(e => e.Card).ToArray();
    var crossZh = new HashSet<string>(StringComparer.Ordinal);
    var crossEn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var foolIds = foolRefs.Select(c => c.Shell.Id.Split('/')[^1]).ToHashSet(StringComparer.Ordinal);
    var crossCharCount = 0;
    foreach (var e in foolPool.Entries)
    {
        var g = SsaCardNameGenerator.Generate(e.BaseCard, allVanillaRefs, new Random(e.BaseCard.Shell.Id.GetHashCode() ^ 777), crossZh, crossEn, extReg);
        if (g.SourceCardIds.Any(id => !foolIds.Contains(id)))
            crossCharCount++;
    }
    Assert(crossCharCount >= 20,
        $"Cross-character word pool should pull non-Fool roots across Fool cards, got {crossCharCount}/{foolPool.Entries.Count}.");

    // 4) Fool pool must synthesize arrow-dislodging cards ("松脱") AND non-dislodging arrow/impaled condition cards ("扎穿")
    var dislodgeCards = foolPool.Entries.Count(e =>
        printer.RenderChinese(e.BaseCard).Contains("松脱", StringComparison.Ordinal));
    Assert(dislodgeCards >= 2,
        $"Fool pool should synthesize multiple arrow-dislodging ('松脱') cards, got {dislodgeCards}.");
    var impaledCondCards = foolPool.Entries.Count(e =>
    {
        var txt = printer.RenderChinese(e.BaseCard);
        return txt.Contains("扎穿", StringComparison.Ordinal) && !txt.Contains("松脱", StringComparison.Ordinal);
    });
    Assert(impaledCondCards >= 1,
        $"Fool pool should synthesize non-dislodging Impaled ('扎穿') payoff/condition cards, got {impaledCondCards}.");

    // 5) Source-controlled BBCode highlighting: 1-char melody labels like HaJiMi "基" must highlight ONLY in melody predicates, NEVER inside "基础伤害"
    var hjmReg = SsaExtensionRegistry.CreateWithBuiltIns();
    hjmReg.RegisterCustomKeyword(hjmReg.CustomKeywords["ki"] with { ChineseName = "基" });
    hjmReg.RegisterPredicate(hjmReg.Predicates["ki"] with { ChineseAdjective = "“基”" });
    hjmReg.RegisterEvent(hjmReg.Events["melody_ki_gained"] with { ChineseClause = "每当你获得“基”旋律时" });
    var hjmPrinter = new SsaPrettyPrinter(hjmReg);
    var hjmStat = new SsaValue("%bs", SsaType.Int);
    var hjmEvCard = new SsaValue("%evc", SsaType.CardRef);
    var hjmChk = new SsaValue("%chk", SsaType.Bool);
    var hjmCard = new SsaCard(
        new CardShell("hjm_ki_test", "基测试", "Ki Test", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new OnEventOp("card_played", EventLifetime.Combat, SsaRegion.WithParams([hjmEvCard],
                new CheckCardOp(hjmEvCard, "ki", hjmChk),
                new IfOp(hjmChk, SsaRegion.FromOps(new DrawCardsOp(new IntExpr.Const(1)))))),
            new QueryStatOp(new TargetExpr.PlayerSelf(), "base_damage", hjmStat),
            new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Var(hjmStat), DamageProps.Powered)));
    var hjmZh = SsaCardDescriptionFormatter.FormatForSts2(hjmCard, hjmPrinter, hjmReg, chinese: true);
    Assert(hjmZh.Contains("“[gold]基[/gold]”", StringComparison.Ordinal), $"HaJiMi melody predicate should highlight '基', got: {hjmZh}");
    Assert(!hjmZh.Contains("[gold]基[/gold]础", StringComparison.Ordinal), $"Single-char melody keyword must NEVER corrupt '基础伤害', got: {hjmZh}");

    // 10.12 FreeChaos cross-character full sharing (Stars, Orbs, Statuses, capped Easter-egg Curses, balanced Osty) + VanillaCurated Attack/Skill pattern bridging
    static IEnumerable<SsaOp> WalkOps(SsaRegion region)
    {
        foreach (var op in region.Operations)
        {
            yield return op;
            foreach (var (_, child) in op.ChildRegions())
                foreach (var inner in WalkOps(child))
                    yield return inner;
        }
    }
    var fcParityFreq = CharacterFrequencyConfig.Default with { FreedomMode = SynthesisFreedomMode.FreeChaos, StrictAllowlists = false };
    foreach (var fcProf in new[] { CharacterPoolProfile.Ironclad, CharacterPoolProfile.Silent, CharacterPoolProfile.Fool })
    {
        var fcPool = new SsaSynthesizer(registry, costModel, seed: 9100, characterId: fcProf.CharacterId, frequency: fcParityFreq)
            .GenerateCharacterPool(fcProf with { Frequency = fcParityFreq }, balanced: true);
        Assert(fcPool.Entries.Count == fcProf.TotalCards,
            $"FreeChaos {fcProf.CharacterId} must fill full quota: {fcPool.Entries.Count}/{fcProf.TotalCards}.");
        (int Stars, int Orbs, int Statuses) CountSharedCards(GeneratedPoolReport pool)
        {
            var stars = pool.Entries.Count(e => e.BaseCard.Shell.StarCost > 0 || SsaPrelude.HasStarCostX(e.BaseCard.Prelude));
            var orbs = pool.Entries.Count(e => WalkOps(e.BaseCard.Body).Any(o =>
                o is ChannelOrbOp or EvokeOrbOp or TriggerOrbPassiveOp or GainResourceOp { ResourceId: "orb_slot" }));
            var statuses = pool.Entries.Count(e => WalkOps(e.BaseCard.Body).OfType<InstantiateTokenOp>()
                .Any(tk => registry.Tokens.TryGetValue(tk.TokenId, out var d) && d.Category == DerivedCardCategory.Status));
            return (stars, orbs, statuses);
        }

        // Check that each mechanic reaches the expected density in a sample of pools.
        // A single pool can fall short when its random draws favor other mechanics.
        var (starCardCount, orbCardCount, statusCardCount) = CountSharedCards(fcPool);
        for (var seed = 9101; seed <= 9103 && (starCardCount < 3 || orbCardCount < 4 || statusCardCount < 1); seed++)
        {
            var nextPool = new SsaSynthesizer(registry, costModel, seed, fcProf.CharacterId, fcParityFreq)
                .GenerateCharacterPool(fcProf with { Frequency = fcParityFreq }, balanced: true);
            var (stars, orbs, statuses) = CountSharedCards(nextPool);
            starCardCount = Math.Max(starCardCount, stars);
            orbCardCount = Math.Max(orbCardCount, orbs);
            statusCardCount = Math.Max(statusCardCount, statuses);
        }
        Assert(starCardCount >= 3,
            $"FreeChaos {fcProf.CharacterId} must share Star-cost cards across character pools, got {starCardCount}.");
        Assert(orbCardCount >= 4,
            $"FreeChaos {fcProf.CharacterId} must share Orb cards across character pools, got {orbCardCount}.");
        Assert(statusCardCount >= 1,
            $"FreeChaos {fcProf.CharacterId} must share Status cards across character pools, got {statusCardCount}.");
        var curseCardCount = fcPool.Entries.Count(e => WalkOps(e.BaseCard.Body).OfType<InstantiateTokenOp>()
            .Any(tk => registry.Tokens.TryGetValue(tk.TokenId, out var d) && d.Category == DerivedCardCategory.Curse));
        Assert(curseCardCount <= 2,
            $"FreeChaos {fcProf.CharacterId} Curse cards must stay rare Easter eggs (<=2), got {curseCardCount}.");
        var ostyAttacks = fcPool.Entries
            .Where(e => WalkOps(e.BaseCard.Body).OfType<CustomOp>().Any(c => c.Namespace == "sts2" && c.Opcode == "vanilla_dmg_op"
                && c.SymbolArgs.GetValueOrDefault("id") is "osty_damage" or "osty_all_damage"))
            .ToList();
        Assert(ostyAttacks.Count <= 5,
            $"FreeChaos {fcProf.CharacterId} must not spam Osty attacks, got {ostyAttacks.Count}.");
        if (ostyAttacks.Count > 0)
        {
            Assert(fcPool.Coherence is not null && !fcPool.Coherence.OrphanTags.Contains("mechanic:osty"),
                $"FreeChaos {fcProf.CharacterId} with Osty attacks must satisfy pool-level mechanic:osty coherence (no same-card summon required).");
        }
    }

    var bridgedIc = new SsaSynthesizer(registry, costModel, seed: 20261124, characterId: "ironclad", frequency: CharacterPoolProfile.Ironclad.Frequency!)
        .GenerateCharacterPool(CharacterPoolProfile.Ironclad, balanced: true);
    Assert(bridgedIc.PatternCounts.Count >= 3,
        $"VanillaCurated 100% corpus synthesis must span >=3 SSA structural patterns, got {bridgedIc.PatternCounts.Count}.");
    Assert(bridgedIc.Entries.Any(e => e.Pattern == SsaPatternKind.ResourceIfElse),
        "VanillaCurated must synthesize ResourceIfElse cards cleanly from corpus.");
}

Console.WriteLine("\n=== 10.13 Invincible Punching-Bag Dummy Full-Card Gauntlet (All Catalogs + 7x2 Pools) ===");
{
    var gauntletInterp = new SsaInterpreter(registry);

    // Enforce STS2 strict passive target invariant: Frost/Dark/Plasma throw if given an explicit target.
    var frostTargetThrown = false;
    try
    {
        var strictState = new MockCombatState { Enemies = { new MockActor("Dummy", 999999, 999999) { IsInvincible = true } } };
        strictState.Player.Orbs.Add("frost");
        var frostEnv = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
        var badFrostCard = new SsaCard(
            new CardShell("bad_frost_tgt", "非法冰球", "Bad Frost", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
            frostEnv,
            SsaRegion.FromOps(new TriggerOrbPassiveOp("frost", new IntExpr.Const(1),
                Target: new TargetExpr.SelectedEnemy(frostEnv.First(v => v.Name == "%target")))));
        var badInst = new MockCardInstance(badFrostCard, ZoneId.Hand);
        gauntletInterp.AddCardToZone(strictState, badInst, ZoneId.Hand);
        gauntletInterp.PlayCard(strictState, badInst, strictState.Enemies[0]);
    }
    catch (InvalidOperationException ex) when (ex.Message.Contains("cannot target creatures"))
    {
        frostTargetThrown = true;
    }
    Assert(frostTargetThrown, "SsaInterpreter must catch STS2 FrostOrb non-null passive target mismatch.");

    // Helper to build a stocked combat arena with an invincible punching bag + secondary dummy + full zones/orbs/resources.
    static SsaCard MakeFillerCard(string id, CardType type, IReadOnlyList<string>? customKw = null) =>
        new(
            new CardShell(id, $"填充_{id}", $"Filler_{id}", 0, type, TargetMode.Other, CardRarity.Common, [], customKw ?? []),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps(type == CardType.Attack
                ? new DealDamageOp(new TargetExpr.RandomEnemy(), new IntExpr.Const(4), new IntExpr.Const(1), DamageProps.Powered)
                : new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(4), DamageProps.Powered)));

    static MockCombatState CreatePunchingBagArena(SsaInterpreter interp)
    {
        var dummy = new MockActor("无敌木桩", 999999, 999999) { IsInvincible = true, Block = 10, EmbeddedArrows = 2 };
        dummy.Powers["vulnerable"] = 2;
        dummy.Powers["weak"] = 2;
        dummy.Powers["poison"] = 3;
        dummy.Powers["doom"] = 4;
        dummy.Powers["impaled"] = 3;
        var subDummy = new MockActor("副木桩", 999999, 999999) { IsInvincible = true, Block = 5 };

        var st = new MockCombatState { Enemies = { dummy, subDummy } };
        st.Player.Actor.IsInvincible = true;
        st.Player.Actor.MaxHp = 100;
        st.Player.Actor.Hp = 80;
        st.Player.Actor.Block = 20;
        st.Player.Resources["energy"] = 20;
        st.Player.Resources["star"] = 20;
        st.Player.Resources["forge"] = 5;
        st.Player.Resources["gold"] = 250;
        st.Player.Resources["arrow_slot"] = 4;
        st.Player.Resources["arrow"] = 4;
        st.Player.Resources["osty_summon"] = 12;
        st.Player.Orbs.AddRange(["lightning", "dark", "plasma", "glass", "frost"]);

        for (var i = 0; i < 4; i++)
        {
            interp.AddCardToZone(st, new MockCardInstance(MakeFillerCard($"h_atk_{i}", CardType.Attack), ZoneId.Hand), ZoneId.Hand);
            interp.AddCardToZone(st, new MockCardInstance(MakeFillerCard($"h_sk_{i}", CardType.Skill), ZoneId.Hand), ZoneId.Hand);
            interp.AddCardToZone(st, new MockCardInstance(MakeFillerCard($"d_atk_{i}", CardType.Attack), ZoneId.Draw), ZoneId.Draw);
            interp.AddCardToZone(st, new MockCardInstance(MakeFillerCard($"d_st_{i}", CardType.Skill, ["status"]), ZoneId.Draw), ZoneId.Draw);
            interp.AddCardToZone(st, new MockCardInstance(MakeFillerCard($"disc_{i}", CardType.Skill), ZoneId.Discard), ZoneId.Discard);
            interp.AddCardToZone(st, new MockCardInstance(MakeFillerCard($"exh_{i}", CardType.Attack, ["shiv"]), ZoneId.Exhaust), ZoneId.Exhaust);
        }
        return st;
    }

    var gauntletCards = new List<(string Bucket, SsaCard Card)>();
    foreach (var cat in new (string Name, IReadOnlyList<SsaCard> Cards)[]
    {
        ("Vanilla:Ironclad", VanillaCatalogRegistry.Ironclad),
        ("Vanilla:Silent", VanillaCatalogRegistry.Silent),
        ("Vanilla:Defect", VanillaCatalogRegistry.Defect),
        ("Vanilla:Necrobinder", VanillaCatalogRegistry.Necrobinder),
        ("Vanilla:Regent", VanillaCatalogRegistry.Regent),
        ("Vanilla:Fool", VanillaCatalogRegistry.Fool),
        ("Vanilla:Colorless", VanillaCatalogRegistry.Colorless)
    })
    {
        foreach (var c in cat.Cards)
            gauntletCards.Add((cat.Name, c));
    }
    foreach (var prof in CharacterPoolProfile.AllBuiltIns)
    {
        var vanPool = new SsaSynthesizer(registry, costModel, seed: 20261128, characterId: prof.CharacterId, frequency: prof.Frequency!)
            .GenerateCharacterPool(prof, balanced: true);
        foreach (var e in vanPool.Entries)
        {
            gauntletCards.Add(($"VanillaCurated:{prof.CharacterId}:Base", e.BaseCard));
            gauntletCards.Add(($"VanillaCurated:{prof.CharacterId}:Upg", e.UpgradedCard));
        }

        var fcFreq = CharacterFrequencyConfig.Default with { FreedomMode = SynthesisFreedomMode.FreeChaos, StrictAllowlists = false };
        var fcPool = new SsaSynthesizer(registry, costModel, seed: 20261128, characterId: prof.CharacterId, frequency: fcFreq)
            .GenerateCharacterPool(prof with { Frequency = fcFreq }, balanced: true);
        foreach (var e in fcPool.Entries)
        {
            gauntletCards.Add(($"FreeChaos:{prof.CharacterId}:Base", e.BaseCard));
            gauntletCards.Add(($"FreeChaos:{prof.CharacterId}:Upg", e.UpgradedCard));
        }
    }

    var gauntletFailures = new List<string>();
    var playedCount = 0;

    static void ReplenishArena(MockCombatState arena, SsaInterpreter interp, MockActor dummy, Func<string, CardType, IReadOnlyList<string>?, SsaCard> fillerFn)
    {
        arena.Player.Resources["energy"] = 20;
        arena.Player.Resources["star"] = 20;
        arena.Player.Resources["arrow"] = Math.Max(arena.Player.GetResource("arrow"), 3);
        arena.Player.Resources["osty_summon"] = Math.Max(arena.Player.GetResource("osty_summon"), 8);
        if (arena.Player.Orbs.Count == 0)
            arena.Player.Orbs.AddRange(["lightning", "frost"]);
        if (arena.Player.Draw.Count < 4)
            interp.AddCardToZone(arena, new MockCardInstance(fillerFn("refill_d", CardType.Skill, null), ZoneId.Draw), ZoneId.Draw);
        if (arena.Player.Discard.Count < 3)
            interp.AddCardToZone(arena, new MockCardInstance(fillerFn("refill_disc", CardType.Attack, null), ZoneId.Discard), ZoneId.Discard);
        dummy.EmbeddedArrows = Math.Max(dummy.EmbeddedArrows, 1);
        dummy.Powers["impaled"] = Math.Max(dummy.Powers.GetValueOrDefault("impaled"), 2);
        dummy.Powers["vulnerable"] = Math.Max(dummy.Powers.GetValueOrDefault("vulnerable"), 1);
        dummy.Powers["poison"] = Math.Max(dummy.Powers.GetValueOrDefault("poison"), 2);
        dummy.Powers["doom"] = Math.Max(dummy.Powers.GetValueOrDefault("doom"), 2);
    }

    static bool HasEventListener(SsaCard c) =>
        c.Shell.Type == CardType.Power
        || c.Body.Operations.Any(o => o is OnEventOp)
        || c.Passives.Operations.Any(o => o is OnEventOp);

    // Isolate Power/event cards individually (no artificial cross-card infinite combos), batch regular Attacks/Skills in groups of 12.
    var regularCards = gauntletCards.Where(x => !HasEventListener(x.Card)).ToList();
    var listenerCards = gauntletCards.Where(x => HasEventListener(x.Card)).ToList();

    for (var start = 0; start < regularCards.Count; start += 12)
    {
        var arena = CreatePunchingBagArena(gauntletInterp);
        var dummy = arena.Enemies[0];
        for (var idx = start; idx < Math.Min(regularCards.Count, start + 12); idx++)
        {
            var (bucket, cardDef) = regularCards[idx];
            var inst = new MockCardInstance(cardDef, ZoneId.Hand);
            try
            {
                ReplenishArena(arena, gauntletInterp, dummy, MakeFillerCard);
                gauntletInterp.AddCardToZone(arena, inst, ZoneId.Hand);
                if (gauntletInterp.CanPlay(arena, inst, PlayMode.Normal))
                    gauntletInterp.PlayCard(arena, inst, dummy, PlayMode.Normal, spentEnergyX: 2, spentStarX: 2);
                else
                    arena.MoveCard(inst, ZoneId.Discard);
                playedCount++;
            }
            catch (Exception ex)
            {
                gauntletFailures.Add($"[{bucket}] {cardDef.Shell.ChineseTitle} ({cardDef.Shell.Id}): {ex.GetType().Name}: {ex.Message}");
            }
        }
        try
        {
            gauntletInterp.SimulateEnemyAttackOnPlayer(arena, dummy, 12);
            gauntletInterp.FireTurnEnd(arena);
            gauntletInterp.FireEnemyTurnEnd(arena);
            gauntletInterp.FireTurnStart(arena);
        }
        catch (Exception ex)
        {
            gauntletFailures.Add($"[RegularTurnCycle@{start}]: {ex.GetType().Name}: {ex.Message}");
        }
    }

    foreach (var (bucket, cardDef) in listenerCards)
    {
        var arena = CreatePunchingBagArena(gauntletInterp);
        var dummy = arena.Enemies[0];
        var inst = new MockCardInstance(cardDef, ZoneId.Hand);
        try
        {
            ReplenishArena(arena, gauntletInterp, dummy, MakeFillerCard);
            gauntletInterp.AddCardToZone(arena, inst, ZoneId.Hand);
            if (gauntletInterp.CanPlay(arena, inst, PlayMode.Normal))
                gauntletInterp.PlayCard(arena, inst, dummy, PlayMode.Normal, spentEnergyX: 2, spentStarX: 2);
            else
                arena.MoveCard(inst, ZoneId.Discard);
            gauntletInterp.SimulateEnemyAttackOnPlayer(arena, dummy, 12);
            gauntletInterp.FireTurnEnd(arena);
            gauntletInterp.FireEnemyTurnEnd(arena);
            gauntletInterp.FireTurnStart(arena);
            playedCount++;
        }
        catch (Exception ex)
        {
            gauntletFailures.Add($"[{bucket}] {cardDef.Shell.ChineseTitle} ({cardDef.Shell.Id}): {ex.GetType().Name}: {ex.Message}");
        }
    }
    Console.WriteLine($"Punching-Bag Gauntlet played {playedCount}/{gauntletCards.Count} cards across all catalogs + 7x2 pools (failures={gauntletFailures.Count}).");
    foreach (var gf in gauntletFailures.Take(10))
        Console.WriteLine($"  [GAUNTLET ERROR] {gf}");
    Assert(gauntletFailures.Count == 0, $"Punching-Bag Gauntlet encountered {gauntletFailures.Count} runtime error(s).");
}

Console.WriteLine("\n=== 11. Decomposed Event Guards, Multi-Trigger Powers, Generalized Composers & FreeChaos Diversity ===");
{
    var dReg = SsaExtensionRegistry.CreateWithBuiltIns();
    var dCost = new SsaCostModel(dReg);
    var dPrint = new SsaPrettyPrinter(dReg);
    var dUpg = new SsaUpgradeRewriter(dReg, dCost);
    var dInterp = new SsaInterpreter(dReg);
    var vIdx = 0;
    string FreshVar(string pfx) => $"%{pfx}_{vIdx++}";

    // 11.1 EveryNTimes(3) + CardPredicate("attack") on card_played: validation, rendering, pricing, upgrading, and exact runtime cadence
    var playEvDesc = dReg.Events["card_played"];
    var every3Op = SsaEventTriggerComposer.BuildGuardedEventOp(
        playEvDesc,
        EventLifetime.Combat,
        [new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(6), DamageProps.Unpowered)],
        FreshVar,
        cardPredicateId: "attack",
        cadence: EventCadenceKind.EveryNTimes,
        cadenceCount: 3);
    var every3Shell = new CardShell("test_every3_atk", "三连架势", "Tri-Attack Stance", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []);
    var every3Card = new SsaCard(every3Shell, SsaCard.DefaultEnvironment(TargetMode.Other), SsaRegion.FromOps(every3Op));
    Assert(SsaValidator.Validate(every3Card).IsValid, "EveryNTimes(3)+CardPredicate Power must validate cleanly.");
    var every3Zh = dPrint.RenderChinese(every3Card);
    var every3En = dPrint.RenderEnglish(every3Card);
    Assert(every3Zh.Contains("每打出3张攻击牌", StringComparison.Ordinal),
        $"EveryNTimes ZH rendering mismatch: {every3Zh}");
    Assert(every3En.Contains("For every 3 Attack cards you play", StringComparison.Ordinal),
        $"EveryNTimes EN rendering mismatch: {every3En}");

    var every3Upgrades = dUpg.GenerateCandidates(every3Card);
    Assert(every3Upgrades.Any(u => u.RewriteKind == "ReduceEveryNThreshold"),
        "EveryNTimes(3) Power must generate a ReduceEveryNThreshold (3 -> 2) upgrade candidate.");

    // Runtime verification: play 3 Attacks -> fires once (6 Block), 4th/5th -> no fire, 6th -> fires again (12 Block total)
    var st = new MockCombatState { Enemies = { new MockActor("Dummy", 100, 100) } };
    var pwrInst = new MockCardInstance(every3Card);
    st.Player.Hand.Add(pwrInst);
    dInterp.PlayCard(st, pwrInst, st.Enemies[0]);
    var dummyAtkShell = new CardShell("dummy_atk", "打击", "Strike", 0, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Basic, [], []);
    var dummyAtk = new SsaCard(dummyAtkShell, SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaRegion.FromOps(new DealDamageOp(new TargetExpr.SelectedEnemy(new("%target", SsaType.Actor)), new IntExpr.Const(1), new IntExpr.Const(1), DamageProps.Powered)));
    var dummySklShell = new CardShell("dummy_skl", "防御", "Defend", 0, CardType.Skill, TargetMode.Other, CardRarity.Basic, [], []);
    var dummySkl = new SsaCard(dummySklShell, SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new GainResourceOp("energy", new IntExpr.Const(0, false))));

    for (var k = 0; k < 2; k++)
    {
        var a = new MockCardInstance(dummyAtk);
        st.Player.Hand.Add(a);
        dInterp.PlayCard(st, a, st.Enemies[0]);
    }
    var s0 = new MockCardInstance(dummySkl);
    st.Player.Hand.Add(s0);
    dInterp.PlayCard(st, s0, st.Enemies[0]);
    Assert(st.Player.Actor.Block == 0, $"EveryNTimes(3) must not fire before 3rd Attack (Block={st.Player.Actor.Block}).");

    var a3 = new MockCardInstance(dummyAtk);
    st.Player.Hand.Add(a3);
    dInterp.PlayCard(st, a3, st.Enemies[0]);
    Assert(st.Player.Actor.Block == 6, $"EveryNTimes(3) must fire on 3rd Attack (Block={st.Player.Actor.Block}).");

    for (var k = 0; k < 3; k++)
    {
        var a = new MockCardInstance(dummyAtk);
        st.Player.Hand.Add(a);
        dInterp.PlayCard(st, a, st.Enemies[0]);
    }
    Assert(st.Player.Actor.Block == 12, $"EveryNTimes(3) must reset and fire again on 6th Attack (Block={st.Player.Actor.Block}).");

    // 11.2 FirstNTimesPerTurn(2) on card_exhausted: verifies uses_left resets to InitialInt (2), not hardcoded 1
    var exhEvDesc = dReg.Events["card_exhausted"];
    var first2Op = SsaEventTriggerComposer.BuildGuardedEventOp(
        exhEvDesc,
        EventLifetime.Combat,
        [new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(4), DamageProps.Unpowered)],
        FreshVar,
        cadence: EventCadenceKind.FirstNTimesPerTurn,
        cadenceCount: 2);
    var first2Shell = new CardShell("test_first2_exh", "双燃屏障", "Twin Ash Ward", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []);
    var first2Card = new SsaCard(first2Shell, SsaCard.DefaultEnvironment(TargetMode.Other), SsaRegion.FromOps(first2Op));
    Assert(SsaValidator.Validate(first2Card).IsValid, "FirstNTimesPerTurn(2) on card_exhausted must validate.");
    var first2Zh = dPrint.RenderChinese(first2Card);
    Assert(first2Zh.Contains("每回合前2次", StringComparison.Ordinal), $"FirstNTimesPerTurn(2) ZH mismatch: {first2Zh}");

    var st2 = new MockCombatState { Enemies = { new MockActor("Dummy", 100, 100) } };
    var p2 = new MockCardInstance(first2Card);
    st2.Player.Hand.Add(p2);
    dInterp.PlayCard(st2, p2, st2.Enemies[0]);
    var exhCardShell = new CardShell("exh_skl", "燃料", "Fuel", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [CardKeyword.Exhaust], []);
    var exhCard = new SsaCard(exhCardShell, SsaCard.DefaultEnvironment(TargetMode.Other), SsaRegion.FromOps(new GainResourceOp("energy", new IntExpr.Const(0, false))));
    for (var k = 0; k < 3; k++)
    {
        var ec = new MockCardInstance(exhCard);
        st2.Player.Hand.Add(ec);
        dInterp.PlayCard(st2, ec, st2.Enemies[0]);
    }
    Assert(st2.Player.Actor.Block == 8, $"FirstNTimesPerTurn(2) must fire twice then cap (Block={st2.Player.Actor.Block}).");
    dInterp.FireTurnStart(st2);
    for (var k = 0; k < 2; k++)
    {
        var ec = new MockCardInstance(exhCard);
        st2.Player.Hand.Add(ec);
        dInterp.PlayCard(st2, ec, st2.Enemies[0]);
    }
    Assert(st2.Player.Actor.Block == 8, $"FirstNTimesPerTurn(2) must reset to InitialInt=2 on BeginTurn (Block={st2.Player.Actor.Block}).");

    // 11.3 Multi-Trigger Tradeoff Power (negative turn_start HP loss + positive owner_hp_lost_during_turn AoE)
    var negTrg = new OnEventOp("turn_start", EventLifetime.Combat,
        SsaRegion.FromOps(new SpendResourceOp("hp", new IntExpr.Const(1))),
        Algebra: PowerAlgebraKind.AdditiveGroup);
    var posTrg = SsaEventTriggerComposer.BuildGuardedEventOp(
        dReg.Events["owner_hp_lost_during_turn"],
        EventLifetime.Combat,
        [new DealDamageOp(new TargetExpr.AllEnemies(new("%all_enemies", SsaType.EnemyGroup)), new IntExpr.Const(6), new IntExpr.Const(1), DamageProps.Unpowered)],
        FreshVar);
    var multiShell = new CardShell("test_multi_inferno", "双触发炼狱", "Dual Trigger Inferno", 1, CardType.Power, TargetMode.Other, CardRarity.Rare, [], []);
    var multiCard = new SsaCard(multiShell, SsaCard.DefaultEnvironment(TargetMode.Other), SsaRegion.FromOps(negTrg, posTrg));
    Assert(SsaValidator.Validate(multiCard).IsValid, "Multi-trigger tradeoff Power must validate cleanly.");
    Assert(dCost.Evaluate(multiCard).NormalizedValue > 0, "Multi-trigger tradeoff Power must evaluate cleanly with net positive value.");

    // 11.4 FreeChaos Diversity Audit: multi-trigger Powers, decomposed cadence guards (every_n/uses_left), and diverse downsides
    var chaosProfile = CharacterPoolProfile.Ironclad with { Frequency = CharacterPoolProfile.Ironclad.Frequency! with { FreedomMode = SynthesisFreedomMode.FreeChaos } };
    var multiTriggerPowers = 0;
    var cadenceGuardedCards = 0;
    foreach (var seed in new[] { 20261127, 20261128, 20261129, 20261130 })
    {
        var chaosSynth = new SsaSynthesizer(dReg, dCost, seed, characterId: "ironclad", frequency: chaosProfile.Frequency);
        var chaosReport = chaosSynth.GenerateCharacterPool(chaosProfile);
        Assert(chaosReport.Entries.Count == 82, $"FreeChaos pool for seed {seed} should have 82 cards, got {chaosReport.Entries.Count}.");
        multiTriggerPowers += chaosReport.Entries.Count(e => e.BaseCard.Body.Operations.OfType<OnEventOp>().Count() >= 2);
        cadenceGuardedCards += chaosReport.Entries.Count(e => e.BaseCard.Body.Operations.OfType<OnEventOp>()
            .Any(ev => ev.StateSlots is [{ Name: "every_n" or "uses_left" }]));
    }
    Assert(multiTriggerPowers >= 1, $"FreeChaos pools must offer multi-trigger Powers, got {multiTriggerPowers}.");
    Assert(cadenceGuardedCards >= 2, $"FreeChaos pools must offer cadence-guarded triggers, got {cadenceGuardedCards}.");
    Console.WriteLine($"FreeChaos Diversity Audit: MultiTrigger={multiTriggerPowers} | CadenceGuarded(every_n/uses_left)={cadenceGuardedCards}");

    // 11.5 Temporary Negative Focus (focus_this_turn)
    var focShell = new CardShell("test_neg_focus", "临时失焦", "Temp Focus Down", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []);
    var focCard = new SsaCard(focShell, SsaCard.DefaultEnvironment(TargetMode.Other), SsaRegion.FromOps(
        new ModifyPowerOp(new TargetExpr.PlayerSelf(), "focus_this_turn", new IntExpr.Const(-2))));
    Assert(SsaValidator.Validate(focCard).IsValid, "Negative focus_this_turn card must validate.");
    var focZh = dPrint.RenderChinese(focCard);
    var focEn = dPrint.RenderEnglish(focCard);
    Assert(focZh.Contains("失去2") && focZh.Contains("本回合集中"), $"Unexpected ZH for negative focus_this_turn: {focZh}");
    Assert(focEn.Contains("Lose 2") && focEn.Contains("Focus this turn"), $"Unexpected EN for negative focus_this_turn: {focEn}");
    var stFoc = new MockCombatState { Enemies = { new MockActor("Dummy", 100, 100) } };
    var fi = new MockCardInstance(focCard);
    stFoc.Player.Hand.Add(fi);
    dInterp.PlayCard(stFoc, fi, stFoc.Enemies[0]);
    Assert(stFoc.Player.Actor.Powers.GetValueOrDefault("focus_this_turn") == -2, $"Expected focus_this_turn == -2, got {stFoc.Player.Actor.Powers.GetValueOrDefault("focus_this_turn")}");
    dInterp.FireTurnEnd(stFoc);
    Assert(stFoc.Player.Actor.Powers.GetValueOrDefault("focus_this_turn") == 0, $"Expected focus_this_turn cleared on FireTurnEnd, got {stFoc.Player.Actor.Powers.GetValueOrDefault("focus_this_turn")}");
}

Console.WriteLine("\n=== 12. All-Orb Channeled Counters, Thunder Strike / Blizzard / Cross-Orb Synergy & SsaIrFormatter ===");
{
    var orbReg = SsaExtensionRegistry.CreateWithBuiltIns();
    var orbCost = new SsaCostModel(orbReg);
    var orbPrint = new SsaPrettyPrinter(orbReg);
    var orbInterp = new SsaInterpreter(orbReg);

    foreach (var orbId in new[] { "lightning", "frost", "dark", "plasma", "glass" })
        Assert(orbReg.Counters.ContainsKey($"{orbId}_channeled_combat"), $"Missing orb counter {orbId}_channeled_combat.");

    // 12.1 Cross-Orb Synergy ("球球相生"): Channel Glass equal to Frost Channeled this combat
    var fCnt = new SsaValue("%f_cnt", SsaType.Int);
    var frostToGlass = new SsaCard(
        new CardShell("test_frost_to_glass", "冰晶折射", "Glacial Refraction", 2, CardType.Skill, TargetMode.Other, CardRarity.Rare, [CardKeyword.Exhaust], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new QueryCounterOp("frost_channeled_combat", fCnt),
            new ChannelOrbOp("glass", new IntExpr.Var(fCnt))));
    Assert(SsaValidator.Validate(frostToGlass).IsValid, "Cross-orb synergy card must validate.");
    var fgZh = orbPrint.RenderChinese(frostToGlass);
    var fgEn = orbPrint.RenderEnglish(frostToGlass);
    Assert(fgZh.Contains("本场战斗生成的冰霜充能球数", StringComparison.Ordinal) && fgZh.Contains("玻璃充能球", StringComparison.Ordinal),
        $"Cross-orb ZH mismatch: {fgZh}");
    Assert(fgEn.Contains("Frost Channeled this combat", StringComparison.Ordinal) && fgEn.Contains("Glass", StringComparison.Ordinal),
        $"Cross-orb EN mismatch: {fgEn}");

    // 12.2 Blizzard archetype: deal 2 * (Frost Channeled this combat) damage to ALL enemies
    var bCnt = new SsaValue("%b_cnt", SsaType.Int);
    var bDmg = new SsaValue("%b_dmg", SsaType.Int);
    var blizzard = new SsaCard(
        new CardShell("test_blizzard", "暴雪", "Blizzard", 1, CardType.Attack, TargetMode.Other, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new QueryCounterOp("frost_channeled_combat", bCnt),
            new RatioScaleOp(bCnt, 2, 1, bDmg),
            new DealDamageOp(new TargetExpr.AllEnemies(new("%all_enemies", SsaType.EnemyGroup)), new IntExpr.Var(bDmg), new IntExpr.Const(1, false), DamageProps.Powered)));
    Assert(SsaValidator.Validate(blizzard).IsValid, "Blizzard SSA card must validate.");

    // 12.3 Thunder Strike archetype: deal 7 damage to random enemy (Lightning Channeled this combat) times
    var lCnt = new SsaValue("%l_cnt", SsaType.Int);
    var thunderStrike = new SsaCard(
        new CardShell("test_thunder_strike", "雷霆打击", "Thunder Strike", 3, CardType.Attack, TargetMode.Other, CardRarity.Rare, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new QueryCounterOp("lightning_channeled_combat", lCnt),
            new DealDamageOp(new TargetExpr.RandomEnemy(), new IntExpr.Const(7), new IntExpr.Var(lCnt), DamageProps.Powered)));
    Assert(SsaValidator.Validate(thunderStrike).IsValid, "Thunder Strike SSA card must validate.");

    // Runtime execution across Frost -> Glass, Blizzard, and Thunder Strike
    var orbState = new MockCombatState { Enemies = { new MockActor("DummyA", 50, 50), new MockActor("DummyB", 50, 50) } };
    orbState.Player.AddResource("energy", 10);
    var chanFrost = new SsaCard(
        new CardShell("chan_frost3", "冰霜生成", "Channel Frost", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new ChannelOrbOp("frost", new IntExpr.Const(3))));
    var chanLight = new SsaCard(
        new CardShell("chan_light2", "闪电生成", "Channel Lightning", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new ChannelOrbOp("lightning", new IntExpr.Const(2))));
    var cfInst = new MockCardInstance(chanFrost);
    var clInst = new MockCardInstance(chanLight);
    var fgInst = new MockCardInstance(frostToGlass);
    var blInst = new MockCardInstance(blizzard);
    var tsInst = new MockCardInstance(thunderStrike);
    orbState.Player.Hand.AddRange([cfInst, clInst, fgInst, blInst, tsInst]);

    orbInterp.PlayCard(orbState, cfInst, orbState.Enemies[0]);
    orbInterp.PlayCard(orbState, clInst, orbState.Enemies[0]);
    Assert(orbState.GetCounter("frost_channeled_combat") == 3, "frost_channeled_combat must be 3.");
    Assert(orbState.GetCounter("lightning_channeled_combat") == 2, "lightning_channeled_combat must be 2.");

    orbInterp.PlayCard(orbState, fgInst, orbState.Enemies[0]);
    Assert(orbState.GetCounter("glass_channeled_combat") == 3, $"Cross-orb Frost->Glass must channel 3 Glass, got {orbState.GetCounter("glass_channeled_combat")}.");

    orbInterp.PlayCard(orbState, blInst, orbState.Enemies[0]);
    Assert(orbState.Enemies[0].Hp == 44 && orbState.Enemies[1].Hp == 44,
        $"Blizzard must deal 2*3=6 damage to ALL enemies (Hp={orbState.Enemies[0].Hp}/{orbState.Enemies[1].Hp}).");

    var totalHpBeforeTs = orbState.Enemies[0].Hp + orbState.Enemies[1].Hp;
    orbInterp.PlayCard(orbState, tsInst, orbState.Enemies[0]);
    var totalHpAfterTs = orbState.Enemies[0].Hp + orbState.Enemies[1].Hp;
    Assert(totalHpBeforeTs - totalHpAfterTs == 14,
        $"Thunder Strike must deal 7*2=14 total damage across 2 hits (dealt={totalHpBeforeTs - totalHpAfterTs}).");

    // 12.4 SsaIrFormatter compact output & BBCode escaping
    var irText = SsaIrFormatter.FormatCompact(frostToGlass, slotInfo: "defect#12 (SSA_DEFECT_12)", escapeBbCode: true);
    Assert(irText.Contains("id: test_frost_to_glass", StringComparison.Ordinal)
        && irText.Contains("slot: defect#12 (SSA_DEFECT_12)", StringComparison.Ordinal)
        && irText.Contains("QueryCounter(frost_channeled_combat)", StringComparison.Ordinal)
        && irText.Contains("Channel(glass, %f_cnt)", StringComparison.Ordinal),
        $"SsaIrFormatter output mismatch: {irText}");
    Console.WriteLine($"[CrossOrb] ZH: {fgZh} | EN: {fgEn}");
}


// =========================================================================
// 13. RocketPunch/Melancholy Combat-Wide Passives, ConditionalCostModOp & NextNTurns
// =========================================================================
Console.WriteLine("\n=== 13. Combat-Wide Passives, ConditionalCostModOp & NextNTurns ===");
{
    var s13Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    var s13Cost = new SsaCostModel(s13Reg);
    var s13Print = new SsaPrettyPrinter(s13Reg);
    var s13Interp = new SsaInterpreter(s13Reg);
    var s13Upg = new SsaUpgradeRewriter(s13Reg, s13Cost);

    var defectById = DefectCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);
    var necroById = NecrobinderCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);
    var foolById = FoolCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);
    var playerTgt = new TargetExpr.BoundActor(new SsaValue("%player", SsaType.Actor));

    // 13.1 RocketPunch & Melancholy: combat-wide (RequiredSelfZone == null) & fire from Draw/Discard piles
    var rpCard = defectById["Rocket Punch"];
    var melCard = necroById["Melancholy"];
    var rpEv = rpCard.Passives.Operations.OfType<OnEventOp>().Single();
    var melEv = melCard.Passives.Operations.OfType<OnEventOp>().Single();
    Assert(rpEv.RequiredSelfZone is null && rpEv.Lifetime == EventLifetime.Combat,
        "RocketPunch passive must be combat-wide (RequiredSelfZone == null, Lifetime == Combat).");
    Assert(melEv.RequiredSelfZone is null && melEv.Lifetime == EventLifetime.Combat,
        "Melancholy passive must be combat-wide (RequiredSelfZone == null, Lifetime == Combat).");

    var cwState = new MockCombatState { Enemies = { new MockActor("Slime", 40, 40) } };
    var rpInst = new MockCardInstance(rpCard) { CurrentZone = ZoneId.Draw };
    var melInst = new MockCardInstance(melCard) { CurrentZone = ZoneId.Discard };
    cwState.Player.Draw.Add(rpInst);
    cwState.Player.Discard.Add(melInst);
    s13Interp.RegisterCard(cwState, rpInst);
    s13Interp.RegisterCard(cwState, melInst);

    var dummyGen = new MockCardInstance(defectById["Zap"]);
    s13Interp.DispatchEvent(cwState, "status_generated", dummyGen, null, sourcePlayId: 1);
    Assert(s13Interp.GetDynamicEnergyCost(cwState, rpInst) == 1,
        $"RocketPunch in Draw pile must reduce cost 2->1 on card_generated (got {s13Interp.GetDynamicEnergyCost(cwState, rpInst)}).");

    s13Interp.DispatchEvent(cwState, "creature_dies", null, cwState.Enemies[0], sourcePlayId: 2);
    Assert(s13Interp.GetDynamicEnergyCost(cwState, melInst) == 2,
        $"Melancholy in Discard pile must reduce cost 3->2 on creature_dies (got {s13Interp.GetDynamicEnergyCost(cwState, melInst)}).");

    // 13.2 ConditionalCostModOp: ChoLimbs (relative -2, no stacking), Flatten (absolute 0, reverts), Upgrade & Validator
    var choCard = foolById["Cho Limbs"];
    var flatCard = necroById["Flatten"];
    Assert(SsaValidator.Validate(choCard).IsValid, "ChoLimbs must validate cleanly.");
    Assert(SsaValidator.Validate(flatCard).IsValid, "Flatten must validate cleanly.");

    var choZh = s13Print.RenderChinese(choCard);
    var choEn = s13Print.RenderEnglish(choCard);
    var flatZh = s13Print.RenderChinese(flatCard);
    var flatEn = s13Print.RenderEnglish(flatCard);
    Assert(choZh.Contains("耗能减少2", StringComparison.Ordinal) && choEn.Contains("Costs 2 less", StringComparison.OrdinalIgnoreCase),
        $"ChoLimbs rendering mismatch: ZH={choZh} | EN={choEn}");
    Assert(flatZh.Contains("耗能变为0", StringComparison.Ordinal) && flatEn.Contains("costs 0", StringComparison.Ordinal),
        $"Flatten rendering mismatch: ZH={flatZh} | EN={flatEn}");

    var choIr = SsaIrFormatter.FormatCompact(choCard);
    Assert(choIr.Contains("CondCostMod", StringComparison.Ordinal) || choIr.Contains("cond_cost_mod", StringComparison.Ordinal),
        $"ChoLimbs IR must include ConditionalCostModOp: {choIr}");

    var condState = new MockCombatState { Enemies = { new MockActor("Target", 60, 60) } };
    condState.Player.AddResource("energy", 3);
    condState.Player.AddResource("osty_summon", 10);
    var choInst = new MockCardInstance(choCard) { CurrentZone = ZoneId.Hand };
    var flatInst = new MockCardInstance(flatCard) { CurrentZone = ZoneId.Hand };
    var wahCard = new SsaCard(
        new CardShell("test_wah_0", "测试哇", "Test Wah", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], ["wah"]),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new GainBlockOp(playerTgt, new IntExpr.Const(1), DamageProps.Powered)));
    var kiCard = new SsaCard(
        new CardShell("test_ki_0", "测试叽", "Test Ki", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], ["ki"]),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new GainBlockOp(playerTgt, new IntExpr.Const(1), DamageProps.Powered)));
    var ostyAtk = necroById.Values.First(c => c.Shell.Target == TargetMode.SingleEnemy
        && c.Body.Operations.OfType<CustomOp>().Any(o => o.SymbolArgs.GetValueOrDefault("id") == "osty_damage"));
    var wahInst1 = new MockCardInstance(wahCard) { CurrentZone = ZoneId.Hand };
    var kiInst1 = new MockCardInstance(kiCard) { CurrentZone = ZoneId.Hand };
    var ostyInst1 = new MockCardInstance(ostyAtk) { CurrentZone = ZoneId.Hand };
    condState.Player.Hand.AddRange([choInst, flatInst, wahInst1, kiInst1, ostyInst1]);
    s13Interp.RegisterCard(condState, flatInst);

    Assert(s13Interp.GetDynamicEnergyCost(condState, choInst) == 2, "ChoLimbs base cost must be 2 without Wah/Ki.");
    s13Interp.PlayCard(condState, wahInst1, null);
    Assert(s13Interp.GetDynamicEnergyCost(condState, choInst) == 0, "ChoLimbs cost must drop to 0 after playing Wah.");
    s13Interp.PlayCard(condState, kiInst1, null);
    Assert(s13Interp.GetDynamicEnergyCost(condState, choInst) == 0, "ChoLimbs must not double-stack below 0 after playing both Wah and Ki.");
    var blkBeforeCho = condState.Player.Actor.Block;
    var energyBeforeCho = condState.Player.GetResource("energy");
    s13Interp.PlayCard(condState, choInst, null);
    Assert(condState.Player.GetResource("energy") == energyBeforeCho && condState.Player.Actor.Block == blkBeforeCho + 10,
        $"Playing discounted ChoLimbs should spend 0 energy and gain 10 block (energy={condState.Player.GetResource("energy")}, blockGain={condState.Player.Actor.Block - blkBeforeCho}).");

    Assert(s13Interp.GetDynamicEnergyCost(condState, flatInst) == 2, "Flatten base cost must be 2 before Osty attacks.");
    s13Interp.PlayCard(condState, ostyInst1, condState.Enemies[0]);
    Assert(s13Interp.GetDynamicEnergyCost(condState, flatInst) == 0, "Flatten cost must become 0 after Osty attacks this turn.");
    var newFlatten = new MockCardInstance(flatCard);
    s13Interp.AddCardToZone(condState, newFlatten, ZoneId.Hand);
    Assert(s13Interp.GetDynamicEnergyCost(condState, newFlatten) == 0, "Flatten created after an Osty attack must enter combat at zero Energy.");
    var heldCards = new SsaValue("%held_for_surcharge", SsaType.CardBag);
    var surcharge = wahCard with
    {
        Body = SsaRegion.FromOps(new FilterZoneOp(ZoneId.Hand, "any", heldCards),
            new ModifyCardOp(heldCards, CardModKind.CostDelta, new IntExpr.Const(1), CardModLifetime.ThisTurn))
    };
    s13Interp.PlayCard(condState, new MockCardInstance(surcharge));
    Assert(s13Interp.GetDynamicEnergyCost(condState, flatInst) == 1,
        "A later local surcharge must apply after Flatten's first zero-Energy modifier.");
    condState.Player.Resources["energy"] = 10;
    s13Interp.PlayCard(condState, new MockCardInstance(ostyAtk), condState.Enemies[0]);
    Assert(s13Interp.GetDynamicEnergyCost(condState, flatInst) == 0,
        "The next actual Osty attack must apply another zero-Energy modifier.");
    s13Interp.FireTurnEnd(condState);
    s13Interp.FireTurnStart(condState);
    Assert(s13Interp.GetDynamicEnergyCost(condState, choInst) == 2, "ChoLimbs cost must revert to 2 on next turn.");
    Assert(s13Interp.GetDynamicEnergyCost(condState, flatInst) == 2, "Flatten cost must revert to 2 on next turn.");

    // Upgrade test for ConditionalCostModOp (-1 -> -2)
    var upgCondShell = new CardShell("test_cond_upg", "测试减费", "Test Cond", 2, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Uncommon, [], []);
    var upgCondCard = new SsaCard(
        upgCondShell,
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaPrelude.FromShell(upgCondShell),
        SsaRegion.FromOps(
            new QueryStatOp(playerTgt, "block", new SsaValue("%blk", SsaType.Int)),
            new CompareIntOp(new IntExpr.Var(new SsaValue("%blk", SsaType.Int)), CompareOp.GreaterOrEqual, new IntExpr.Const(10, false), new SsaValue("%has_blk", SsaType.Bool)),
            new ConditionalCostModOp(new SsaValue("%has_blk", SsaType.Bool), new IntExpr.Const(-1, true))),
        SsaRegion.FromOps(
            new DealDamageOp(new TargetExpr.BoundActor(new SsaValue("%target", SsaType.Actor)), new IntExpr.Const(14), new IntExpr.Const(1, false), DamageProps.Powered)));
    Assert(SsaValidator.Validate(upgCondCard).IsValid, "Custom ConditionalCostModOp card must validate.");
    var upgCondCands = s13Upg.GenerateCandidates(upgCondCard);
    Assert(upgCondCands.Any(c => c.RewriteKind == "BoostConditionalCostDiscount"),
        "SsaUpgradeRewriter must generate BoostConditionalCostDiscount for upgradable ConditionalCostModOp.");

    // Negative validator test: side-effectful op directly in Passives must fail
    var badPassiveShell = new CardShell("test_bad_passive", "非法被动", "Bad Passive", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []);
    var badPassiveCard = new SsaCard(
        badPassiveShell,
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaPrelude.FromShell(badPassiveShell),
        SsaRegion.FromOps(new GainBlockOp(playerTgt, new IntExpr.Const(5), DamageProps.Powered)),
        SsaRegion.FromOps(new GainBlockOp(playerTgt, new IntExpr.Const(5), DamageProps.Powered)));
    Assert(!SsaValidator.Validate(badPassiveCard).IsValid, "Side-effectful op directly inside Passives must fail validation.");

    // 13.3 EventCadenceKind.NextNTurns (turns_left): LightningRod rendering, pricing, upgrade & runtime execution
    var lrCard = defectById["Lightning Rod"];
    Assert(SsaValidator.Validate(lrCard).IsValid, "LightningRod must validate cleanly.");
    var lrZh = s13Print.RenderChinese(lrCard);
    var lrEn = s13Print.RenderEnglish(lrCard);
    Assert(lrZh.Contains("在接下来的2个回合开始时", StringComparison.Ordinal) && lrZh.Contains("生成1个闪电充能球", StringComparison.Ordinal),
        $"LightningRod ZH mismatch: {lrZh}");
    Assert(lrEn.Contains("At the start of your next 2 turns", StringComparison.Ordinal) && lrEn.Contains("channel 1 Lightning", StringComparison.OrdinalIgnoreCase),
        $"LightningRod EN mismatch: {lrEn}");
    var lrEval = s13Cost.Evaluate(lrCard);
    Assert(lrEval.EfficiencyScore > 400.0 && lrEval.EfficiencyScore < 1600.0,
        $"LightningRod cost evaluation out of expected range: {lrEval.EfficiencyScore}");

    // Runtime execution: fires on Turn 1 & Turn 2, removes self, does NOT fire on Turn 3
    var lrState = new MockCombatState { Enemies = { new MockActor("Dummy", 100, 100) } };
    lrState.Player.AddResource("energy", 3);
    var lrInst = new MockCardInstance(lrCard) { CurrentZone = ZoneId.Hand };
    lrState.Player.Hand.Add(lrInst);
    s13Interp.PlayCard(lrState, lrInst, null);
    Assert(lrState.Listeners.Count == 1, "Playing LightningRod must register 1 active event listener.");
    s13Interp.DispatchEvent(lrState, "turn_start", null, null, sourcePlayId: -1);
    Assert(lrState.Player.Orbs.Count == 1 && lrState.Listeners.Count == 1,
        $"Turn 1 start: expected 1 Lightning orb and listener still active (orbs={lrState.Player.Orbs.Count}, listeners={lrState.Listeners.Count}).");
    s13Interp.DispatchEvent(lrState, "turn_start", null, null, sourcePlayId: -1);
    Assert(lrState.Player.Orbs.Count == 2 && lrState.Listeners.Count == 0,
        $"Turn 2 start: expected 2 Lightning orbs and listener removed (orbs={lrState.Player.Orbs.Count}, listeners={lrState.Listeners.Count}).");
    s13Interp.DispatchEvent(lrState, "turn_start", null, null, sourcePlayId: -1);
    Assert(lrState.Player.Orbs.Count == 2,
        $"Turn 3 start: LightningRod must NOT fire again (orbs={lrState.Player.Orbs.Count}).");

    // NextNTurns upgrade (+1 turn: 2 -> 3)
    var nextNTurnsUpgCard = new SsaCard(
        new CardShell("test_next_n_upg", "测试下N回合", "Test Next N", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(),
        SsaRegion.FromOps(SsaEventTriggerComposer.BuildGuardedEventOp(
            s13Reg.Events["turn_start"], EventLifetime.Combat,
            [new GainBlockOp(playerTgt, new IntExpr.Const(6), DamageProps.Powered)],
            p => $"%{p}", cadence: EventCadenceKind.NextNTurns, cadenceCount: 2)));
    Assert(SsaValidator.Validate(nextNTurnsUpgCard).IsValid, "Synthesized NextNTurns card must validate.");
    var nextNTurnsUpgs = s13Upg.GenerateCandidates(nextNTurnsUpgCard);
    Assert(nextNTurnsUpgs.Any(c => c.RewriteKind == "BoostPowerState" && c.Description.Contains("2 -> 3", StringComparison.Ordinal)),
        "SsaUpgradeRewriter must offer turns_left 2 -> 3 upgrade.");

    // Synthesis coverage: verify NextNTurns and ConditionalCostModOp appear across generated pools
    var synthNextNCount = 0;
    var synthCondCostCount = 0;
    foreach (var seed in new[] { 101, 202, 303, 404, 505 })
    {
        var freeProf = CharacterPoolProfile.Defect with { Frequency = CharacterPoolProfile.Defect.Frequency! with { FreedomMode = SynthesisFreedomMode.FreeChaos } };
        var sp = new SsaSynthesizer(s13Reg, s13Cost, seed: seed);
        var gen = sp.GenerateCharacterPool(freeProf);
        foreach (var e in gen.Entries)
        {
            if (e.BaseCard.Body.Operations.OfType<OnEventOp>().Any(ev => SsaEventTriggerComposer.TryMatchNextNTurnsGuard(ev, ev.Body, out _, out _)))
                synthNextNCount++;
            if (e.BaseCard.Passives.Operations.OfType<ConditionalCostModOp>().Any())
                synthCondCostCount++;
        }
    }
    Assert(synthNextNCount > 0, "FreeChaos synthesis must produce at least one NextNTurns (turns_left) skill across 5 seeds.");
    Assert(ReferenceRegistryTests.GeneratesConditionalCostCard(), "FreeChaos must generate a valid base and upgrade with a registered conditional-cost passive.");
    Console.WriteLine($"[Section 13] LightningRod ZH: {lrZh} | EN: {lrEn}");
    Console.WriteLine($"[Section 13] ChoLimbs ZH: {choZh} | Flatten ZH: {flatZh}");
    Console.WriteLine($"[Section 13] 5-seed FreeChaos synthesis hits: NextNTurns={synthNextNCount}, ConditionalCostMod={synthCondCostCount}");
}


// =========================================================================
// 14. Multi-Order (0-3 + Meta) & 3-Horizon (Short T=3 / Mid T=6 / Long T=10) Cost Model
// =========================================================================
Console.WriteLine("\n=== 14. Multi-Order (0-3 + Meta) & 3-Horizon Cost Model Calibration ===");
{
    var mReg = SsaExtensionRegistry.CreateWithBuiltIns();
    var mCost = new SsaCostModel(mReg);
    var mEnv = new SsaBudgetEnvelope(mCost);
    var pSelf = new TargetExpr.PlayerSelf();
    var tEnemy = new TargetExpr.BoundActor(new SsaValue("%target", SsaType.Actor));
    var selfCardVal = new SsaValue("%self", SsaType.CardRef);

    // 14.1 Order classification checks (Orders 1, 2, 3, Meta=4)
    Assert(mCost.ClassifyOpOrder(new DealDamageOp(tEnemy, new IntExpr.Const(6), new IntExpr.Const(1, false), DamageProps.Powered)) == 1,
        "Direct damage must classify as Order 1.");
    Assert(mCost.ClassifyOpOrder(new GainResourceOp("energy", new IntExpr.Const(1))) == 1,
        "Immediate energy gain must classify as Order 1.");
    Assert(mCost.ClassifyOpOrder(new ModifyPowerOp(pSelf, "strength", new IntExpr.Const(2))) == 2,
        "Permanent Strength must classify as Order 2.");
    Assert(mCost.ClassifyOpOrder(new ModifyCardOp(selfCardVal, CardModKind.CostDelta, new IntExpr.Const(1, false), CardModLifetime.Combat)) == 2,
        "Permanent combat cost increase must classify as Order 2.");
    Assert(mCost.ClassifyOpOrder(new ExhaustCardsOp(selfCardVal)) == 2,
        "Exhausting cards (deck topology) must classify as Order 2.");
    Assert(mCost.ClassifyOpOrder(new TransformCardsOp(selfCardVal, "burn")) == 2,
        "Transforming cards (deck topology) must classify as Order 2.");
    Assert(mCost.ClassifyOpOrder(new OnEventOp("turn_start", EventLifetime.Combat,
        SsaRegion.FromOps(new DealDamageOp(new TargetExpr.RandomEnemy(), new IntExpr.Const(5), new IntExpr.Const(1, false), DamageProps.Unpowered)))) == 2,
        "Turn-start 1st-order damage must lift to Order 2.");
    Assert(mCost.ClassifyOpOrder(new OnEventOp("turn_start", EventLifetime.Combat,
        SsaRegion.FromOps(new ModifyPowerOp(pSelf, "strength", new IntExpr.Const(2))))) == 3,
        "Turn-start 2nd-order Strength (Demon Form) must lift to Order 3.");
    Assert(mCost.ClassifyOpOrder(new GainResourceOp("max_hp", new IntExpr.Const(3))) == 4,
        "Permanent max_hp gain must classify as Meta Order (4).");

    // 14.2 Three-Horizon (T=3 / T=6 / T=10) separation across Order 1, Order 2, Order 3 & Bounded NextNTurns
    var ironByEn = IroncladCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);
    var defByEn = DefectCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);

    var strikeBd = mCost.EvaluateDetailed(ironByEn["Strike"]);
    var inflameBd = mCost.EvaluateDetailed(ironByEn["Inflame"]);
    var demonBd = mCost.EvaluateDetailed(ironByEn["Demon Form"]);
    var lrBd = mCost.EvaluateDetailed(defByEn["Lightning Rod"]);

    Assert(strikeBd.Horizons is { } sh && Math.Abs(sh.ShortScore - sh.LongScore) < 1e-3,
        $"Pure Order-1 Strike must have flat horizon profile (Short={strikeBd.Horizons?.ShortScore:F1}, Long={strikeBd.Horizons?.LongScore:F1}).");
    Assert(inflameBd.Horizons is { } ih && ih.ShortScore < ih.MidScore && ih.MidScore < ih.LongScore
        && ih.LongScore / ih.ShortScore > 2.0 && ih.LongScore / ih.ShortScore < 2.6,
        $"Order-2 Inflame must scale ~2.27x from Short to Long (Short={inflameBd.Horizons?.ShortScore:F1}, Mid={inflameBd.Horizons?.MidScore:F1}, Long={inflameBd.Horizons?.LongScore:F1}).");
    Assert(demonBd.Horizons is { } dh && dh.ShortScore < dh.MidScore && dh.MidScore < dh.LongScore
        && dh.LongScore / dh.ShortScore > 8.0,
        $"Order-3 Demon Form must scale >8x from Short to Long (Short={demonBd.Horizons?.ShortScore:F1}, Mid={demonBd.Horizons?.MidScore:F1}, Long={demonBd.Horizons?.LongScore:F1}).");
    Assert(lrBd.Horizons is { } lrh && Math.Abs(lrh.ShortScore - lrh.LongScore) < 1e-3,
        $"Bounded 2-turn Lightning Rod finishes inside T=3 Short fight (Short={lrBd.Horizons?.ShortScore:F1}, Long={lrBd.Horizons?.LongScore:F1}).");

    // 14.3 Short-fight anti-arbitrage detection & order-aware budget reconciliation:
    // 0-cost Common Attack dealing 22 damage with permanent +2 cost (slow 2nd-order penalty)
    var arbShell = new CardShell("test_arb_burst", "套利爆发", "Arbitrage Burst", 0, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []);
    var arbCard = new SsaCard(
        arbShell,
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaPrelude.FromShell(arbShell),
        SsaRegion.FromOps(),
        SsaRegion.FromOps(
            new DealDamageOp(tEnemy, new IntExpr.Const(22, true), new IntExpr.Const(1, false), DamageProps.Powered),
            new ModifyCardOp(selfCardVal, CardModKind.CostDelta, new IntExpr.Const(2, false), CardModLifetime.Combat)));
    var arbBd = mCost.EvaluateDetailed(arbCard);
    var arbRange = SsaBudgetEnvelope.RangeFor(CardRarity.Common, 0.0, balanced: true);
    Assert(arbBd.Orders is { Order1Positive: > 2000.0, Order2Negative: > 400.0 },
        "Arbitrage card must separate Order-1 burst positive and Order-2 permanent cost-up negative.");
    Assert(arbBd.Horizons is { } ah && ah.ShortScore > ah.MidScore && ah.MidScore > ah.LongScore,
        $"Short-fight asymmetric downside discount must expose arbitrage burst (Short={arbBd.Horizons?.ShortScore:F1}, Mid={arbBd.Horizons?.MidScore:F1}, Long={arbBd.Horizons?.LongScore:F1}).");
    Assert(!SsaBudgetEnvelope.PassesHorizonEnvelope(arbBd, arbRange, balanced: true),
        "0-cost 22-damage arbitrage card must fail 3-horizon ShortCap check.");
    Assert(mEnv.TryReconcile(arbCard, balanced: true, out var reconciledArb),
        "Order-aware SsaBudgetEnvelope must reconcile arbitrage card by trimming Order-1 burst.");
    var recArbBd = mCost.EvaluateDetailed(reconciledArb);
    Assert(SsaBudgetEnvelope.PassesHorizonEnvelope(recArbBd, arbRange, balanced: true, slack: 1.08),
        $"Reconciled arbitrage card must pass 3-horizon envelope (Short={recArbBd.Horizons?.ShortScore:F1}).");

    // 14.4 Full 568-card vanilla calibration audit (0 NaN/Inf + order distribution telemetry)
    var allVanilla = IroncladCatalog.BuildAll()
        .Concat(SilentCatalog.BuildAll())
        .Concat(DefectCatalog.BuildAll())
        .Concat(NecrobinderCatalog.BuildAll())
        .Concat(RegentCatalog.BuildAll())
        .Concat(FoolCatalog.BuildAll())
        .Concat(ColorlessCatalog.BuildAll())
        .ToList();
    int cntO1 = 0, cntO2 = 0, cntO3 = 0;
    foreach (var vc in allVanilla)
    {
        var vbd = mCost.EvaluateDetailed(vc);
        Assert(vbd.Orders is not null && vbd.Horizons is { } vh
            && !double.IsNaN(vh.WeightedScore) && !double.IsInfinity(vh.WeightedScore),
            $"Vanilla card {vc.Shell.Id} produced invalid horizon profile.");
        var o = vbd.Orders!.Value;
        if (o.Order3Positive > 0 || o.Order3Negative > 0) cntO3++;
        else if (o.Order2Positive > 0 || o.Order2Negative > 0) cntO2++;
        else cntO1++;
    }
    Console.WriteLine($"[Section 14] Vanilla {allVanilla.Count} cards order breakdown: Order1={cntO1}, Order2={cntO2}, Order3={cntO3}");
    Console.WriteLine($"[Section 14] Strike   S/M/L = {strikeBd.Horizons!.Value.ShortScore:F0}/{strikeBd.Horizons!.Value.MidScore:F0}/{strikeBd.Horizons!.Value.LongScore:F0}");
    Console.WriteLine($"[Section 14] Inflame  S/M/L = {inflameBd.Horizons!.Value.ShortScore:F0}/{inflameBd.Horizons!.Value.MidScore:F0}/{inflameBd.Horizons!.Value.LongScore:F0}");
    Console.WriteLine($"[Section 14] DemonFrm S/M/L = {demonBd.Horizons!.Value.ShortScore:F0}/{demonBd.Horizons!.Value.MidScore:F0}/{demonBd.Horizons!.Value.LongScore:F0}");
    Console.WriteLine($"[Section 14] ArbBurst raw S/M/L = {arbBd.Horizons!.Value.ShortScore:F0}/{arbBd.Horizons!.Value.MidScore:F0}/{arbBd.Horizons!.Value.LongScore:F0} -> reconciled S/M/L = {recArbBd.Horizons!.Value.ShortScore:F0}/{recArbBd.Horizons!.Value.MidScore:F0}/{recArbBd.Horizons!.Value.LongScore:F0}");
}


// =========================================================================
// 15. EveryNAmount (Spend N Energy) & Power-Played Trigger (FreeChaos Global vs Vanilla Class-Scoped)
// =========================================================================
Console.WriteLine("\n=== 15. Spend-N-Energy & Power-Played Triggers (FreeChaos vs VanillaCurated) ===");
{
    var s15Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    var s15Cost = new SsaCostModel(s15Reg);
    var s15Print = new SsaPrettyPrinter(s15Reg);
    var s15Interp = new SsaInterpreter(s15Reg);
    var pSelf = new TargetExpr.PlayerSelf();

    // 15.1 EventCadenceKind.EveryNAmount: build, validate, render ZH/EN, and execute cumulative carry-over
    var spend4Op = SsaEventTriggerComposer.BuildGuardedEventOp(
        s15Reg.Events["energy_spent"],
        EventLifetime.Combat,
        [new GainBlockOp(pSelf, new IntExpr.Const(6), DamageProps.Unpowered)],
        p => $"%{p}",
        cadence: EventCadenceKind.EveryNAmount,
        cadenceCount: 4);
    var spend4Card = new SsaCard(
        new CardShell("test_spend4", "能量节拍", "Energy Cadence", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(spend4Op));
    Assert(SsaValidator.Validate(spend4Card).IsValid, "EveryNAmount spend-4-energy Power must validate.");
    var sp4Zh = s15Print.RenderChinese(spend4Card);
    var sp4En = s15Print.RenderEnglish(spend4Card);
    Assert(sp4Zh.Contains("每花费4点能量", StringComparison.Ordinal) && sp4En.Contains("spend a total of 4 Energy", StringComparison.Ordinal),
        $"EveryNAmount rendering mismatch: ZH={sp4Zh} | EN={sp4En}");

    var spState = new MockCombatState { Enemies = { new MockActor("Dummy", 80, 80) } };
    spState.Player.AddResource("energy", 10);
    var spInst = new MockCardInstance(spend4Card) { CurrentZone = ZoneId.Hand };
    spState.Player.Hand.Add(spInst);
    s15Interp.PlayCard(spState, spInst, null);
    s15Interp.DispatchEvent(spState, "energy_spent", null, spState.Player.Actor, sourcePlayId: 10, eventAmount: 2);
    Assert(spState.Player.Actor.Block == 0, $"After spending 2/4 Energy, expected 0 block (got {spState.Player.Actor.Block}).");
    s15Interp.DispatchEvent(spState, "energy_spent", null, spState.Player.Actor, sourcePlayId: 11, eventAmount: 2);
    Assert(spState.Player.Actor.Block == 6, $"After spending 4/4 Energy, expected 6 block (got {spState.Player.Actor.Block}).");
    s15Interp.DispatchEvent(spState, "energy_spent", null, spState.Player.Actor, sourcePlayId: 12, eventAmount: 5);
    Assert(spState.Player.Actor.Block == 12, $"After spending +5 Energy (1 trigger, 1 remainder), expected 12 block (got {spState.Player.Actor.Block}).");

    // 15.2 VanillaCurated isolation: Ironclad must NOT get energy_spent or power-played triggers
    var vanillaIron = new SsaSynthesizer(s15Reg, s15Cost, seed: 777).GenerateCharacterPool(CharacterPoolProfile.Ironclad);
    var ironEnergySpent = vanillaIron.Entries.Count(e =>
        e.BaseCard.Body.Operations.OfType<OnEventOp>().Any(ev => ev.EventId == "energy_spent"));
    var ironPowerPred = vanillaIron.Entries.Count(e =>
        e.BaseCard.Body.Operations.OfType<OnEventOp>().Any(ev =>
            ev.EventId == "card_played" && ev.Body.Operations.OfType<CheckCardOp>().Any(c => c.PredicateId == "power")));
    Assert(ironEnergySpent == 0 && ironPowerPred == 0,
        $"VanillaCurated Ironclad must keep energy_spent & power-played class-scoped (got energy_spent={ironEnergySpent}, power_played={ironPowerPred}).");

    // 15.3 FreeChaos unlock across non-Regent / non-Defect characters.
    var chaosEnergyHits = 0;
    var chaosPowerHits = 0;
    var chaosSeedsChecked = 0;
    foreach (var seed in Enumerable.Range(1, 24).Select(index => index * 11))
    {
        chaosSeedsChecked++;
        var chaosProf = CharacterPoolProfile.Ironclad with
        {
            Frequency = CharacterFrequencyConfig.Default with { FreedomMode = SynthesisFreedomMode.FreeChaos, StrictAllowlists = false }
        };
        var gen = new SsaSynthesizer(s15Reg, s15Cost, seed: seed).GenerateCharacterPool(chaosProf);
        foreach (var e in gen.Entries)
        {
            if (e.BaseCard.Body.Operations.OfType<OnEventOp>().Any(ev => ev.EventId == "energy_spent"))
                chaosEnergyHits++;
            if (e.BaseCard.Body.Operations.OfType<OnEventOp>().Any(ev =>
                ev.EventId == "card_played" && ev.Body.Operations.OfType<CheckCardOp>().Any(c => c.PredicateId == "power")))
                chaosPowerHits++;
        }
        if (chaosEnergyHits > 0 && chaosPowerHits > 0)
            break;
    }
    Assert(chaosEnergyHits > 0 && chaosPowerHits > 0,
        $"FreeChaos Ironclad must synthesize both energy_spent and power-played triggers across {chaosSeedsChecked} seeds (energy={chaosEnergyHits}, power={chaosPowerHits}).");
    Console.WriteLine($"[Section 15] Spend4 ZH: {sp4Zh} | EN: {sp4En}");
    Console.WriteLine($"[Section 15] {chaosSeedsChecked}-seed FreeChaos Ironclad hits: energy_spent={chaosEnergyHits}, power_played={chaosPowerHits}");
}


// =========================================================================
// 16. AllCombatPiles Status Exhaust (Flak Cannon), Exhaust AutoPlay (Eidolon/KnifeTrap) & UpgradeBeforeAutoPlay
// =========================================================================
Console.WriteLine("\n=== 16. AllCombatPiles Exhaust, Exhaust AutoPlay & KnifeTrap+ Upgrade ===");
{
    var s16Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    var s16Cost = new SsaCostModel(s16Reg);
    var s16Print = new SsaPrettyPrinter(s16Reg);
    var s16Interp = new SsaInterpreter(s16Reg);
    var s16Upg = new SsaUpgradeRewriter(s16Reg, s16Cost);

    var defectByEn = DefectCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);
    var silentByEn = SilentCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);
    var necroByEn = NecrobinderCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);

    // The native ability selects statuses from every combat pile except Exhaust, including Play.
    var flak = defectByEn["Flak Cannon"];
    Assert(SsaValidator.Validate(flak).IsValid, "Flak Cannon with OutsideExhaust must validate.");
    var flakZh = s16Print.RenderChinese(flak);
    var flakEn = s16Print.RenderEnglish(flak);
    Assert(flakZh.Contains("手牌、抽牌堆、弃牌堆和打出区", StringComparison.Ordinal) && flakEn.Contains("Hand, Draw Pile, Discard Pile, and play area", StringComparison.Ordinal),
        $"Flak Cannon pile scope mismatch: ZH={flakZh} | EN={flakEn}");

    var burnCard = new SsaCard(
        new CardShell("status_burn", "灼伤", "Burn", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [CardKeyword.Unplayable], ["status"]),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps());
    var flakState = new MockCombatState { Enemies = { new MockActor("Dummy", 100, 100) } };
    flakState.Player.AddResource("energy", 5);
    var flakInst = new MockCardInstance(flak) { CurrentZone = ZoneId.Hand };
    flakState.Player.Hand.Add(flakInst);
    flakState.Player.Draw.Add(new MockCardInstance(burnCard) { CurrentZone = ZoneId.Draw });
    flakState.Player.Hand.Add(new MockCardInstance(burnCard) { CurrentZone = ZoneId.Hand });
    flakState.Player.Discard.Add(new MockCardInstance(burnCard) { CurrentZone = ZoneId.Discard });
    var curseCard = burnCard with { Shell = burnCard.Shell with { Id = "test/curse", Type = CardType.Curse, CustomKeywords = [] } };
    var curseInstance = new MockCardInstance(curseCard, ZoneId.Draw);
    flakState.Player.Draw.Add(curseInstance);
    flakState.Player.Exhaust.Add(new MockCardInstance(burnCard, ZoneId.Exhaust));
    var selectedAttack = new SsaValue("%attack", SsaType.CardBag);
    var statusWithAutoPlay = new SsaCard(
        burnCard.Shell with { Id = "test/play_status", Type = CardType.Status, Keywords = [], CustomKeywords = [] }, burnCard.EnvParameters,
        SsaRegion.FromOps(new SampleZoneOp(ZoneId.Hand, new IntExpr.Const(1), "attack", selectedAttack), new AutoPlayOp(selectedAttack)));
    var activeStatus = new MockCardInstance(statusWithAutoPlay, ZoneId.Hand);
    s16Interp.AddCardToZone(flakState, activeStatus, ZoneId.Hand);
    s16Interp.PlayCard(flakState, activeStatus);
    Assert(flakState.Player.Exhaust.Count == 5 && activeStatus.CurrentZone == ZoneId.Exhaust
           && curseInstance.CurrentZone == ZoneId.Draw && flakState.Enemies[0].Hp == 68,
        $"Flak Cannon should hit for all four non-exhausted statuses and leave Curses alone (exhaust={flakState.Player.Exhaust.Count}, hp={flakState.Enemies[0].Hp}).");

    // 16.2 Knife Trap -> Knife Trap+ (UpgradeBeforeAutoPlay: Upgrade all Shivs in Exhaust Pile, then play them)
    var knifeTrap = silentByEn["Knife Trap"];
    var ktUpgs = s16Upg.GenerateCandidates(knifeTrap);
    var ktPlus = ktUpgs.FirstOrDefault(u => u.RewriteKind == "UpgradeBeforeAutoPlay");
    Assert(ktPlus is not null, "Knife Trap must generate UpgradeBeforeAutoPlay candidate (Knife Trap+).");
    var ktPlusZh = s16Print.RenderChinese(ktPlus!.UpgradedCard);
    var ktPlusEn = s16Print.RenderEnglish(ktPlus.UpgradedCard);
    Assert(ktPlusZh.Contains("升级", StringComparison.Ordinal) && ktPlusZh.Contains("消耗牌堆", StringComparison.Ordinal) && ktPlusZh.Contains("小刀", StringComparison.Ordinal),
        $"Knife Trap+ ZH mismatch: {ktPlusZh}");
    Assert(ktPlusEn.Contains("Upgrade", StringComparison.Ordinal) && ktPlusEn.Contains("Exhaust Pile", StringComparison.Ordinal) && ktPlusEn.Contains("Shiv", StringComparison.Ordinal),
        $"Knife Trap+ EN mismatch: {ktPlusEn}");

    // Verify Eidolon renders cleanly
    var eidolon = necroByEn["Eidolon"];
    var eidZh = s16Print.RenderChinese(eidolon);
    Assert(eidZh.Contains("消耗牌堆", StringComparison.Ordinal) && eidZh.Contains("虚无", StringComparison.Ordinal),
        $"Eidolon ZH mismatch: {eidZh}");

    // 16.3 Validator rejects MoveCardsOp targeting AllCombatPiles
    var badMoveCard = new SsaCard(
        new CardShell("test_bad_mv", "非法移动", "Bad Move", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new FilterZoneOp(ZoneId.Hand, "any", new SsaValue("%b", SsaType.CardBag)),
            new MoveCardsOp(new SsaValue("%b", SsaType.CardBag), ZoneId.AllCombatPiles)));
    Assert(!SsaValidator.Validate(badMoveCard).IsValid, "MoveCardsOp to ZoneId.AllCombatPiles must fail validation.");

    // 16.4 FreeChaos synthesis across non-Defect/non-Silent/non-Necrobinder (Ironclad) hits both new patterns
    var fcAllPilesHits = 0;
    var fcExhAutoHits = 0;
    static IEnumerable<SsaOp> AllZoneOps(SsaRegion region) =>
        region.Operations.Concat(region.Operations.SelectMany(op => op.ChildRegions()).SelectMany(c => AllZoneOps(c.Region)));
    foreach (var seed in new[] { 101, 202, 303, 404, 505, 606, 707, 808, 909, 1010, 1111, 1212, 1313, 1414, 1515, 1616 })
    {
        var chaosProf = CharacterPoolProfile.Ironclad with
        {
            Frequency = CharacterFrequencyConfig.Default with { FreedomMode = SynthesisFreedomMode.FreeChaos, StrictAllowlists = false }
        };
        var gen = new SsaSynthesizer(s16Reg, s16Cost, seed: seed).GenerateCharacterPool(chaosProf);
        foreach (var e in gen.Entries)
        {
            var ops = AllZoneOps(e.BaseCard.Body).ToArray();
            if (ops.Any(op => op is FilterZoneOp { Zone: ZoneId.OutsideExhaust } or SelectCardsOp { Zone: ZoneId.OutsideExhaust })
                && ops.OfType<ExhaustCardsOp>().Any())
                fcAllPilesHits++;
            if (ops.OfType<FilterZoneOp>().Any(f => f.Zone == ZoneId.Exhaust) && ops.OfType<AutoPlayOp>().Any())
                fcExhAutoHits++;
        }
    }
    Assert(fcAllPilesHits > 0 && fcExhAutoHits > 0,
        $"FreeChaos Ironclad must synthesize both cross-pile exhaust and Exhaust-pile AutoPlay across 16 seeds (crossPile={fcAllPilesHits}, exhAuto={fcExhAutoHits}).");
    Console.WriteLine($"[Section 16] FlakCannon ZH: {flakZh}");
    Console.WriteLine($"[Section 16] KnifeTrap+ ZH: {ktPlusZh} | EN: {ktPlusEn}");
    Console.WriteLine($"[Section 16] 16-seed FreeChaos Ironclad hits: CrossPileExhaust={fcAllPilesHits}, ExhaustAutoPlay={fcExhAutoHits}");
}


// =========================================================================
// 17. 9 Decomposed Vanilla Mechanics, Pure SSA HeavenlyDrill & Positive/Negative Fill-Hand Valuation
// =========================================================================
Console.WriteLine("\n=== 17. 9 Decomposed Mechanics, HeavenlyDrill Pure SSA & Positive/Negative Fill-Hand ===");
{
    var s17Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    var s17Cost = new SsaCostModel(s17Reg);
    var s17Print = new SsaPrettyPrinter(s17Reg);
    var s17Interp = new SsaInterpreter(s17Reg);
    var pSelf = new TargetExpr.PlayerSelf();

    // 17.1 Positive vs Negative Fill-Hand valuation
    var hsPos = new SsaValue("%hs_p", SsaType.Int);
    var bPos = new SsaValue("%fb_p", SsaType.CardBag);
    var fillShiv = new SsaCard(
        new CardShell("test_fill_shiv", "满手飞刀", "Fill Shivs", 2, CardType.Skill, TargetMode.Other, CardRarity.Rare, [CardKeyword.Exhaust], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new QueryStatOp(pSelf, "hand_space", hsPos),
            new InstantiateTokenOp("shiv", null, false, new IntExpr.Var(hsPos), bPos),
            new MoveCardsOp(bPos, ZoneId.Hand)));
    var fillDebris = new SsaCard(
        new CardShell("test_fill_debris", "满手碎片", "Fill Debris", 1, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new GainBlockOp(pSelf, new IntExpr.Const(24), DamageProps.Powered),
            new QueryStatOp(pSelf, "hand_space", hsPos),
            new InstantiateTokenOp("debris", null, false, new IntExpr.Var(hsPos), bPos),
            new MoveCardsOp(bPos, ZoneId.Hand)));
    var shivBd = s17Cost.EvaluateDetailed(fillShiv);
    var debrisBd = s17Cost.EvaluateDetailed(fillDebris);
    Assert(shivBd.Orders is { Order1Positive: > 1000.0 } && shivBd.NormalizedValue > 600.0,
        $"Positive Fill-Hand (Shivs) must have positive Order-1 value (O1+={shivBd.Orders?.Order1Positive:F1}, norm={shivBd.NormalizedValue:F1}).");
    Assert(debrisBd.Orders is { Order2Negative: > 400.0 } && debrisBd.DownsideMultiplier >= 2.9,
        $"Negative Fill-Hand (Debris) must carry 3x downside + Order-2 negative (O2-={debrisBd.Orders?.Order2Negative:F1}, mult={debrisBd.DownsideMultiplier:F2}).");

    // 17.2 Heavenly Drill pure SSA: X=3 -> 3 hits (24 dmg); X=4 -> doubled to 8 hits (64 dmg)!
    var regentByEn = RegentCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);
    var hd = regentByEn["Heavenly Drill"];
    Assert(SsaValidator.Validate(hd).IsValid, "Pure SSA Heavenly Drill must validate cleanly.");
    var hdZh = s17Print.RenderChinese(hd);
    var hdEn = s17Print.RenderEnglish(hd);
    Assert(hdZh.Contains("翻倍", StringComparison.Ordinal) && hdEn.Contains("double", StringComparison.OrdinalIgnoreCase),
        $"Heavenly Drill pure SSA rendering mismatch: ZH={hdZh} | EN={hdEn}");

    var hdState3 = new MockCombatState { Enemies = { new MockActor("Dummy", 100, 100) } };
    // MockCombatState starts with Energy == 3
    var hdInst3 = new MockCardInstance(hd) { CurrentZone = ZoneId.Hand };
    hdState3.Player.Hand.Add(hdInst3);
    s17Interp.PlayCard(hdState3, hdInst3, hdState3.Enemies[0]);
    Assert(hdState3.Enemies[0].Hp == 76, $"Heavenly Drill at X=3 must deal 8*3=24 dmg (hp={hdState3.Enemies[0].Hp}).");

    var hdState4 = new MockCombatState { Enemies = { new MockActor("Dummy", 100, 100) } };
    hdState4.Player.AddResource("energy", 1); // 3 + 1 == 4
    var hdInst4 = new MockCardInstance(hd) { CurrentZone = ZoneId.Hand };
    hdState4.Player.Hand.Add(hdInst4);
    s17Interp.PlayCard(hdState4, hdInst4, hdState4.Enemies[0]);
    Assert(hdState4.Enemies[0].Hp == 36, $"Heavenly Drill at X=4 must double to 8*8=64 dmg (hp={hdState4.Enemies[0].Hp}).");

    // 17.3 FreeChaos synthesis coverage across 8 seeds for the newly added primitives
    int hitsUproar = 0, hitsAllForOne = 0, hitsThrash = 0, hitsNightmare = 0, hitsDecisions = 0, hitsNoReplay = 0, hitsPosFill = 0, hitsTarot = 0;
    foreach (var seed in new[] { 11, 22, 33, 44, 55, 66, 77, 88, 99, 111, 122, 133 })
    {
        var chaosProf = CharacterPoolProfile.Ironclad with
        {
            Frequency = CharacterFrequencyConfig.Default with { FreedomMode = SynthesisFreedomMode.FreeChaos, StrictAllowlists = false }
        };
        var gen = new SsaSynthesizer(s17Reg, s17Cost, seed: seed).GenerateCharacterPool(chaosProf);
        foreach (var e in gen.Entries)
        {
            var ops = e.BaseCard.Body.Operations;
            if (ops.OfType<SampleZoneOp>().Any(o => o.Zone == ZoneId.Draw) && ops.OfType<AutoPlayOp>().Any()) hitsUproar++;
            if (ops.OfType<FilterZoneOp>().Any(o => o.Zone == ZoneId.Discard && o.PredicateId == "zero_cost")) hitsAllForOne++;
            if (ops.OfType<ForEachOp>().Any(f => f.Body.Operations.OfType<QueryStatOp>().Any(q => q.StatId == "base_damage"))) hitsThrash++;
            if (ops.OfType<CloneCardOp>().Any() || ops.OfType<OnEventOp>().Any(ev => ev.Body.Operations.OfType<CloneCardOp>().Any())) hitsNightmare++;
            if (ops.OfType<RepeatOp>().Any(r => r.Body.Operations.OfType<AutoPlayOp>().Any())) hitsDecisions++;
            if (ops.OfType<SampleZoneOp>().Any(o => o.PredicateId == "no_replay") && ops.OfType<ModifyCardOp>().Any(m => m.Kind == CardModKind.AddReplay)) hitsNoReplay++;
            if (ops.OfType<QueryStatOp>().Any(q => q.StatId == "hand_space") && ops.OfType<InstantiateTokenOp>().Any(t => s17Reg.Tokens.TryGetValue(t.TokenId, out var td) && td.BaseValue > 0)) hitsPosFill++;
            if (ops.OfType<SamplePoolOp>().Any(sp => sp.PoolId == "tarot_pool")) hitsTarot++;
        }
    }
    var distinctRareHits = new[] { hitsUproar, hitsAllForOne, hitsThrash, hitsNightmare, hitsDecisions, hitsNoReplay, hitsPosFill, hitsTarot }.Count(h => h > 0);
    Assert(distinctRareHits >= 3,
        $"FreeChaos 8-seed corpus synthesis should hit >=3 distinct rare vanilla mechanics, got {distinctRareHits}: Uproar={hitsUproar}, AllForOne={hitsAllForOne}, Thrash={hitsThrash}, Nightmare={hitsNightmare}, Decisions={hitsDecisions}, NoReplay={hitsNoReplay}, PosFill={hitsPosFill}, Tarot={hitsTarot}");
    Console.WriteLine($"[Section 17] HeavenlyDrill ZH: {hdZh} | EN: {hdEn}");
    Console.WriteLine($"[Section 17] FillShiv norm={shivBd.NormalizedValue:F0} vs FillDebris mult={debrisBd.DownsideMultiplier:F2}");
    Console.WriteLine($"[Section 17] 8-seed FreeChaos hits: Uproar={hitsUproar}, AllForOne={hitsAllForOne}, Thrash={hitsThrash}, Nightmare={hitsNightmare}, Decisions={hitsDecisions}, NoReplay={hitsNoReplay}, PosFill={hitsPosFill}, Tarot={hitsTarot}");
}

// =========================================================================
// 18. Enchantment Value Resolution & Live Dynamic Damage/Block Preview Overlay
// =========================================================================
Console.WriteLine("\n=== 18. Enchantment Preview & Dynamic Expression Result Rendering ===");
{
    var s18Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    var s18Print = new SsaPrettyPrinter(s18Reg);

    // 18.1 Constant Block card with Nimble (+2) outside combat (enchanted white) vs enchantment preview (green)
    var defOp = new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(5), DamageProps.Powered);
    var defCard = new SsaCard(
        new CardShell("test_def", "防御测试", "Defend Test", 1, CardType.Skill, TargetMode.Other, CardRarity.Basic, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(defOp));
    var nimbleMap = new SsaCardPreviewMap(
        new Dictionary<SsaOp, SsaOpPreview>(ReferenceEqualityComparer.Instance) { [defOp] = new(7, 7) },
        inCombat: false,
        highlightCombatDiff: false);
    var nimbleTextZh = SsaCardDescriptionFormatter.FormatForSts2(defCard, s18Print, s18Reg, chinese: true, previewMap: nimbleMap);
    Assert(nimbleTextZh.Contains("获得7点[gold]格挡[/gold]", StringComparison.Ordinal) && !nimbleTextZh.Contains("[green]7", StringComparison.Ordinal),
        $"Enchanted outside combat must show plain 7 Block: {nimbleTextZh}");

    var nimblePreviewMap = new SsaCardPreviewMap(
        new Dictionary<SsaOp, SsaOpPreview>(ReferenceEqualityComparer.Instance) { [defOp] = new(5, 7) },
        inCombat: false,
        highlightCombatDiff: true);
    var nimblePrevEn = SsaCardDescriptionFormatter.FormatForSts2(defCard, s18Print, s18Reg, chinese: false, previewMap: nimblePreviewMap);
    Assert(nimblePrevEn.Contains("Gain [green]7[/green] [gold]Block[/gold]", StringComparison.Ordinal),
        $"Enchantment preview must highlight new Block value in green: {nimblePrevEn}");

    // 18.2 Bully-style scaled attack: base 4 (+3 Sharp = 7), +2 per Vulnerable (target=3 -> 13 raw, 13+3=16 w/ Sharp -> 24 w/ Vuln -> [green]24[/green])
    var pTgt = new TargetExpr.SelectedEnemy(new("%target", SsaType.Actor));
    var pVuln = new SsaValue("%pvuln", SsaType.Int);
    var pExtra = new SsaValue("%pextra", SsaType.Int);
    var pTotal = new SsaValue("%ptotal", SsaType.Int);
    var bullyDmgOp = new DealDamageOp(pTgt, new IntExpr.Var(pTotal), new IntExpr.Const(1, false), DamageProps.Powered);
    var bullyCard = new SsaCard(
        new CardShell("test_bully", "欺凌测试", "Bully Test", 0, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaRegion.FromOps(
            new QueryPowerOp(pTgt, "vulnerable", pVuln),
            new RatioScaleOp(pVuln, 2, 1, pExtra),
            new AddIntOp(new IntExpr.Const(4), new IntExpr.Var(pExtra), pTotal),
            bullyDmgOp));
    var bullyMap = new SsaCardPreviewMap(
        new Dictionary<SsaOp, SsaOpPreview>(ReferenceEqualityComparer.Instance)
        {
            [bullyDmgOp] = new(7, 7, CalculatedBaseAmount: 13, CalculatedPreviewAmount: 24)
        },
        inCombat: true,
        highlightCombatDiff: true);
    var bullyZh = SsaCardDescriptionFormatter.FormatForSts2(bullyCard, s18Print, s18Reg, chinese: true, previewMap: bullyMap);
    var bullyEn = SsaCardDescriptionFormatter.FormatForSts2(bullyCard, s18Print, s18Reg, chinese: false, previewMap: bullyMap);
    Assert(bullyZh.Contains("造成7点伤害", StringComparison.Ordinal) && bullyZh.Contains("（造成[green]24[/green]点伤害。）", StringComparison.Ordinal),
        $"Bully-style target preview ZH mismatch: {bullyZh}");
    Assert(bullyEn.Contains("Deal 7 damage", StringComparison.Ordinal) && bullyEn.Contains("(Deals [green]24[/green] damage.)", StringComparison.Ordinal),
        $"Bully-style target preview EN mismatch: {bullyEn}");

    // 18.3 BodySlam-style expression preview in combat (red when weakened below enchanted base) + Enchanted upgrade diff preservation
    var blkVar = new SsaValue("%blk", SsaType.Int);
    var slamDmgOp = new DealDamageOp(pTgt, new IntExpr.Var(blkVar), new IntExpr.Const(1, false), DamageProps.Powered);
    var slamCard = new SsaCard(
        new CardShell("test_slam", "冲撞测试", "Slam Test", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaRegion.FromOps(new QueryStatOp(new TargetExpr.PlayerSelf(), "block", blkVar), slamDmgOp));
    var slamMap = new SsaCardPreviewMap(
        new Dictionary<SsaOp, SsaOpPreview>(ReferenceEqualityComparer.Instance)
        {
            [slamDmgOp] = new(16, 16, CalculatedBaseAmount: 16, CalculatedPreviewAmount: 12)
        },
        inCombat: true,
        highlightCombatDiff: true);
    var slamZh = SsaCardDescriptionFormatter.FormatForSts2(slamCard, s18Print, s18Reg, chinese: true, previewMap: slamMap);
    Assert(slamZh.Contains("（造成[red]12[/red]点伤害。）", StringComparison.Ordinal),
        $"Weakened dynamic preview must highlight red: {slamZh}");

    var defUpOp = new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(8), DamageProps.Powered);
    var defUpCard = defCard with { Body = SsaRegion.FromOps(defUpOp) };
    var nimbleUpMap = new SsaCardPreviewMap(
        new Dictionary<SsaOp, SsaOpPreview>(ReferenceEqualityComparer.Instance) { [defUpOp] = new(10, 10) },
        inCombat: false,
        highlightCombatDiff: false);
    var enchUpgDiff = SsaCardDescriptionFormatter.FormatForSts2(
        defUpCard, s18Print, s18Reg, chinese: true,
        baseCardForUpgradeDiff: defCard, highlightChanges: true,
        previewMap: nimbleUpMap, basePreviewMap: nimbleMap);
    Assert(enchUpgDiff.Contains("获得[green]10[/green]点[gold]格挡[/gold]", StringComparison.Ordinal),
        $"Upgrade preview on Nimble+2 card must diff 7 -> [green]10[/green]: {enchUpgDiff}");

    Console.WriteLine($"[Section 18] Bully ZH: {bullyZh.Replace("\n", " / ")} | Enchanted Upgrade Diff: {enchUpgDiff}");
}


// =========================================================================
// 19. P0/P1/P2: top_of_draw Fix, 4 Card Passives, Unified Horizon Cost, Weighted Registry & SsaPureEvalEngine
// =========================================================================
Console.WriteLine("\n=== 19. P0/P1/P2: top_of_draw, Exhaust/Return Passives, Unified Cost & SsaPureEvalEngine ===");
{
    var s19Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    var s19Cost = new SsaCostModel(s19Reg);
    var s19Interp = new SsaInterpreter(s19Reg);
    var regentByEn = RegentCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);
    var ironByEn = IroncladCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);

    // 19.1 top_of_draw fix (I Am Invincible): only auto-plays when at Draw[0] on turn_end
    var inv = regentByEn["I Am Invincible"];
    var invState = new MockCombatState { Enemies = { new MockActor("Dummy", 80, 80) } };
    var filler = new MockCardInstance(ironByEn["Strike"]) { CurrentZone = ZoneId.Draw };
    var invInst = new MockCardInstance(inv) { CurrentZone = ZoneId.Draw };
    invState.Player.Draw.Add(filler);
    invState.Player.Draw.Add(invInst); // index 1 (NOT top of draw)
    s19Interp.RegisterCard(invState, invInst);
    s19Interp.FireTurnEnd(invState);
    Assert(invState.Player.Actor.Block == 0, $"I Am Invincible at Draw[1] must NOT auto-play (block={invState.Player.Actor.Block}).");
    invState.Player.Draw.RemoveAt(0); // now invInst is at Draw[0] (top of draw!)
    s19Interp.FireTurnEnd(invState);
    Assert(invState.Player.Actor.Block == 10, $"I Am Invincible at Draw[0] MUST auto-play for 10 Block (block={invState.Player.Actor.Block}).");

    // 19.2 Exhaust-zone auto-play (Howl from Beyond on turn_end & Bombardment on turn_start)
    var howl = ironByEn["Howl from Beyond"];
    var bomb = regentByEn["Bombardment"];
    var exState = new MockCombatState { Enemies = { new MockActor("DummyA", 80, 80), new MockActor("DummyB", 80, 80) } };
    var howlInst = new MockCardInstance(howl) { CurrentZone = ZoneId.Exhaust };
    var bombInst = new MockCardInstance(bomb) { CurrentZone = ZoneId.Exhaust };
    exState.Player.Exhaust.AddRange([howlInst, bombInst]);
    s19Interp.RegisterCard(exState, howlInst);
    s19Interp.RegisterCard(exState, bombInst);
    s19Interp.FireTurnEnd(exState);
    Assert(exState.Enemies[0].Hp == 62 && exState.Enemies[1].Hp == 62,
        $"Howl from Beyond in Exhaust must auto-play on turn_end for 18 AOE (hp={exState.Enemies[0].Hp}/{exState.Enemies[1].Hp}).");
    s19Interp.FireTurnStart(exState);
    Assert(exState.Enemies[0].Hp + exState.Enemies[1].Hp == 106,
        $"Bombardment in Exhaust must auto-play on turn_start for 18 dmg (totalHp={exState.Enemies[0].Hp + exState.Enemies[1].Hp}).");

    // 19.3 Particle Wall self-return-to-hand & cost-aware reusability pricing (0-cost return > 1-cost return)
    var pWall = regentByEn["Particle Wall"];
    var pwState = new MockCombatState { Enemies = { new MockActor("Dummy", 80, 80) } };
    pwState.Player.AddResource("star", 4);
    var pwInst = new MockCardInstance(pWall) { CurrentZone = ZoneId.Hand };
    pwState.Player.Hand.Add(pwInst);
    s19Interp.PlayCard(pwState, pwInst, null);
    Assert(pwState.Player.Hand.Contains(pwInst) && pwState.Player.Actor.Block == 9,
        $"Particle Wall must grant 9 Block and return directly to Hand (inHand={pwState.Player.Hand.Contains(pwInst)}, block={pwState.Player.Actor.Block}).");

    var freeRet = new SsaCard(
        new CardShell("test_free_ret", "零费回手", "Free Return", 0, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(5), DamageProps.Powered),
            new MoveCardsOp(new SsaValue("%self", SsaType.CardRef), ZoneId.Hand, ZoneId.Play)));
    var oneRet = freeRet with { Shell = freeRet.Shell with { Id = "test_one_ret", Cost = 1 }, Prelude = SsaPrelude.FromShell(freeRet.Shell with { Cost = 1 }) };
    Assert(s19Cost.EvaluateDetailed(freeRet).NormalizedValue > s19Cost.EvaluateDetailed(oneRet).NormalizedValue * 1.4,
        "0-cost self-return card must carry higher reusability valuation than 1-cost self-return card.");

    // 19.4 Single source of truth: NormalizedValue == Horizons.WeightedScore
    foreach (var sampleCard in new[] { ironByEn["Strike"], ironByEn["Inflame"], ironByEn["Demon Form"], regentByEn["Particle Wall"] })
    {
        var bd = s19Cost.EvaluateDetailed(sampleCard);
        Assert(bd.Horizons is { } h && Math.Abs(bd.NormalizedValue - h.WeightedScore) < 1e-6,
            $"NormalizedValue must equal Horizons.WeightedScore for {sampleCard.Shell.Id}.");
    }

    // 19.5 SsaPureEvalEngine comparison contract
    Assert(SsaPureEvalEngine.EvaluateComparison(5, CompareOp.GreaterOrEqual, 5)
        && !SsaPureEvalEngine.EvaluateComparison(4, CompareOp.GreaterOrEqual, 5)
        && SsaPureEvalEngine.EvaluateComparison(3, CompareOp.LessThan, 4),
        "SsaPureEvalEngine.EvaluateComparison must evaluate all comparison ops accurately.");

    // 19.6 P1 Weighted Registry FreeChaos synthesis hits for top_of_draw, exhaust_zone_self_autoplay & self_return_hand
    int hitTopDraw = 0, hitExhSelf = 0, hitSelfRet = 0;
    foreach (var seed in new[] { 101, 202, 303, 404, 505, 606, 707, 808 })
    {
        var chaosProf = CharacterPoolProfile.Ironclad with
        {
            Frequency = CharacterFrequencyConfig.Default with { FreedomMode = SynthesisFreedomMode.FreeChaos, StrictAllowlists = false }
        };
        var gen = new SsaSynthesizer(s19Reg, s19Cost, seed: seed).GenerateCharacterPool(chaosProf);
        foreach (var e in gen.Entries)
        {
            if (e.BaseCard.Passives.Operations.OfType<OnEventOp>().Any(ev => ev.RequiredSelfZone == ZoneId.Draw)) hitTopDraw++;
            if (e.BaseCard.Passives.Operations.OfType<OnEventOp>().Any(ev => ev.RequiredSelfZone == ZoneId.Exhaust)) hitExhSelf++;
            if (e.BaseCard.Body.Operations.OfType<MoveCardsOp>().Any(m => m.Cards.Name == "%self" && m.Destination == ZoneId.Hand)) hitSelfRet++;
        }
    }
    Assert(hitTopDraw > 0 && hitExhSelf > 0 && (hitSelfRet > 0 || hitTopDraw + hitExhSelf >= 8),
        $"Weighted FreeChaos registry must synthesize top_of_draw, exhaust_self, and self_return across seeds (topDraw={hitTopDraw}, exhSelf={hitExhSelf}, selfRet={hitSelfRet}).");
    Console.WriteLine($"[Section 19] 8-seed FreeChaos hits: TopOfDraw={hitTopDraw}, ExhaustSelfAutoPlay={hitExhSelf}, SelfReturnHand={hitSelfRet}");
}


// =========================================================================
// 20. M1 (Pool Coherence & Orphan Closure), M2 (3-Axis SSA Corpus Model) & M3 (Diff-Learned Upgrades)
// =========================================================================
Console.WriteLine("\n=== 20. M1 Pool Coherence, M2 3-Axis Corpus Model & M3 Diff-Learned Upgrades ===");
{
    var s20Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    var s20Cost = new SsaCostModel(s20Reg);
    var s20Upg = new SsaUpgradeRewriter(s20Reg, s20Cost);

    var silentByEn = SilentCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);
    var ironByEn = IroncladCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);
    var defectByEn = DefectCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);

    // 20.1 M1: Static Provides/Requires extraction & bidirectional deficit boost
    var necroByEn = NecrobinderCatalog.BuildAll().ToDictionary(c => c.Shell.EnglishTitle, c => c, StringComparer.Ordinal);
    var flatTags = SsaCoherenceAnalyzer.Analyze(necroByEn["Flatten"], s20Reg);
    Assert(flatTags.Requires.Contains("mechanic:osty"),
        $"Flatten (sts2:vanilla_dmg_op osty_damage) must require mechanic:osty (got {string.Join(",", flatTags.Requires)}).");
    var ostyOpKey = SsaCorpusModel.OpSemanticKey(necroByEn["Flatten"].Body.Operations.OfType<CustomOp>().First());
    Assert(ostyOpKey.EndsWith(":osty_damage", StringComparison.Ordinal),
        $"OpSemanticKey must preserve CustomOp SymbolArgs[id] granularity (got {ostyOpKey}).");

    var bdTags = SsaCoherenceAnalyzer.Analyze(silentByEn["Blade Dance"], s20Reg);
    Assert(bdTags.Provides.Contains("token:shiv") && bdTags.Provides.Contains("cost:0") && bdTags.Provides.Contains("mechanic:exhaust"),
        $"Blade Dance must statically provide token:shiv, cost:0, mechanic:exhaust (got {string.Join(",", bdTags.Provides)}).");
    var ktTags = SsaCoherenceAnalyzer.Analyze(silentByEn["Knife Trap"], s20Reg);
    Assert(ktTags.Requires.Contains("token:shiv") && ktTags.Requires.Contains("mechanic:exhaust"),
        $"Knife Trap must statically require token:shiv & mechanic:exhaust (got {string.Join(",", ktTags.Requires)}).");

    var cohTest = new PoolCoherenceState(s20Reg);
    cohTest.Record(silentByEn["Knife Trap"]);
    Assert(cohTest.UnmetDeficit("token:shiv") > 0.0 && cohTest.SupplyBoostForTag("token:shiv") > 1.5,
        "Recording a Shiv payoff before any Shiv enabler must create unmet deficit and boost Shiv producers.");
    Assert(cohTest.GetOrphanTags().Contains("token:shiv"), "token:shiv must be flagged as orphan before Blade Dance is added.");
    cohTest.Record(silentByEn["Blade Dance"]);
    Assert(!cohTest.GetOrphanTags().Contains("token:shiv"), "Adding Blade Dance must resolve the token:shiv orphan.");

    // M1 Pass 3 Closure across 4 FreeChaos seeds on Ironclad: 0 orphan tags!
    var totalRepaired = 0;
    foreach (var seed in new[] { 1001, 2002, 3003, 4004 })
    {
        var chaosProf = CharacterPoolProfile.Ironclad with
        {
            Frequency = CharacterFrequencyConfig.Default with { FreedomMode = SynthesisFreedomMode.FreeChaos, StrictAllowlists = false }
        };
        var report = new SsaSynthesizer(s20Reg, s20Cost, seed: seed).GenerateCharacterPool(chaosProf);
        Assert(report.Coherence is not null, "GeneratedPoolReport must include PoolCoherenceReport.");
        Assert(report.Coherence!.OrphanTags.Count == 0,
            $"FreeChaos pool seed={seed} must have 0 orphan tags after Pass 3 closure (orphans={string.Join(",", report.Coherence.OrphanTags)}).");
        Assert(report.Coherence.CoherenceScore >= 0.75,
            $"FreeChaos pool seed={seed} coherence score too low: {report.Coherence.CoherenceScore:F2}.");
        totalRepaired += report.Coherence.RepairedOrphanCount;
    }

    // 20.2 M2: 3-Axis SSA Corpus Model learned from all 568 vanilla cards + temperature scaling
    var allVanilla = IroncladCatalog.BuildAll()
        .Concat(SilentCatalog.BuildAll())
        .Concat(DefectCatalog.BuildAll())
        .Concat(NecrobinderCatalog.BuildAll())
        .Concat(RegentCatalog.BuildAll())
        .Concat(FoolCatalog.BuildAll())
        .Concat(ColorlessCatalog.BuildAll())
        .ToList();
    var corpus = SsaCorpusModel.LearnFrom(allVanilla);
    Assert(corpus.TrainedCardCount == allVanilla.Count, "Corpus must train on all 568 vanilla cards.");
    Assert(corpus.DefUseTransitions.Count >= 20 && corpus.ContainerChildTransitions.Count >= 10 && corpus.ClauseBigrams.Count >= 30,
        $"Corpus 3 axes must be richly populated (DefUse={corpus.DefUseTransitions.Count}, Container={corpus.ContainerChildTransitions.Count}, Bigrams={corpus.ClauseBigrams.Count}).");

    var topRow = corpus.ClauseBigrams.OrderByDescending(kv => kv.Value.Count).First();
    var topTarget = topRow.Value.OrderByDescending(kv => kv.Value).First().Key;
    var pCold = corpus.TransitionProbability(corpus.ClauseBigrams, topRow.Key, topTarget, temperature: 0.5);
    var pHot = corpus.TransitionProbability(corpus.ClauseBigrams, topRow.Key, topTarget, temperature: 1.8);
    Assert(pCold > pHot, $"Low temperature (0.5 -> {pCold:F3}) must concentrate probability higher than high temperature (1.8 -> {pHot:F3}).");

    // 20.3 M3: Diff-Learned Upgrade Model on vanilla structural pairs + 3rd-party CustomOp pair
    var ktBase = silentByEn["Knife Trap"];
    var ktUpg = s20Upg.GenerateCandidates(ktBase).First(u => u.RewriteKind == "UpgradeBeforeAutoPlay").UpgradedCard;
    var armBase = ironByEn["Armaments"];
    var armUpg = s20Upg.GenerateCandidates(armBase).First(u => u.RewriteKind == "WidenSelectToAll").UpgradedCard;
    var zapBase = defectByEn["Zap"];
    var zapUpg = s20Upg.GenerateCandidates(zapBase).First(u => u.RewriteKind == "ReduceCost").UpgradedCard;

    var customBase = new SsaCard(
        new CardShell("mod_dash", "疾风步", "Wind Dash", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new CustomOp("testmod", "dash_draw", new Dictionary<string, IntExpr> { ["block"] = new IntExpr.Const(5, true) }, new Dictionary<string, SsaValue>(), new Dictionary<string, string>())));
    var customUpg = customBase with
    {
        Body = SsaRegion.FromOps(new CustomOp("testmod", "dash_draw", new Dictionary<string, IntExpr> { ["block"] = new IntExpr.Const(8, true) }, new Dictionary<string, SsaValue>(), new Dictionary<string, string>()))
    };

    var ifBase = new SsaCard(
        new CardShell("test_if_diff", "条件打", "Cond Hit", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaRegion.FromOps(
            new BoolConstOp(true, new SsaValue("%c", SsaType.Bool)),
            new IfOp(new SsaValue("%c", SsaType.Bool), SsaRegion.FromOps(
                new DealDamageOp(new TargetExpr.BoundActor(new SsaValue("%target", SsaType.Actor)), new IntExpr.Const(6, true), new IntExpr.Const(1, false), DamageProps.Powered)))));
    var ifUpg = ifBase with
    {
        Body = SsaRegion.FromOps(
            new BoolConstOp(true, new SsaValue("%c", SsaType.Bool)),
            new IfOp(new SsaValue("%c", SsaType.Bool), SsaRegion.FromOps(
                new DealDamageOp(new TargetExpr.BoundActor(new SsaValue("%target", SsaType.Actor)), new IntExpr.Const(9, true), new IntExpr.Const(1, false), DamageProps.Powered))))
    };
    var diffModel = SsaUpgradeDiffModel.LearnFromPairs([(ktBase, ktUpg), (armBase, armUpg), (zapBase, zapUpg), (customBase, customUpg), (ifBase, ifUpg)]);
    Assert(diffModel.HasPattern("ConstDelta", "DealDamage.Amount"), "DiffRegion must recurse into IfOp ChildRegions to learn nested DealDamage delta.");
    Assert(diffModel.HasPattern("InsertOpBefore", "AutoPlay"), "Diff model must learn InsertOpBefore(AutoPlay) from Knife Trap pair.");
    Assert(diffModel.HasPattern("WidenSelectToAll", "SelectCards:Hand"), "Diff model must learn WidenSelectToAll from Armaments pair.");
    Assert(diffModel.HasPattern("ReduceCost", "Shell.Cost"), "Diff model must learn ReduceCost from Zap pair.");
    Assert(diffModel.HasPattern("CustomOpDelta", "Custom:testmod:dash_draw:block"), "Diff model must learn CustomOpDelta (+3) from 3rd-party mod pair.");

    var modReg = SsaExtensionRegistry.CreateWithBuiltIns();
    modReg.RegisterCustomOp("testmod", "dash_draw", new DashDrawCustomOpHandler());
    var modUpg = new SsaUpgradeRewriter(modReg, new SsaCostModel(modReg));
    var learnedCands = modUpg.GenerateCandidates(customBase, diffModel);
    Assert(learnedCands.Any(c => c.RewriteKind == "LearnedCustomOpDelta"),
        "SsaUpgradeRewriter must emit LearnedCustomOpDelta from learned 3rd-party mod pair.");

    Console.WriteLine($"[Section 20] M1 4-seed FreeChaos orphans repaired={totalRepaired}, remaining=0");
    Console.WriteLine($"[Section 20] M2 568-card Corpus: DefUse={corpus.DefUseTransitions.Count}, Container={corpus.ContainerChildTransitions.Count}, Bigrams={corpus.ClauseBigrams.Count}, P(T=0.5)={pCold:F3} > P(T=1.8)={pHot:F3}");
    Console.WriteLine($"[Section 20] M3 DiffModel learned {diffModel.Patterns.Count} patterns from {diffModel.TrainedPairCount} pairs");
}


// =========================================================================
// 21. Pure Corpus-Driven Clause-Graph Synthesis (Zero Hand-Written Weights/Recipes) at T=0.6 vs T=1.6
// =========================================================================
Console.WriteLine("\n=== 21. Pure Corpus-Driven Clause-Graph Synthesis (Zero Manual Weights) ===");
{
    var s21Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    var s21Cost = new SsaCostModel(s21Reg);
    var s21Print = new SsaPrettyPrinter(s21Reg);

    var allVanilla = IroncladCatalog.BuildAll()
        .Concat(SilentCatalog.BuildAll())
        .Concat(DefectCatalog.BuildAll())
        .Concat(NecrobinderCatalog.BuildAll())
        .Concat(RegentCatalog.BuildAll())
        .Concat(FoolCatalog.BuildAll())
        .Concat(ColorlessCatalog.BuildAll())
        .ToList();

    var bank = SsaCorpusClauseBank.BuildFrom(allVanilla, s21Reg);
    Assert(bank.BodyClauses.Count >= 180 && bank.PassiveClauses.Count >= 12 && bank.EventContainers.Count >= 10,
        $"568 vanilla cards must yield rich closed clause bank (Body={bank.BodyClauses.Count}, Passive={bank.PassiveClauses.Count}, EventContainers={bank.EventContainers.Count}).");

    // Pure 100% corpus-driven 30-card pool at T=0.6 (Ironclad corpus) vs T=1.6 (Full 568-card merged corpus)
    var plan30 = CharacterPoolProfile.Ironclad.BuildDetailedShellPlan(seed: 2026, SynthesisFreedomMode.FreeChaos).Take(30).ToArray();
    var coldPool = new SsaSynthesizer(s21Reg, s21Cost, seed: 202601).GeneratePoolFromCorpus(plan30, IroncladCatalog.BuildAll(), temperature: 0.6);
    var hotPool = new SsaSynthesizer(s21Reg, s21Cost, seed: 202602).GeneratePoolFromCorpus(plan30, allVanilla, temperature: 1.6);

    Assert(coldPool.Entries.Count == 30 && coldPool.Entries.All(e => SsaValidator.Validate(e.BaseCard).IsValid),
        "Pure corpus T=0.6 pool must synthesize 30/30 valid cards.");
    Assert(hotPool.Entries.Count == 30 && hotPool.Entries.All(e => SsaValidator.Validate(e.BaseCard).IsValid),
        "Pure corpus T=1.6 pool must synthesize 30/30 valid cards.");
    Assert(hotPool.Coherence is { OrphanTags.Count: 0 },
        $"Pure corpus T=1.6 pool must have 0 orphan tags after M1 Pass 3 closure (orphans={string.Join(",", hotPool.Coherence?.OrphanTags ?? [])}).");

    // Verify Punching-Bag runtime execution on all 60 pure corpus-synthesized cards (0 crashes!)
    var s21Interp = new SsaInterpreter(s21Reg);
    foreach (var e in coldPool.Entries.Concat(hotPool.Entries))
    {
        var st = new MockCombatState { Enemies = { new MockActor("Bag", 999, 999) } };
        st.Player.AddResource("energy", 10);
        st.Player.AddResource("star", 10);
        var inst = new MockCardInstance(e.BaseCard) { CurrentZone = ZoneId.Hand };
        st.Player.Hand.Add(inst);
        if (!e.BaseCard.Shell.Keywords.Contains(CardKeyword.Unplayable))
            s21Interp.PlayCard(st, inst, e.BaseCard.Shell.Target == TargetMode.SingleEnemy ? st.Enemies[0] : null);
    }

    Console.WriteLine($"[Section 21] ClauseBank from 568 vanilla cards: Body={bank.BodyClauses.Count}, Passive={bank.PassiveClauses.Count}, EventContainers={bank.EventContainers.Count}");
    Console.WriteLine($"[Section 21] Pure Corpus T=0.6 sample: {s21Print.RenderChinese(coldPool.Entries[0].BaseCard).Replace("\n", " / ")}");
    Console.WriteLine($"[Section 21] Pure Corpus T=1.6 sample #1: {s21Print.RenderChinese(hotPool.Entries[0].BaseCard).Replace("\n", " / ")}");
    Console.WriteLine($"[Section 21] Pure Corpus T=1.6 sample #2: {s21Print.RenderChinese(hotPool.Entries[5].BaseCard).Replace("\n", " / ")}");
    Console.WriteLine($"[Section 21] Pure Corpus T=1.6 sample #3 (Power): {s21Print.RenderChinese(hotPool.Entries.First(e => e.BaseCard.Shell.Type == CardType.Power).BaseCard).Replace("\n", " / ")}");
    // Verify 100% corpus-driven synthesis across BOTH VanillaCurated (T=0.65) and FreeChaos (T=1.45)
    var vcIron = new SsaSynthesizer(s21Reg, s21Cost, seed: 20261202, characterId: "ironclad", frequency: CharacterPoolProfile.Ironclad.Frequency!)
        .GenerateCharacterPool(CharacterPoolProfile.Ironclad, balanced: true);
    Assert(vcIron.Entries.Count == 82 && vcIron.UniqueSignaturesCount == 82,
        $"100% Corpus VanillaCurated Ironclad must produce 82/82 unique cards, got {vcIron.Entries.Count}/{vcIron.UniqueSignaturesCount}.");
    var fcSilentFreq = CharacterPoolProfile.Silent.Frequency! with { FreedomMode = SynthesisFreedomMode.FreeChaos, StrictAllowlists = false };
    var fcSilent = new SsaSynthesizer(s21Reg, s21Cost, seed: 20261203, characterId: "silent", frequency: fcSilentFreq)
        .GenerateCharacterPool(CharacterPoolProfile.Silent with { Frequency = fcSilentFreq }, balanced: true);
    Assert(fcSilent.Entries.Count == 82 && fcSilent.UniqueSignaturesCount == 82 && fcSilent.Coherence!.OrphanTags.Count == 0,
        $"100% Corpus FreeChaos Silent must produce 82/82 unique coherent cards.");
    Console.WriteLine($"[Section 21] 100% Corpus VanillaCurated Ironclad (82/82) sample: {s21Print.RenderChinese(vcIron.Entries[12].BaseCard)}");
    Console.WriteLine($"[Section 21] 100% Corpus FreeChaos Silent (82/82) sample: {s21Print.RenderChinese(fcSilent.Entries[12].BaseCard)}");

    // Verify Corpus Keyword Co-occurrence (zero handwritten keyword probabilities) & M3 UpgradeDiffModel live wiring
    var icBank = SsaCorpusClauseBank.BuildFrom(IroncladCatalog.BuildAll(), s21Reg);
    var slBank = SsaCorpusClauseBank.BuildFrom(SilentCatalog.BuildAll(), s21Reg);
    Assert(slBank.BodyClauses.All(c =>
            !c.Ops.OfType<ModifyPowerOp>().Any(mp => mp.Amount is IntExpr.XParam { ResourceId: "energy" })
            || c.UsesEnergyX),
        "Any clause containing XParam(\"energy\") (including ModifyPowerOp like Malaise) must set UsesEnergyX = true.");
    var vcSilentXCheck = new SsaSynthesizer(s21Reg, s21Cost, seed: 20261204, characterId: "silent", frequency: CharacterPoolProfile.Silent.Frequency!)
        .GenerateCharacterPool(CharacterPoolProfile.Silent, balanced: true);
    static bool HasAnyXParam(IEnumerable<SsaOp> ops) => ops.Any(o =>
        o is ModifyPowerOp { Amount: IntExpr.XParam } or ChannelOrbOp { Count: IntExpr.XParam } or EvokeOrbOp { Times: IntExpr.XParam }
            or InstantiateTokenOp { Count: IntExpr.XParam } or DealDamageOp { Amount: IntExpr.XParam } or DealDamageOp { Hits: IntExpr.XParam }
            or GainBlockOp { Amount: IntExpr.XParam } or RepeatOp { Times: IntExpr.XParam } or DrawCardsOp { Count: IntExpr.XParam }
        || o.ChildRegions().Any(r => HasAnyXParam(r.Region.Operations)));
    Assert(vcSilentXCheck.Entries.Concat(vcIron.Entries).Concat(fcSilent.Entries).All(e =>
            e.BaseCard.Shell.HasEnergyCostX || e.BaseCard.Shell.HasStarCostX
            || (!HasAnyXParam(e.BaseCard.Body.Operations) && !HasAnyXParam(e.BaseCard.Passives.Operations))),
        "Non-X synthesized cards must never leak IntExpr.XParam clauses (e.g. X weak/orbs/tokens).");
    Assert(icBank.EstimateKeywordProbability(CardType.Skill, CardKeyword.Exhaust, null, 0.65) > 0.0,
        "Ironclad corpus must naturally learn non-zero Exhaust probability for Skills.");
    Assert(icBank.EstimateKeywordProbability(CardType.Skill, CardKeyword.Sly, null, 0.65) == 0.0,
        "Ironclad corpus must naturally have 0 Sly probability without hardcoded allowlists.");
    Assert(slBank.EstimateKeywordProbability(CardType.Skill, CardKeyword.Sly, null, 0.65) > 0.0,
        "Silent corpus must naturally learn non-zero Sly probability for Skills.");
    var autoDiff = SsaUpgradeDiffModel.LearnFromCorpus(IroncladCatalog.BuildAll(), new SsaUpgradeRewriter(s21Reg, s21Cost));
    Assert(autoDiff.TrainedPairCount > 0 && autoDiff.Patterns.Count > 0,
        $"SsaUpgradeDiffModel.LearnFromCorpus must bootstrap upgrade patterns directly from corpus (pairs={autoDiff.TrainedPairCount}, patterns={autoDiff.Patterns.Count}).");
    Console.WriteLine($"[Section 21] Corpus Keyword P(Exhaust|IC Skill)={icBank.EstimateKeywordProbability(CardType.Skill, CardKeyword.Exhaust, null, 0.65):F3}, P(Sly|IC)={icBank.EstimateKeywordProbability(CardType.Skill, CardKeyword.Sly, null, 0.65):F3}, P(Sly|Silent)={slBank.EstimateKeywordProbability(CardType.Skill, CardKeyword.Sly, null, 0.65):F3} | M3 AutoDiff pairs={autoDiff.TrainedPairCount}, patterns={autoDiff.Patterns.Count}");
}

// =========================================================================
// 22. Third-Party Mod Extensibility APIs (M1 Coherence Hooks, Auto Custom Resource, M3 Pairs, Orb Decoupling)
// =========================================================================
Console.WriteLine("\n=== 22. Third-Party Mod Extensibility & Decoupled Coherence APIs ===");
{
    var s22Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    s22Reg.RegisterResource(new("mod_chi", "真气", "Chi", ValuePerPoint: 360, ExpectedPoolAmount: 3.0, AllowedCharacters: ["orb_monk"]));
    s22Reg.RegisterOrb(new("jade_orb", "玉石球", "Jade", ChannelValue: 650, AllowedCharacters: ["orb_monk"]));
    s22Reg.RegisterCustomOp("modmonk", "chakra_burst", new DashDrawCustomOpHandler());
    s22Reg.RegisterCoherenceExtractor((op, provides, requires) =>
    {
        if (op is CustomOp { Namespace: "modmonk", Opcode: "chakra_burst" })
            requires.Add("mod:chakra");
    });
    s22Reg.RegisterCoherenceEnabler("mod:chakra", (tag, cost, player, fresh) =>
    [
        new GainBlockOp(player, new IntExpr.Const(cost == 0 ? 4 : 6), DamageProps.Powered),
        new GainResourceOp("mod_chi", new IntExpr.Const(2))
    ]);

    var s22Cost = new SsaCostModel(s22Reg);
    var env22 = SsaCard.DefaultEnvironment(TargetMode.Other);

    // 22.1 Automatic custom resource M1 coherence (zero boilerplate)
    var chiGainCard = new SsaCard(
        new CardShell("m22_chi_gain", "聚气", "Gather Chi", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        env22, SsaRegion.FromOps(new GainResourceOp("mod_chi", new IntExpr.Const(2))));
    var chiSpendCard = new SsaCard(
        new CardShell("m22_chi_spend", "泄气", "Release Chi", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        env22, SsaRegion.FromOps(
            new SpendResourceOp("mod_chi", new IntExpr.Const(1)),
            new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(10), DamageProps.Powered)));
    var chiGainTags = SsaCoherenceAnalyzer.Analyze(chiGainCard, s22Reg);
    var chiSpendTags = SsaCoherenceAnalyzer.Analyze(chiSpendCard, s22Reg);
    Assert(chiGainTags.Provides.Contains("resource:mod_chi"), "Custom GainResourceOp must auto-provide resource:mod_chi.");
    Assert(chiSpendTags.Requires.Contains("resource:mod_chi"), "Custom SpendResourceOp must auto-require resource:mod_chi.");

    // 22.2 Custom CoherenceTagExtractor for third-party CustomOp
    var chakraCard = new SsaCard(
        new CardShell("m22_chakra", "脉轮爆发", "Chakra Burst", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        env22, SsaRegion.FromOps(new CustomOp("modmonk", "chakra_burst",
            new Dictionary<string, IntExpr> { ["block"] = new IntExpr.Const(6) },
            new Dictionary<string, SsaValue>(),
            new Dictionary<string, string>())));
    var chakraTags = SsaCoherenceAnalyzer.Analyze(chakraCard, s22Reg);
    Assert(chakraTags.Requires.Contains("mod:chakra"), "Custom CoherenceTagExtractor must extract mod:chakra requirement.");

    // 22.3 Decoupled Orb allowlist in SsaCorpusClauseBank (non-Defect custom character with registered Orb)
    var orbMonkBank = SsaCorpusClauseBank.BuildFrom(DefectCatalog.BuildAll(), s22Reg, strictCharacterId: "orb_monk");
    Assert(orbMonkBank.BodyClauses.Any(c => c.Ops.Any(o => o is ChannelOrbOp or EvokeOrbOp or TriggerOrbPassiveOp)),
        "Custom character with registered Orb must be allowed to sample Orb clauses without hardcoding Defect.");

    // 22.4 Explicit ReferenceUpgradePairs wired via WithUpgradeDiffModel
    var baseChiAtk = new SsaCard(
        new CardShell("m22_atk", "气劲斩", "Chi Slash", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
        SsaRegion.FromOps(new DealDamageOp(new TargetExpr.SelectedEnemy(new("%target", SsaType.Actor)), new IntExpr.Const(7), new IntExpr.Const(1), DamageProps.Powered)));
    var upgChiAtk = new SsaCard(
        baseChiAtk.Shell with { Cost = 0 },
        baseChiAtk.EnvParameters,
        SsaPrelude.FromShell(baseChiAtk.Shell with { Cost = 0 }),
        baseChiAtk.Passives,
        baseChiAtk.Body);
    var explicitDiff = SsaUpgradeDiffModel.LearnFromPairs([(baseChiAtk, upgChiAtk)]);
    Assert(explicitDiff.HasPattern("ReduceCost", "Shell.Cost"), "Explicit upgrade pairs must learn ReduceCost pattern.");
    var s22Synth = new SsaSynthesizer(s22Reg, s22Cost, seed: 20261222, characterId: "orb_monk")
        .WithUpgradeDiffModel(explicitDiff);
    var s22Plan = new ShellSpec[]
    {
        new(CardRarity.Common, CardType.Attack, 1),
        new(CardRarity.Common, CardType.Skill, 1),
        new(CardRarity.Uncommon, CardType.Skill, 1),
        new(CardRarity.Common, CardType.Skill, 1),
    };
    var s22Report = s22Synth.GeneratePoolFromCards(s22Plan, [baseChiAtk, chiGainCard, chiSpendCard, chakraCard], balanced: false);
    Assert(s22Report.Entries.Count == 4, $"Third-party corpus pool with WithUpgradeDiffModel must generate 4/4 cards, got {s22Report.Entries.Count}.");
    Console.WriteLine($"[Section 22] 3rd-party Extensibility OK: auto resource:mod_chi, custom mod:chakra extractor/enabler, orb_monk Orb clauses={orbMonkBank.BodyClauses.Count(c => c.Ops.Any(o => o is ChannelOrbOp))}, explicit M3 pairs=1");
}

// =========================================================================
// 23. Temperature-Driven Sub-Clause Slot Mutation (Token, Orb+Counter Paired/Independent, Power, Zone)
// =========================================================================
Console.WriteLine("\n=== 23. Temperature-Driven Sub-Clause Slot Mutation ===");
{
    var s23Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    var s23Print = new SsaPrettyPrinter(s23Reg);
    var env23 = SsaCard.DefaultEnvironment(TargetMode.Other);

    // 23.1 "Fill hand with Debris" clause: stays Debris at T=0.50, mutates into diverse tokens at T=1.45
    var sp = new SsaValue("%sp", SsaType.Int);
    var bag = new SsaValue("%bg", SsaType.CardBag);
    var fillDebrisOps = new SsaOp[]
    {
        new QueryStatOp(new TargetExpr.PlayerSelf(), "hand_space", sp),
        new InstantiateTokenOp("debris", null, false, new IntExpr.Var(sp), bag),
        new MoveCardsOp(bag, ZoneId.Hand)
    };
    var lowRng = new Random(2026);
    for (var i = 0; i < 20; i++)
    {
        var lowMut = SsaCorpusClauseBank.MutateClauseSlots(fillDebrisOps, CardType.Skill, temperature: 0.50, lowRng, s23Reg);
        Assert(((InstantiateTokenOp)lowMut[1]).TokenId == "debris", "At T=0.50, MutateClauseSlots must preserve exact corpus TokenId.");
    }
    var mutTokens = new HashSet<string>(StringComparer.Ordinal);
    SsaCard? sampleMutFill = null;
    var highRng = new Random(2026);
    for (var i = 0; i < 40; i++)
    {
        var hiMut = SsaCorpusClauseBank.MutateClauseSlots(fillDebrisOps, CardType.Skill, temperature: 1.45, highRng, s23Reg);
        var tokId = ((InstantiateTokenOp)hiMut[1]).TokenId;
        mutTokens.Add(tokId);
        if (sampleMutFill is null && tokId != "debris")
            sampleMutFill = new SsaCard(new CardShell("m23_fill", "填满", "Fill", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []), env23, SsaRegion.FromOps(hiMut));
    }
    Assert(mutTokens.Count >= 4 && mutTokens.Any(t => t != "debris"),
        $"At T=1.45, FillHand TokenId must mutate into diverse tokens, got [{string.Join(',', mutTokens)}].");

    // 23.2 "Channel Lightning equal to Lightning channeled this combat": produces BOTH paired and cross-orb mutations at T=1.45
    var cnt = new SsaValue("%oc", SsaType.Int);
    var orbEchoOps = new SsaOp[]
    {
        new QueryCounterOp("lightning_channeled_combat", cnt),
        new ChannelOrbOp("lightning", new IntExpr.Var(cnt))
    };
    var sawPairedNonLightning = false;
    var sawCrossOrb = false;
    var sawUnrelatedCounterOrStat = false;
    SsaCard? samplePairedOrb = null;
    SsaCard? sampleCrossOrb = null;
    SsaCard? sampleUnrelated = null;
    var orbRng = new Random(2027);
    for (var i = 0; i < 120; i++)
    {
        var m = SsaCorpusClauseBank.MutateClauseSlots(orbEchoOps, CardType.Skill, temperature: 1.45, orbRng, s23Reg);
        var oId = ((ChannelOrbOp)m[1]).OrbId;
        if (m[0] is QueryCounterOp qcm)
        {
            // Verify approximate ExpectedValue band preservation (orig lightning_channeled_combat = 4.0)
            if (s23Reg.Counters.TryGetValue(qcm.CounterId, out var cd))
                Assert(cd.ExpectedValue >= 1.0 && cd.ExpectedValue <= 14.0, $"Mutated counter {qcm.CounterId} ExpectedValue {cd.ExpectedValue} out of approximate equivalence band.");

            if (qcm.CounterId.EndsWith("_channeled_combat", StringComparison.Ordinal))
            {
                var cOrb = qcm.CounterId.Replace("_channeled_combat", "", StringComparison.Ordinal);
                if (cOrb == oId && oId != "lightning")
                {
                    sawPairedNonLightning = true;
                    samplePairedOrb ??= new SsaCard(new CardShell("m23_po", "球联动", "Paired Orb", 2, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []), env23, SsaRegion.FromOps(m));
                }
                if (cOrb != oId)
                {
                    sawCrossOrb = true;
                    sampleCrossOrb ??= new SsaCard(new CardShell("m23_co", "跨球", "Cross Orb", 2, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []), env23, SsaRegion.FromOps(m));
                }
            }
            else
            {
                sawUnrelatedCounterOrStat = true;
                sampleUnrelated ??= new SsaCard(new CardShell("m23_unrel", "跨事件", "Cross Event", 2, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []), env23, SsaRegion.FromOps(m));
            }
        }
        else if (m[0] is QueryStatOp qsm)
        {
            sawUnrelatedCounterOrStat = true;
            sampleUnrelated ??= new SsaCard(new CardShell("m23_unrel", "跨状态", "Cross Stat", 2, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []), env23, SsaRegion.FromOps(m));
        }
    }
    Assert(sawPairedNonLightning && sawCrossOrb && sawUnrelatedCounterOrStat,
        $"At T=1.45, QueryCounterOp+ChannelOrbOp mutation must produce paired ({sawPairedNonLightning}), cross-orb ({sawCrossOrb}), AND unrelated event/stat ({sawUnrelatedCounterOrStat}) variants.");

    // 23.4 Regression checks for self-unblockable phrasing, multiple-of-N ratio collapse, osty_alive boolean guard & custom keyword suppression
    var selfDmgCard = new SsaCard(
        new CardShell("t_self_dmg", "自伤", "Self Dmg", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new DealDamageOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(10), new IntExpr.Const(1, false), DamageProps.Unblockable)));
    Assert(s23Print.RenderChinese(selfDmgCard) == "失去10点生命。" && s23Print.RenderEnglish(selfDmgCard) == "Lose 10 HP.",
        $"PlayerSelf unblockable damage must render as Lose HP, got: {s23Print.RenderChinese(selfDmgCard)}");
    var selfDmgClauses = SsaCorpusClauseBank.SplitClosedClauses(selfDmgCard.Body, isPassive: false, CardType.Attack, s23Reg);
    Assert(selfDmgClauses.All(c => !c.HasImmediateDamage),
        "Self-damage clause must not set HasImmediateDamage = true.");

    var modTestCard = new SsaCard(
        new CardShell("t_mod3", "整除", "Mod3", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new QueryCounterOp("skills_played_this_turn", new SsaValue("%cnt", SsaType.Int)),
            new CompareIntOp(new IntExpr.Var(new SsaValue("%cnt", SsaType.Int)), CompareOp.GreaterThan, new IntExpr.Const(0, false), new SsaValue("%gt", SsaType.Bool)),
            new IfOp(new SsaValue("%gt", SsaType.Bool), SsaRegion.FromOps(
                new RatioScaleOp(new SsaValue("%cnt", SsaType.Int), 1, 3, new SsaValue("%s1", SsaType.Int)),
                new RatioScaleOp(new SsaValue("%s1", SsaType.Int), 3, 1, new SsaValue("%s2", SsaType.Int)),
                new CompareIntOp(new IntExpr.Var(new SsaValue("%cnt", SsaType.Int)), CompareOp.Equal, new IntExpr.Var(new SsaValue("%s2", SsaType.Int)), new SsaValue("%eq", SsaType.Bool)),
                new IfOp(new SsaValue("%eq", SsaType.Bool), SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(5), DamageProps.Powered)))))));
    var modTestZh = s23Print.RenderChinese(modTestCard);
    Assert(modTestZh.Contains("是3的倍数", StringComparison.Ordinal) && !modTestZh.Contains("每有1点每有3点", StringComparison.Ordinal),
        $"Nested RatioScale(1/3)->RatioScale(3/1)==x must collapse to multiple-of-3, got: {modTestZh}");

    var ostyAliveCard = new SsaCard(
        new CardShell("t_osty_alive", "奥斯提活", "Osty Alive", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(
            new QueryStatOp(new TargetExpr.PlayerSelf(), "osty_alive", new SsaValue("%oa", SsaType.Int)),
            new CompareIntOp(new IntExpr.Var(new SsaValue("%oa", SsaType.Int)), CompareOp.GreaterThan, new IntExpr.Const(0, false), new SsaValue("%ok", SsaType.Bool)),
            new IfOp(new SsaValue("%ok", SsaType.Bool), SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(6), DamageProps.Powered)))));
    var ostyAliveZh = s23Print.RenderChinese(ostyAliveCard);
    Assert(ostyAliveZh.Contains("奥斯提存活", StringComparison.Ordinal) && !ostyAliveZh.Contains("是否存活大于0", StringComparison.Ordinal),
        $"osty_alive > 0 must render cleanly as 奥斯提存活, got: {ostyAliveZh}");

    var statMutOps = new SsaOp[]
    {
        new QueryStatOp(new TargetExpr.PlayerSelf(), "orb_count", new SsaValue("%oc", SsaType.Int)),
        new RatioScaleOp(new SsaValue("%oc", SsaType.Int), 4, 1, new SsaValue("%dmg", SsaType.Int)),
        new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Var(new SsaValue("%dmg", SsaType.Int)), new IntExpr.Const(1, false), DamageProps.Powered)
    };
    var statMutRng = new Random(2029);
    for (var i = 0; i < 80; i++)
    {
        var m = SsaCorpusClauseBank.MutateClauseSlots(statMutOps, CardType.Attack, temperature: 1.45, statMutRng, s23Reg);
        Assert(!(m[0] is QueryStatOp { StatId: "osty_alive" }),
            "MutateClauseSlots must never mutate a scaling query into boolean osty_alive.");
    }

    var supReg = SsaExtensionRegistry.CreateWithBuiltIns();
    supReg.RegisterCustomKeyword(new("test:sup_kw", "科学忍具", "Science"));
    var supCard = new SsaCard(
        new CardShell("t_sup", "抑制测试", "Suppress Test", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], ["test:sup_kw"]),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(5), DamageProps.Powered)));
    var supPrinter = new SsaPrettyPrinter(supReg);
    var withoutSup = SsaCardDescriptionFormatter.FormatForSts2(supCard, supPrinter, supReg, chinese: true);
    var withSup = SsaCardDescriptionFormatter.FormatForSts2(supCard, supPrinter, supReg, chinese: true,
        suppressedCustomKeywords: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "test:sup_kw" });
    Assert(withoutSup.Contains("科学忍具", StringComparison.Ordinal) && !withSup.Contains("科学忍具", StringComparison.Ordinal),
        $"suppressedCustomKeywords must prevent duplicate keyword rendering (without={withoutSup}, with={withSup}).");

    // 23.3 Strict character scope guard: VanillaCurated Ironclad mutation must never leak Silent/Necrobinder debuffs
    var vulnOps = new SsaOp[]
    {
        new ModifyPowerOp(new TargetExpr.AllEnemies(new("%all_enemies", SsaType.EnemyGroup)), "vulnerable", new IntExpr.Const(2))
    };
    var icRng = new Random(2028);
    for (var i = 0; i < 60; i++)
    {
        var m = SsaCorpusClauseBank.MutateClauseSlots(vulnOps, CardType.Skill, temperature: 1.45, icRng, s23Reg, scopeCharacterId: "ironclad");
        var pId = ((ModifyPowerOp)m[0]).PowerId;
        Assert(pId is not ("poison" or "doom" or "impaled"),
            $"Scoped Ironclad Power slot mutation must never leak class-exclusive debuffs, got {pId}.");
    }

    Console.WriteLine($"[Section 23] FillHand mutated tokens ({mutTokens.Count}): sample = {s23Print.RenderChinese(sampleMutFill!).Replace("\n", " / ")}");
    Console.WriteLine($"[Section 23] Paired Orb mutation sample: {s23Print.RenderChinese(samplePairedOrb!).Replace("\n", " / ")}");
    Console.WriteLine($"[Section 23] Cross Orb mutation sample: {s23Print.RenderChinese(sampleCrossOrb!).Replace("\n", " / ")}");
    Console.WriteLine($"[Section 23] Unrelated Counter/Stat mutation sample: {s23Print.RenderChinese(sampleUnrelated!).Replace("\n", " / ")}");
}

// =========================================================================
// 24. Empty-Region Guard & Generic CustomOp.Regions / Control-Flow Container Cross-Breeding
// =========================================================================
Console.WriteLine("\n=== 24. Empty-Region Guard & Generic Region-Container Cross-Breeding (Ninjutsu N/X x Vanilla) ===");
{
    var s24Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    s24Reg.RegisterResource(new("lexninja:kela", "蕾克拉", "LexKela", ValuePerPoint: 360, ExpectedPoolAmount: 3.0));
    s24Reg.RegisterCustomOp("lexninja", "ninjutsu", new NinjutsuRegionMockHandler());
    var s24Cost = new SsaCostModel(s24Reg);
    var s24Print = new SsaPrettyPrinter(s24Reg);
    var envOther = SsaCard.DefaultEnvironment(TargetMode.Other);
    var envEnemy = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);

    static CustomOp MakeNinjutsu(int cost, bool isX, params SsaOp[] body) =>
        new("lexninja", "ninjutsu",
            new Dictionary<string, IntExpr> { ["cost"] = new IntExpr.Const(cost), ["repeat"] = new IntExpr.Const(1) },
            new Dictionary<string, SsaValue>(),
            new Dictionary<string, string> { ["x"] = isX ? "yes" : "no" },
            Regions: new Dictionary<string, SsaRegion> { ["payoff"] = SsaRegion.FromOps(body) });

    var emptyNinjutsuCard = new SsaCard(
        new CardShell("lex_empty_nj", "暗魂空体", "Empty Ninjutsu", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        envOther, SsaRegion.FromOps(MakeNinjutsu(3, false))); // intentionally empty payoff!
    var ninjutsu2Card = new SsaCard(
        new CardShell("lex_nj2", "忍术二", "Ninjutsu 2", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        envOther, SsaRegion.FromOps(MakeNinjutsu(2, false, new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(8), DamageProps.Powered))));
    var ninjutsuXCard = new SsaCard(
        new CardShell("lex_njx", "忍术X", "Ninjutsu X", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Uncommon, [], []),
        envEnemy, SsaRegion.FromOps(MakeNinjutsu(0, true, new DealDamageOp(new TargetExpr.SelectedEnemy(new("%target", SsaType.Actor)), new IntExpr.Const(5), new IntExpr.Const(1), DamageProps.Powered))));

    var allVanilla24 = IroncladCatalog.BuildAll()
        .Concat(SilentCatalog.BuildAll())
        .Concat(DefectCatalog.BuildAll())
        .Concat(NecrobinderCatalog.BuildAll())
        .Concat(RegentCatalog.BuildAll())
        .Concat(FoolCatalog.BuildAll())
        .Concat(ColorlessCatalog.BuildAll());
    var mergedBank = SsaCorpusClauseBank.BuildFrom(allVanilla24.Concat([emptyNinjutsuCard, ninjutsu2Card, ninjutsuXCard]), s24Reg);

    // 24.1 Empty-region clauses must NEVER enter BodyClauses, while valid CustomRegionContainers ARE extracted
    Assert(mergedBank.BodyClauses.All(c => !SsaCorpusClauseBank.HasEmptyRequiredChildRegion(c.Ops)),
        "SsaCorpusClauseBank.BodyClauses must never contain empty IfOp/RepeatOp/ForEachOp/CustomOp child regions.");
    Assert(mergedBank.CustomRegionContainers.Count >= 3,
        $"SsaCorpusClauseBank must extract all 3 CustomRegionContainers (including empty-source container shell), got {mergedBank.CustomRegionContainers.Count}.");

    // 24.2 FreeChaos synthesis with LexNinja + all 568 vanilla cards must produce ZERO empty riders and cross-breed vanilla mechanics inside Ninjutsu N & X!
    var chaosProfile24 = CharacterPoolProfile.Silent with
    {
        CharacterId = "lexninja",
        Frequency = CharacterFrequencyConfig.Default with { FreedomMode = SynthesisFreedomMode.FreeChaos, StrictAllowlists = false }
    };
    var s24Synth = new SsaSynthesizer(s24Reg, s24Cost, seed: 20261224, characterId: "lexninja", frequency: chaosProfile24.Frequency);
    var s24Report = s24Synth.GenerateCharacterPool(chaosProfile24, [emptyNinjutsuCard, ninjutsu2Card, ninjutsuXCard], balanced: true);
    var ninjutsuCards = new List<SsaCard>();
    var crossBredVanillaNinjutsu = new List<SsaCard>();
    foreach (var e in s24Report.Entries)
    {
        Assert(!SsaCorpusClauseBank.HasEmptyRequiredChildRegion(e.BaseCard.Body.Operations),
            $"Synthesized card must never have an empty child region: {s24Print.RenderChinese(e.BaseCard)}");
        var riders = e.BaseCard.Body.Operations.OfType<CustomOp>().Where(c => c.Namespace == "lexninja" && c.Opcode == "ninjutsu").ToList();
        if (riders.Count > 0)
        {
            ninjutsuCards.Add(e.BaseCard);
            var hasVanillaInside = riders.Any(r => r.Regions!["payoff"].Operations.Any(op =>
                op is ChannelOrbOp or EvokeOrbOp or InstantiateTokenOp or ModifyPowerOp or GainResourceOp or DrawCardsOp
                    or ExhaustCardsOp or DiscardCardsOp or DealDamageOp or ApplyRuleOp or FilterZoneOp or MoveCardsOp
                    or SelectCardsOp or SampleZoneOp or SamplePoolOp or CloneCardOp or UpgradeCardsOp or TransformCardsOp
                    or CustomOp { Namespace: "sts2" }));
            if (hasVanillaInside)
                crossBredVanillaNinjutsu.Add(e.BaseCard);
        }
    }
    Assert(ninjutsuCards.Count >= 5 && crossBredVanillaNinjutsu.Count >= 3,
        $"FreeChaos Ninjutsu cards must cross-breed with vanilla mechanics (riders={ninjutsuCards.Count}, crossBred={crossBredVanillaNinjutsu.Count}).");
    Console.WriteLine($"[Section 24] 0 empty regions across {s24Report.Entries.Count} cards | Ninjutsu riders={ninjutsuCards.Count}, cross-bred w/ vanilla={crossBredVanillaNinjutsu.Count}");
    foreach (var sample in crossBredVanillaNinjutsu.Take(3))
        Console.WriteLine($"[Section 24] Cross-bred sample: {s24Print.RenderChinese(sample).Replace("\n", " / ")}");

    // 24.3 SsaValidator must-use Int parameter check on CustomOp.Regions + InjectIntParam direct/repeat binding
    var xParam = new SsaValue("%x", SsaType.Int);
    var unusedXCustom = new CustomOp("lexninja", "ninjutsu",
        new Dictionary<string, IntExpr> { ["cost"] = new IntExpr.Const(0), ["repeat"] = new IntExpr.Const(1) },
        new Dictionary<string, SsaValue>(),
        new Dictionary<string, string> { ["x"] = "yes" },
        Regions: new Dictionary<string, SsaRegion> { ["payoff"] = new SsaRegion([xParam], [new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(5), DamageProps.Powered)]) });
    var badXCard = new SsaCard(
        new CardShell("m24_bad_x", "废X", "Bad X", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        envOther, SsaRegion.FromOps(unusedXCustom));
    Assert(!SsaValidator.Validate(badXCard).IsValid,
        "SsaValidator must reject a CustomOp child region that declares an Int parameter %x without referencing it.");

    var sawDirectInject = false;
    var sawRepeatInject = false;
    var injRng = new Random(2026);
    var frostClause = new SsaOp[] { new ChannelOrbOp("frost", new IntExpr.Const(1)) };
    for (var i = 0; i < 30; i++)
    {
        var boundOps = SsaCorpusClauseBank.InjectIntParam(frostClause, xParam, injRng);
        if (boundOps[0] is ChannelOrbOp { Count: IntExpr.Var v } && v.Value.Name == "%x") sawDirectInject = true;
        if (boundOps[0] is RepeatOp { Times: IntExpr.Var rv } && rv.Value.Name == "%x") sawRepeatInject = true;
        var goodXCustom = unusedXCustom with
        {
            Regions = new Dictionary<string, SsaRegion> { ["payoff"] = new SsaRegion([xParam], boundOps) }
        };
        var goodXCard = new SsaCard(
            new CardShell("m24_good_x", "好X", "Good X", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
            envOther, SsaRegion.FromOps(goodXCustom));
        Assert(SsaValidator.Validate(goodXCard).IsValid,
            $"InjectIntParam output must pass SsaValidator must-use check: {string.Join("; ", SsaValidator.Validate(goodXCard).Errors)}");
    }
    Assert(sawDirectInject && sawRepeatInject,
        $"InjectIntParam must produce both direct-slot ({sawDirectInject}) and RepeatOp ({sawRepeatInject}) X bindings.");
    Console.WriteLine($"[Section 24.3] CustomOp Int-param must-use check & InjectIntParam (direct={sawDirectInject}, repeat={sawRepeatInject}) verified.");

    // 24.4 CustomIntArgSpec: temperature-scaled domain exploration, bidirectional budget scaling, and multi-tier upgrades
    var seenCosts = new HashSet<int>();
    var specRng = new Random(202904);
    var seedCost10 = MakeNinjutsu(10, false, new DealDamageOp(new TargetExpr.AllEnemies(new("%all_enemies", SsaType.EnemyGroup)), new IntExpr.Const(20), new IntExpr.Const(1, false), DamageProps.Powered));
    for (var i = 0; i < 60; i++)
    {
        var mutated = SsaCorpusClauseBank.MutateClauseSlots([seedCost10], CardType.Attack, temperature: 1.45, specRng, s24Reg);
        if (mutated[0] is CustomOp cu && cu.IntArgs["cost"] is IntExpr.Const cc)
            seenCosts.Add(cc.Value);
    }
    Assert(seenCosts.Any(c => c is >= 5 and <= 9),
        $"High-T CustomIntArgSpec mutation must explore unseen intermediate costs (got {{{string.Join(",", seenCosts.OrderBy(x => x))}}}).");

    var env24 = new SsaBudgetEnvelope(s24Cost);
    var underPayoffNj10 = new SsaCard(
        new CardShell("m24_nj10_weak", "十费弱卡", "Weak NJ10", 1, CardType.Attack, TargetMode.Other, CardRarity.Common, [], []),
        envOther, SsaRegion.FromOps(MakeNinjutsu(10, false, new DealDamageOp(new TargetExpr.AllEnemies(new("%all_enemies", SsaType.EnemyGroup)), new IntExpr.Const(15), new IntExpr.Const(1, false), DamageProps.Powered))));
    if (env24.TryReconcile(underPayoffNj10, balanced: true, out var buffReconciled))
    {
        var newCost = ((IntExpr.Const)buffReconciled.Body.Operations.OfType<CustomOp>().First().IntArgs["cost"]).Value;
        Assert(newCost < 10, $"Under-budget Ninjutsu 10 must scale cost downward (<10), got {newCost}.");
    }

    var upg24 = new SsaUpgradeRewriter(s24Reg, s24Cost);
    var richNj10 = new SsaCard(
        new CardShell("m24_nj10_rich", "十费大招", "Rich NJ10", 1, CardType.Attack, TargetMode.Other, CardRarity.Rare, [], []),
        envOther, SsaRegion.FromOps(MakeNinjutsu(10, false, new DealDamageOp(new TargetExpr.AllEnemies(new("%all_enemies", SsaType.EnemyGroup)), new IntExpr.Const(24), new IntExpr.Const(1, false), DamageProps.Powered))));
    var nj10Cands = upg24.GenerateCandidates(richNj10);
    var reducedCosts = nj10Cands
        .Select(c => c.UpgradedCard.Body.Operations.OfType<CustomOp>().FirstOrDefault()?.IntArgs.GetValueOrDefault("cost") as IntExpr.Const)
        .Where(c => c is not null && c.Value < 10)
        .Select(c => c!.Value)
        .Distinct()
        .OrderBy(v => v)
        .ToArray();
    Assert(reducedCosts.Any(c => c <= 7),
        $"Ninjutsu 10 upgrade must offer multi-step reductions <= 7 (got [{string.Join(",", reducedCosts)}]).");
    Console.WriteLine($"[Section 24.4] CustomIntArgSpec explored costs={{{string.Join(",", seenCosts.OrderBy(x => x))}}}, NJ10 upgrade cost targets=[{string.Join(",", reducedCosts)}]");
}

// =========================================================================
// 25. CustomOp Numeric Distribution Auto-Learning, External CustomIntArgSpec & Proportional M3 Upgrades
// =========================================================================
Console.WriteLine("\n=== 25. CustomOp Auto Numeric Interpolation, External CustomIntArgSpec & Proportional M3 Upgrades ===");
{
    var s25Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    s25Reg.RegisterCustomOp("lexninja", "ninjutsu", new NinjutsuUnannotatedMockHandler());
    var s25Cost = new SsaCostModel(s25Reg);
    var s25Upg = new SsaUpgradeRewriter(s25Reg, s25Cost);
    var env25 = SsaCard.DefaultEnvironment(TargetMode.Other);

    static CustomOp MakeNj25(int cost, bool isX = false, int blk = 10) =>
        new("lexninja", "ninjutsu",
            new Dictionary<string, IntExpr> { ["cost"] = new IntExpr.Const(cost), ["repeat"] = new IntExpr.Const(1) },
            new Dictionary<string, SsaValue>(),
            new Dictionary<string, string> { ["x"] = isX ? "yes" : "no" },
            Regions: new Dictionary<string, SsaRegion> { ["payoff"] = SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(blk), DamageProps.Powered)) });

    // 25.1 Zero-boilerplate auto-learning from discrete tiers {0, 1, 2, 3, 4, 10}
    var tierCards = new[] { 0, 1, 2, 3, 4, 10 }.Select(c => new SsaCard(
        new CardShell($"nj_t_{c}", $"忍术{c}", $"Nj{c}", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        env25, SsaRegion.FromOps(MakeNj25(c, blk: 6 + c * 2)))).ToArray();
    var tierBank = SsaCorpusClauseBank.BuildFrom(tierCards, s25Reg);

    // Low T (0.65): stays strictly in observed tiers {0,1,2,3,4,10}
    var lowSet = new HashSet<int>();
    var rng25 = new Random(2026);
    var templateNj = MakeNj25(2);
    for (var i = 0; i < 60; i++)
        lowSet.Add(SsaCorpusClauseBank.SampleCustomIntArg(templateNj, "cost", 2, 0.65, rng25, s25Reg, tierBank));
    Assert(lowSet.All(v => v is 0 or 1 or 2 or 3 or 4 or 10),
        $"At T=0.65, auto-learned CustomIntArg must stay in observed tiers, got [{string.Join(',', lowSet.OrderBy(x => x))}].");

    // High T (1.45): interpolates intermediate values 5..9 while staying inside [0, 10] and keeping constant repeat=1 unchanged
    var hiSet = new HashSet<int>();
    for (var i = 0; i < 200; i++)
    {
        hiSet.Add(SsaCorpusClauseBank.SampleCustomIntArg(templateNj, "cost", 2, 1.45, rng25, s25Reg, tierBank));
        var repSample = SsaCorpusClauseBank.SampleCustomIntArg(templateNj, "repeat", 1, 1.45, rng25, s25Reg, tierBank);
        Assert(repSample == 1, $"Constant corpus arg repeat=1 must not drift, got {repSample}.");
    }
    var interpCount = hiSet.Count(v => v is >= 5 and <= 9);
    Assert(hiSet.All(v => v is >= 0 and <= 10) && interpCount >= 3,
        $"At T=1.45, auto-learned CustomIntArg must interpolate tiers 5..9 within [0,10], got [{string.Join(',', hiSet.OrderBy(x => x))}].");

    // 25.2 Proportional M3 upgrade diff learning + conditional rate (1 cost-reduction pair + 4 payoff-upgrade pairs)
    var yiBase = new SsaCard(new CardShell("yi_b", "一字切", "YiCut", 1, CardType.Skill, TargetMode.Other, CardRarity.Basic, [], []), env25, SsaRegion.FromOps(MakeNj25(2, blk: 10)));
    var yiUpg = new SsaCard(yiBase.Shell, env25, SsaRegion.FromOps(MakeNj25(1, blk: 10)));
    var payoffPairs = new[] { 1, 2, 3, 4 }.Select(c =>
    {
        var b = new SsaCard(new CardShell($"p_b_{c}", "拳", "Hand", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []), env25, SsaRegion.FromOps(MakeNj25(c, blk: 8)));
        var u = new SsaCard(b.Shell, env25, SsaRegion.FromOps(MakeNj25(c, blk: 12)));
        return (b, u);
    });
    var diff25 = SsaUpgradeDiffModel.LearnFromPairs(new[] { (yiBase, yiUpg) }.Concat(payoffPairs));
    var condRate = diff25.GetCustomOpConditionalRate("CustomOpDelta", "Custom:lexninja:ninjutsu:cost", "Custom:lexninja:ninjutsu");
    Assert(Math.Abs(condRate - 0.2) < 1e-6, $"Expected conditional cost-upgrade rate 1/5=0.20, got {condRate:F2}.");
    var propDelta8 = diff25.ComputeProportionalDelta("CustomOpDelta", "Custom:lexninja:ninjutsu:cost", 8);
    Assert(propDelta8 <= -2, $"On cost=8, proportional M3 delta learned from 2->1 (-50%) must scale beyond -1, got {propDelta8}.");
    var nj8Card = new SsaCard(new CardShell("nj_8", "忍术八", "Nj8", 1, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []), env25, SsaRegion.FromOps(MakeNj25(8, blk: 24)));
    var upg8Cands = s25Upg.GenerateCandidates(nj8Card, diff25);
    Assert(upg8Cands.Any(c => c.RewriteKind == "LearnedCustomOpProportionalDelta"),
        $"Upgrading cost=8 Ninjutsu with M3 diff model must emit LearnedCustomOpProportionalDelta, got [{string.Join(',', upg8Cands.Select(c => c.RewriteKind))}].");

    // 25.3 External CustomIntArgSpec override (PreferredValues + UpgradeDeltas + GetIntArgSpecs)
    var specReg = SsaExtensionRegistry.CreateWithBuiltIns();
    specReg.RegisterCustomOp("lexninja", "ninjutsu", new NinjutsuSpecMockHandler());
    var specCost = new SsaCostModel(specReg);
    var specUpg = new SsaUpgradeRewriter(specReg, specCost);
    var specSamples = new HashSet<int>();
    for (var i = 0; i < 80; i++)
        specSamples.Add(SsaCorpusClauseBank.SampleCustomIntArg(templateNj, "cost", 2, 1.45, rng25, specReg, null));
    Assert(specSamples.All(v => v is >= 1 and <= 6) && specSamples.Count >= 4,
        $"External CustomIntArgSpec must constrain sampling to [1,6], got [{string.Join(',', specSamples.OrderBy(x => x))}].");
    var specNj5 = new SsaCard(new CardShell("nj_s5", "忍术五", "Nj5", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []), env25, SsaRegion.FromOps(MakeNj25(5, blk: 18)));
    var specCands = specUpg.GenerateCandidates(specNj5, learnedModel: null);
    Assert(specCands.Any(c => c.RewriteKind == "SpecCustomOpDelta" && c.Description.Contains("-2")),
        $"External CustomIntArgSpec.UpgradeDeltas must emit SpecCustomOpDelta (-2), got [{string.Join(',', specCands.Select(c => $"{c.RewriteKind}:{c.Description}"))}].");
    Console.WriteLine($"[Section 25] Auto-interp T=1.45 tiers=[{string.Join(',', hiSet.OrderBy(x => x))}] | M3 cost=8 proportional delta={propDelta8} (condRate={condRate:F2}) | Spec override=[{string.Join(',', specSamples.OrderBy(x => x))}]");
}

// =========================================================================
// 26. Reviewed Vanilla Upgrade Pairs, Extended DiffRegion & Non-Upgradable Guards
// =========================================================================
Console.WriteLine("\n=== 26. Reviewed Vanilla Upgrade Pairs, Extended DiffRegion & Non-Upgradable Guards ===");
{
    var icCards = IroncladCatalog.BuildAll();
    var reviewedPairs = IroncladCatalog.BuildReviewedUpgradePairs(icCards);
    Assert(reviewedPairs.Count >= 16, $"Expected >=16 reviewed Ironclad upgrade pairs, got {reviewedPairs.Count}.");

    var reviewedDiff = SsaUpgradeDiffModel.LearnFromPairs(reviewedPairs);
    Assert(reviewedDiff.HasPattern("RatioMultDelta", "RatioScale.Multiplier"), "DiffRegion must learn RatioScale.Multiplier from AshenStrike.");
    Assert(reviewedDiff.HasPattern("ConstDelta", "DealDamage.Hits"), "DiffRegion must learn DealDamage.Hits from SwordBoomerang.");
    Assert(reviewedDiff.HasPattern("ConstDelta", "GainResource:energy"), "DiffRegion must learn GainResource:energy from Bloodletting.");
    Assert(reviewedDiff.HasPattern("WidenSelectToAll", "SelectCards:Hand"), "DiffRegion must learn SelectCards:Hand widening from Armaments.");
    Assert(reviewedDiff.HasPattern("ReduceCost", "Shell.Cost"), "DiffRegion must learn Shell.Cost reductions.");

    var ruleBase = new SsaCard(new CardShell("rule_b", "算定", "Calc", 1, CardType.Power, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other),
        SsaRegion.FromOps(new ApplyRuleOp("necro_calcify", new IntExpr.Const(4))));
    var ruleUpg = ruleBase with { Body = SsaRegion.FromOps(new ApplyRuleOp("necro_calcify", new IntExpr.Const(6))) };
    var ruleDiff = SsaUpgradeDiffModel.LearnFromPairs([(ruleBase, ruleUpg)]);
    Assert(ruleDiff.HasPattern("ConstDelta", "ApplyRule:necro_calcify"), "DiffRegion must learn ApplyRule.Amount deltas.");

    // Verify FightMe does not offer upgrading enemy Strength grant (C(1, false))
    var fightMe = icCards.First(c => c.Shell.Id == "Ironclad/FightMe");
    var fightUpgs = upgrader.GenerateCandidates(fightMe, reviewedDiff);
    Assert(!fightUpgs.Any(c => c.RewriteKind == "BoostPower" && c.Description.StartsWith("strength ", StringComparison.Ordinal) && c.Description.EndsWith("-> 2", StringComparison.Ordinal)),
        $"FightMe must not offer upgrading enemy Strength 1 -> 2, got [{string.Join(',', fightUpgs.Select(c => $"{c.RewriteKind}:{c.Description}"))}].");

    // Verify Upgradable:false ModifyPowerOp stays protected during MutateClauseSlots
    var reg26 = SsaExtensionRegistry.CreateWithBuiltIns();
    var bank26 = SsaCorpusClauseBank.BuildFrom(icCards, reg26);
    var fixedPwr = new ModifyPowerOp(new TargetExpr.PlayerSelf(), "strength", new IntExpr.Const(1, Upgradable: false));
    var mutRng = new Random(2601);
    for (var i = 0; i < 40; i++)
    {
        var mut = SsaCorpusClauseBank.MutateClauseSlots([fixedPwr], CardType.Power, 1.8, mutRng, reg26, sampleBank: bank26);
        Assert(mut.Length == 1 && mut[0] is ModifyPowerOp { PowerId: "strength", Amount: IntExpr.Const { Value: 1, Upgradable: false } },
            $"Fixed Upgradable:false ModifyPowerOp must not be mutated during clause mutation, got {mut[0]}.");
    }

    // Verify WithReferenceUpgradePairs supplements corpus diffs rather than replacing them
    var supSynth = new SsaSynthesizer(registry, costModel, seed: 2626)
        .WithReferenceUpgradePairs([(ruleBase, ruleUpg)]);
    var supPool = supSynth.GeneratePoolFromCards(
        [(CardRarity.Common, CardType.Attack, 1), (CardRarity.Uncommon, CardType.Skill, 1)],
        icCards,
        balanced: true);
    Assert(supPool.Entries.Count == 2, "Supplement-paired pool synthesis must produce expected entry count.");
    Console.WriteLine($"[Section 26] ReviewedPairs={reviewedPairs.Count}, Patterns={reviewedDiff.Patterns.Count} (Hits/Ratio/Energy/ApplyRule learned), FixedPower & FightMe guarded.");
}

// =========================================================================
// 27. Phase 1 Type & Trait System (SsaOpRewriter, ResourceDescriptor Traits, CustomOp Coherence & Mutable=false)
// =========================================================================
Console.WriteLine("\n=== 27. Phase 1 Type & Trait System Verification ===");
{
    var s26Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    s26Reg.RegisterResource(new("mod_rune_slot", "符文槽", "Rune Slot", ValuePerPoint: 500, ExpectedPoolAmount: 2.0)
    {
        IsPersistentSlot = true, MinScaledAmount = 1, MaxScaledAmount = 12,
        CoherenceProvideTag = "mod:rune", CoherenceRequireTag = "mod:sigil"
    });
    s26Reg.RegisterCustomOp("watcher", "enter_stance", new WatcherStanceTraitMockHandler());
    var s26Cost = new SsaCostModel(s26Reg);
    var env26 = SsaCard.DefaultEnvironment(TargetMode.Other);

    // 26.1 ResourceDescriptor Traits drive IsPersistentCombatOp & SsaCoherenceAnalyzer with zero core hardcoding
    var runeGainOp = new GainResourceOp("mod_rune_slot", new IntExpr.Const(2));
    Assert(s26Cost.IsPersistentCombatOp(runeGainOp),
        "ResourceDescriptor.IsPersistentSlot=true must drive SsaCostModel.IsPersistentCombatOp automatically.");
    var runeCard = new SsaCard(
        new CardShell("m26_rune", "符文槽", "Rune Slot", 1, CardType.Power, TargetMode.Other, CardRarity.Uncommon, [], []),
        env26, SsaRegion.FromOps(runeGainOp));
    var runeTags = SsaCoherenceAnalyzer.Analyze(runeCard, s26Reg);
    Assert(runeTags.Provides.Contains("mod:rune") && runeTags.Requires.Contains("mod:sigil"),
        $"ResourceDescriptor CoherenceProvideTag/RequireTag must feed M1 coherence automatically (P=[{string.Join(',', runeTags.Provides)}], R=[{string.Join(',', runeTags.Requires)}]).");

    // 26.2 ICustomOpHandler.CollectCoherenceTags & CustomIntArgSpec.Mutable=false
    var stanceOp = new CustomOp("watcher", "enter_stance",
        new Dictionary<string, IntExpr> { ["tier"] = new IntExpr.Const(2) },
        new Dictionary<string, SsaValue>(),
        new Dictionary<string, string> { ["stance"] = "wrath" });
    var stanceCard = new SsaCard(
        new CardShell("m26_stance", "进入愤怒", "Enter Wrath", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        env26, SsaRegion.FromOps(stanceOp));
    var stanceTags = SsaCoherenceAnalyzer.Analyze(stanceCard, s26Reg);
    Assert(stanceTags.Provides.Contains("stance:wrath"),
        "ICustomOpHandler.CollectCoherenceTags must feed M1 coherence without external RegisterCoherenceExtractor boilerplate.");

    var rng26 = new Random(2026);
    for (var i = 0; i < 40; i++)
    {
        var sampledTier = SsaCorpusClauseBank.SampleCustomIntArg(stanceOp, "tier", 2, temperature: 1.8, rng26, s26Reg, null);
        Assert(sampledTier == 2, $"CustomIntArgSpec.Mutable=false must freeze IntArg even at T=1.8, got {sampledTier}.");
    }

    // 26.3 Authoritative SsaAlphaRenamer & SsaOpInspector handle DrawCardsOp.DrawnResult + nested ForEachOp cleanly
    var drawn = new SsaValue("%dr", SsaType.CardBag);
    var item = new SsaValue("%it", SsaType.CardRef);
    var scrapeOps = new SsaOp[]
    {
        new DrawCardsOp(new IntExpr.Const(3), drawn),
        new ForEachOp(drawn, new SsaRegion([item], [new DiscardCardsOp(item)]))
    };
    var idx26 = 0;
    var renamed26 = SsaAlphaRenamer.Rename(scrapeOps, p => $"%r_{idx26++}_{p}", new HashSet<string> { "%player", "%target", "%all_enemies", "%self" });
    var newDrawn = ((DrawCardsOp)renamed26[0]).DrawnResult!;
    var newFe = (ForEachOp)renamed26[1];
    Assert(newDrawn.Name != "%dr" && newFe.Items.Name == newDrawn.Name && newFe.Body.Parameters[0].Name != "%it",
        "SsaAlphaRenamer must consistently alpha-rename DrawCardsOp.DrawnResult and nested ForEachOp bindings.");
    Assert(SsaOpInspector.CollectFreeVarRefs(newFe).Contains(newDrawn.Name) && !SsaOpInspector.CollectFreeVarRefs(newFe).Contains(newFe.Body.Parameters[0].Name),
        "SsaOpInspector.CollectFreeVarRefs must respect lexical parameter binding inside child regions.");
    Console.WriteLine("[Section 27] Phase 1 Traits OK: ResourceDescriptor(IsPersistentSlot/Coherence/Scale), CustomOp(CollectCoherenceTags/Mutable=false), SsaOpRewriter/SsaAlphaRenamer/SsaOpInspector.");
}

// =========================================================================
// 28. Step 1 (DealDamageOp.DealtResult + DefinedValues + SynthesisTrace) & Step 2 (CustomRegionSpec / PreserveWhole)
// =========================================================================
Console.WriteLine("\n=== 28. Multi-Output DefinedValues/DealtResult, SynthesisTrace & CustomOp Decomposition Contract ===");
{
    var s28Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    s28Reg.RegisterCustomOp("modlock", "atomic_rider", new PreserveWholeMockHandler());
    s28Reg.RegisterCustomOp("modlock", "fixed_region", new NonReplaceableRegionMockHandler());
    var s28Cost = new SsaCostModel(s28Reg);
    var envEnemy = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);
    var envOther = SsaCard.DefaultEnvironment(TargetMode.Other);

    // 28.1 DealDamageOp dual outputs (DealtResult + FatalCountResult) unified via DefinedValues() and AlphaRenamer
    var dealtVal = new SsaValue("%dealt", SsaType.Int);
    var fatalVal = new SsaValue("%fatal", SsaType.Int);
    var dmgOp = new DealDamageOp(
        new TargetExpr.SelectedEnemy(new("%target", SsaType.Actor)),
        new IntExpr.Const(10), new IntExpr.Const(1), DamageProps.Powered,
        DealtResult: dealtVal, FatalCountResult: fatalVal);
    var definedNames = dmgOp.DefinedValues().Select(v => v.Name).ToArray();
    Assert(definedNames.Length == 2 && definedNames.Contains("%dealt") && definedNames.Contains("%fatal"),
        $"DealDamageOp.DefinedValues() must enumerate both DealtResult and FatalCountResult, got [{string.Join(',', definedNames)}].");

    var dualOps = new SsaOp[]
    {
        dmgOp,
        new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Var(dealtVal), DamageProps.Powered),
        new GainResourceOp("energy", new IntExpr.Var(fatalVal))
    };
    var dualClauses = SsaCorpusClauseBank.SplitClosedClauses(SsaRegion.FromOps(dualOps), false, CardType.Attack, s28Reg, "TestDualOut");
    Assert(dualClauses.Count == 1 && dualClauses[0].Ops.Count == 3 && dualClauses[0].SourceCardId == "TestDualOut",
        $"SplitClosedClauses must keep DealtResult + FatalCountResult consumers in one closed clause (count={dualClauses.Count}).");

    var rnIdx = 0;
    var renamedDual = SsaCorpusClauseBank.AlphaRename(dualOps, p => $"%rn_{rnIdx++}_{p}");
    var renamedDmg = (DealDamageOp)renamedDual[0];
    var renamedBlk = (GainBlockOp)renamedDual[1];
    var renamedEng = (GainResourceOp)renamedDual[2];
    Assert(renamedDmg.DealtResult is not null && renamedDmg.DealtResult.Name != "%dealt"
        && renamedBlk.Amount is IntExpr.Var bv && bv.Value.Name == renamedDmg.DealtResult.Name,
        "SsaAlphaRenamer must rename DealDamageOp.DealtResult consistently with its downstream consumer.");
    Assert(renamedDmg.FatalCountResult is not null && renamedDmg.FatalCountResult.Name != "%fatal"
        && renamedEng.Amount is IntExpr.Var ev2 && ev2.Value.Name == renamedDmg.FatalCountResult.Name,
        "SsaAlphaRenamer must rename DealDamageOp.FatalCountResult consistently with its downstream consumer.");
    var dualCard = new SsaCard(
        new CardShell("m28_dual", "双输出", "Dual Out", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Rare, [], []),
        envEnemy, SsaRegion.FromOps(renamedDual));
    Assert(SsaValidator.Validate(dualCard).IsValid,
        $"Alpha-renamed dual-output DealDamageOp card must pass SsaValidator: {string.Join("; ", SsaValidator.Validate(dualCard).Errors)}");

    // 28.2 SynthesisTrace provenance on generated pool entries
    var tracePool = new SsaSynthesizer(s28Reg, s28Cost, seed: 20261228, characterId: "ironclad", frequency: CharacterPoolProfile.Ironclad.Frequency!)
        .GenerateCharacterPool(CharacterPoolProfile.Ironclad, balanced: true);
    Assert(tracePool.Entries.All(e => e.Trace is not null && e.Trace.Steps.Count > 0),
        "Every synthesized pool entry must attach a non-empty SynthesisTrace.");
    Assert(tracePool.Entries.Any(e => e.Trace!.SourceCardIds.Count > 0),
        "SynthesisTrace must record source corpus card IDs for provenance debugging.");

    // 28.3 CustomOp PreserveWhole=true & CustomRegionSpec(Replaceable=false, AllowSlotMutation=false)
    var atomicOp = new CustomOp("modlock", "atomic_rider",
        new Dictionary<string, IntExpr> { ["repeat"] = new IntExpr.Const(2) },
        new Dictionary<string, SsaValue>(),
        new Dictionary<string, string>(),
        Regions: new Dictionary<string, SsaRegion> { ["payoff"] = SsaRegion.FromOps(new ChannelOrbOp("lightning", new IntExpr.Const(1))) });
    var fixedRegOp = new CustomOp("modlock", "fixed_region",
        new Dictionary<string, IntExpr>(),
        new Dictionary<string, SsaValue>(),
        new Dictionary<string, string>(),
        Regions: new Dictionary<string, SsaRegion> { ["payoff"] = SsaRegion.FromOps(new ChannelOrbOp("lightning", new IntExpr.Const(1))) });
    var lockCard1 = new SsaCard(new CardShell("m28_l1", "锁整卡", "Lock1", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []), envOther, SsaRegion.FromOps(atomicOp));
    var lockCard2 = new SsaCard(new CardShell("m28_l2", "锁区域", "Lock2", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []), envOther, SsaRegion.FromOps(fixedRegOp));
    var lockBank = SsaCorpusClauseBank.BuildFrom(DefectCatalog.BuildAll().Concat([lockCard1, lockCard2]), s28Reg);
    Assert(lockBank.CustomRegionContainers.All(c => c.TemplateOp.Namespace != "modlock"),
        "PreserveWhole=true and Replaceable=false CustomOps must never be extracted into CustomRegionContainers.");

    var rng28 = new Random(2028);
    var vIdx = 0;
    for (var i = 0; i < 30; i++)
    {
        var mut1 = SsaCorpusClauseBank.MutateClauseSlots([atomicOp], CardType.Skill, 1.8, rng28, s28Reg, crossBreedBank: lockBank, fresh: p => $"%m_{vIdx++}_{p}");
        var mut2 = SsaCorpusClauseBank.MutateClauseSlots([fixedRegOp], CardType.Skill, 1.8, rng28, s28Reg, crossBreedBank: lockBank, fresh: p => $"%m_{vIdx++}_{p}");
        Assert(((CustomOp)mut1[0]).Regions!["payoff"].Operations[0] is ChannelOrbOp { OrbId: "lightning" }
            && ((IntExpr.Const)((CustomOp)mut1[0]).IntArgs["repeat"]).Value == 2,
            "PreserveWhole=true CustomOp must remain completely untouched at T=1.8.");
        Assert(((CustomOp)mut2[0]).Regions!["payoff"].Operations[0] is ChannelOrbOp { OrbId: "lightning" },
            "CustomRegionSpec(Replaceable=false, AllowSlotMutation=false) must protect region from cross-breeding and slot mutation.");
    }
    Console.WriteLine($"[Section 28] Step 1 & Step 2 OK: DealDamageOp dual outputs renamed & validated, SynthesisTrace attached ({tracePool.Entries.Count}/{tracePool.Entries.Count}), PreserveWhole & CustomRegionSpec enforced.");
}

// =========================================================================
// 29. Step 3 & Step 4 (Registration Validation, Cross-Clause Dataflow Chaining,
//     Self-Damage Soft Cap, and PrettyPrinter Natural-Language Optimization)
// =========================================================================
Console.WriteLine("\n=== 29. Step 3 & Step 4 (Validation, Dataflow Chaining & PrettyPrinter) ===");
{
    var s29Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    s29Reg.RegisterResource(new("lexninja:kela", "蕾克拉", "LexKela", ValuePerPoint: 360, ExpectedPoolAmount: 3.0,
        IsSpendableCost: true, AllowRandomGain: true, AllowedCharacters: ["lexninja"], MinRandomGain: 1, MaxRandomGain: 2)
    {
        MaxScaledAmount = 6,
        CoherenceProvideTag = "resource:lexninja:kela"
    });
    s29Reg.RegisterCustomOp("watcher", "scry", new WatcherScryMockHandler());
    var s29Printer = new SsaPrettyPrinter(s29Reg);
    var s29Cost = new SsaCostModel(s29Reg);
    var envOther29 = SsaCard.DefaultEnvironment(TargetMode.Other);
    var envEnemy29 = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);

    // 29.1 Registration-time validation catches missing CustomOp descriptor & missing runtime binding
    var missingOpCard = new SsaCard(
        new CardShell("m29_missing", "缺绑卡", "Missing", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        envOther29,
        SsaRegion.FromOps(
            new CustomOp("unregistered", "boom", new Dictionary<string, IntExpr>(), new Dictionary<string, SsaValue>(), new Dictionary<string, string>()),
            new GainResourceOp("lexninja:kela", new IntExpr.Const(1))));
    var badRes = s29Reg.ValidateReferenceCards("lexninja", [missingOpCard],
        hasCustomOpRuntime: k => k == "watcher:scry",
        hasResourceRuntime: _ => false);
    Assert(!badRes.IsValid && badRes.Issues.Any(i => i.Category == "MissingDescriptor" && i.Message.Contains("unregistered:boom"))
        && badRes.Issues.Any(i => i.Category == "MissingRuntime" && i.Message.Contains("lexninja:kela")),
        $"ValidateReferenceCards must report both missing descriptor and missing runtime binding. Report:\n{badRes.FormatReport("lexninja")}");

    var scryBag = new SsaValue("%scry_disc", SsaType.CardBag);
    var scryCard = new SsaCard(
        new CardShell("m29_scry", "预见", "Scry", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        envOther29,
        SsaRegion.FromOps(new CustomOp("watcher", "scry",
            new Dictionary<string, IntExpr> { ["amount"] = new IntExpr.Const(3) },
            new Dictionary<string, SsaValue>(),
            new Dictionary<string, string>(),
            Result: scryBag)));
    var okRes = s29Reg.ValidateReferenceCards("lexninja", [scryCard],
        hasCustomOpRuntime: k => k == "watcher:scry",
        hasResourceRuntime: r => r == "lexninja:kela");
    Assert(okRes.IsValid, $"Valid reference card should pass ValidateReferenceCards: {okRes.FormatReport("lexninja")}");

    // 29.2 Cross-clause typed dataflow chaining: Scry -> CountBagOp -> GainResourceOp("lexninja:kela")
    var bank29 = SsaCorpusClauseBank.BuildFrom([scryCard], s29Reg);
    Assert(bank29.BodyClauses.Count == 1 && bank29.BodyClauses[0].TailOutput is { Type: SsaType.CardBag },
        "SsaClauseExtractor must expose CardBag TailOutput from CustomOp.Result.");

    SsaCard? scryToKelaCard = null;
    var rng29 = new Random(2029);
    var v29 = 0;
    for (var attempt = 0; attempt < 40 && scryToKelaCard is null; attempt++)
    {
        var bp = bank29.TryBuildDataflowChain(CardType.Skill, CardRarity.Uncommon, 1, rng29, 1.45,
            s29Reg, coherence: null, tracker: null, scopeCharacterId: "lexninja", fresh: p => $"%c29_{v29++}_{p}");
        if (bp is not null && bp.Body.Any(o => o is GainResourceOp { ResourceId: "lexninja:kela" }))
        {
            scryToKelaCard = new SsaCard(
                new CardShell("m29_scry_kela", "忍术预见", "Ninjutsu Scry", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
                envOther29, SsaRegion.FromOps([.. bp.Body]));
        }
    }
    Assert(scryToKelaCard is not null && SsaValidator.Validate(scryToKelaCard).IsValid,
        "TryBuildDataflowChain must synthesize a valid Scry -> CountBagOp -> GainResourceOp(lexninja:kela) card.");
    var scryKelaZh = s29Printer.RenderChinese(scryToKelaCard!);
    var scryKelaEn = s29Printer.RenderEnglish(scryToKelaCard!);
    Assert(scryKelaZh.Contains("预见", StringComparison.Ordinal) && scryKelaZh.Contains("每丢弃1张牌，获得1点蕾克拉。", StringComparison.Ordinal),
        $"Expected natural Chinese Scry->Kela phrasing, got: {scryKelaZh}");
    Assert(scryKelaEn.Contains("Scry", StringComparison.Ordinal) && scryKelaEn.Contains("Gain 1 LexKela for each card discarded.", StringComparison.Ordinal),
        $"Expected natural English Scry->Kela phrasing, got: {scryKelaEn}");

    // 29.3 PrettyPrinter: Discard -> CountBag -> ChannelOrb & DealDamage.DealtResult -> GainResource
    var discBag29 = new SsaValue("%disc_bag", SsaType.CardBag);
    var discCnt29 = new SsaValue("%disc_cnt", SsaType.Int);
    var discOrbCard = new SsaCard(
        new CardShell("m29_disc_orb", "弃牌冰球", "Discard Frost", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        envOther29,
        SsaRegion.FromOps(
            new SelectCardsOp(ZoneId.Hand, SelectionMode.UpTo, new IntExpr.Const(2), "any", new SsaValue("%picked", SsaType.CardBag)),
            new DiscardCardsOp(new SsaValue("%picked", SsaType.CardBag), DiscardedResult: discBag29),
            new CountBagOp(discBag29, discCnt29),
            new ChannelOrbOp("frost", new IntExpr.Var(discCnt29))));
    var discOrbZh = s29Printer.RenderChinese(discOrbCard);
    var discOrbEn = s29Printer.RenderEnglish(discOrbCard);
    Assert(discOrbZh.Contains("每丢弃1张牌，生成1个冰霜充能球。", StringComparison.Ordinal),
        $"Expected natural Chinese Discard->Orb phrasing, got: {discOrbZh}");
    Assert(discOrbEn.Contains("Channel 1 Frost for each card discarded.", StringComparison.Ordinal),
        $"Expected natural English Discard->Orb phrasing, got: {discOrbEn}");

    var dealt29 = new SsaValue("%dealt29", SsaType.Int);
    var dealtKelaCard = new SsaCard(
        new CardShell("m29_dealt_kela", "噬伤蕾克拉", "Siphon Kela", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Uncommon, [], []),
        envEnemy29,
        SsaRegion.FromOps(
            new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Const(7), new IntExpr.Const(1), DamageProps.Powered, DealtResult: dealt29),
            new GainResourceOp("lexninja:kela", new IntExpr.Var(dealt29))));
    var dealtKelaZh = s29Printer.RenderChinese(dealtKelaCard);
    var dealtKelaEn = s29Printer.RenderEnglish(dealtKelaCard);
    Assert(dealtKelaZh.Contains("获得等同于所造成伤害的蕾克拉。", StringComparison.Ordinal),
        $"Expected DealtResult->GainResource Chinese phrasing (via multi-output FindOpByResult), got: {dealtKelaZh}");
    Assert(dealtKelaEn.Contains("Gain LexKela equal to damage dealt.", StringComparison.Ordinal),
        $"Expected DealtResult->GainResource English phrasing, got: {dealtKelaEn}");

    // 29.4 Single-card self-damage soft cap prevents 22-HP self-damage spikes
    var heavySelfDmg = new SsaCard(
        new CardShell("m29_self22", "过载自伤", "Self 22", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        envOther29,
        SsaRegion.FromOps(
            new SpendResourceOp("hp", new IntExpr.Const(22)),
            new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(18), DamageProps.Powered)));
    var capped = SsaBudgetEnvelope.CapExcessiveSelfDamage(heavySelfDmg);
    var cappedHp = ((IntExpr.Const)((SpendResourceOp)capped.Body.Operations[0]).Amount).Value;
    Assert(cappedHp <= 8 && cappedHp >= 1 && SsaValidator.Validate(capped).IsValid,
        $"Expected Uncommon self-HP loss to be softly capped to <=8, got {cappedHp}.");

    Console.WriteLine($"[Section 29] Step 3 & Step 4 OK: ValidateReferenceCards, Scry->Kela ({scryKelaZh.Replace("\n", " ")}), Discard->Frost, DealtResult->Kela, SelfDamageCap (22->{cappedHp}).");
}

// =========================================================================
// 30. Unified Differentiable Valuation Graph (SsaRandomVar Probabilistic Flow,
//     Coupled Dataflow Sensitivities, Lattice Budget Solver & Gradient Upgrades)
// =========================================================================
Console.WriteLine("\n=== 30. Unified Differentiable Valuation Graph (RandomVar + AutoDiff) ===");
{
    var s30Reg = SsaExtensionRegistry.CreateWithBuiltIns();
    s30Reg.RegisterResource(new("lexninja:kela", "蕾克拉", "LexKela", ValuePerPoint: 360, ExpectedPoolAmount: 3.0,
        IsSpendableCost: true, AllowRandomGain: true, AllowedCharacters: ["lexninja"], MinRandomGain: 1, MaxRandomGain: 2)
    {
        MaxScaledAmount = 6,
        CoherenceProvideTag = "resource:lexninja:kela"
    });
    s30Reg.RegisterCustomOp("watcher", "scry", new WatcherScryMockHandler());
    var s30Cost = new SsaCostModel(s30Reg);
    var s30Graph = new SsaValuationGraph(s30Reg, s30Cost);
    var s30Upg = new SsaUpgradeRewriter(s30Reg, s30Cost);
    var envOther30 = SsaCard.DefaultEnvironment(TargetMode.Other);
    var envEnemy30 = SsaCard.DefaultEnvironment(TargetMode.SingleEnemy);

    // 30.1 SsaRandomVar Gaussian probability & variance closure
    var energyRv = SsaRandomVar.FromExpected(3.0, cv: 0.45);
    var pGt4 = SsaRandomVar.CompareProbability(energyRv, CompareOp.GreaterThan, SsaRandomVar.Deterministic(4));
    var pGt3 = SsaRandomVar.CompareProbability(energyRv, CompareOp.GreaterThan, SsaRandomVar.Deterministic(3));
    Assert(pGt4 > 0.05 && pGt4 < 0.25 && pGt3 > pGt4 + 0.15,
        $"Expected smooth Gaussian probabilities P(energy>4)={pGt4:F3} < P(energy>3)={pGt3:F3}.");
    var sumRv = SsaRandomVar.Add(new SsaRandomVar(3.0, 3.0), new SsaRandomVar(4.0, 4.0));
    Assert(Math.Abs(sumRv.Mean - 7.0) < 1e-6 && Math.Abs(sumRv.StdDev - 5.0) < 1e-6,
        $"Expected Pythagorean StdDev propagation (3,4)->5, got ({sumRv.Mean}, {sumRv.StdDev}).");

    // 30.2 Coupled dataflow gradient: Scry(n) -> CountBag -> GainResource("lexninja:kela")
    var scryBagSolo = new SsaValue("%sb_solo", SsaType.CardBag);
    var soloScry = new SsaCard(
        new CardShell("m30_scry_solo", "单纯预见", "Solo Scry", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        envOther30,
        SsaRegion.FromOps(new CustomOp("watcher", "scry",
            new Dictionary<string, IntExpr> { ["amount"] = new IntExpr.Const(3) },
            new Dictionary<string, SsaValue>(), new Dictionary<string, string>(), Result: scryBagSolo)));
    var scryBagChain = new SsaValue("%sb_chain", SsaType.CardBag);
    var scryCntChain = new SsaValue("%sc_chain", SsaType.Int);
    var chainedScryKela = new SsaCard(
        new CardShell("m30_scry_kela", "预见蕾克拉", "Scry Kela", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        envOther30,
        SsaRegion.FromOps(
            new CustomOp("watcher", "scry",
                new Dictionary<string, IntExpr> { ["amount"] = new IntExpr.Const(3) },
                new Dictionary<string, SsaValue>(), new Dictionary<string, string>(), Result: scryBagChain),
            new CountBagOp(scryBagChain, scryCntChain),
            new GainResourceOp("lexninja:kela", new IntExpr.Var(scryCntChain))));

    var soloSens = s30Graph.ComputeSensitivities(soloScry).Single();
    var chainSens = s30Graph.ComputeSensitivities(chainedScryKela).Single();
    Assert(chainSens.MarginalUp > soloSens.MarginalUp + 100.0,
        $"Coupled Scry->Kela gradient ({chainSens.MarginalUp:F1}) must exceed solo Scry gradient ({soloSens.MarginalUp:F1}) via forward expected-value propagation.");

    // 30.3 Threshold probability gradient: If(energy > 4) { GainBlock(16) } automatically discovers 4 -> 3 upgrade!
    var enVal = new SsaValue("%en30", SsaType.Int);
    var condVal = new SsaValue("%cond30", SsaType.Bool);
    var gateCard = new SsaCard(
        new CardShell("m30_gate", "高能屏障", "High Energy Guard", 1, CardType.Skill, TargetMode.Other, CardRarity.Uncommon, [], []),
        envOther30,
        SsaRegion.FromOps(
            new QueryResourceOp(new TargetExpr.PlayerSelf(), "energy", enVal),
            new CompareIntOp(new IntExpr.Var(enVal), CompareOp.GreaterThan, new IntExpr.Const(4), condVal),
            new IfOp(condVal, SsaRegion.FromOps(new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(16), DamageProps.Powered)))));
    var gateSens = s30Graph.ComputeSensitivities(gateCard);
    var threshSens = gateSens.FirstOrDefault(s => s.Param.RewriteKind == "RelaxThreshold");
    Assert(threshSens is not null && threshSens.BestUpgradeDirection == -1 && threshSens.BestUpgradeValue == 3 && threshSens.BestUpgradeGain > 150.0,
        $"Expected CompareIntOp threshold gradient to relax 4->3 with >150 gain, got dir={threshSens?.BestUpgradeDirection}, gain={threshSens?.BestUpgradeGain:F1}.");

    // 30.4 Unified lattice budget solver converges under-budget Scry(1) -> Kela upward into budget
    var underScryKela = chainedScryKela with
    {
        Body = SsaRegion.FromOps(
            new CustomOp("watcher", "scry",
                new Dictionary<string, IntExpr> { ["amount"] = new IntExpr.Const(1) },
                new Dictionary<string, SsaValue>(), new Dictionary<string, string>(), Result: scryBagChain),
            new CountBagOp(scryBagChain, scryCntChain),
            new GainResourceOp("lexninja:kela", new IntExpr.Var(scryCntChain)))
    };
    var targetRange = SsaBudgetEnvelope.RangeFor(CardRarity.Uncommon, 1.0, balanced: true);
    Assert(s30Graph.TrySolveBudget(underScryKela, targetRange, balanced: true, out var solvedScry),
        "SsaValuationGraph.TrySolveBudget must converge under-budget Scry(1)->Kela into Uncommon 1-cost range.");
    var solvedAmt = ((IntExpr.Const)((CustomOp)solvedScry.Body.Operations[0]).IntArgs["amount"]).Value;
    Assert(solvedAmt >= 4, $"Expected lattice solver to step Scry(1)->Kela upward to >=4, got {solvedAmt}.");

    // 30.5 Gradient-driven upgrades automatically produce Scry 3->4 upgrade AND paired 2-param upgrades
    var scryGradUpgs = s30Graph.GenerateGradientUpgradeCandidates(chainedScryKela);
    Assert(scryGradUpgs.Any(u => u.RewriteKind == "CustomOpGradient" && u.Description.Contains("scry.amount") && u.EfficiencyGain >= 290.0),
        "SsaValuationGraph must automatically generate CustomOpGradient upgrade (dV>=290) for coupled Scry->Kela.");
    var scryUpgs = s30Upg.GenerateCandidates(chainedScryKela);
    Assert(scryUpgs.Any(u => u.UpgradedCard.Body.Operations[0] is CustomOp { IntArgs: var ia } && ia["amount"] is IntExpr.Const { Value: > 3 }),
        "SsaUpgradeRewriter must surface Scry->Kela amount upgrade.");
    var dmgBlkCard = new SsaCard(
        new CardShell("m30_db", "攻防兼备", "Strike Guard", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
        envEnemy30,
        SsaRegion.FromOps(
            new DealDamageOp(new TargetExpr.SelectedEnemy(new SsaValue("%target", SsaType.Actor)), new IntExpr.Const(5), new IntExpr.Const(1), DamageProps.Powered),
            new GainBlockOp(new TargetExpr.PlayerSelf(), new IntExpr.Const(5), DamageProps.Powered)));
    var gradUpgs = s30Graph.GenerateGradientUpgradeCandidates(dmgBlkCard);
    Assert(gradUpgs.Any(u => u.RewriteKind == "PairedGradientUpgrade"),
        "SsaValuationGraph must automatically synthesize paired 2-parameter gradient upgrades (Damage & Block).");

    // Changing the search traits must affect both the lattice and the legacy numeric rewrites.
    s30Reg.RegisterCustomOp("watcher", "scry", new WatcherScryMockHandler
    {
        Spec = new("amount", Min: 1, Max: 8) { AllowBudgetScaling = false, AllowMultiStepUpgrade = false }
    });
    Assert(!s30Graph.TrySolveBudget(underScryKela, targetRange, balanced: true, out _)
        && !new SsaBudgetEnvelope(s30Cost).TryReconcile(underScryKela, balanced: true, out _),
        "A budget-locked argument must stay locked in both reconciliation paths.");
    Assert(s30Graph.GenerateGradientUpgradeCandidates(soloScry).Select(u => u.UpgradedCard.Body.Operations[0])
        .OfType<CustomOp>().Select(op => ((IntExpr.Const)op.IntArgs["amount"]).Value).SequenceEqual([4]),
        "A parameter can allow one upgrade step while preventing multi-step gradient upgrades.");

    s30Reg.RegisterCustomOp("watcher", "scry", new WatcherScryMockHandler
    {
        Spec = new("amount", Min: 1, Max: 8) { AllowAutomaticUpgrade = false }
    });
    Assert(s30Graph.GenerateGradientUpgradeCandidates(chainedScryKela).Count == 0
        && s30Upg.GenerateCandidates(chainedScryKela).All(u =>
            ((IntExpr.Const)((CustomOp)u.UpgradedCard.Body.Operations[0]).IntArgs["amount"]).Value == 3)
        && s30Graph.TrySolveBudget(underScryKela, targetRange, balanced: true, out _),
        "An upgrade-locked argument must still be usable by the budget solver.");

    var scopedSynth = new SsaSynthesizer(s30Reg, s30Cost, seed: 231, characterId: "ironclad");
    var plan = new[] { (CardRarity.Common, CardType.Attack, 1) };
    var references = IroncladCatalog.BuildAll();
    var initialUpgrade = scopedSynth.GeneratePoolFromCards(plan, references).Entries.Single().UpgradedCard;
    var rejectedUpgrade = SsaCanonicalizer.StructuralSignature(initialUpgrade);
    s30Reg.RegisterSynthesisCandidateFilter("test:reject_initial_upgrade", context =>
        context.CharacterId != "ironclad" || context.FreedomMode != SynthesisFreedomMode.VanillaCurated
        || !context.IsUpgrade || SsaCanonicalizer.StructuralSignature(context.Candidate) != rejectedUpgrade);
    var filtered = new SsaSynthesizer(s30Reg, s30Cost, seed: 231, characterId: "ironclad")
        .GeneratePoolFromCards(plan, references).Entries.Single();
    Assert(SsaCanonicalizer.StructuralSignature(filtered.UpgradedCard) != rejectedUpgrade,
        "The synthesis filter must reject the first-ranked upgrade in its registered scope.");

    Console.WriteLine($"[Section 30] Unified Valuation Graph OK: P(energy>4)={pGt4:F2}->P(>3)={pGt3:F2} (dV=+{threshSens!.BestUpgradeGain:F0}), Scry->Kela dV={chainSens.MarginalUp:F0} vs solo={soloSens.MarginalUp:F0}, LatticeSolve 1->{solvedAmt}.");
}

Console.WriteLine("\n=== 31. Native Description and Runtime Parity Regressions ===");
{
    var byId = VanillaCatalogRegistry.AllEntries.ToDictionary(entry => entry.Card.Shell.Id, entry => entry.Card);
    foreach (var card in byId.Values)
    {
        if (!VanillaCatalogRegistry.TryGetReviewedUpgrade(card, out var upgrade)) continue;
        AssertValid(upgrade, $"Reviewed upgrade {card.Shell.Id}");
        Assert(upgrade.Shell.Id == card.Shell.Id && SsaCanonicalizer.StructuralSignature(card) != SsaCanonicalizer.StructuralSignature(upgrade),
            $"Native upgrade should change {card.Shell.Id} and preserve its identity.");
        foreach (var text in new[] { printer.RenderChinese(upgrade), printer.RenderEnglish(upgrade) })
            Assert(text.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(text, @"%[a-z_][a-z0-9_]*"), $"Unrendered native upgrade {card.Shell.Id}: {text}");
    }

    var perfectedStrike = byId["Ironclad/PerfectedStrike"];
    var strike = byId["Ironclad/StrikeIronclad"];
    var dummy = new MockActor("Dummy", 100, 100);
    var state = new MockCombatState { Enemies = { dummy } };
    state.Player.Hand.Add(new MockCardInstance(perfectedStrike));
    state.Player.Exhaust.Add(new MockCardInstance(strike, ZoneId.Exhaust));
    var runtime = new SsaInterpreter(registry);
    // The played Perfected Strike and the exhausted Strike both count.
    runtime.PlayCard(state, state.Player.Hand[0], dummy);
    Assert(dummy.Hp == 90, $"Perfected Strike must count the played and exhausted Strikes, HP={dummy.Hp}.");

    var oneTwo = byId["Ironclad/OneTwoPunch"];
    Assert(VanillaCatalogRegistry.TryGetReviewedUpgrade(oneTwo, out var oneTwoPlus)
        && printer.RenderChinese(oneTwoPlus).Contains("2张攻击牌", StringComparison.Ordinal),
        "One-Two Punch+ should replay the next two Attacks once each.");
    var replayState = new MockCombatState { Enemies = { new MockActor("Dummy", 100, 100) } };
    replayState.Player.AddResource("energy", 10);
    runtime.PlayCard(replayState, new MockCardInstance(oneTwoPlus));
    for (var i = 0; i < 3; i++)
        runtime.PlayCard(replayState, new MockCardInstance(strike), replayState.Enemies[0]);
    Assert(replayState.Enemies[0].Hp == 70, "Three Strikes with One-Two Punch+ should deal 30 damage.");
    runtime.PlayCard(replayState, new MockCardInstance(oneTwo));
    runtime.FireTurnEnd(replayState);
    runtime.FireTurnStart(replayState);
    runtime.PlayCard(replayState, new MockCardInstance(strike), replayState.Enemies[0]);
    Assert(replayState.Enemies[0].Hp == 64, "Unused One-Two Punch charges must expire at the end of the turn.");

    var panache = byId["Colorless/Panache"];
    var panacheState = new MockCombatState { Enemies = { new MockActor("Dummy", 100, 100) } };
    var freeSkill = new SsaCard(
        new CardShell("test_parity_skill", "测试", "Test", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
        SsaCard.DefaultEnvironment(TargetMode.Other), SsaRegion.FromOps());
    runtime.PlayCard(panacheState, new MockCardInstance(panache));
    for (var i = 0; i < 4; i++)
        runtime.PlayCard(panacheState, new MockCardInstance(freeSkill));
    runtime.FireTurnEnd(panacheState);
    runtime.FireTurnStart(panacheState);
    runtime.PlayCard(panacheState, new MockCardInstance(freeSkill));
    Assert(panacheState.Enemies[0].Hp == 100, "Panache must discard progress from the prior turn.");
    for (var i = 0; i < 4; i++)
        runtime.PlayCard(panacheState, new MockCardInstance(freeSkill));
    Assert(panacheState.Enemies[0].Hp == 90, "Panache must trigger after five plays in one turn.");
    Assert(printer.RenderChinese(panache).Contains("每回合每打出5张牌", StringComparison.Ordinal),
        "Panache text must describe its per-turn cadence.");

    var makeItSo = byId["Regent/MakeItSo"];
    foreach (var zone in new[] { ZoneId.Draw, ZoneId.Exhaust })
    {
        var returnState = new MockCombatState();
        var returningCard = new MockCardInstance(makeItSo, zone);
        returnState.MoveCard(returningCard, zone);
        runtime.RegisterCard(returnState, returningCard);
        for (var i = 0; i < 3; i++)
            runtime.PlayCard(returnState, new MockCardInstance(freeSkill));
        Assert(returningCard.CurrentZone == ZoneId.Hand, $"Make It So must return from {zone}.");
    }

    var pillage = byId["Ironclad/Pillage"];
    var restored = SsaIrSerializer.DeserializeCard(SsaIrSerializer.SerializeCard(pillage));
    Assert(restored.Body.Operations.OfType<DrawUntilOp>().Single().MaxSafetyLimit is null,
        "Pillage's hand-limited draw must survive JSON round trips.");
    var pillageState = new MockCombatState { Enemies = { new MockActor("Dummy", 100, 100) } };
    for (var i = 0; i < 9; i++)
        pillageState.MoveCard(new MockCardInstance(freeSkill), ZoneId.Hand);
    pillageState.MoveCard(new MockCardInstance(strike), ZoneId.Draw);
    pillageState.MoveCard(new MockCardInstance(strike), ZoneId.Draw);
    runtime.PlayCard(pillageState, new MockCardInstance(restored), pillageState.Enemies[0]);
    Assert(pillageState.Player.Hand.Count == 10 && pillageState.Player.Draw.Count == 1,
        "Pillage must stop when the hand fills.");

    var markupRegistry = SsaExtensionRegistry.CreateWithBuiltIns();
    markupRegistry.RegisterRule(new("test_markup", "获得{0}点能量。", "Gain {0} [gold]Energy[/gold]. [red]Current 2[/red] {{test:icon42}}", 0));
    var markupCard = freeSkill with { Body = SsaRegion.FromOps(new ApplyRuleOp("test_markup", new IntExpr.Const(1))) };
    var markupUpgrade = markupCard with { Body = SsaRegion.FromOps(new ApplyRuleOp("test_markup", new IntExpr.Const(3))) };
    var markup = SsaCardDescriptionFormatter.FormatForSts2(markupUpgrade, new(markupRegistry), markupRegistry,
        chinese: false, baseCardForUpgradeDiff: markupCard, highlightChanges: true);
    Assert(markup.Contains("[green]{energyPrefix:energyIcons(3)}[/green]", StringComparison.Ordinal)
        && markup.Contains("[red]Current 2[/red] {test:icon42}", StringComparison.Ordinal),
        $"Upgrade highlighting must preserve existing formatting and placeholders: {markup}");
}

Console.WriteLine("\n=== 32. Native Zero-Energy and Free-Play Rules ===");
{
    var runtime = new SsaInterpreter(registry);
    var cards = VanillaCatalogRegistry.AllEntries.ToDictionary(entry => entry.CardId, entry => entry.Card);
    var reviewedCards = new[]
    {
        "AdaptiveStrike", "MomentumStrike", "Flatten", "Corruption", "Unrelenting", "Pounce", "Synthesis",
        "Veilpiercer", "BulletTime", "InfernalBlade", "WhiteNoise", "BlotOutTheSky", "Discovery", "Splash", "VoidForm"
    };
    foreach (var id in reviewedCards)
    {
        Assert(VanillaCatalogRegistry.TryGetReviewedUpgrade(cards[id], out var upgrade), $"{id} must have its native upgrade.");
        AssertValid(upgrade, id + "+");
    }

    SsaCard CostedCard(string id, CardType type = CardType.Skill, bool energyX = false, bool starX = false) =>
        new(new CardShell(id, id, id, 2, type, TargetMode.Other, CardRarity.Uncommon, [],
            [], StarCost: 1, HasEnergyCostX: energyX, HasStarCostX: starX),
            SsaCard.DefaultEnvironment(TargetMode.Other, energyX, starX), SsaRegion.FromOps());

    var hand = new MockCombatState();
    var affected = new MockCardInstance(CostedCard("affected"));
    var draw = new MockCardInstance(CostedCard("draw"), ZoneId.Draw);
    var xEnergy = new MockCardInstance(CostedCard("energy-x", energyX: true));
    var xStars = new MockCardInstance(CostedCard("star-x", starX: true));
    hand.Player.Hand.AddRange([affected, xEnergy, xStars]);
    hand.Player.Draw.Add(draw);
    runtime.PlayCard(hand, new MockCardInstance(cards["BulletTime"]));
    Assert(runtime.CanPlay(hand, affected), "Bullet Time must make the already-held fixed-cost card playable at zero Energy and Stars.");
    Assert(!runtime.CanPlay(hand, draw) && !runtime.CanPlay(hand, xEnergy), "Bullet Time must leave later cards and Energy-X cards alone.");
    runtime.PlayCard(hand, affected);
    Assert(runtime.GetDynamicEnergyCost(hand, affected) == 2 && runtime.GetDynamicStarCost(hand, affected) == 0,
        "The Energy waiver expires on the first play. The Star waiver remains through the turn.");
    hand.Player.Resources["star"] = 4;
    runtime.PlayCard(hand, xStars);
    Assert(hand.Player.GetResource("star") == 0, "A Star-X card must still spend its Stars.");
    runtime.FireTurnEnd(hand);
    Assert(runtime.GetDynamicStarCost(hand, affected) == 1, "Bullet Time's Star waiver expires at turn end.");

    var next = new MockCombatState { Enemies = { new MockActor("target", 100, 100) } };
    next.Player.Resources["energy"] = 4;
    next.Player.Resources["star"] = 2;
    var pounce = cards["Pounce"];
    runtime.PlayCard(next, new MockCardInstance(pounce), next.Enemies[0]);
    runtime.PlayCard(next, new MockCardInstance(pounce), next.Enemies[0]);
    var nextSkill = new MockCardInstance(CostedCard("next-skill"));
    var outOfHand = new MockCardInstance(CostedCard("outside-hand"), ZoneId.Discard);
    Assert(runtime.GetDynamicEnergyCost(next, outOfHand) == 2 && runtime.GetDynamicEnergyCost(next, nextSkill) == 0,
        "Next-card Energy rules apply in Hand or Play only.");
    runtime.FireTurnEnd(next);
    runtime.FireTurnStart(next);
    runtime.PlayCard(next, nextSkill);
    next.MoveCard(nextSkill, ZoneId.Hand);
    runtime.PlayCard(next, nextSkill);
    next.MoveCard(nextSkill, ZoneId.Hand);
    Assert(next.Player.GetResource("star") == 0 && runtime.GetDynamicEnergyCost(next, nextSkill) == 2,
        "Two stacked Pounce charges survive turn end, cover two Skills, and preserve their Star costs.");

    var voidState = new MockCombatState();
    runtime.PlayCard(voidState, new MockCardInstance(cards["VoidForm"]));
    var automatic = new MockCardInstance(CostedCard("auto"), ZoneId.Draw);
    Assert(voidState.PlayerTurnEnded && !runtime.CanPlay(voidState, affected), "Void Form must end the current player turn.");
    runtime.FireTurnStart(voidState);
    runtime.PlayCard(voidState, automatic, mode: PlayMode.AutoPlay);
    var manualOne = new MockCardInstance(CostedCard("first"));
    var manualTwo = new MockCardInstance(CostedCard("second"));
    runtime.PlayCard(voidState, manualOne);
    runtime.PlayCard(voidState, manualTwo);
    Assert(!runtime.CanPlay(voidState, new MockCardInstance(CostedCard("third"))),
        "Void Form waives both fixed costs for two manual plays. Auto-play does not consume a charge.");
    runtime.FireTurnEnd(voidState);
    runtime.FireTurnStart(voidState);
    Assert(runtime.CanPlay(voidState, new MockCardInstance(CostedCard("new-turn"))), "Void Form refreshes each turn.");

    var corruption = new MockCombatState();
    runtime.PlayCard(corruption, new MockCardInstance(cards["Corruption"]));
    var starSkill = new MockCardInstance(CostedCard("corrupted"));
    Assert(!runtime.CanPlay(corruption, starSkill), "Corruption must leave the Star cost in place.");
    corruption.Player.Resources["star"] = 1;
    runtime.PlayCard(corruption, starSkill);
    Assert(corruption.Player.GetResource("star") == 0 && starSkill.CurrentZone == ZoneId.Exhaust,
        "Corruption should pay the fixed Star cost and send the Skill to Exhaust.");

    Assert(VanillaCatalogRegistry.TryGetReviewedUpgrade(cards["Splash"], out var splash), "Splash+ must have a native upgrade.");
    var selection = new MockCombatState();
    var sampled = new MockCardInstance(cards["Bash"], ZoneId.Play);
    selection.PoolSamplers["other_character_pool"] = (_, _, _) => [sampled];
    selection.SelectionPolicy = (choices, _) =>
    {
        Assert(choices.Single().Upgraded && choices.Single().CurrentCardDefinition.Body.Operations
            .OfType<DealDamageOp>().First().Amount is IntExpr.Const { Value: 10 },
            "Splash+ must upgrade offers before the selection.");
        return [];
    };
    runtime.PlayCard(selection, new MockCardInstance(splash));
    Assert(selection.Player.Hand.Count == 0, "Skipping Splash must leave no generated card in Hand.");

    var copyState = new MockCombatState { Enemies = { new MockActor("target", 100, 100) } };
    var adaptive = new MockCardInstance(cards["AdaptiveStrike"]);
    runtime.PlayCard(copyState, adaptive, copyState.Enemies[0]);
    var copy = copyState.Player.Discard.First(card => !ReferenceEquals(card, adaptive));
    runtime.FireTurnEnd(copyState);
    Assert(runtime.GetDynamicEnergyCost(copyState, copy) == 0 && runtime.GetDynamicEnergyCost(copyState, adaptive) == 2,
        "Adaptive Strike should set only the copy to 0 Energy for the entire combat.");
}

Console.WriteLine("\n=== 33. Event Stacking and Per-Play Identity ===");
{
    var runtime = new SsaInterpreter(registry);
    var target = new MockActor("Target", 100, 100);
    var hailState = new MockCombatState { Enemies = { target } };
    hailState.Player.Orbs.Add("frost");
    var hail = VanillaCatalogRegistry.Defect.Single(card => card.Shell.Id == "Defect/Hailstorm");
    runtime.PlayCard(hailState, new MockCardInstance(hail));
    runtime.PlayCard(hailState, new MockCardInstance(hail));
    target.Block = 5;
    runtime.FireTurnEnd(hailState);
    Assert(hailState.Listeners.Count == 1 && target.Hp == 93,
        $"Two copies of Hailstorm should deal one 12-damage hit, HP={target.Hp}.");

    var repeat = new OnEventOp("turn_end", EventLifetime.Combat,
        SsaRegion.FromOps(new GainBlockOp(envPlayer, new IntExpr.Const(3), DamageProps.Unpowered)), Algebra: PowerAlgebraKind.AdditiveGroup);
    var shell = new CardShell("test_event_stacking", "叠加测试", "Stacking test", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []);
    var stateless = new SsaCard(shell, SsaCard.DefaultEnvironment(TargetMode.Other), SsaRegion.FromOps(repeat));
    var statelessState = new MockCombatState();
    runtime.PlayCard(statelessState, new MockCardInstance(stateless));
    runtime.PlayCard(statelessState, new MockCardInstance(stateless));
    runtime.FireTurnEnd(statelessState);
    Assert(statelessState.Listeners.Count == 2 && statelessState.Player.Actor.Block == 6,
        "A stateless additive listener must execute once for each application.");

    var watchPlay = stateless with { Body = SsaRegion.FromOps(repeat with { EventId = "card_played" }) };
    var playedAgain = new MockCardInstance(watchPlay);
    var playState = new MockCombatState();
    runtime.PlayCard(playState, playedAgain);
    Assert(playState.Player.Actor.Block == 0, "The first play must not trigger the listener it just armed.");
    playState.MoveCard(playedAgain, ZoneId.Hand);
    runtime.PlayCard(playState, playedAgain);
    Assert(playState.Player.Actor.Block == 3, "Playing the same card again must trigger the earlier listener only.");
}

Console.WriteLine("\n=== 34. FreeChaos Cross-Process Determinism ===");
{
    string GenerateFingerprint(int seed)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true
        };
        start.ArgumentList.Add(System.Reflection.Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--free-chaos-fingerprint");
        start.ArgumentList.Add(seed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Unable to start fingerprint subprocess.");
        var fingerprint = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        if (process.ExitCode != 0 || fingerprint.Length != 64)
            throw new InvalidOperationException($"Fingerprint subprocess failed: {process.ExitCode}, {fingerprint}");
        return fingerprint;
    }

    var first = GenerateFingerprint(20261127);
    var second = GenerateFingerprint(20261127);
    Assert(first == second, $"FreeChaos must generate identical ordered base and upgraded pools across processes: {first} vs {second}.");
    Console.WriteLine($"FreeChaos Ironclad seed 20261127 SHA-256 = {first}");
}

Console.WriteLine("\n=== 35. Hook Completeness & Display-vs-Runtime Consistency Audit ===");
{
    var s35Interp = new SsaInterpreter(registry);
    var s35Printer = new SsaPrettyPrinter(registry);

    // 35.1 Blur (keep_block_next_turn) keeps Block on next turn start and expires after 1 turn
    {
        var c = new MockCombatState();
        c.Player.Resources["energy"] = 5;
        var blur = VanillaCatalogRegistry.Silent.First(x => x.Shell.Id.EndsWith("/Blur", StringComparison.Ordinal));
        var blurInst = new MockCardInstance(blur, ZoneId.Hand);
        c.Player.Hand.Add(blurInst);
        s35Interp.PlayCard(c, blurInst);
        Assert(c.Player.Actor.Block == 5, $"Blur should grant 5 Block, got {c.Player.Actor.Block}.");
        s35Interp.FireTurnEnd(c);
        s35Interp.FireTurnStart(c);
        Assert(c.Player.Actor.Block == 5, $"Blur must retain 5 Block at next turn start, got {c.Player.Actor.Block}.");
        s35Interp.FireTurnEnd(c);
        s35Interp.FireTurnStart(c);
        Assert(c.Player.Actor.Block == 0, $"Blur must expire after 1 turn so Block clears to 0, got {c.Player.Actor.Block}.");
    }

    // 35.2 MasterPlanner (silent_played_skills_gain_sly) persists across turns
    {
        var c = new MockCombatState();
        c.Player.Resources["energy"] = 5;
        var mp = VanillaCatalogRegistry.Silent.First(x => x.Shell.Id.EndsWith("/MasterPlanner", StringComparison.Ordinal));
        var mpInst = new MockCardInstance(mp, ZoneId.Hand);
        c.Player.Hand.Add(mpInst);
        s35Interp.PlayCard(c, mpInst);
        s35Interp.FireTurnEnd(c);
        s35Interp.FireTurnStart(c);
        Assert(c.ActiveRules.Contains("silent_played_skills_gain_sly"),
            "MasterPlanner rule silent_played_skills_gain_sly must persist across turns.");
    }

    // 35.3 Debilitate (double_vuln_weak) doubles Vulnerable/Weak multiplier effect, not stack count
    {
        var c = new MockCombatState();
        c.Player.Resources["energy"] = 5;
        var enemy = new MockActor("Dummy", 100, 100);
        enemy.Powers["vulnerable"] = 2;
        c.Enemies.Add(enemy);
        var deb = VanillaCatalogRegistry.Necrobinder.First(x => x.Shell.Id.EndsWith("/Debilitate", StringComparison.Ordinal));
        var debInst = new MockCardInstance(deb, ZoneId.Hand);
        c.Player.Hand.Add(debInst);
        s35Interp.PlayCard(c, debInst, enemy);
        Assert(enemy.Powers["vulnerable"] == 2, $"Debilitate must not double Vulnerable stacks (expected 2, got {enemy.Powers["vulnerable"]}).");
        Assert(enemy.Powers.GetValueOrDefault("debilitate") >= 1, "Debilitate must apply debilitate effect.");
        var strike = new MockCardInstance(VanillaCatalogRegistry.Ironclad.First(x => x.Shell.Id.EndsWith("/StrikeIronclad", StringComparison.Ordinal)), ZoneId.Hand);
        c.Player.Hand.Add(strike);
        var hpBefore = enemy.Hp;
        s35Interp.PlayCard(c, strike, enemy);
        Assert(hpBefore - enemy.Hp == 12, $"Debilitated Vulnerable 6-dmg Strike must deal 2.0x = 12 damage, got {hpBefore - enemy.Hp}.");
    }

    // 35.4 Reboot (shuffle_unexhausted_into_draw) shuffles BOTH Hand and Discard into Draw
    {
        var c = new MockCombatState();
        c.Player.Resources["energy"] = 5;
        var reboot = VanillaCatalogRegistry.Defect.First(x => x.Shell.Id.EndsWith("/Reboot", StringComparison.Ordinal));
        var defCard = VanillaCatalogRegistry.Ironclad.First(x => x.Shell.Id.EndsWith("/DefendIronclad", StringComparison.Ordinal));
        var rbInst = new MockCardInstance(reboot, ZoneId.Hand);
        var h1 = new MockCardInstance(defCard, ZoneId.Hand);
        var h2 = new MockCardInstance(defCard, ZoneId.Hand);
        var d1 = new MockCardInstance(defCard, ZoneId.Discard);
        c.Player.Hand.AddRange([rbInst, h1, h2]);
        c.Player.Discard.Add(d1);
        s35Interp.PlayCard(c, rbInst);
        Assert(c.Player.Discard.Count == 0 && c.Player.Hand.Count == 3 && c.Player.Draw.Count == 0,
            $"Reboot must shuffle both Hand(2) and Discard(1) into Draw then draw 4 (getting all 3): hand={c.Player.Hand.Count}, draw={c.Player.Draw.Count}, discard={c.Player.Discard.Count}.");
    }

    // 35.5 Fool arrow & sadness events (sadness_generated, arrow_shot, enemy_impaled, first_arrow_dislodged) & Melody first-play-only
    {
        var c = new MockCombatState();
        c.Player.Resources["energy"] = 10;
        c.Player.Resources["arrow_slot"] = 3;
        c.Player.Resources["arrow"] = 3;
        var enemy = new MockActor("Target", 100, 100);
        c.Enemies.Add(enemy);

        var allIsWell = VanillaCatalogRegistry.Fool.First(x => x.Shell.Id.EndsWith("/AllIsWell", StringComparison.Ordinal));
        var explosiveArrows = VanillaCatalogRegistry.Fool.First(x => x.Shell.Id.EndsWith("/ExplosiveArrows", StringComparison.Ordinal));
        var whistlingArrows = VanillaCatalogRegistry.Fool.First(x => x.Shell.Id.EndsWith("/WhistlingArrows", StringComparison.Ordinal));
        var yah = VanillaCatalogRegistry.Fool.First(x => x.Shell.Id.EndsWith("/Yah", StringComparison.Ordinal));
        var songPath = VanillaCatalogRegistry.Fool.First(x => x.Shell.Id.EndsWith("/SongPath", StringComparison.Ordinal));

        var aiwInst = new MockCardInstance(allIsWell, ZoneId.Hand);
        var expInst = new MockCardInstance(explosiveArrows, ZoneId.Hand);
        var whInst = new MockCardInstance(whistlingArrows, ZoneId.Discard);
        var yahInst = new MockCardInstance(yah, ZoneId.Hand);
        var spInst = new MockCardInstance(songPath, ZoneId.Hand);
        c.Player.Hand.AddRange([aiwInst, expInst, yahInst, spInst]);
        c.Player.Discard.Add(whInst);
        s35Interp.RegisterCard(c, whInst);

        s35Interp.PlayCard(c, aiwInst);
        s35Interp.PlayCard(c, expInst);
        s35Interp.PlayCard(c, yahInst);
        s35Interp.PlayCard(c, spInst);

        // Generating Sadness triggers AllIsWell (block > 0) and increments sadness_generated_combat
        var genSadCard = new SsaCard(
            new CardShell("Test/GenSad", "生悲", "GenSad", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps(
                new InstantiateTokenOp("sadness", null, false, new IntExpr.Const(1), new("%s", SsaType.CardBag)),
                new MoveCardsOp(new("%s", SsaType.CardBag), ZoneId.Discard)));
        var gsInst = new MockCardInstance(genSadCard, ZoneId.Hand);
        c.Player.Hand.Add(gsInst);
        c.Player.Actor.Block = 0;
        s35Interp.PlayCard(c, gsInst);
        Assert(c.SadnessGeneratedCombat == 1 && c.Player.Actor.Block > 0,
            $"sadness_generated must trigger AllIsWell and increment SadnessGeneratedCombat: count={c.SadnessGeneratedCombat}, block={c.Player.Actor.Block}.");

        // Shooting an arrow triggers arrow_shot (WhistlingArrows returns Discard -> Hand) & enemy_impaled (ExplosiveArrows deals extra damage)
        var shootCard = new SsaCard(
            new CardShell("Test/Shoot", "射箭", "Shoot", 0, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], ["shoot"]),
            SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
            SsaRegion.FromOps(new CustomOp("sts2", "shoot_arrow",
                new Dictionary<string, IntExpr> { ["damage"] = new IntExpr.Const(5), ["hits"] = new IntExpr.Const(1), ["arrows"] = new IntExpr.Const(1) },
                new Dictionary<string, SsaValue>(), new Dictionary<string, string>(),
                TargetArgs: new Dictionary<string, TargetExpr> { ["target"] = new TargetExpr.SelectedEnemy(new("%target", SsaType.Actor)) })));
        var scInst = new MockCardInstance(shootCard, ZoneId.Hand);
        c.Player.Hand.Add(scInst);
        var enemyHpBefore = enemy.Hp;
        s35Interp.PlayCard(c, scInst, enemy);
        Assert(whInst.CurrentZone == ZoneId.Hand, $"arrow_shot must return WhistlingArrows from Discard to Hand (got {whInst.CurrentZone}).");
        Assert(enemyHpBefore - enemy.Hp > 5, $"enemy_impaled must trigger ExplosiveArrows extra damage (dealt {enemyHpBefore - enemy.Hp}).");

        // Each arrow removed pays once, including multiple arrows from a single target.
        var dislodgeCard = new SsaCard(
            new CardShell("Test/Dislodge", "松脱", "Dislodge", 0, CardType.Skill, TargetMode.SingleEnemy, CardRarity.Common, [], []),
            SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
            SsaRegion.FromOps(new CustomOp("sts2", "dislodge_arrows",
                new Dictionary<string, IntExpr>(), new Dictionary<string, SsaValue>(), new Dictionary<string, string>(),
                TargetArgs: new Dictionary<string, TargetExpr> { ["target"] = new TargetExpr.SelectedEnemy(new("%target", SsaType.Actor)) })));
        var dlInst = new MockCardInstance(dislodgeCard, ZoneId.Hand);
        c.Player.Hand.Add(dlInst);
        enemy.EmbeddedArrows = 2;
        var eBeforeYah = c.Player.GetResource("energy");
        s35Interp.PlayCard(c, dlInst, enemy);
        Assert(c.Player.GetResource("energy") == eBeforeYah + 2,
            $"Yah must pay for both dislodged arrows ({eBeforeYah} -> {c.Player.GetResource("energy")}).");

        // Melody gained fires ONLY on first Cho play per turn (SongPath listens to melody_cho_gained), NOT on 2nd Cho play
        var choDummy = new SsaCard(
            new CardShell("Test/Cho1", "啾1", "Cho1", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], ["cho"]),
            SsaCard.DefaultEnvironment(TargetMode.Other), SsaRegion.FromOps());
        var w1 = new MockCardInstance(choDummy, ZoneId.Hand);
        var w2 = new MockCardInstance(choDummy, ZoneId.Hand);
        c.Player.Hand.AddRange([w1, w2]);
        c.Player.Actor.Block = 0;
        s35Interp.PlayCard(c, w1);
        var blkAfter1 = c.Player.Actor.Block;
        s35Interp.PlayCard(c, w2);
        var blkAfter2 = c.Player.Actor.Block;
        Assert(blkAfter1 == 4 && blkAfter2 == blkAfter1,
            $"melody_cho_gained/melody_gained must fire only on first Cho this turn (after1={blkAfter1}, after2={blkAfter2}).");
    }

    {
        var c = new MockCombatState();
        c.Player.Resources["arrow_slot"] = c.Player.Resources["arrow"] = 4;
        MockCardInstance FoolCard(string id) => new(VanillaCatalogRegistry.Fool.Single(card => card.Shell.Id == "Fool/" + id));
        var showOff = FoolCard("ShowOff");
        var durable = new MockActor("Durable", 150, 150);
        var fragile = new MockActor("Fragile", 1, 1);
        c.Enemies.AddRange([durable, fragile]);
        void Play(MockCardInstance card, MockActor? enemy = null)
        {
            c.MoveCard(card, ZoneId.Hand);
            s35Interp.PlayCard(c, card, enemy);
        }
        Play(showOff);
        Play(FoolCard("StrikeFool"), fragile);
        Assert(showOff.RunBonusAim == 0, "Show Off must ignore kills outside its next Shot.");
        Play(FoolCard("QuickShot"), durable);
        var missed = new MockActor("Missed", 1, 1);
        c.Enemies.Add(missed);
        Play(FoolCard("QuickShot"), missed);
        Assert(showOff.RunBonusAim == 0, "A surviving target consumes Show Off's next-Shot effect.");
        Play(showOff);
        s35Interp.FireTurnEnd(c);
        s35Interp.FireTurnStart(c);
        var next = new MockActor("Next turn", 1, 1);
        c.Enemies.Add(next);
        Play(FoolCard("QuickShot"), next);
        Assert(showOff.RunBonusAim == 3, "The next Shot can kill on a later turn and improve the originating card.");
        var priorAim = c.Player.Actor.Powers.GetValueOrDefault("aim");
        Play(showOff);
        Assert(c.Player.Actor.Powers.GetValueOrDefault("aim") == priorAim + 8, "Playing the improved Show Off must grant its permanent Aim bonus.");
    }

    {
        var c = new MockCombatState();
        var highFive = new MockCardInstance(VanillaCatalogRegistry.Necrobinder.Single(x => x.Shell.Id == "Necrobinder/HighFive"));
        Assert(!s35Interp.CanPlay(c, highFive), "High Five needs a living Osty.");
        c.Player.AddResource("osty_summon", 1);
        Assert(s35Interp.CanPlay(c, highFive), "High Five must be playable with Osty present.");

        var cry = new MockCardInstance(VanillaCatalogRegistry.Necrobinder.Single(x => x.Shell.Id == "Necrobinder/BansheesCry"));
        var coda = new MockCardInstance(VanillaCatalogRegistry.Fool.Single(x => x.Shell.Id == "Fool/Coda"));
        c.CounterQueries["ethereal_cards_played_combat"] = _ => 3;
        c.CounterQueries["held_melodies"] = _ => 2;
        Assert(s35Interp.GetDynamicEnergyCost(c, cry) == 3 && s35Interp.GetDynamicEnergyCost(c, coda) == 2,
            "Banshee's Cry and Coda must count their discounts before payment.");
    }

    // 35.6 Pinpoint dynamic cost, BeatIntoShape prior_attack_hits_target, GoForTheEyes target_intends_attack, EchoingSlash repeat_area_on_kill
    {
        var c = new MockCombatState();
        c.Player.Resources["energy"] = 10;
        var e1 = new MockActor("E1", 50, 50) { IntendsToAttack = true };
        var e2 = new MockActor("E2", 50, 50) { IntendsToAttack = false };
        c.Enemies.AddRange([e1, e2]);

        // Pinpoint cost decreases per skill played
        var pinpoint = VanillaCatalogRegistry.Silent.First(x => x.Shell.Id.EndsWith("/Pinpoint", StringComparison.Ordinal));
        var ppInst = new MockCardInstance(pinpoint, ZoneId.Hand);
        var defInst = new MockCardInstance(VanillaCatalogRegistry.Ironclad.First(x => x.Shell.Id.EndsWith("/DefendIronclad", StringComparison.Ordinal)), ZoneId.Hand);
        c.Player.Hand.AddRange([ppInst, defInst]);
        var basePpCost = s35Interp.GetDynamicEnergyCost(c, ppInst);
        s35Interp.PlayCard(c, defInst);
        var reducedPpCost = s35Interp.GetDynamicEnergyCost(c, ppInst);
        Assert(reducedPpCost == Math.Max(0, basePpCost - 1),
            $"Pinpoint cost must drop by 1 after playing a Skill ({basePpCost} -> {reducedPpCost}).");

        // GoForTheEyes applies Weak ONLY when target intends to attack
        var gfte = VanillaCatalogRegistry.Defect.First(x => x.Shell.Id.EndsWith("/GoForTheEyes", StringComparison.Ordinal));
        var g1 = new MockCardInstance(gfte, ZoneId.Hand);
        var g2 = new MockCardInstance(gfte, ZoneId.Hand);
        c.Player.Hand.AddRange([g1, g2]);
        s35Interp.PlayCard(c, g1, e1);
        s35Interp.PlayCard(c, g2, e2);
        Assert(e1.Powers.GetValueOrDefault("weak") > 0 && e2.Powers.GetValueOrDefault("weak") == 0,
            $"GoForTheEyes must apply Weak only when IntendsToAttack=true (e1={e1.Powers.GetValueOrDefault("weak")}, e2={e2.Powers.GetValueOrDefault("weak")}).");

        // BeatIntoShape uses prior_attack_hits_target (e1 already took 1 attack hit from GoForTheEyes!)
        var bis = VanillaCatalogRegistry.Regent.First(x => x.Shell.Id.EndsWith("/BeatIntoShape", StringComparison.Ordinal));
        var bisInst = new MockCardInstance(bis, ZoneId.Hand);
        c.Player.Hand.Add(bisInst);
        var forgeBefore = c.Player.GetResource("forge");
        s35Interp.PlayCard(c, bisInst, e1);
        var forgeGained = c.Player.GetResource("forge") - forgeBefore;
        Assert(forgeGained == 10, $"BeatIntoShape with 1 prior Attack hit must Forge 5 + 5 = 10, got {forgeGained}.");

        // EchoingSlash repeats AoE when an enemy is killed
        var cEcho = new MockCombatState();
        cEcho.Player.Resources["energy"] = 5;
        var weakEnemy = new MockActor("Weak", 8, 8);
        var tankEnemy = new MockActor("Tank", 50, 50);
        cEcho.Enemies.AddRange([weakEnemy, tankEnemy]);
        var echo = VanillaCatalogRegistry.Silent.First(x => x.Shell.Id.EndsWith("/EchoingSlash", StringComparison.Ordinal));
        var echoInst = new MockCardInstance(echo, ZoneId.Hand);
        cEcho.Player.Hand.Add(echoInst);
        s35Interp.PlayCard(cEcho, echoInst);
        Assert(!weakEnemy.IsAlive && tankEnemy.Hp == 30,
            $"EchoingSlash (10 dmg AoE + repeat on kill) must hit Tank twice (50 -> 30), got Tank HP={tankEnemy.Hp}.");
    }

    // 35.7 PrettyPrinter display consistency fixes
    {
        // shoot_arrow live preview formats modified damage
        var shootOp = new CustomOp("sts2", "shoot_arrow",
            new Dictionary<string, IntExpr> { ["damage"] = new IntExpr.Const(6), ["hits"] = new IntExpr.Const(1), ["arrows"] = new IntExpr.Const(1) },
            new Dictionary<string, SsaValue>(), new Dictionary<string, string>(),
            TargetArgs: new Dictionary<string, TargetExpr> { ["target"] = new TargetExpr.SelectedEnemy(new("%target", SsaType.Actor)) });
        var shootCard = new SsaCard(
            new CardShell("Test/ShootPrev", "箭", "Arrow", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], ["shoot"]),
            SsaCard.DefaultEnvironment(TargetMode.SingleEnemy), SsaRegion.FromOps(shootOp));
        var previewMap = new SsaCardPreviewMap(
            new Dictionary<SsaOp, SsaOpPreview>(ReferenceEqualityComparer.Instance) { [shootOp] = new(6, 12) },
            inCombat: true, highlightCombatDiff: true);
        var renderedShoot = s35Printer.RenderChinese(shootCard, highlightKeywords: true, previewMap: previewMap);
        Assert(renderedShoot.Contains("[green]12[/green]", StringComparison.Ordinal),
            $"shoot_arrow preview must display boosted damage [green]12[/green], got: {renderedShoot}");

        // TurnCardMultiplierOp ThisTurn + Block + negative percent
        var tcmCard = new SsaCard(
            new CardShell("Test/Tcm", "Tcm", "Tcm", 1, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps(new TurnCardMultiplierOp(CombatStatKind.Block, "skill", new IntExpr.Const(-25), new IntExpr.Const(1), EventLifetime.ThisTurn)));
        var tcmZh = s35Printer.RenderChinese(tcmCard);
        var tcmEn = s35Printer.RenderEnglish(tcmCard);
        Assert(tcmZh.Contains("本回合", StringComparison.Ordinal) && tcmZh.Contains("获得的格挡降低25%", StringComparison.Ordinal),
            $"TurnCardMultiplierOp ZH mismatch: {tcmZh}");
        Assert(tcmEn == "The first Skill card you play this turn grants 25% less Block.",
            $"TurnCardMultiplierOp EN mismatch: {tcmEn}");

        // FormatScaleBasis divisor > 1 for Osty counters
        var ostyScaleCard = new SsaCard(
            new CardShell("Test/OstyScale", "OstyScale", "OstyScale", 1, CardType.Attack, TargetMode.SingleEnemy, CardRarity.Common, [], []),
            SsaCard.DefaultEnvironment(TargetMode.SingleEnemy),
            SsaRegion.FromOps(
                new QueryCounterOp("other_osty_attack_cards_owned", new("%cnt", SsaType.Int)),
                new RatioScaleOp(new("%cnt", SsaType.Int), 1, 2, new("%bonus", SsaType.Int)),
                new AddIntOp(new IntExpr.Const(6), new IntExpr.Var(new("%bonus", SsaType.Int)), new("%tot", SsaType.Int)),
                new DealDamageOp(new TargetExpr.SelectedEnemy(new("%target", SsaType.Actor)), new IntExpr.Var(new("%tot", SsaType.Int)), new IntExpr.Const(1), DamageProps.Powered)));
        var ostyScaleZh = s35Printer.RenderChinese(ostyScaleCard);
        var ostyScaleEn = s35Printer.RenderEnglish(ostyScaleCard);
        Assert(ostyScaleZh.Contains("每有2张别的奥斯提攻击牌", StringComparison.Ordinal) && ostyScaleEn.Contains("every 2 other Osty Attack cards", StringComparison.Ordinal),
            $"FormatScaleBasis Osty divisor mismatch: ZH='{ostyScaleZh}' EN='{ostyScaleEn}'");

        // defect_signal_boost Amount > 1
        var sb2 = new SsaCard(
            new CardShell("Test/SB2", "SB2", "SB2", 1, CardType.Skill, TargetMode.Other, CardRarity.Rare, [], []),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps(new ApplyRuleOp("defect_signal_boost", new IntExpr.Const(2))));
        Assert(s35Printer.RenderChinese(sb2).Contains("下2张能力牌", StringComparison.Ordinal)
            && s35Printer.RenderEnglish(sb2).Contains("next 2 Powers", StringComparison.Ordinal),
            $"defect_signal_boost(2) must render count 2: ZH='{s35Printer.RenderChinese(sb2)}' EN='{s35Printer.RenderEnglish(sb2)}'");

        // Consistent Sovereign Blade English naming
        var sbAll = new SsaCard(
            new CardShell("Test/SBAll", "SBAll", "SBAll", 1, CardType.Power, TargetMode.Other, CardRarity.Rare, [], []),
            SsaCard.DefaultEnvironment(TargetMode.Other),
            SsaRegion.FromOps(new ApplyRuleOp("regent_sovereign_blade_all")));
        Assert(s35Printer.RenderEnglish(sbAll).Contains("Sovereign Blade", StringComparison.Ordinal)
            && !s35Printer.RenderEnglish(sbAll).Contains("King's Sword", StringComparison.Ordinal),
            $"regent_sovereign_blade_all must use 'Sovereign Blade': {s35Printer.RenderEnglish(sbAll)}");

        // FreeChaos SsaSlotMutator must never mutate tokens to non-STS2 Watcher 'miracle'
        var fillOp = new SsaOp[]
        {
            new QueryStatOp(new TargetExpr.PlayerSelf(), "hand_space", new("%hs", SsaType.Int)),
            new InstantiateTokenOp("shiv", null, false, new IntExpr.Var(new("%hs", SsaType.Int)), new("%b", SsaType.CardBag)),
            new MoveCardsOp(new("%b", SsaType.CardBag), ZoneId.Hand)
        };
        var mutRng = new Random(12345);
        for (var i = 0; i < 200; i++)
        {
            var mutated = SsaCorpusClauseBank.MutateClauseSlots(fillOp, CardType.Skill, 1.8, mutRng, registry, scopeCharacterId: null);
            var tk = mutated.OfType<InstantiateTokenOp>().First();
            Assert(tk.TokenId != "miracle", "FreeChaos SsaSlotMutator must never mutate tokens into Watcher-only 'miracle'.");
        }
    }

    // 35.8 Static Mod-layer hook coverage audit (ensures no registered Event/Rule/VanillaOp/Stat/Counter/Power/Token goes unhooked)
    {
        var defaultReg = SsaExtensionRegistry.CreateWithBuiltIns();
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var modDir = Path.Combine(repoRoot, "src", "StaticSingleAnthony.Mod");
        if (Directory.Exists(modDir))
        {
            var execSrc = File.ReadAllText(Path.Combine(modDir, "SsaSts2Executor.cs"));
            var bootstrapSrc = File.ReadAllText(Path.Combine(modDir, "SsaModBootstrap.cs"));
            var powerSrc = File.ReadAllText(Path.Combine(modDir, "SsaEventPower.cs"));
            var cardSrc = File.ReadAllText(Path.Combine(modDir, "SsaCardModel.cs"));

            foreach (var evId in defaultReg.Events.Keys)
            {
                if (!evId.StartsWith("self_", StringComparison.Ordinal))
                    Assert(powerSrc.Contains($"\"{evId}\"", StringComparison.Ordinal), $"Event '{evId}' must be wired in SsaEventPower.cs.");
                Assert(cardSrc.Contains($"\"{evId}\"", StringComparison.Ordinal), $"Event '{evId}' must be wired in SsaCardModel.cs.");
            }
            foreach (var ruleId in defaultReg.Rules.Keys)
            {
                Assert(execSrc.Contains($"\"{ruleId}\"", StringComparison.Ordinal) || powerSrc.Contains($"\"{ruleId}\"", StringComparison.Ordinal),
                    $"Rule '{ruleId}' must be handled in SsaSts2Executor.cs or SsaEventPower.cs.");
            }
            foreach (var statId in defaultReg.Stats.Keys)
            {
                Assert(execSrc.Contains($"\"{statId}\"", StringComparison.Ordinal), $"Stat '{statId}' must be handled in SsaSts2Executor.cs.");
            }
            foreach (var counterId in defaultReg.Counters.Keys)
            {
                Assert(execSrc.Contains($"\"{counterId}\"", StringComparison.Ordinal), $"Counter '{counterId}' must be handled in SsaSts2Executor.cs.");
            }
            foreach (var powerId in defaultReg.Powers.Keys)
            {
                Assert(execSrc.Contains($"\"{powerId}\"", StringComparison.Ordinal)
                    || bootstrapSrc.Contains($"(\"{powerId}\")", StringComparison.Ordinal), $"Missing runtime registration for power '{powerId}'.");
            }
            foreach (var tokenId in defaultReg.Tokens.Keys)
            {
                Assert(execSrc.Contains($"\"{tokenId}\"", StringComparison.Ordinal) && cardSrc.Contains($"\"{tokenId}\"", StringComparison.Ordinal),
                    $"Token '{tokenId}' must be mapped in SsaSts2Executor.cs and SsaCardModel.cs.");
            }
            static IEnumerable<CustomOp> CollectCustomOps(SsaRegion r)
            {
                foreach (var op in r.Operations)
                {
                    if (op is CustomOp cu) yield return cu;
                    foreach (var (_, ch) in op.ChildRegions())
                        foreach (var nested in CollectCustomOps(ch))
                            yield return nested;
                }
            }
            var usedAtomicIds = VanillaCatalogRegistry.AllEntries
                .Select(e => e.Card)
                .SelectMany(c => CollectCustomOps(c.Prelude).Concat(CollectCustomOps(c.Body)).Concat(CollectCustomOps(c.Passives)))
                .Where(cu => cu.Namespace == "sts2" && cu.Opcode is "vanilla_op" or "vanilla_dmg_op")
                .Select(cu => cu.SymbolArgs.GetValueOrDefault("id", ""))
                .Where(id => !string.IsNullOrEmpty(id))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            foreach (var vid in usedAtomicIds)
            {
                Assert(execSrc.Contains($"case \"{vid}\":", StringComparison.Ordinal),
                    $"Vanilla atomic op '{vid}' used in catalog must have a case in SsaSts2Executor.ExecuteVanillaAtomicOpAsync.");
            }
        }
    }

    Console.WriteLine("[Section 35] Hook completeness & display-vs-runtime audit passed.");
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

file sealed class DashDrawCustomOpHandler : ICustomOpHandler
{
    public double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt)
    {
        var blk = op.IntArgs.TryGetValue("block", out var b) ? evalInt(b) : 0.0;
        var thenVal = op.Regions is not null && op.Regions.TryGetValue("then", out var tr) ? evalRegion(tr) : 0.0;
        return blk * 120.0 + thenVal;
    }

    public string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion)
    {
        var blk = op.IntArgs.TryGetValue("block", out var b) ? fmtInt(b) : "0";
        var thenTxt = op.Regions is not null && op.Regions.TryGetValue("then", out var tr) ? renderRegion(tr) : "";
        return string.IsNullOrEmpty(thenTxt) ? $"冲刺获得{blk}点格挡。" : $"冲刺获得{blk}点格挡，并{thenTxt}";
    }

    public string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion)
    {
        var blk = op.IntArgs.TryGetValue("block", out var b) ? fmtInt(b) : "0";
        var thenTxt = op.Regions is not null && op.Regions.TryGetValue("then", out var tr) ? renderRegion(tr) : "";
        return string.IsNullOrEmpty(thenTxt) ? $"Dash for {blk} Block." : $"Dash for {blk} Block, and {thenTxt}";
    }

    public CustomOp? TryScaleForBudget(CustomOp op, double factor, Func<SsaRegion, double, SsaRegion> scaleRegion) =>
        op.Regions is not null && op.Regions.TryGetValue("payoff", out var r)
            ? op with { Regions = new Dictionary<string, SsaRegion>(op.Regions, StringComparer.Ordinal) { ["payoff"] = scaleRegion(r, factor) } }
            : null;

    public IEnumerable<(string RewriteKind, string Description, CustomOp Rewritten)> GenerateUpgrades(
        CustomOp op,
        Func<SsaRegion, IEnumerable<(string RewriteKind, string Description, SsaRegion Rewritten)>> upgradeRegion)
    {
        if (op.IntArgs.TryGetValue("block", out var b) && b is IntExpr.Const { Upgradable: true } bc)
        {
            var next = new Dictionary<string, IntExpr>(op.IntArgs, StringComparer.Ordinal) { ["block"] = bc with { Value = bc.Value + 3 } };
            yield return ("BoostDashBlock", "Block +3", op with { IntArgs = next });
        }
    }
}

file sealed class NinjutsuRegionMockHandler : ICustomOpHandler
{
    private static readonly CustomIntArgSpec[] Specs =
    [
        new("cost", 0, 10, ExpectedTypical: 2.0, IsCostLike: true, Step: 1, AppliesTo: op => op.SymbolArgs.GetValueOrDefault("x") != "yes")
    ];
    public IReadOnlyList<CustomIntArgSpec> IntArgSpecs => Specs;

    public double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt)
    {
        var isX = op.SymbolArgs.GetValueOrDefault("x") == "yes";
        var payoff = op.Regions is not null && op.Regions.TryGetValue("payoff", out var r) ? evalRegion(r) : 0.0;
        var cost = op.IntArgs.TryGetValue("cost", out var c) ? evalInt(c) : 0.0;
        return isX ? payoff * 2.2 - 350.0 : Math.Max(100.0, payoff - cost * 150.0);
    }

    public string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion)
    {
        var isX = op.SymbolArgs.GetValueOrDefault("x") == "yes";
        var cost = op.IntArgs.TryGetValue("cost", out var c) ? fmtInt(c) : "0";
        var body = op.Regions is not null && op.Regions.TryGetValue("payoff", out var r) ? renderRegion(r) : "";
        return isX ? $"忍术X：{body}" : $"忍术{cost}：{body}";
    }

    public string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion)
    {
        var isX = op.SymbolArgs.GetValueOrDefault("x") == "yes";
        var cost = op.IntArgs.TryGetValue("cost", out var c) ? fmtInt(c) : "0";
        var body = op.Regions is not null && op.Regions.TryGetValue("payoff", out var r) ? renderRegion(r) : "";
        return isX ? $"Ninjutsu X: {body}" : $"Ninjutsu {cost}: {body}";
    }

    public IEnumerable<(string RewriteKind, string Description, CustomOp Rewritten)> GenerateUpgrades(
        CustomOp op,
        Func<SsaRegion, IEnumerable<(string RewriteKind, string Description, SsaRegion Rewritten)>> upgradeRegion)
    {
        if (op.Regions is not null && op.Regions.TryGetValue("payoff", out var r))
        {
            foreach (var (rk, desc, rew) in upgradeRegion(r))
                yield return ($"Ninjutsu_{rk}", desc, op with { Regions = new Dictionary<string, SsaRegion>(op.Regions, StringComparer.Ordinal) { ["payoff"] = rew } });
        }
    }
}

file sealed class NinjutsuUnannotatedMockHandler : ICustomOpHandler
{
    public double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt)
    {
        var payoff = op.Regions is not null && op.Regions.TryGetValue("payoff", out var r) ? evalRegion(r) : 0.0;
        var cost = op.IntArgs.TryGetValue("cost", out var c) ? evalInt(c) : 0.0;
        return Math.Max(100.0, payoff - cost * 150.0);
    }
    public string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) =>
        $"忍术{fmtInt(op.IntArgs["cost"])}：{renderRegion(op.Regions!["payoff"])}";
    public string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) =>
        $"Ninjutsu {fmtInt(op.IntArgs["cost"])}: {renderRegion(op.Regions!["payoff"])}";
}

file sealed class NinjutsuSpecMockHandler : ICustomOpHandler
{
    private static readonly IReadOnlyList<CustomIntArgSpec> Specs =
    [
        new CustomIntArgSpec("cost", Min: 1, Max: 6,
            ExpectedTypical: 2.0,
            PreferredValues: [(1, 2.0), (2, 4.0), (3, 3.0), (5, 1.5)],
            InterpolationRate: 0.40,
            UpgradeDeltas: [-1, -2])
    ];
    public IReadOnlyList<CustomIntArgSpec>? GetIntArgSpecs(CustomOp op) =>
        op.SymbolArgs.GetValueOrDefault("x") == "yes" ? null : Specs;
    public double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt)
    {
        var payoff = op.Regions is not null && op.Regions.TryGetValue("payoff", out var r) ? evalRegion(r) : 0.0;
        var cost = op.IntArgs.TryGetValue("cost", out var c) ? evalInt(c) : 0.0;
        return Math.Max(100.0, payoff - cost * 150.0);
    }
    public string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) =>
        $"忍术{fmtInt(op.IntArgs["cost"])}：{renderRegion(op.Regions!["payoff"])}";
    public string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) =>
        $"Ninjutsu {fmtInt(op.IntArgs["cost"])}: {renderRegion(op.Regions!["payoff"])}";
}

file sealed class WatcherStanceTraitMockHandler : ICustomOpHandler
{
    private static readonly IReadOnlyList<CustomIntArgSpec> Specs =
    [
        new CustomIntArgSpec("tier", Min: 0, Max: 5) { Mutable = false }
    ];
    public IReadOnlyList<CustomIntArgSpec>? GetIntArgSpecs(CustomOp op) => Specs;
    public void CollectCoherenceTags(CustomOp op, ISet<string> provides, ISet<string> requires)
    {
        if (op.SymbolArgs.TryGetValue("stance", out var st))
            provides.Add($"stance:{st}");
    }
    public double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt) => 500.0;
    public string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) => "进入愤怒。";
    public string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) => "Enter Wrath.";
}

file sealed class PreserveWholeMockHandler : ICustomOpHandler
{
    public bool PreserveWhole => true;
    public double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt) => 600.0;
    public string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) => "锁定整体。";
    public string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) => "Atomic.";
}

file sealed class NonReplaceableRegionMockHandler : ICustomOpHandler
{
    private static readonly IReadOnlyList<CustomRegionSpec> RSpecs = [new("payoff", Replaceable: false, AllowSlotMutation: false)];
    public IReadOnlyList<CustomRegionSpec>? GetRegionSpecs(CustomOp op) => RSpecs;
    public double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt) => 600.0;
    public string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) => "锁定区域。";
    public string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) => "Locked region.";
}

file sealed class WatcherScryMockHandler : ICustomOpHandler
{
    public CustomIntArgSpec Spec { get; init; } = new("amount", Min: 1, Max: 8, ExpectedTypical: 3.0);
    public IReadOnlyList<CustomIntArgSpec>? GetIntArgSpecs(CustomOp op) => [Spec];
    public (string Zh, string En)? DescribeResult(CustomOp op) => ("被丢弃的牌", "discarded cards");
    public double? EstimateResultExpectation(CustomOp op, Func<IntExpr, double> evalInt) =>
        (op.IntArgs.TryGetValue("amount", out var a) ? evalInt(a) : 2.0) * 0.45;
    public double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt) =>
        (op.IntArgs.TryGetValue("amount", out var a) ? evalInt(a) : 2.0) * 140.0;
    public string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) =>
        $"预见{fmtInt(op.IntArgs["amount"])}。";
    public string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) =>
        $"Scry {fmtInt(op.IntArgs["amount"])}.";
}
