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

    protected SsaCardModel()
        : base(0, StsCardType.Skill, StsCardRarity.Common, TargetType.Self)
    {
    }

    public SsaCard BaseSsaCard => SsaRunManager.GetSlot(Slot);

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

    public override CardPoolModel Pool => ModelDb.CardPool<SsaIroncladCardPool>();

    protected override int CanonicalEnergyCost => Math.Max(0, SsaPrelude.GetDisplayEnergyCost(CurrentSsaCard));

    protected override bool HasEnergyCostX => SsaPrelude.HasEnergyCostX(CurrentSsaCard.Prelude);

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

    public override string PortraitPath => CurrentSsaCard.Shell.Type switch
    {
        SsaCardType.Attack => ModelDb.Card<StrikeIronclad>().PortraitPath,
        SsaCardType.Power => ModelDb.Card<Inflame>().PortraitPath,
        _ => ModelDb.Card<DefendIronclad>().PortraitPath
    };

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
                    case ModifyPowerOp { PowerId: "dexterity" }: tips.Add(HoverTipFactory.FromPower<DexterityPower>()); break;
                    case ModifyPowerOp { PowerId: "plating" }: tips.Add(HoverTipFactory.FromPower<PlatingPower>()); break;
                    case ModifyPowerOp { PowerId: "poison" }: tips.Add(HoverTipFactory.FromPower<PoisonPower>()); break;
                    case ModifyPowerOp { PowerId: "intangible" }: tips.Add(HoverTipFactory.FromPower<IntangiblePower>()); break;
                    case ExhaustCardsOp: tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Exhaust)); break;
                    case GainResourceOp { ResourceId: "energy" }: tips.Add(HoverTipFactory.ForEnergy(this)); break;
                    case InstantiateTokenOp { TokenId: "shiv" } tk: tips.Add(HoverTipFactory.FromCard<Shiv>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "soul" } tk: tips.Add(HoverTipFactory.FromCard<Soul>(tk.Upgraded)); break;
                    case InstantiateTokenOp { TokenId: "wound" }: tips.Add(HoverTipFactory.FromCard<Wound>()); break;
                    case InstantiateTokenOp { TokenId: "giant_rock" }: tips.Add(HoverTipFactory.FromCard<GiantRock>()); break;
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
        description.Add("energyPrefix", "ironclad");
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

    public override async Task AfterAutoPostPlayPhaseEntered(PlayerChoiceContext choiceContext, Player player)
    {
        if (player != Owner || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "turn_end", choiceContext);
    }

    public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        if (cardPlay.Card.Owner != Owner || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "card_played", choiceContext, eventCard: cardPlay.Card);
        if (cardPlay.Card.Type == StsCardType.Attack)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "attack_played", choiceContext, eventCard: cardPlay.Card);
        else if (cardPlay.Card.Type == StsCardType.Skill)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "skill_played", choiceContext, eventCard: cardPlay.Card);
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
