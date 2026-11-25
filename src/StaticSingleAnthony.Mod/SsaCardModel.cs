using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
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

    protected abstract int Slot { get; }
    public abstract string CharacterId { get; }

    protected SsaCardModel()
        : base(0, StsCardType.Skill, StsCardRarity.Common, TargetType.Self)
    {
    }

    public SsaCard BaseSsaCard => SsaRunManager.GetSlot(CharacterId, Slot);

    public SsaCard CurrentSsaCard => _combatModifiedCard ?? _upgradedSsaCard ?? BaseSsaCard;

    public void ApplyCombatModification(SsaCard modified)
    {
        _combatModifiedCard = modified;
        var prevCost = EnergyCost.Canonical;
        var nextCost = SsaPrelude.GetDisplayEnergyCost(modified);
        if (!HasEnergyCostX && nextCost >= 0 && nextCost != prevCost)
            EnergyCost.SetThisCombat(nextCost);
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

    public override TargetType TargetType => CurrentSsaCard.Shell.Target == TargetMode.SingleEnemy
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

    public override string PortraitPath => SsaRunManager.GetPortraitPath(CharacterId, CurrentSsaCard.Shell.Type);

    public override string BetaPortraitPath => PortraitPath;

    public override IEnumerable<string> AllPortraitPaths => [PortraitPath];

    public override bool GainsBlock => SsaSts2Executor.ContainsOp<GainBlockOp>(CurrentSsaCard.Body);

    protected override bool IsPlayable =>
        base.IsPlayable && SsaSts2Executor.EvaluatePreludeCanPlay(Owner, this, CurrentSsaCard);

    protected override IEnumerable<IHoverTip> ExtraHoverTips
    {
        get
        {
            var tips = new List<IHoverTip>();
            if (GainsBlock) tips.Add(HoverTipFactory.Static(StaticHoverTip.Block));
            foreach (var op in SsaSts2Executor.EnumerateAllOps(CurrentSsaCard.Body).Concat(SsaSts2Executor.EnumerateAllOps(CurrentSsaCard.Passives)))
            {
                switch (op)
                {
                    case ModifyPowerOp { PowerId: "vulnerable" }: tips.Add(HoverTipFactory.FromPower<VulnerablePower>()); break;
                    case ModifyPowerOp { PowerId: "weak" }: tips.Add(HoverTipFactory.FromPower<WeakPower>()); break;
                    case ModifyPowerOp { PowerId: "strength" or "strength_this_turn" }: tips.Add(HoverTipFactory.FromPower<StrengthPower>()); break;
                    case ModifyPowerOp { PowerId: "vigor" }: tips.Add(HoverTipFactory.FromPower<VigorPower>()); break;
                    case ModifyPowerOp { PowerId: "dexterity" }: tips.Add(HoverTipFactory.FromPower<DexterityPower>()); break;
                    case ModifyPowerOp { PowerId: "thorns" }: tips.Add(HoverTipFactory.FromPower<ThornsPower>()); break;
                    case ModifyPowerOp { PowerId: "plating" }: tips.Add(HoverTipFactory.FromPower<PlatingPower>()); break;
                    case ModifyPowerOp { PowerId: "poison" }: tips.Add(HoverTipFactory.FromPower<PoisonPower>()); break;
                    case ModifyPowerOp { PowerId: "intangible" }: tips.Add(HoverTipFactory.FromPower<IntangiblePower>()); break;
                    case ModifyPowerOp { PowerId: "stretch" }: tips.Add(HoverTipFactory.FromPower<StretchPower>()); break;
                    case ModifyPowerOp { PowerId: "aim" }: tips.Add(HoverTipFactory.FromPower<AimPower>()); break;
                    case ModifyPowerOp { PowerId: "focus" }: tips.Add(HoverTipFactory.FromPower<FocusPower>()); break;
                    case ModifyPowerOp { PowerId: "doom" }: tips.Add(HoverTipFactory.FromPower<DoomPower>()); break;
                    case ChannelOrbOp { OrbId: "lightning" }: tips.Add(HoverTipFactory.FromOrb<LightningOrb>()); break;
                    case ChannelOrbOp { OrbId: "frost" }: tips.Add(HoverTipFactory.FromOrb<FrostOrb>()); break;
                    case ChannelOrbOp { OrbId: "dark" }: tips.Add(HoverTipFactory.FromOrb<DarkOrb>()); break;
                    case ChannelOrbOp { OrbId: "plasma" }: tips.Add(HoverTipFactory.FromOrb<PlasmaOrb>()); break;
                    case ChannelOrbOp { OrbId: "glass" }: tips.Add(HoverTipFactory.FromOrb<GlassOrb>()); break;
                    case ExhaustCardsOp: tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Exhaust)); break;
                    case GainResourceOp { ResourceId: "energy" }: tips.Add(HoverTipFactory.ForEnergy(this)); break;
                    case GainResourceOp { ResourceId: "forge" }: tips.AddRange(HoverTipFactory.FromForge()); break;
                    case InstantiateTokenOp { TokenId: "shiv" } tk: tips.Add(HoverTipFactory.FromCard<Shiv>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "soul" } tk: tips.Add(HoverTipFactory.FromCard<Soul>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "sweeping_gaze" } tk: tips.Add(HoverTipFactory.FromCard<SweepingGaze>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "giant_rock" } tk: tips.Add(HoverTipFactory.FromCard<GiantRock>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "fuel" } tk: tips.Add(HoverTipFactory.FromCard<Fuel>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "luminesce" } tk: tips.Add(HoverTipFactory.FromCard<Luminesce>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "sovereign_blade" } tk: tips.Add(HoverTipFactory.FromCard<SovereignBlade>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "minion_strike" } tk: tips.Add(HoverTipFactory.FromCard<MinionStrike>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "minion_dive_bomb" } tk: tips.Add(HoverTipFactory.FromCard<MinionDiveBomb>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "minion_sacrifice" } tk: tips.Add(HoverTipFactory.FromCard<MinionSacrifice>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "joy" } tk: tips.Add(HoverTipFactory.FromCard<Joy>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "the_shot" } tk: tips.Add(HoverTipFactory.FromCard<TheShot>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "sadness" }: tips.Add(HoverTipFactory.FromCard<Sadness>()); break;
                    case InstantiateTokenOp { TokenId: "wound" }: tips.Add(HoverTipFactory.FromCard<Wound>()); break;
                    case InstantiateTokenOp { TokenId: "burn" }: tips.Add(HoverTipFactory.FromCard<Burn>()); break;
                    case InstantiateTokenOp { TokenId: "dazed" }: tips.Add(HoverTipFactory.FromCard<Dazed>()); break;
                    case InstantiateTokenOp { TokenId: "void" }: tips.Add(HoverTipFactory.FromCard<MegaCrit.Sts2.Core.Models.Cards.Void>()); break;
                    case InstantiateTokenOp { TokenId: "slimed" }: tips.Add(HoverTipFactory.FromCard<Slimed>()); break;
                    case InstantiateTokenOp { TokenId: "debris" }: tips.Add(HoverTipFactory.FromCard<Debris>()); break;
                    case InstantiateTokenOp { TokenId: "curse_clumsy" }: tips.Add(HoverTipFactory.FromCard<Clumsy>()); break;
                    case InstantiateTokenOp { TokenId: "curse_decay" }: tips.Add(HoverTipFactory.FromCard<Decay>()); break;
                    case InstantiateTokenOp { TokenId: "curse_doubt" }: tips.Add(HoverTipFactory.FromCard<Doubt>()); break;
                    case InstantiateTokenOp { TokenId: "curse_injury" }: tips.Add(HoverTipFactory.FromCard<Injury>()); break;
                    case InstantiateTokenOp { TokenId: "curse_regret" }: tips.Add(HoverTipFactory.FromCard<Regret>()); break;
                    case InstantiateTokenOp { TokenId: "curse_shame" }: tips.Add(HoverTipFactory.FromCard<Shame>()); break;
                    case InstantiateTokenOp { TokenId: "curse_writhe" }: tips.Add(HoverTipFactory.FromCard<Writhe>()); break;
                    case InstantiateTokenOp { TokenId: "curse_bad_luck" }: tips.Add(HoverTipFactory.FromCard<BadLuck>()); break;
                    case InstantiateTokenOp { TokenId: "curse_debt" }: tips.Add(HoverTipFactory.FromCard<Debt>()); break;
                    case InstantiateTokenOp { TokenId: "curse_normality" }: tips.Add(HoverTipFactory.FromCard<Normality>()); break;
                    case ModifyCardOp { Kind: CardModKind.AddEthereal }: tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Ethereal)); break;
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
        if (!IsUpgraded) _upgradedSsaCard = null;
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await SsaSts2Executor.ExecuteCardPlayAsync(this, CurrentSsaCard, choiceContext, cardPlay);
    }

    protected override void OnUpgrade()
    {
        var baseCard = BaseSsaCard;
        var candidate = SsaRunManager.UpgradeRewriter.GenerateCandidates(baseCard).FirstOrDefault();
        if (candidate is null) return;

        var upgraded = candidate.UpgradedCard;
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
        if (drawnCard != this || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "self_drawn", choiceContext, eventCard: drawnCard);
    }

    public override async Task AfterCardExhausted(PlayerChoiceContext choiceContext, CardModel card, bool causedByEthereal)
    {
        if (card != this || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "self_exhausted", choiceContext, eventCard: card);
    }

    public override async Task AfterCardDiscarded(PlayerChoiceContext choiceContext, CardModel card)
    {
        if (card != this || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "self_discarded", choiceContext, eventCard: card);
    }

    public override async Task AfterAutoPostPlayPhaseEntered(PlayerChoiceContext choiceContext, Player player)
    {
        if (player != Owner || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "turn_end", choiceContext);
    }

    public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        if (cardPlay.Card.Owner != Owner || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "card_played", choiceContext, eventCard: cardPlay.Card);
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
