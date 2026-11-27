using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;
using StaticSingleAnthony.Core;
using StaticSingleAnthony.IR;
using SsaCardKeyword = StaticSingleAnthony.IR.CardKeyword;
using SsaCardRarity = StaticSingleAnthony.IR.CardRarity;
using SsaCardType = StaticSingleAnthony.IR.CardType;
using StsCardKeyword = MegaCrit.Sts2.Core.Entities.Cards.CardKeyword;
using StsCardRarity = MegaCrit.Sts2.Core.Entities.Cards.CardRarity;
using StsCardType = MegaCrit.Sts2.Core.Entities.Cards.CardType;

namespace StaticSingleAnthony.Mod;

/// <summary>
/// Live STS2 CardModel backed by a StaticSingleAnthony SsaCard IR tree.
/// Translates Prelude (CanPlay & Energy/X-cost), Passives (drawn/exhausted/in-hand triggers),
/// Body (OnPlay async commands), and SsaUpgradeRewriter upgrades directly to sts2.dll APIs.
/// </summary>
public abstract class SsaCardModel : CardModel
{
    private static readonly FieldInfo? CardKeywordsField = AccessTools.Field(typeof(CardModel), "_keywords");
    private static readonly FieldInfo? CardEnergyCostField = AccessTools.Field(typeof(CardModel), "_energyCost");

    private SsaCard? _upgradedSsaCard;
    private SsaCard? _combatModifiedCard;
    private SsaCard? _turnModifiedCard;
    internal Dictionary<string, object?>? LastSeriesPrePlayCommit { get; set; }

    protected abstract int Slot { get; }
    public abstract string CharacterId { get; }

    protected SsaCardModel()
        : base(0, StsCardType.Skill, StsCardRarity.Common, TargetType.Self)
    {
    }

    public SsaCard BaseSsaCard => SsaRunManager.GetSlot(CharacterId, Slot);

    public SsaCard CurrentSsaCard => _turnModifiedCard ?? _combatModifiedCard ?? _upgradedSsaCard ?? BaseSsaCard;

    public void ApplyCombatModification(SsaCard modified, CardModLifetime lifetime = CardModLifetime.Combat)
    {
        if (lifetime == CardModLifetime.ThisTurn)
            _turnModifiedCard = modified;
        else
        {
            _combatModifiedCard = modified;
            if (_turnModifiedCard is not null && SsaPrelude.TryMatchFixedEnergyCost(modified.Prelude, out var combatCost))
                _ = SsaPrelude.TryRewriteFixedEnergyCost(_turnModifiedCard, _ => combatCost, out _turnModifiedCard);
        }
        var nextCost = SsaPrelude.GetDisplayEnergyCost(modified);
        if (!HasEnergyCostX && nextCost >= 0 && nextCost != EnergyCost.GetWithModifiers(CostModifiers.All))
        {
            if (lifetime == CardModLifetime.ThisTurn)
                EnergyCost.SetThisTurn(nextCost);
            else
                EnergyCost.SetThisCombat(nextCost);
        }
    }

    internal void ResetCachedShellProperties()
    {
        CardKeywordsField?.SetValue(this, null);
        CardEnergyCostField?.SetValue(this, null);
    }

    public override CardPoolModel Pool => SsaRunManager.GetPoolModel(CharacterId);

    protected override int CanonicalEnergyCost => Math.Max(0, SsaPrelude.GetDisplayEnergyCost(CurrentSsaCard));

    protected override bool HasEnergyCostX => SsaPrelude.HasEnergyCostX(CurrentSsaCard.Prelude);

    public override int CanonicalStarCost => CurrentSsaCard.Shell.StarCost;

    public override bool HasStarCostX => SsaPrelude.HasStarCostX(CurrentSsaCard.Prelude);

    public override StsCardType Type => CurrentSsaCard.Shell.Type switch
    {
        SsaCardType.Attack => StsCardType.Attack,
        SsaCardType.Power => StsCardType.Power,
        _ => StsCardType.Skill
    };

    public override StsCardRarity Rarity => CurrentSsaCard.Shell.Rarity switch
    {
        SsaCardRarity.Basic => StsCardRarity.Basic,
        SsaCardRarity.Common => StsCardRarity.Common,
        SsaCardRarity.Uncommon => StsCardRarity.Uncommon,
        SsaCardRarity.Rare => StsCardRarity.Rare,
        SsaCardRarity.Ancient => StsCardRarity.Ancient,
        _ => StsCardRarity.Common
    };

    public override TargetType TargetType => (CurrentSsaCard.Shell.Target == TargetMode.SingleEnemy
        || SsaSts2Executor.UsesSelectedEnemy(CurrentSsaCard.Body))
        ? TargetType.AnyEnemy
        : CurrentSsaCard.Shell.Type == SsaCardType.Attack
            ? TargetType.AllEnemies
            : TargetType.Self;

    public override IEnumerable<StsCardKeyword> CanonicalKeywords
    {
        get
        {
            foreach (var kw in CurrentSsaCard.Shell.Keywords)
            {
                if (TryMapKeyword(kw, out var mapped))
                    yield return mapped;
            }
            foreach (var kw in SsaSts2Executor.EnumerateCustomKeywordFlags(CurrentSsaCard.Shell.CustomKeywords))
                yield return kw;
        }
    }

    protected override HashSet<CardTag> CanonicalTags
    {
        get
        {
            var tags = new HashSet<CardTag>();
            var sh = CurrentSsaCard.Shell;
            if (sh.Id.Contains("Strike", StringComparison.OrdinalIgnoreCase)
                || sh.EnglishTitle.Contains("Strike", StringComparison.OrdinalIgnoreCase)
                || sh.ChineseTitle.Contains("打击", StringComparison.Ordinal))
            {
                tags.Add(CardTag.Strike);
            }
            foreach (var kw in sh.CustomKeywords)
            {
                if (SsaSts2Executor.TryGetCustomKeywordTag(kw, out var mappedTag))
                {
                    tags.Add(mappedTag);
                    continue;
                }
                switch (kw.ToLowerInvariant())
                {
                    case "shiv": tags.Add(CardTag.Shiv); break;
                    case "minion": tags.Add(CardTag.Minion); break;
                    case "wah": tags.Add(CardTag.Wah); break;
                    case "cho": tags.Add(CardTag.Cho); break;
                    case "ki": tags.Add(CardTag.Ki); break;
                    case "shoot": tags.Add(CardTag.Shoot); break;
                }
            }
            return tags;
        }
    }

    public override string Title
    {
        get
        {
            var chinese = LocManager.Instance?.Language is "zhs" or "zht";
            var name = chinese ? CurrentSsaCard.Shell.ChineseTitle : CurrentSsaCard.Shell.EnglishTitle;
            return IsUpgraded ? name + "+" : name;
        }
    }

    public override string PortraitPath =>
        CurrentSsaCard.Shell.PortraitPath
        ?? SsaRunManager.GetPortraitPath(CharacterId, CurrentSsaCard.Shell.Type);

    public override string BetaPortraitPath => PortraitPath;

    public override IEnumerable<string> AllPortraitPaths => [PortraitPath];

    public override bool GainsBlock => SsaSts2Executor.ContainsOp<GainBlockOp>(CurrentSsaCard.Body);

    public override bool HasTurnEndInHandEffect =>
        CurrentSsaCard.Passives.Operations.OfType<OnEventOp>()
            .Any(op => op.EventId == "turn_end" && op.RequiredSelfZone == ZoneId.Hand);

    protected override bool IsPlayable =>
        base.IsPlayable && SsaSts2Executor.EvaluatePreludeCanPlay(Owner, this, CurrentSsaCard);

    protected override bool ShouldGlowGoldInternal =>
        Owner is { } owner
        && (CombatState ?? owner.Creature?.CombatState) is { } combatState
        && Pile?.Type == PileType.Hand
        && SsaSts2Executor.ShouldCardGlowGold(owner, combatState, this, CurrentSsaCard);

    protected override IEnumerable<IHoverTip> ExtraHoverTips
    {
        get
        {
            var tips = new List<IHoverTip>();
            if (GainsBlock) tips.Add(HoverTipFactory.Static(StaticHoverTip.Block));
            foreach (var kw in CurrentSsaCard.Shell.CustomKeywords)
            {
                if (SsaSts2Executor.TryGetCustomKeywordHoverTip(kw, out var kwTip))
                    tips.Add(kwTip);
            }
            foreach (var op in SsaSts2Executor.EnumerateAllOps(CurrentSsaCard.Body).Concat(SsaSts2Executor.EnumerateAllOps(CurrentSsaCard.Passives)))
            {
                switch (op)
                {
                    case ModifyPowerOp mp when SsaSts2Executor.TryGetPowerHoverTip(mp.PowerId, null, out var powerTip):
                        tips.Add(powerTip);
                        break;
                    case ModifyPowerOp { PowerId: "vulnerable" }: tips.Add(HoverTipFactory.FromPower<VulnerablePower>()); break;
                    case ModifyPowerOp { PowerId: "weak" }: tips.Add(HoverTipFactory.FromPower<WeakPower>()); break;
                    case ModifyPowerOp { PowerId: "strength" or "strength_this_turn" }: tips.Add(HoverTipFactory.FromPower<StrengthPower>()); break;
                    case ModifyPowerOp { PowerId: "vigor" }: tips.Add(HoverTipFactory.FromPower<VigorPower>()); break;
                    case ModifyPowerOp { PowerId: "dexterity" or "dexterity_this_turn" }: tips.Add(HoverTipFactory.FromPower<DexterityPower>()); break;
                    case ModifyPowerOp { PowerId: "thorns" }: tips.Add(HoverTipFactory.FromPower<ThornsPower>()); break;
                    case ModifyPowerOp { PowerId: "plating" }: tips.Add(HoverTipFactory.FromPower<PlatingPower>()); break;
                    case ModifyPowerOp { PowerId: "poison" }: tips.Add(HoverTipFactory.FromPower<PoisonPower>()); break;
                    case ModifyPowerOp { PowerId: "intangible" }: tips.Add(HoverTipFactory.FromPower<IntangiblePower>()); break;
                    case ModifyPowerOp { PowerId: "stretch" }: tips.Add(HoverTipFactory.FromPower<StretchPower>()); break;
                    case ModifyPowerOp { PowerId: "aim" }: tips.Add(HoverTipFactory.FromPower<AimPower>()); break;
                    case ModifyPowerOp { PowerId: "focus" }: tips.Add(HoverTipFactory.FromPower<FocusPower>()); break;
                    case ModifyPowerOp { PowerId: "doom" }: tips.Add(HoverTipFactory.FromPower<DoomPower>()); break;
                    case ChannelOrbOp ch when SsaSts2Executor.TryGetOrbHoverTip(ch.OrbId, out var orbTip):
                        tips.Add(orbTip);
                        break;
                    case ChannelOrbOp { OrbId: "lightning" }: tips.Add(HoverTipFactory.FromOrb<LightningOrb>()); break;
                    case ChannelOrbOp { OrbId: "frost" }: tips.Add(HoverTipFactory.FromOrb<FrostOrb>()); break;
                    case ChannelOrbOp { OrbId: "dark" }: tips.Add(HoverTipFactory.FromOrb<DarkOrb>()); break;
                    case ChannelOrbOp { OrbId: "plasma" }: tips.Add(HoverTipFactory.FromOrb<PlasmaOrb>()); break;
                    case ChannelOrbOp { OrbId: "glass" }: tips.Add(HoverTipFactory.FromOrb<GlassOrb>()); break;
                    case ExhaustCardsOp: tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Exhaust)); break;
                    case GainResourceOp gr when SsaSts2Executor.TryGetResourceHoverTip(gr.ResourceId, this, out var grTip):
                        tips.Add(grTip);
                        break;
                    case GainResourceOp { ResourceId: "energy" }: tips.Add(HoverTipFactory.ForEnergy(this)); break;
                    case GainResourceOp { ResourceId: "forge" }: tips.AddRange(HoverTipFactory.FromForge()); break;
                    case SpendResourceOp sr when SsaSts2Executor.TryGetResourceHoverTip(sr.ResourceId, this, out var srTip):
                        tips.Add(srTip);
                        break;
                    case SpendAllResourceOp sar when SsaSts2Executor.TryGetResourceHoverTip(sar.ResourceId, this, out var sarTip):
                        tips.Add(sarTip);
                        break;
                    case TrySpendResourceOp tsr when SsaSts2Executor.TryGetResourceHoverTip(tsr.ResourceId, this, out var tsrTip):
                        tips.Add(tsrTip);
                        break;
                    case RequireResourceOp rr when SsaSts2Executor.TryGetResourceHoverTip(rr.ResourceId, this, out var rrTip):
                        tips.Add(rrTip);
                        break;
                    case QueryResourceOp qr when SsaSts2Executor.TryGetResourceHoverTip(qr.ResourceId, this, out var qrTip):
                        tips.Add(qrTip);
                        break;
                    case InstantiateTokenOp tk:
                        if (SsaSts2Executor.TryGetTokenHoverTip(tk.TokenId, tk.Upgraded, out var tokTip))
                            tips.Add(tokTip);
                        else
                        {
                            switch (tk.TokenId)
                            {
                                case "shiv": tips.Add(HoverTipFactory.FromCard<Shiv>(tk.Upgraded)); break;
                                case "soul": tips.Add(HoverTipFactory.FromCard<Soul>(tk.Upgraded)); break;
                                case "sweeping_gaze": tips.Add(HoverTipFactory.FromCard<SweepingGaze>(tk.Upgraded)); break;
                                case "giant_rock": tips.Add(HoverTipFactory.FromCard<GiantRock>(tk.Upgraded)); break;
                                case "fuel": tips.Add(HoverTipFactory.FromCard<Fuel>(tk.Upgraded)); break;
                                case "luminesce": tips.Add(HoverTipFactory.FromCard<Luminesce>(tk.Upgraded)); break;
                                case "sovereign_blade": tips.Add(HoverTipFactory.FromCard<SovereignBlade>(tk.Upgraded)); break;
                                case "minion_strike": tips.Add(HoverTipFactory.FromCard<MinionStrike>(tk.Upgraded)); break;
                                case "minion_dive_bomb": tips.Add(HoverTipFactory.FromCard<MinionDiveBomb>(tk.Upgraded)); break;
                                case "minion_sacrifice": tips.Add(HoverTipFactory.FromCard<MinionSacrifice>(tk.Upgraded)); break;
                                case "joy": tips.Add(HoverTipFactory.FromCard<Joy>(tk.Upgraded)); break;
                                case "the_shot": tips.Add(HoverTipFactory.FromCard<TheShot>(tk.Upgraded)); break;
                                case "sadness": tips.Add(HoverTipFactory.FromCard<Sadness>()); break;
                                case "wound": tips.Add(HoverTipFactory.FromCard<Wound>()); break;
                                case "burn": tips.Add(HoverTipFactory.FromCard<Burn>()); break;
                                case "dazed": tips.Add(HoverTipFactory.FromCard<Dazed>()); break;
                                case "void": tips.Add(HoverTipFactory.FromCard<MegaCrit.Sts2.Core.Models.Cards.Void>()); break;
                                case "slimed": tips.Add(HoverTipFactory.FromCard<Slimed>()); break;
                                case "debris": tips.Add(HoverTipFactory.FromCard<Debris>()); break;
                                case "curse_clumsy": tips.Add(HoverTipFactory.FromCard<Clumsy>()); break;
                                case "curse_decay": tips.Add(HoverTipFactory.FromCard<Decay>()); break;
                                case "curse_doubt": tips.Add(HoverTipFactory.FromCard<Doubt>()); break;
                                case "curse_injury": tips.Add(HoverTipFactory.FromCard<Injury>()); break;
                                case "curse_regret": tips.Add(HoverTipFactory.FromCard<Regret>()); break;
                                case "curse_shame": tips.Add(HoverTipFactory.FromCard<Shame>()); break;
                                case "curse_writhe": tips.Add(HoverTipFactory.FromCard<Writhe>()); break;
                                case "curse_bad_luck": tips.Add(HoverTipFactory.FromCard<BadLuck>()); break;
                                case "curse_debt": tips.Add(HoverTipFactory.FromCard<Debt>()); break;
                                case "curse_normality": tips.Add(HoverTipFactory.FromCard<Normality>()); break;
                            }
                        }
                        if (!string.IsNullOrEmpty(tk.EnchantId) && SsaSts2Executor.TryGetEnchantHoverTips(tk.EnchantId, 1, out var encTips))
                            tips.AddRange(encTips);
                        break;
                    case ModifyCardOp { Kind: CardModKind.AddEthereal }: tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Ethereal)); break;
                    case ModifyCardOp { Kind: CardModKind.AddRetain }: tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Retain)); break;
                    case ModifyCardOp { Kind: CardModKind.AddSly }: tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Sly)); break;
                    case CustomOp cu when SsaSts2Executor.TryGetCustomOpHoverTips(cu, out var cuTips):
                        tips.AddRange(cuTips);
                        break;
                    case CustomOp { Namespace: "sts2", Opcode: "shoot_arrow" } or CustomOp { Namespace: "sts2", Opcode: "dislodge_arrows" }:
                        if (Owner is not null) tips.Add(HoverTipFactory.ForArrow(Owner, false));
                        tips.Add(HoverTipFactory.FromPower<ImpaledPower>());
                        break;
                }
            }
            return IHoverTip.RemoveDupes(tips);
        }
    }

    protected override void AddExtraArgsToDescription(LocString description)
    {
        var chinese = LocManager.Instance?.Language is "zhs" or "zht";
        var cardsTable = LocManager.Instance?.GetTable("cards");
        if (cardsTable is not null)
        {
            cardsTable.MergeWith(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [Id.Entry + ".title"] = Title,
                [Id.Entry + ".description"] = SsaRunManager.FormatDescription(CurrentSsaCard, chinese)
            });
        }
        description.Add("energyPrefix", Pool.EnergyColorName);
        description.Add("singleStarIcon", "[img]res://images/packed/sprite_fonts/star_icon.png[/img]");
    }

    protected override void AfterCloned()
    {
        base.AfterCloned();
        _combatModifiedCard = null;
        _turnModifiedCard = null;
        LastSeriesPrePlayCommit = null;
        if (!IsUpgraded) _upgradedSsaCard = null;
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await SsaSts2Executor.ExecuteCardPlayAsync(this, CurrentSsaCard, choiceContext, cardPlay);
    }

    public override CardLocation ModifyCardPlayResultLocation(
        CardModel card,
        bool isAutoPlay,
        ResourceInfo resources,
        CardLocation location)
    {
        if (card == this && !ExhaustOnNextPlay && CurrentSsaCard.Shell.Type != StaticSingleAnthony.IR.CardType.Power)
        {
            var selfMove = CurrentSsaCard.Body.Operations
                .OfType<MoveCardsOp>()
                .LastOrDefault(mv => mv.Cards.Name == "%self" && mv.ExplicitSource == ZoneId.Play);
            if (selfMove is not null)
            {
                var pile = SsaSts2Executor.ToStsPileType(selfMove.Destination);
                var pos = selfMove.DestinationPosition switch
                {
                    ZoneEdge.Top => CardPilePosition.Top,
                    ZoneEdge.Bottom => CardPilePosition.Bottom,
                    _ => CardPilePosition.Random
                };
                return new CardLocation(Owner, pile, pos);
            }
        }
        return base.ModifyCardPlayResultLocation(card, isAutoPlay, resources, location);
    }

    protected override void OnUpgrade()
    {
        var baseCard = BaseSsaCard;
        var upgraded = SsaRunManager.TryGetSavedUpgrade(CharacterId, Slot, out var savedUpgraded)
            ? savedUpgraded
            : SsaRunManager.UpgradeRewriter.GenerateCandidates(baseCard).FirstOrDefault()?.UpgradedCard;
        if (upgraded is null) return;

        _upgradedSsaCard = upgraded;

        var oldCost = SsaPrelude.GetDisplayEnergyCost(baseCard);
        var newCost = SsaPrelude.GetDisplayEnergyCost(upgraded);
        if (!EnergyCost.CostsX && oldCost >= 0 && newCost >= 0 && newCost != oldCost)
            EnergyCost.UpgradeBy(newCost - oldCost);

        foreach (var added in upgraded.Shell.Keywords.Except(baseCard.Shell.Keywords))
        {
            if (TryMapKeyword(added, out var k)) AddKeyword(k);
        }
        foreach (var removed in baseCard.Shell.Keywords.Except(upgraded.Shell.Keywords))
        {
            if (TryMapKeyword(removed, out var k)) RemoveKeyword(k);
        }
    }

    public override async Task AfterCardDrawn(PlayerChoiceContext choiceContext, CardModel drawnCard, bool fromHandDraw)
    {
        if (CurrentSsaCard.Passives.Operations.Count == 0) return;
        if (drawnCard == this)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "self_drawn", choiceContext, eventCard: drawnCard);
        if (drawnCard.Owner == Owner)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "card_drawn", choiceContext, eventCard: drawnCard);
    }

    public override async Task AfterCardExhausted(PlayerChoiceContext choiceContext, CardModel card, bool causedByEthereal)
    {
        if (CurrentSsaCard.Passives.Operations.Count == 0) return;
        if (card == this)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "self_exhausted", choiceContext, eventCard: card);
        if (card.Owner == Owner)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "card_exhausted", choiceContext, eventCard: card);
    }

    public override async Task AfterCardDiscarded(PlayerChoiceContext choiceContext, CardModel card)
    {
        if (CurrentSsaCard.Passives.Operations.Count == 0) return;
        if (card == this)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "self_discarded", choiceContext, eventCard: card);
        if (card.Owner == Owner)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "card_discarded", choiceContext, eventCard: card);
    }

    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        if (player != Owner || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "turn_start", choiceContext);
    }

    public override async Task AfterAutoPostPlayPhaseEntered(PlayerChoiceContext choiceContext, Player player)
    {
        if (player != Owner || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "turn_end", choiceContext);
    }

    public override Task AfterSideTurnEnd(PlayerChoiceContext choiceContext, CombatSide side, IEnumerable<Creature> participants)
    {
        if (Owner?.Creature is { } ownerCreature && side == ownerCreature.Side)
            _turnModifiedCard = null;
        return Task.CompletedTask;
    }

    public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        if (cardPlay.Card.Owner != Owner || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "card_played", choiceContext, eventCard: cardPlay.Card);
    }

    public override async Task AfterBlockGained(Creature creature, decimal amount, ValueProp props, CardModel? cardSource)
    {
        if (Owner is null || creature != Owner.Creature || amount <= 0m || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "block_gained", new ThrowingPlayerChoiceContext(), eventActor: creature);
    }

    public override async Task AfterDamageReceived(PlayerChoiceContext choiceContext, Creature target, DamageResult result, ValueProp props, Creature? dealer, CardModel? cardSource)
    {
        if (Owner is null || target != Owner.Creature || CurrentSsaCard.Passives.Operations.Count == 0) return;
        if (dealer is not null && dealer != Owner.Creature && props.HasFlag(ValueProp.Move))
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "attack_received", choiceContext, eventActor: dealer);
        var side = (CombatState ?? Owner.Creature.CombatState)?.CurrentSide;
        if (result.UnblockedDamage > 0 && side == Owner.Creature.Side)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "owner_hp_lost_during_turn", choiceContext, eventActor: target);
    }

    private static bool TryMapKeyword(SsaCardKeyword kw, out StsCardKeyword sts)
    {
        switch (kw)
        {
            case SsaCardKeyword.Innate: sts = StsCardKeyword.Innate; return true;
            case SsaCardKeyword.Retain: sts = StsCardKeyword.Retain; return true;
            case SsaCardKeyword.Ethereal: sts = StsCardKeyword.Ethereal; return true;
            case SsaCardKeyword.Exhaust: sts = StsCardKeyword.Exhaust; return true;
            case SsaCardKeyword.Unplayable: sts = StsCardKeyword.Unplayable; return true;
            case SsaCardKeyword.Sly: sts = StsCardKeyword.Sly; return true;
            case SsaCardKeyword.Eternal: sts = StsCardKeyword.Eternal; return true;
            default: sts = default; return false;
        }
    }
}
