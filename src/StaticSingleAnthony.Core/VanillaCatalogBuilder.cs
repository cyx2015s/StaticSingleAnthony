using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>
/// Shared builder helpers for lowering all vanilla STS2 character card catalogs cleanly into StaticSingleAnthony SSA IR.
/// </summary>
internal static class VanillaCatalogBuilder
{
    internal static readonly TargetExpr Player = new TargetExpr.PlayerSelf();
    internal static readonly TargetExpr RandomEnemy = new TargetExpr.RandomEnemy();
    internal static readonly TargetExpr AllEnemies = new TargetExpr.AllEnemies(new("%all_enemies", SsaType.EnemyGroup));
    internal static readonly SsaValue SelfCard = new("%self", SsaType.CardRef);

    internal static IntExpr C(int value, bool upgradable = true) => new IntExpr.Const(value, upgradable);
    internal static IntExpr V(SsaValue val) => new IntExpr.Var(val);
    internal static SsaValue Val(string name, SsaType type) => new(name, type);

    internal static SsaRegion CostLessPerCount(string counterId)
    {
        var count = Val("%discount_count", SsaType.Int);
        var hasDiscount = Val("%has_discount", SsaType.Bool);
        var delta = Val("%cost_delta", SsaType.Int);
        return SsaRegion.FromOps(new QueryCounterOp(counterId, count),
            new CompareIntOp(V(count), CompareOp.GreaterThan, C(0, false), hasDiscount),
            new SubIntOp(C(0, false), V(count), delta), new ConditionalCostModOp(hasDiscount, V(delta)));
    }

    internal static SsaCard MakeCard(
        string characterPrefix,
        string id,
        string zh,
        string en,
        int cost,
        CardType type,
        CardRarity rarity,
        TargetMode target,
        Func<TargetExpr, SsaRegion> buildBody,
        CardKeyword[]? keywords = null,
        string[]? customKeywords = null,
        int starCost = -1,
        bool hasCostX = false,
        bool hasStarCostX = false,
        SsaRegion? passives = null,
        SsaRegion? customPrelude = null)
    {
        var shell = new CardShell(
            $"{characterPrefix}/{id}",
            zh,
            en,
            cost,
            type,
            target,
            rarity,
            keywords ?? [],
            customKeywords ?? [],
            StarCost: starCost,
            HasStarCostX: hasStarCostX,
            HasEnergyCostX: hasCostX,
            PortraitSourceId: id) { Tags = VanillaCardTags.For(id) };
        var env = SsaCard.DefaultEnvironment(target, hasCostX, hasStarCostX);
        var tgtExpr = target == TargetMode.SingleEnemy
            ? (TargetExpr)new TargetExpr.SelectedEnemy(env.First(v => v.Name == "%target"))
            : RandomEnemy;
        var prelude = customPrelude ?? SsaPrelude.FromShell(shell);
        return new SsaCard(shell, env, prelude, passives ?? SsaRegion.FromOps(), buildBody(tgtExpr));
    }

    internal static SsaCard MakeAttack(
        string prefix, string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> buildBody, CardKeyword[]? keywords = null, string[]? customKeywords = null,
        int starCost = -1, bool hasCostX = false, bool hasStarCostX = false, SsaRegion? passives = null,
        SsaRegion? customPrelude = null) =>
        MakeCard(prefix, id, zh, en, cost, CardType.Attack, rarity, target, buildBody, keywords, customKeywords,
            starCost, hasCostX, hasStarCostX, passives, customPrelude);

    internal static SsaCard MakeSkill(
        string prefix, string id, string zh, string en, int cost, CardRarity rarity, TargetMode target,
        Func<TargetExpr, SsaRegion> buildBody, CardKeyword[]? keywords = null, string[]? customKeywords = null,
        int starCost = -1, bool hasCostX = false, bool hasStarCostX = false, SsaRegion? passives = null,
        SsaRegion? customPrelude = null) =>
        MakeCard(prefix, id, zh, en, cost, CardType.Skill, rarity, target, buildBody, keywords, customKeywords,
            starCost, hasCostX, hasStarCostX, passives, customPrelude);

    internal static SsaCard MakePower(
        string prefix, string id, string zh, string en, int cost, CardRarity rarity,
        Func<SsaRegion> buildBody, CardKeyword[]? keywords = null, int starCost = -1, bool hasStarCostX = false) =>
        MakeCard(prefix, id, zh, en, cost, CardType.Power, rarity, TargetMode.Self, _ => buildBody(),
            keywords, starCost: starCost, hasStarCostX: hasStarCostX);

    internal static SsaRegion TransformInto(bool upgraded, string tokenId, SsaValue selected, params SsaOp[] selection)
    {
        if (!upgraded)
            return SsaRegion.FromOps([.. selection, new TransformCardsOp(selected, tokenId)]);

        var transformed = Val("%transformed", SsaType.CardBag);
        return SsaRegion.FromOps([.. selection, new TransformCardsOp(selected, tokenId, transformed),
            new UpgradeCardsOp(transformed)]);
    }

    internal static OnEventOp GuardCardEvent(
        string eventId,
        EventLifetime lifetime,
        string predicateId,
        SsaOp[] thenOps,
        ZoneId? requiredSelfZone = null,
        PowerAlgebraKind algebra = PowerAlgebraKind.InstancedStateful,
        PowerStateSlot[]? stateSlots = null)
    {
        var evCard = new SsaValue("%ev_card", SsaType.CardRef);
        var chkPred = new SsaValue("%chk_pred", SsaType.Bool);
        return new OnEventOp(
            eventId,
            lifetime,
            SsaRegion.WithParams([evCard],
                new CheckCardOp(evCard, predicateId, chkPred),
                new IfOp(chkPred, SsaRegion.FromOps(thenOps))),
            RequiredSelfZone: requiredSelfZone,
            Algebra: algebra,
            StateSlots: stateSlots);
    }

    internal static CustomOp VanillaOp(
        string id,
        int amount = 0,
        TargetExpr? target = null,
        bool upgradable = true,
        bool isDamage = false,
        IntExpr? amountExpr = null)
    {
        var ints = amountExpr is not null
            ? new Dictionary<string, IntExpr>(StringComparer.Ordinal) { ["amount"] = amountExpr }
            : (amount != 0
                ? new Dictionary<string, IntExpr>(StringComparer.Ordinal) { ["amount"] = new IntExpr.Const(amount, upgradable) }
                : new Dictionary<string, IntExpr>(StringComparer.Ordinal));
        var syms = new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = id };
        var tgts = target is null
            ? null
            : new Dictionary<string, TargetExpr>(StringComparer.Ordinal) { ["target"] = target };
        return new CustomOp(
            "sts2",
            isDamage ? "vanilla_dmg_op" : "vanilla_op",
            ints,
            new Dictionary<string, SsaValue>(StringComparer.Ordinal),
            syms,
            TargetArgs: tgts);
    }
}
