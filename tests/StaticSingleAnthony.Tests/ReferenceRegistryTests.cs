using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using StaticSingleAnthony.Runtime;

internal static class ReferenceRegistryTests
{
    internal static bool GeneratesConditionalCostCard()
    {
        var registry = SsaExtensionRegistry.CreateWithBuiltIns();
        registry.RegisterSynthesisCandidateFilter("test:conditional-cost", context =>
            context.Candidate.Passives.Operations.OfType<ConditionalCostModOp>().Any());
        var frequency = new CharacterFrequencyConfig { FreedomMode = SynthesisFreedomMode.FreeChaos };
        var synth = new SsaSynthesizer(registry, new SsaCostModel(registry), seed: 20261211, frequency: frequency);
        var entry = synth.GeneratePool(new ShellSpec[] { new(CardRarity.Uncommon, CardType.Skill, 2) }).Entries.Single();
        return new[] { entry.BaseCard, entry.UpgradedCard }.All(card =>
            SsaValidator.Validate(card).IsValid && card.Passives.Operations.OfType<ConditionalCostModOp>().Any());
    }

    internal static void Run(Action<bool, string> assert)
    {
        var registry = SsaExtensionRegistry.CreateWithBuiltIns();
        var source = VanillaCatalogRegistry.Ironclad.First(card => card.Shell.Id == "Ironclad/Bash");
        TestPowerSlotMutation(registry, source, assert);
        var reference = source with { Shell = source.Shell with { Id = "Adapter/Primer" } };
        var input = new List<SsaCard> { reference, reference };
        registry.RegisterReferenceCatalog("adapter", input);
        input.Clear();
        assert(registry.TryGetReferenceCatalog("ADAPTER", out var local) && local.Count == 1,
            "Registration must snapshot the input and deduplicate reference IDs.");

        var profile = new CharacterPoolProfile("adapter", [new(CardRarity.Common, 1, 0, 0)]);
        var report = new SsaSynthesizer(registry, new SsaCostModel(registry), seed: 123)
            .GenerateCharacterPool(profile);
        assert(report.Entries.Single().Trace?.SourceCardIds.Contains(reference.Shell.Id) == true,
            "Generating from a profile must use its registered reference cards without a constructor character ID.");
        var before = registry.AllReferenceCards;
        registry.RegisterReferenceCatalog("Adapter", [source]);
        assert(before.Contains(reference) && !registry.AllReferenceCards.Contains(reference) &&
            registry.AllReferenceCards.Count(card => card.Shell.Id == source.Shell.Id) == 1,
            "Replacing a catalog must refresh the shared corpus without duplicating cards or changing earlier snapshots.");

        var privateEvent = new EventDescriptor("adapter_event", "", "", [], 1, 1, AllowedCharacters: ["adapter"]);
        registry.RegisterEvent(privateEvent);
        var eventCard = reference with { Body = SsaRegion.FromOps(new OnEventOp(
            privateEvent.Id, EventLifetime.Combat, SsaRegion.FromOps(new DrawCardsOp(new IntExpr.Const(1))))) };
        var ownBank = SsaCorpusClauseBank.BuildFrom([eventCard], registry, strictCharacterId: "adapter");
        var foreignBank = SsaCorpusClauseBank.BuildFrom([eventCard], registry, strictCharacterId: "other");
        assert(ownBank.EventContainers.Count == 1 && foreignBank.EventContainers.Count == 0 &&
            foreignBank.BodyClauses.Count == 0, "Both event clauses and reusable wrappers must honor the registered owners.");

        var starProfile = new CharacterPoolProfile("adapter", [new(CardRarity.Rare, 50, 50, 0)]);
        var ordinary = starProfile.BuildDetailedShellPlan(42);
        var withStars = (starProfile with { UsesStarCosts = true }).BuildDetailedShellPlan(42);
        assert(ordinary.All(spec => spec.StarCost <= 0 && !spec.HasStarCostX) &&
            withStars.Any(spec => spec.StarCost > 0 || spec.HasStarCostX),
            "Character profiles must control regular Star costs independently of the character ID.");

        var orbRegistry = new SsaExtensionRegistry();
        orbRegistry.RegisterOrb(new("custom", "", "", 0) { InRandomOrbPool = true });
        orbRegistry.RegisterOrb(new("special", "", "", 0));
        var channel = new SsaCard(
            new CardShell("Adapter/Orb", "", "", 0, CardType.Skill, TargetMode.Other, CardRarity.Common, [], []),
            SsaCard.DefaultEnvironment(TargetMode.Other), SsaRegion.FromOps(new ChannelOrbOp("random", new IntExpr.Const(2))));
        var state = new MockCombatState();
        var card = new MockCardInstance(channel);
        state.Player.Hand.Add(card);
        new SsaInterpreter(orbRegistry).PlayCard(state, card);
        assert(state.Player.Orbs.SequenceEqual(["custom", "custom"]),
            "Random channel in the simulator must use the registered random orb pool.");

        var power = new PowerDescriptor("adapter_charge", "", "", 1) { IsPersistent = false };
        var rule = new RuleDescriptor("adapter_rule", "", "", 1) { IsPersistent = false };
        registry.RegisterPower(power);
        registry.RegisterRule(rule);
        var effects = SsaRegion.FromOps(new ModifyPowerOp(new TargetExpr.PlayerSelf(), power.Id, new IntExpr.Const(1)),
            new ApplyRuleOp(rule.Id));
        var costs = new SsaCostModel(registry);
        bool PersistentEffects(bool expected) =>
            effects.Operations.All(op => costs.IsPersistentCombatOp(op) == expected && costs.ClassifyOpOrder(op) == (expected ? 2 : 1))
            && SsaCorpusClauseBank.SplitClosedClauses(effects, false, CardType.Skill, registry).All(c => c.IsPersistentPower == expected);
        assert(PersistentEffects(false), "Temporary extension effects must stay temporary in pricing and clause extraction.");
        registry.RegisterPower(power with { IsPersistent = true });
        registry.RegisterRule(rule with { IsPersistent = true });
        assert(PersistentEffects(true), "Replacing either descriptor must update its persistence classification.");

        var gateValue = new SsaValue("%value", SsaType.Int);
        var gate = new SsaValue("%enabled", SsaType.Bool);
        var query = new QueryStatOp(new TargetExpr.BoundCard(new("%self", SsaType.CardRef)), "adapter_gate", gateValue);
        var compare = new CompareIntOp(new IntExpr.Var(gateValue), CompareOp.GreaterThan, new IntExpr.Const(0), gate);
        var guarded = new MockCardInstance(channel with
        {
            Shell = channel.Shell with { Cost = 2 },
            Prelude = SsaRegion.FromOps(query, compare, new RequireGateOp(gate)),
            Passives = SsaRegion.FromOps(query, compare, new ConditionalCostModOp(gate, new IntExpr.Const(-1)))
        });
        var interpreter = new SsaInterpreter(registry);
        state.StatQueries["adapter_gate"] = (_, _, target) => ReferenceEquals(guarded, target) ? 1 : 0;
        assert(interpreter.CanPlay(state, guarded) && interpreter.GetDynamicEnergyCost(state, guarded) == 1,
            "Bound-card stat callbacks must apply to playability and conditional costs.");
        state.StatQueries["adapter_gate"] = (_, _, _) => 0;
        assert(!interpreter.CanPlay(state, guarded) && interpreter.GetDynamicEnergyCost(state, guarded) == 2,
            "Both read-only stat paths must see the current registered callback.");

        var shell = new CardShell("Adapter/Unplayable", "", "", -1, CardType.Skill, TargetMode.None,
            CardRarity.Common, [CardKeyword.Unplayable], []);
        var unplayable = new SsaCard(shell, SsaCard.DefaultEnvironment(shell.Target), SsaRegion.FromOps());
        assert(!SsaPrelude.HasEnergyCostX(unplayable.Prelude) && !SsaPrelude.TryMatchFixedEnergyCost(unplayable.Prelude, out _)
            && SsaPrelude.GetDisplayEnergyCost(unplayable) == -1, "An unplayable card with no Energy cost must display -1 without a payment.");
    }

    private static void TestPowerSlotMutation(SsaExtensionRegistry builtIns, SsaCard reference, Action<bool, string> assert)
    {
        assert(builtIns.Powers.Values.Where(p => !p.AllowAsSlotMutationSource).Select(p => p.Id).ToHashSet()
                .SetEquals(["impaled", "strength_loss_this_turn"])
            && builtIns.Powers.Values.Where(p => !p.AllowAsSlotMutationTarget).Select(p => p.Id).ToHashSet()
                .SetEquals(["impaled", "strength_loss_this_turn", "strength_this_turn", "strength_gain"]),
            "Built-in power mutation sources and replacements must keep their existing membership.");

        var registry = new SsaExtensionRegistry();
        registry.RegisterPower(new("locked", "", "", 1) { AllowAsSlotMutationSource = false, AllowAsSlotMutationTarget = false });
        registry.RegisterPower(new("source_only", "", "", 1) { AllowAsSlotMutationTarget = false });
        registry.RegisterPower(new("target_only", "", "", 1) { AllowAsSlotMutationSource = false });
        registry.RegisterPower(new("ordinary", "", "", 1));
        ModifyPowerOp Grant(string id) => new(new TargetExpr.PlayerSelf(), id, new IntExpr.Const(1));
        var region = SsaRegion.FromOps(registry.Powers.Keys.Select(Grant).ToArray());
        var bank = SsaCorpusClauseBank.BuildFrom([reference with { Body = region }], registry);
        HashSet<string> Replacements(string id) => Enumerable.Range(0, 64).Select(seed =>
            ((ModifyPowerOp)SsaCorpusClauseBank.MutateClauseSlots([Grant(id)], CardType.Skill, 2, new Random(seed), registry,
                sampleBank: bank).Single()).PowerId).ToHashSet();
        assert(Replacements("source_only").SetEquals(["source_only", "ordinary", "target_only"])
            && Replacements("ordinary").SetEquals(["ordinary", "target_only"])
            && Replacements("target_only").SetEquals(["target_only"])
            && Replacements("locked").SetEquals(["locked"]),
            "Power slot mutation must honor independent source and replacement permissions on third-party descriptors.");
    }
}
