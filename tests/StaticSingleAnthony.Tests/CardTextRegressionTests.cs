using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;

internal static class CardTextRegressionTests
{
    public static void Run(Action<bool, string> assert)
    {
        var registry = SsaExtensionRegistry.CreateWithBuiltIns();
        var printer = new SsaPrettyPrinter(registry);
        var shell = new CardShell("test/text", "文本", "Text", 1, CardType.Skill, TargetMode.SingleEnemy, CardRarity.Common, [], []);
        var environment = SsaCard.DefaultEnvironment(shell.Target);
        var enemy = new TargetExpr.SelectedEnemy(new("%target", SsaType.Actor));
        var owner = new TargetExpr.PlayerSelf();
        var amount = new SsaValue("%amount", SsaType.Int);
        var condition = new SsaValue("%condition", SsaType.Bool);
        var pile = new SsaValue("%pile", SsaType.CardBag);

        SsaCard Body(params SsaOp[] ops) => new(shell, environment, SsaRegion.FromOps(ops));

        var lute = VanillaCatalogRegistry.Fool.Single(card => card.Shell.Id == "Fool/LostLute");
        assert(printer.RenderChinese(lute).StartsWith("每当你获得旋律时", StringComparison.Ordinal),
            "Lost Lute must trigger on gaining a Melody.");

        foreach (var upgraded in new[] { false, true })
        {
            var dodge = SilentCatalog.BuildAll(upgraded).Single(card => card.Shell.Id == "Silent/DodgeAndRoll");
            var block = upgraded ? 6 : 4;
            var preview = new SsaCardPreviewMap(new Dictionary<SsaOp, SsaOpPreview>
            {
                [dodge.Body.Operations.OfType<GainBlockOp>().Single()] = new(block, block + 3)
            }, inCombat: true, highlightCombatDiff: true);
            var previewNumber = $"[green]{block + 3}[/green]";
            assert(printer.RenderEnglish(dodge).EndsWith($"Next turn, gain {block} Block.", StringComparison.Ordinal)
                && printer.RenderChinese(dodge).EndsWith($"下回合获得{block}点格挡。", StringComparison.Ordinal)
                && printer.RenderEnglish(dodge, previewMap: preview).EndsWith($"Next turn, gain {previewNumber} Block.", StringComparison.Ordinal)
                && printer.RenderChinese(dodge, previewMap: preview).EndsWith($"下回合获得{previewNumber}点格挡。", StringComparison.Ordinal),
                "Dodge and Roll should repeat the same Block amount in both languages, including combat and upgrade previews.");
        }

        var vulnerable = Body(
            new QueryPowerOp(enemy, "vulnerable", amount),
            new CompareIntOp(new IntExpr.Var(amount), CompareOp.GreaterThan, new IntExpr.Const(0), condition),
            new IfOp(condition, SsaRegion.FromOps(new DrawCardsOp(new IntExpr.Const(1)))));
        assert(printer.RenderChinese(vulnerable) == "如果目标有易伤，则抽1张牌。"
            && printer.RenderEnglish(vulnerable) == "If the target has Vulnerable, draw 1 card.",
            "A positive power check should read as a condition on the target.");

        var conditionalEnergy = vulnerable with
        {
            Body = SsaRegion.FromOps(vulnerable.Body.Operations[0], vulnerable.Body.Operations[1],
                new IfOp(condition, SsaRegion.FromOps(new GainResourceOp("energy", new IntExpr.Const(2)))))
        };
        assert(SsaCardDescriptionFormatter.FormatForSts2(conditionalEnergy, printer, registry, false)
                .EndsWith(", gain {energyPrefix:energyIcons(2)}.", StringComparison.Ordinal),
            "Energy gains within an English condition should retain lowercase wording and use energy icons.");

        var outer = new SsaValue("%outer", SsaType.Bool);
        var guarded = Body() with
        {
            Prelude = SsaPrelude.WithExtraGuard(shell,
                new HasOrbOp(owner, "frost", outer),
                new IfOp(outer, SsaRegion.FromOps(
                    new FilterZoneOp(ZoneId.Exhaust, "any", pile),
                    new CountBagOp(pile, amount),
                    new CompareIntOp(new IntExpr.Var(amount), CompareOp.Equal, new IntExpr.Const(0), condition),
                    new RequireGateOp(condition))))
        };
        var guard = SsaCardDescriptionFormatter.FormatForSts2(guarded, printer, registry, chinese: true);
        assert(guard.Contains("[gold]消耗牌堆[/gold]为空", StringComparison.Ordinal)
            && guard.Contains("如果", StringComparison.Ordinal) && !guard.Contains("能量", StringComparison.Ordinal),
            "Nested card guards and full pile names should survive STS2 formatting with frame costs suppressed.");

        registry.RegisterCounter(new("test_beats", "节拍数", "beat count", 2)
        {
            PositiveCondition = ("你已有节拍", "you have a beat"),
            Scaling = new("每累计{0}拍", "for each beat", "for every {0} beats")
        });
        var scaled = new SsaValue("%scaled", SsaType.Int);
        var ext = Body(
            new QueryCounterOp("test_beats", amount),
            new CompareIntOp(new IntExpr.Var(amount), CompareOp.GreaterOrEqual, new IntExpr.Const(1), condition),
            new IfOp(condition, SsaRegion.FromOps(new DrawCardsOp(new IntExpr.Const(1)))),
            new RatioScaleOp(amount, 1, 2, scaled),
            new GainBlockOp(owner, new IntExpr.Var(scaled), DamageProps.Powered));
        assert(printer.RenderChinese(ext).Contains("如果你已有节拍", StringComparison.Ordinal)
            && printer.RenderEnglish(ext).Contains("for every 2 beats", StringComparison.Ordinal),
            "Registered comparison and per-group phrases should work for external numeric queries.");

        var discount = new SsaValue("%discount", SsaType.Int);
        var cheaper = Body(
            new QueryCounterOp("test_beats", amount),
            new RatioScaleOp(amount, 2, 1, scaled),
            new SubIntOp(new IntExpr.Const(0), new IntExpr.Var(scaled), discount),
            new CompareIntOp(new IntExpr.Var(amount), CompareOp.GreaterThan, new IntExpr.Const(0), condition),
            new ConditionalCostModOp(condition, new IntExpr.Var(discount)));
        assert(printer.RenderChinese(cheaper) == "每累计1拍，此牌耗能减少2。"
            && printer.RenderEnglish(cheaper) == "Costs 2 less for each beat.",
            "A scaled discount should identify its per-unit cost, without exposing the subtraction.");

        var moved = new SsaValue("%moved", SsaType.CardRef);
        var moveUpgrade = Body(
            new SampleZoneOp(ZoneId.Discard, new IntExpr.Const(1), "attack", pile),
            new ForEachOp(pile, SsaRegion.WithParams([moved],
                new MoveCardsOp(moved, ZoneId.Hand, ZoneId.Discard), new UpgradeCardsOp(moved))));
        assert(printer.RenderEnglish(moveUpgrade) == "Put 1 random Attack card in your Discard Pile into your Hand and upgrade it.",
            "A single-card loop should name the card once and preserve the action order.");

        var echo = Body(new ModifyPowerOp(new TargetExpr.AllOtherEnemies(new("%target", SsaType.Actor)), "weak", new IntExpr.Const(2)));
        assert(printer.RenderChinese(echo) == "给予所有其他敌人2层虚弱。", "Power applications should identify all other enemies.");

        var plus = new SsaValue("%plus", SsaType.Int);
        var x = Body(new AddIntOp(new IntExpr.XParam("energy"), new IntExpr.Const(1), plus), new DrawCardsOp(new IntExpr.Var(plus)));
        assert(printer.RenderChinese(x) == "抽X+1张牌。", "X offsets should read inline.");
        var plainX = Body(new DrawCardsOp(new IntExpr.XParam("energy")));
        var up = SsaCardDescriptionFormatter.FormatForSts2(x, printer, registry, true, baseCardForUpgradeDiff: plainX, highlightChanges: true);
        assert(up == "抽X[green]+1[/green]张牌。", "The upgrade preview should highlight just the X-cost offset.");

        var five = Body(new SelectCardsOp(ZoneId.Hand, SelectionMode.UpTo, new IntExpr.Const(5), "cost_at_least_2", pile),
            new DiscardCardsOp(pile));
        assert(printer.RenderEnglish(five).Contains("5 cards that cost 2 or more", StringComparison.Ordinal),
            "A predicate with an English relative clause should follow the noun and agree with its count.");

        var custom = new CustomOp("ext", "select", new Dictionary<string, IntExpr>(),
            new Dictionary<string, SsaValue> { ["card"] = moved }, new Dictionary<string, string>(),
            Regions: new Dictionary<string, SsaRegion> { ["then"] = SsaRegion.FromOps(new YieldOp(moved)) },
            TargetArgs: new Dictionary<string, TargetExpr> { ["enemy"] = enemy });
        var ir = SsaIrFormatter.FormatCompact(Body(custom));
        assert(ir.Contains("card=%moved, enemy=%target", StringComparison.Ordinal)
            && ir.Contains("then:", StringComparison.Ordinal) && ir.Contains("Yield(%moved)", StringComparison.Ordinal),
            "The IR tooltip should show extension operands and nested region contents.");
    }
}
