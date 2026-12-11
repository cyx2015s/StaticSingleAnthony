using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.FoolArrows;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Saves.Runs;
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
    private static readonly FieldInfo? CardStarCostSetField = AccessTools.Field(typeof(CardModel), "_starCostSet");
    private static readonly FieldInfo? CardBaseStarCostField = AccessTools.Field(typeof(CardModel), "_baseStarCost");

    private SsaCard? _upgradedSsaCard;
    private SsaCard? _combatModifiedCard;
    private SsaCard? _turnModifiedCard;
    private SsaCard? _runBonusCachedSource;
    private SsaCard? _runBonusCachedCard;
    private int _runBonusDamage;
    private int _runBonusBlock;
    private int _runBonusAim;
    private bool _singleTurnEthereal;
    private bool _passiveStatusDrawnFirstUsedThisTurn;
    private HashSet<int>? _completedMelodies;
    private bool _passiveFirstArrowDislodgedUsedThisTurn;
    internal Dictionary<string, object?>? LastSeriesPrePlayCommit { get; set; }

    [SavedProperty]
    public int RunBonusDamage
    {
        get => _runBonusDamage;
        set
        {
            AssertMutable();
            _runBonusDamage = value;
            _runBonusCachedSource = null;
            _runBonusCachedCard = null;
        }
    }

    [SavedProperty]
    public int RunBonusBlock
    {
        get => _runBonusBlock;
        set
        {
            AssertMutable();
            _runBonusBlock = value;
            _runBonusCachedSource = null;
            _runBonusCachedCard = null;
        }
    }

    [SavedProperty]
    public int RunBonusAim
    {
        get => _runBonusAim;
        set
        {
            AssertMutable();
            _runBonusAim = value;
            _runBonusCachedSource = null;
            _runBonusCachedCard = null;
        }
    }

    internal void AddRunBonusDamage(int delta)
    {
        if (delta == 0 || !IsMutable) return;
        RunBonusDamage += delta;
        if (DeckVersion is SsaCardModel deckCopy && !ReferenceEquals(deckCopy, this))
            deckCopy.RunBonusDamage += delta;
    }

    internal void AddRunBonusBlock(int delta)
    {
        if (delta == 0 || !IsMutable) return;
        RunBonusBlock += delta;
        if (DeckVersion is SsaCardModel deckCopy && !ReferenceEquals(deckCopy, this))
            deckCopy.RunBonusBlock += delta;
    }

    internal void AddRunBonusAim(int delta)
    {
        if (delta == 0 || !IsMutable) return;
        RunBonusAim += delta;
        if (DeckVersion is SsaCardModel deckCopy && !ReferenceEquals(deckCopy, this))
            deckCopy.RunBonusAim += delta;
    }

    internal void MarkSingleTurnEthereal() => _singleTurnEthereal = true;

    protected abstract int Slot { get; }
    public abstract string CharacterId { get; }

    protected SsaCardModel()
        : base(0, StsCardType.Skill, StsCardRarity.Common, TargetType.Self)
    {
    }

    public SsaCard BaseSsaCard => SsaRunManager.GetSlot(CharacterId, Slot);

    public SsaCard CurrentSsaCard
    {
        get
        {
            var raw = _turnModifiedCard ?? _combatModifiedCard ?? (IsUpgraded ? _upgradedSsaCard : null) ?? BaseSsaCard;
            if (_runBonusDamage == 0 && _runBonusBlock == 0 && _runBonusAim == 0)
                return raw;
            if (ReferenceEquals(_runBonusCachedSource, raw) && _runBonusCachedCard is not null)
                return _runBonusCachedCard;
            _runBonusCachedSource = raw;
            _runBonusCachedCard = SsaSts2Executor.ApplyRunBonuses(raw, _runBonusDamage, _runBonusBlock, _runBonusAim);
            return _runBonusCachedCard;
        }
    }

    public void ApplyCombatModification(SsaCard modified, CardModLifetime lifetime = CardModLifetime.Combat)
    {
        if (lifetime == CardModLifetime.ThisTurn)
            _turnModifiedCard = modified;
        else
            _combatModifiedCard = modified;
        _runBonusCachedSource = null;
        _runBonusCachedCard = null;
    }

    internal void ResetCachedShellProperties()
    {
        CardKeywordsField?.SetValue(this, null);
        CardEnergyCostField?.SetValue(this, null);
        CardStarCostSetField?.SetValue(this, false);
        CardBaseStarCostField?.SetValue(this, 0);
        _runBonusCachedSource = null;
        _runBonusCachedCard = null;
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
        SsaCardType.Curse => StsCardType.Curse,
        SsaCardType.Status => StsCardType.Status,
        _ => StsCardType.Skill
    };

    public override StsCardRarity Rarity => CurrentSsaCard.Shell.Rarity switch
    {
        SsaCardRarity.Basic => StsCardRarity.Basic,
        SsaCardRarity.Common => StsCardRarity.Common,
        SsaCardRarity.Uncommon => StsCardRarity.Uncommon,
        SsaCardRarity.Rare => StsCardRarity.Rare,
        SsaCardRarity.Ancient => StsCardRarity.Ancient,
        SsaCardRarity.Curse => StsCardRarity.Curse,
        SsaCardRarity.Status => StsCardRarity.Status,
        _ => StsCardRarity.Common
    };

    public override TargetType TargetType => ResolveTargetType(CurrentSsaCard);

    internal static TargetType ResolveTargetType(SsaCard card) => card.Shell.Target switch
    {
        TargetMode.SingleEnemy => TargetType.AnyEnemy,
        TargetMode.Self => TargetType.Self,
        TargetMode.AllEnemies => TargetType.AllEnemies,
        TargetMode.RandomEnemy => TargetType.RandomEnemy,
        TargetMode.AnyAlly => TargetType.AnyAlly,
        TargetMode.AllAllies => TargetType.AllAllies,
        TargetMode.None => TargetType.None,
        _ when SsaSts2Executor.UsesSelectedEnemy(card.Body) => TargetType.AnyEnemy,
        _ => card.Shell.Type == SsaCardType.Attack ? TargetType.AllEnemies : TargetType.Self
    };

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
            foreach (var tag in sh.Tags ?? [])
                if (Enum.TryParse<CardTag>(tag, ignoreCase: true, out var nativeTag)) tags.Add(nativeTag);
            if (sh.Tags is null && (sh.Id.Contains("Strike", StringComparison.OrdinalIgnoreCase)
                || sh.EnglishTitle.Contains("Strike", StringComparison.OrdinalIgnoreCase)
                || sh.ChineseTitle.Contains("打击", StringComparison.Ordinal)))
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
            if (SsaSts2Executor.HasOstyAttackOp(CurrentSsaCard.Body))
                tags.Add(CardTag.OstyAttack);
            if (SsaSts2Executor.HasShootArrowOp(CurrentSsaCard.Body))
                tags.Add(CardTag.Shoot);
            return tags;
        }
    }

    public override string Title
    {
        get
        {
            var chinese = LocManager.Instance?.Language is "zhs" or "zht";
            var name = SsaRunManager.FormatTitle(CurrentSsaCard, chinese);
            return IsUpgraded ? name + "+" : name;
        }
    }

    public override string PortraitPath =>
        CurrentSsaCard.Shell.PortraitPath
        ?? SsaRunManager.GetPortraitPath(CharacterId, CurrentSsaCard.Shell.Type);

    public override string BetaPortraitPath => PortraitPath;

    public override IEnumerable<string> AllPortraitPaths => [PortraitPath];

    public override bool GainsBlock => SsaSts2Executor.ContainsDirectOp<GainBlockOp>(CurrentSsaCard.Body);

    protected override bool IsPlayable =>
        base.IsPlayable && SsaSts2Executor.EvaluatePreludeCanPlay(Owner, this, CurrentSsaCard);

    protected override bool ShouldGlowGoldInternal =>
        IsMutable
        && Owner is { } owner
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
                else
                    TryAddCustomKeywordFallbackTip(kw, tips);
            }
            var allOps = SsaSts2Executor.EnumerateAllOps(CurrentSsaCard.Prelude)
                .Concat(SsaSts2Executor.EnumerateAllOps(CurrentSsaCard.Body))
                .Concat(SsaSts2Executor.EnumerateAllOps(CurrentSsaCard.Passives));
            foreach (var op in allOps)
            {
                switch (op)
                {
                    case GainBlockOp:
                        tips.Add(HoverTipFactory.Static(StaticHoverTip.Block));
                        break;
                    case ModifyPowerOp mp:
                        TryAddPowerHoverTip(mp.PowerId, tips);
                        break;
                    case ChannelOrbOp ch:
                        tips.Add(HoverTipFactory.Static(StaticHoverTip.Channeling));
                        TryAddOrbHoverTip(ch.OrbId, tips);
                        break;
                    case TriggerOrbPassiveOp trp:
                        TryAddOrbHoverTip(trp.ScopeId, tips);
                        break;
                    case EvokeOrbOp:
                        tips.Add(HoverTipFactory.Static(StaticHoverTip.Evoke));
                        break;
                    case ExhaustCardsOp:
                        tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Exhaust));
                        break;
                    case GainResourceOp gr:
                        TryAddResourceHoverTip(gr.ResourceId, tips);
                        break;
                    case SpendResourceOp sr:
                        TryAddResourceHoverTip(sr.ResourceId, tips);
                        break;
                    case SpendAllResourceOp sar:
                        TryAddResourceHoverTip(sar.ResourceId, tips);
                        break;
                    case TrySpendResourceOp tsr:
                        TryAddResourceHoverTip(tsr.ResourceId, tips);
                        break;
                    case RequireResourceOp rr:
                        TryAddResourceHoverTip(rr.ResourceId, tips);
                        break;
                    case QueryResourceOp qr:
                        TryAddResourceHoverTip(qr.ResourceId, tips);
                        break;
                    case InstantiateTokenOp tk:
                        TryAddTokenHoverTip(tk.TokenId, tk.Upgraded, tips);
                        if (!string.IsNullOrEmpty(tk.EnchantId) && SsaSts2Executor.TryGetEnchantHoverTips(tk.EnchantId, 1, out var encTips))
                            tips.AddRange(encTips);
                        break;
                    case TransformCardsOp tr:
                        TryAddTokenHoverTip(tr.TokenId, upgraded: false, tips);
                        break;
                    case ModifyCardOp mc:
                        switch (mc.Kind)
                        {
                            case CardModKind.AddEthereal: tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Ethereal)); break;
                            case CardModKind.AddRetain: tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Retain)); break;
                            case CardModKind.AddSly: tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Sly)); break;
                            case CardModKind.AddReplay: tips.Add(HoverTipFactory.Static(StaticHoverTip.ReplayStatic)); break;
                        }
                        break;
                    case CheckCardOp cc:
                        TryAddPredicateHoverTips(cc.PredicateId, tips);
                        break;
                    case SelectCardsOp sc:
                        TryAddPredicateHoverTips(sc.PredicateId, tips);
                        break;
                    case FilterZoneOp fz:
                        TryAddPredicateHoverTips(fz.PredicateId, tips);
                        break;
                    case SampleZoneOp sz:
                        TryAddPredicateHoverTips(sz.PredicateId, tips);
                        break;
                    case ModifyCardCostRuleOp mcc:
                        TryAddPredicateHoverTips(mcc.PredicateId, tips);
                        break;
                    case TurnCardMultiplierOp tcm:
                        TryAddPredicateHoverTips(tcm.PredicateId, tips);
                        break;
                    case DamageMultiplierRuleOp dmr:
                        if (string.Equals(dmr.ActorConditionId, "vulnerable", StringComparison.OrdinalIgnoreCase))
                            tips.Add(HoverTipFactory.FromPower<VulnerablePower>());
                        break;
                    case QueryCounterOp qc:
                        TryAddCounterHoverTips(qc.CounterId, tips);
                        break;
                    case ApplyRuleOp ar:
                        TryAddRuleHoverTips(ar.RuleId, tips);
                        break;
                    case OnEventOp ev:
                        switch (ev.EventId)
                        {
                            case "fatal": tips.Add(HoverTipFactory.Static(StaticHoverTip.Fatal)); break;
                            case "card_exhausted" or "self_exhausted": tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Exhaust)); break;
                            case "vulnerable_applied": tips.Add(HoverTipFactory.FromPower<VulnerablePower>()); break;
                            case "doom_applied": tips.Add(HoverTipFactory.FromPower<DoomPower>()); break;
                            case "block_gained": tips.Add(HoverTipFactory.Static(StaticHoverTip.Block)); break;
                            case "sadness_generated": tips.Add(HoverTipFactory.FromCard<Sadness>()); break;
                            case "enemy_impaled" or "arrow_dislodged" or "first_arrow_dislodged": tips.Add(HoverTipFactory.FromPower<ImpaledPower>()); break;
                            case "arrow_shot":
                                if (IsMutable && Owner is not null) tips.Add(HoverTipFactory.ForArrow(Owner, false));
                                break;
                            case "melody_wah_gained": tips.Add(HoverTipFactory.Static(StaticHoverTip.WahMelody)); break;
                            case "melody_cho_gained": tips.Add(HoverTipFactory.Static(StaticHoverTip.ChoMelody)); break;
                            case "melody_ki_gained": tips.Add(HoverTipFactory.Static(StaticHoverTip.KiMelody)); break;
                            case "melody_gained" or "all_melodies_collected":
                                tips.Add(HoverTipFactory.Static(StaticHoverTip.WahMelody));
                                tips.Add(HoverTipFactory.Static(StaticHoverTip.ChoMelody));
                                tips.Add(HoverTipFactory.Static(StaticHoverTip.KiMelody));
                                break;
                        }
                        break;
                    case CustomOp cu:
                        if (SsaSts2Executor.TryGetCustomOpHoverTips(cu, out var cuTips))
                            tips.AddRange(cuTips);
                        else if (cu is { Namespace: "sts2", Opcode: "shoot_arrow" or "dislodge_arrows" })
                        {
                            if (IsMutable && Owner is not null) tips.Add(HoverTipFactory.ForArrow(Owner, false));
                            tips.Add(HoverTipFactory.FromPower<ImpaledPower>());
                        }
                        else if (cu is { Namespace: "sts2", Opcode: "vanilla_op" or "vanilla_dmg_op" })
                        {
                            switch (cu.SymbolArgs.GetValueOrDefault("id"))
                            {
                                case "osty_damage" or "osty_damage_bonus_hp" or "osty_damage_bonus_max_hp" or "osty_all_damage" or "kill_osty" or "heal_osty" or "sic_em_osty_summon":
                                    tips.Add(HoverTipFactory.Static(StaticHoverTip.SummonStatic));
                                    break;
                                case "double_vuln_weak":
                                    tips.Add(HoverTipFactory.FromPower<VulnerablePower>());
                                    tips.Add(HoverTipFactory.FromPower<WeakPower>());
                                    break;
                                case "kill_enemies_at_doom_threshold" or "apply_doom_self" or "oblivion_doom_per_play":
                                    tips.Add(HoverTipFactory.FromPower<DoomPower>());
                                    break;
                                case "trigger_poison_now":
                                    tips.Add(HoverTipFactory.FromPower<PoisonPower>());
                                    break;
                                case "no_block_from_cards" or "next_turn_block_equal_current":
                                    tips.Add(HoverTipFactory.Static(StaticHoverTip.Block));
                                    break;
                                case "fool_reclaim_spent_stretch":
                                    tips.Add(HoverTipFactory.FromPower<StretchPower>());
                                    break;
                                case "fool_aim_multiplier" or "fool_show_off_scaling" or "next_shot_kill_grants_run_aim":
                                    tips.Add(HoverTipFactory.FromPower<AimPower>());
                                    break;
                                case "fool_double_if_impaled" or "fool_impaled_bonus_pct":
                                    tips.Add(HoverTipFactory.FromPower<ImpaledPower>());
                                    break;
                                case "fool_if_dislodged_energy":
                                    tips.Add(HoverTipFactory.FromPower<ImpaledPower>());
                                    tips.Add(HoverTipFactory.ForEnergy(this));
                                    break;
                                case "fool_arrows_double_damage" or "fool_next_shot_bonus_mult" or "fool_enemy_shoot_dmg_up":
                                    if (IsMutable && Owner is not null) tips.Add(HoverTipFactory.ForArrow(Owner, false));
                                    break;
                            }
                        }
                        break;
                }
            }
            if (SsaModSettings.ShowInternalIrHoverTip && BuildInternalIrHoverTip(CurrentSsaCard) is { } irTip)
                tips.Add(irTip);
            return IHoverTip.RemoveDupes(tips);
        }
    }

    private IHoverTip? BuildInternalIrHoverTip(SsaCard card)
    {
        var table = LocManager.Instance?.GetTable("main_menu_ui");
        if (table is null) return null;
        var zh = LocManager.Instance?.Language is "zhs" or "zht";
        var keySuffix = $"{CharacterId}_{Slot}_{(IsUpgraded ? "U" : "B")}";
        var titleKey = $"SSA_IR_TIP_TITLE_{keySuffix}";
        var descKey = $"SSA_IR_TIP_DESC_{keySuffix}";
        var title = zh ? $"内部 ID 与 SSA IR ({card.Shell.Id})" : $"Internal ID & SSA IR ({card.Shell.Id})";
        var desc = SsaIrFormatter.FormatCompact(card, slotInfo: $"{CharacterId}#{Slot} ({Id.Entry})", escapeBbCode: true);
        table.MergeWith(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [titleKey] = title,
            [descKey] = desc
        });
        return new HoverTip(new LocString("main_menu_ui", titleKey), new LocString("main_menu_ui", descKey));
    }

    private void TryAddCustomKeywordFallbackTip(string keyword, List<IHoverTip> tips)
    {
        switch (keyword.ToLowerInvariant())
        {
            case "wah": tips.Add(HoverTipFactory.Static(StaticHoverTip.WahMelody)); break;
            case "cho": tips.Add(HoverTipFactory.Static(StaticHoverTip.ChoMelody)); break;
            case "ki": tips.Add(HoverTipFactory.Static(StaticHoverTip.KiMelody)); break;
            case "shoot":
                if (IsMutable && Owner is not null) tips.Add(HoverTipFactory.ForArrow(Owner, false));
                break;
        }
    }

    private void TryAddPowerHoverTip(string powerId, List<IHoverTip> tips)
    {
        if (SsaSts2Executor.TryGetPowerHoverTip(powerId, null, out var powerTip))
        {
            tips.Add(powerTip);
            return;
        }
        switch (powerId)
        {
            case "vulnerable": tips.Add(HoverTipFactory.FromPower<VulnerablePower>()); break;
            case "weak": tips.Add(HoverTipFactory.FromPower<WeakPower>()); break;
            case "strength" or "strength_this_turn" or "strength_gain" or "strength_loss_this_turn":
                tips.Add(HoverTipFactory.FromPower<StrengthPower>()); break;
            case "vigor": tips.Add(HoverTipFactory.FromPower<VigorPower>()); break;
            case "dexterity" or "dexterity_this_turn": tips.Add(HoverTipFactory.FromPower<DexterityPower>()); break;
            case "thorns" or "thorns_this_turn": tips.Add(HoverTipFactory.FromPower<ThornsPower>()); break;
            case "plating": tips.Add(HoverTipFactory.FromPower<PlatingPower>()); break;
            case "poison": tips.Add(HoverTipFactory.FromPower<PoisonPower>()); break;
            case "intangible": tips.Add(HoverTipFactory.FromPower<IntangiblePower>()); break;
            case "stretch": tips.Add(HoverTipFactory.FromPower<StretchPower>()); break;
            case "aim": tips.Add(HoverTipFactory.FromPower<AimPower>()); break;
            case "focus" or "focus_this_turn": tips.Add(HoverTipFactory.FromPower<FocusPower>()); break;
            case "doom": tips.Add(HoverTipFactory.FromPower<DoomPower>()); break;
            case "impaled": tips.Add(HoverTipFactory.FromPower<ImpaledPower>()); break;
            case "energy_next_turn": tips.Add(HoverTipFactory.ForEnergy(this)); break;
            case "block_next_turn": tips.Add(HoverTipFactory.Static(StaticHoverTip.Block)); break;
        }
    }

    private static void TryAddOrbHoverTip(string orbId, List<IHoverTip> tips)
    {
        if (SsaSts2Executor.TryGetOrbHoverTip(orbId, out var tip))
            tips.Add(tip);
    }

    private void TryAddResourceHoverTip(string resourceId, List<IHoverTip> tips)
    {
        if (SsaSts2Executor.TryGetResourceHoverTip(resourceId, this, out var rtTip))
        {
            tips.Add(rtTip);
            return;
        }
        switch (resourceId)
        {
            case "energy": tips.Add(HoverTipFactory.ForEnergy(this)); break;
            case "forge": tips.AddRange(HoverTipFactory.FromForge()); break;
            case "osty_summon": tips.Add(HoverTipFactory.Static(StaticHoverTip.SummonStatic)); break;
        }
    }

    private static void TryAddTokenHoverTip(string tokenId, bool upgraded, List<IHoverTip> tips)
    {
        if (SsaSts2Executor.TryGetTokenHoverTip(tokenId, upgraded, out var tokTip))
        {
            tips.Add(tokTip);
            return;
        }
        switch (tokenId)
        {
            case "shiv": tips.Add(HoverTipFactory.FromCard<Shiv>(upgraded)); break;
            case "ink_shiv":
                tips.Add(HoverTipFactory.FromCard<Shiv>(upgraded));
                tips.AddRange(HoverTipFactory.FromEnchantment<Inky>());
                break;
            case "soul": tips.Add(HoverTipFactory.FromCard<Soul>(upgraded)); break;
            case "sweeping_gaze": tips.Add(HoverTipFactory.FromCard<SweepingGaze>(upgraded)); break;
            case "giant_rock": tips.Add(HoverTipFactory.FromCard<GiantRock>(upgraded)); break;
            case "fuel": tips.Add(HoverTipFactory.FromCard<Fuel>(upgraded)); break;
            case "luminesce" or "miracle": tips.Add(HoverTipFactory.FromCard<Luminesce>(upgraded)); break;
            case "sovereign_blade": tips.Add(HoverTipFactory.FromCard<SovereignBlade>(upgraded)); break;
            case "minion_strike": tips.Add(HoverTipFactory.FromCard<MinionStrike>(upgraded)); break;
            case "minion_dive_bomb": tips.Add(HoverTipFactory.FromCard<MinionDiveBomb>(upgraded)); break;
            case "minion_sacrifice": tips.Add(HoverTipFactory.FromCard<MinionSacrifice>(upgraded)); break;
            case "joy": tips.Add(HoverTipFactory.FromCard<Joy>(upgraded)); break;
            case "the_shot": tips.Add(HoverTipFactory.FromCard<TheShot>(upgraded)); break;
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

    private static void TryAddPredicateHoverTips(string? predicateId, List<IHoverTip> tips)
    {
        if (string.IsNullOrEmpty(predicateId))
            return;
        if (SsaSts2Executor.TryGetPredicateHoverTips(predicateId, out var predTips))
        {
            tips.AddRange(predTips);
            return;
        }
        switch (predicateId)
        {
            case "shiv": tips.Add(HoverTipFactory.FromCard<Shiv>()); break;
            case "sadness": tips.Add(HoverTipFactory.FromCard<Sadness>()); break;
            case "ethereal": tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Ethereal)); break;
            case "gains_block": tips.Add(HoverTipFactory.Static(StaticHoverTip.Block)); break;
            case "wah": tips.Add(HoverTipFactory.Static(StaticHoverTip.WahMelody)); break;
            case "cho": tips.Add(HoverTipFactory.Static(StaticHoverTip.ChoMelody)); break;
            case "ki": tips.Add(HoverTipFactory.Static(StaticHoverTip.KiMelody)); break;
            case "wah_or_cho":
                tips.Add(HoverTipFactory.Static(StaticHoverTip.WahMelody));
                tips.Add(HoverTipFactory.Static(StaticHoverTip.ChoMelody));
                break;
            case "cho_or_ki":
                tips.Add(HoverTipFactory.Static(StaticHoverTip.ChoMelody));
                tips.Add(HoverTipFactory.Static(StaticHoverTip.KiMelody));
                break;
            case "wah_or_ki":
                tips.Add(HoverTipFactory.Static(StaticHoverTip.WahMelody));
                tips.Add(HoverTipFactory.Static(StaticHoverTip.KiMelody));
                break;
            case "melody":
                tips.Add(HoverTipFactory.Static(StaticHoverTip.WahMelody));
                tips.Add(HoverTipFactory.Static(StaticHoverTip.ChoMelody));
                tips.Add(HoverTipFactory.Static(StaticHoverTip.KiMelody));
                break;
        }
    }

    private static void TryAddCounterHoverTips(string? counterId, List<IHoverTip> tips)
    {
        if (string.IsNullOrEmpty(counterId))
            return;
        if (SsaSts2Executor.TryGetCounterHoverTips(counterId, out var cntTips))
        {
            tips.AddRange(cntTips);
            return;
        }
        switch (counterId)
        {
            case "lightning_channeled_combat": tips.Add(HoverTipFactory.FromOrb<LightningOrb>()); break;
            case "frost_channeled_combat": tips.Add(HoverTipFactory.FromOrb<FrostOrb>()); break;
            case "dark_channeled_combat": tips.Add(HoverTipFactory.FromOrb<DarkOrb>()); break;
            case "plasma_channeled_combat": tips.Add(HoverTipFactory.FromOrb<PlasmaOrb>()); break;
            case "glass_channeled_combat": tips.Add(HoverTipFactory.FromOrb<GlassOrb>()); break;
            case "sadness_generated_combat": tips.Add(HoverTipFactory.FromCard<Sadness>()); break;
            case "deck_cho_or_ki_count":
                tips.Add(HoverTipFactory.Static(StaticHoverTip.ChoMelody));
                tips.Add(HoverTipFactory.Static(StaticHoverTip.KiMelody));
                break;
            case "osty_attacks_this_turn" or "osty_attack_cards_owned" or "other_osty_attack_cards_owned":
                tips.Add(HoverTipFactory.Static(StaticHoverTip.SummonStatic));
                break;
        }
    }

    private static void TryAddRuleHoverTips(string ruleId, List<IHoverTip> tips)
    {
        if (SsaSts2Executor.TryGetRuleHoverTips(ruleId, out var ruleTips))
        {
            tips.AddRange(ruleTips);
            return;
        }
        switch (ruleId)
        {
            case "retain_hand_this_turn":
                tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Retain));
                break;
            case "silent_poison_extra_triggers":
                tips.Add(HoverTipFactory.FromPower<PoisonPower>());
                break;
            case "silent_shiv_bonus_damage" or "silent_shivs_hit_all" or "silent_first_shiv_bonus":
                tips.Add(HoverTipFactory.FromCard<Shiv>());
                break;
            case "silent_shivs_retain":
                tips.Add(HoverTipFactory.FromCard<Shiv>());
                tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Retain));
                break;
            case "silent_played_skills_gain_sly":
                tips.Add(HoverTipFactory.FromKeyword(StsCardKeyword.Sly));
                break;
            case "silent_replay_next_skills":
                tips.Add(HoverTipFactory.Static(StaticHoverTip.ReplayStatic));
                break;
            case "silent_double_block_this_turn" or "keep_block_next_turn" or "retain_block_between_turns":
                tips.Add(HoverTipFactory.Static(StaticHoverTip.Block));
                break;
            case "regent_sovereign_blade_all":
                tips.Add(HoverTipFactory.FromCard<SovereignBlade>());
                break;
            case "regent_sovereign_blade_block":
                tips.Add(HoverTipFactory.FromCard<SovereignBlade>());
                tips.Add(HoverTipFactory.Static(StaticHoverTip.Block));
                break;
            case "regent_sovereign_blade_replay":
                tips.Add(HoverTipFactory.FromCard<SovereignBlade>());
                tips.Add(HoverTipFactory.Static(StaticHoverTip.ReplayStatic));
                break;
            case "necro_calcify":
                tips.Add(HoverTipFactory.Static(StaticHoverTip.SummonStatic));
                break;
        }
    }

    protected override void AddExtraArgsToDescription(LocString description)
    {
        var chinese = LocManager.Instance?.Language is "zhs" or "zht";
        var cardsTable = LocManager.Instance?.GetTable("cards");
        if (cardsTable is not null)
        {
            var renderCtx = SsaCardRenderContext.Current;
            var preview = SsaNativeDescriptionController.IsUpgradePreview || renderCtx.IsUpgradePreview;
            var targetCard = preview && !IsUpgraded
                ? (ResolveUpgradedSsaCard() ?? CurrentSsaCard)
                : CurrentSsaCard;
            var baseDiff = preview ? BaseSsaCard : null;
            var previewMap = SsaSts2Executor.BuildCardPreviewMap(this, targetCard, renderCtx);
            var basePreviewMap = baseDiff is not null
                ? SsaSts2Executor.BuildCardPreviewMap(this, baseDiff, renderCtx)
                : null;
            cardsTable.MergeWith(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [Id.Entry + ".title"] = Title,
                [Id.Entry + ".description"] = SsaRunManager.FormatDescription(
                    targetCard,
                    chinese,
                    baseCardForUpgradeDiff: baseDiff,
                    highlightChanges: preview,
                    previewMap: previewMap,
                    basePreviewMap: basePreviewMap)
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
        _runBonusCachedSource = null;
        _runBonusCachedCard = null;
        _singleTurnEthereal = false;
        _passiveStatusDrawnFirstUsedThisTurn = false;
        _completedMelodies = null;
        _passiveFirstArrowDislodgedUsedThisTurn = false;
        LastSeriesPrePlayCommit = null;
        if (!IsUpgraded) _upgradedSsaCard = null;
    }

    protected override void AfterDowngraded()
    {
        base.AfterDowngraded();
        if (!IsUpgraded)
        {
            _upgradedSsaCard = null;
            _combatModifiedCard = null;
            _turnModifiedCard = null;
            _runBonusCachedSource = null;
            _runBonusCachedCard = null;
        }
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

    private SsaCard? ResolveUpgradedSsaCard() =>
        SsaRunManager.TryGetSavedUpgrade(CharacterId, Slot, out var savedUpgraded)
            ? savedUpgraded
            : SsaRunManager.UpgradeRewriter.GenerateCandidates(BaseSsaCard).FirstOrDefault()?.UpgradedCard;

    protected override void OnUpgrade()
    {
        var baseCard = BaseSsaCard;
        var upgraded = ResolveUpgradedSsaCard();
        if (upgraded is null) return;

        _upgradedSsaCard = upgraded;

        var oldCost = SsaPrelude.GetDisplayEnergyCost(baseCard);
        var newCost = SsaPrelude.GetDisplayEnergyCost(upgraded);
        if (!EnergyCost.CostsX && oldCost >= 0 && newCost >= 0 && newCost != oldCost)
            EnergyCost.UpgradeBy(newCost - oldCost);

        var oldStar = baseCard.Shell.StarCost;
        var newStar = upgraded.Shell.StarCost;
        if (!HasStarCostX && oldStar >= 0 && newStar >= 0 && newStar != oldStar)
            UpgradeStarCostBy(newStar - oldStar);

        _runBonusCachedSource = null;
        _runBonusCachedCard = null;

        foreach (var added in upgraded.Shell.Keywords.Except(baseCard.Shell.Keywords))
        {
            if (TryMapKeyword(added, out var k)) AddKeyword(k);
        }
        foreach (var removed in baseCard.Shell.Keywords.Except(upgraded.Shell.Keywords))
        {
            if (TryMapKeyword(removed, out var k)) RemoveKeyword(k);
        }
    }

    public override async Task BeforeSideTurnStart(PlayerChoiceContext choiceContext, CombatSide side, IReadOnlyList<Creature> participants, ICombatState combatState)
    {
        if (Owner is null || side != Owner.Creature.Side) return;
        _passiveStatusDrawnFirstUsedThisTurn = false;
        _completedMelodies = null;
        _passiveFirstArrowDislodgedUsedThisTurn = false;
        if (CurrentSsaCard.Passives.Operations.Count > 0 && participants.Contains(Owner.Creature))
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "before_turn_start", choiceContext);
    }

    public override async Task AfterCardDrawn(PlayerChoiceContext choiceContext, CardModel drawnCard, bool fromHandDraw)
    {
        if (CurrentSsaCard.Passives.Operations.Count == 0) return;
        if (drawnCard == this)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "self_drawn", choiceContext, eventCard: drawnCard);
        if (drawnCard.Owner == Owner)
        {
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "card_drawn", choiceContext, eventCard: drawnCard);
            var side = (CombatState ?? Owner.Creature.CombatState)?.CurrentSide;
            if (side == Owner.Creature.Side)
                await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "card_drawn_during_turn", choiceContext, eventCard: drawnCard);
            if (drawnCard.Keywords.Contains(StsCardKeyword.Ethereal))
                await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "ethereal_drawn", choiceContext, eventCard: drawnCard);
            if ((drawnCard.Type == StsCardType.Status || drawnCard is Sadness) && !_passiveStatusDrawnFirstUsedThisTurn)
            {
                _passiveStatusDrawnFirstUsedThisTurn = true;
                await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "status_drawn_first", choiceContext, eventCard: drawnCard);
            }
        }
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
        {
            _turnModifiedCard = null;
            _runBonusCachedSource = null;
            _runBonusCachedCard = null;
            if (_singleTurnEthereal)
            {
                _singleTurnEthereal = false;
                if (!CurrentSsaCard.Shell.Keywords.Contains(SsaCardKeyword.Ethereal))
                    RemoveKeyword(StsCardKeyword.Ethereal);
            }
        }
        return Task.CompletedTask;
    }

    public override Task AfterCardEnteredCombat(CardModel card) =>
        card == this
            ? SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "self_entered_combat", new ThrowingPlayerChoiceContext(), eventCard: card)
            : Task.CompletedTask;

    public override Task AfterAttack(PlayerChoiceContext choiceContext, AttackCommand command) =>
        Owner?.Osty is { } osty && command.Attacker == osty
            ? SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "osty_attacked", choiceContext)
            : Task.CompletedTask;

    public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        if (Owner is null || cardPlay.Card.Owner != Owner || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "card_played", choiceContext, eventCard: cardPlay.Card);
        if (cardPlay.Card is Soul)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "soul_played", choiceContext, eventCard: cardPlay.Card);
        if (cardPlay.Card.Keywords.Contains(StsCardKeyword.Ethereal))
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "ethereal_played", choiceContext, eventCard: cardPlay.Card);
        var gainedWah = SsaSts2Executor.MatchesPredicate(cardPlay.Card, "wah") && MelodyCmd.IsFirstPlayOfMelody(cardPlay, CardTag.Wah);
        var gainedCho = SsaSts2Executor.MatchesPredicate(cardPlay.Card, "cho") && MelodyCmd.IsFirstPlayOfMelody(cardPlay, CardTag.Cho);
        var gainedKi = SsaSts2Executor.MatchesPredicate(cardPlay.Card, "ki") && MelodyCmd.IsFirstPlayOfMelody(cardPlay, CardTag.Ki);
        if (gainedWah)
        {
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "melody_wah_gained", choiceContext, eventCard: cardPlay.Card);
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "melody_gained", choiceContext, eventCard: cardPlay.Card);
        }
        if (gainedCho)
        {
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "melody_cho_gained", choiceContext, eventCard: cardPlay.Card);
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "melody_gained", choiceContext, eventCard: cardPlay.Card);
        }
        if (gainedKi)
        {
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "melody_ki_gained", choiceContext, eventCard: cardPlay.Card);
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "melody_gained", choiceContext, eventCard: cardPlay.Card);
        }
        if ((gainedWah || gainedCho || gainedKi) && MelodyCmd.AllMelodiesCompletion(cardPlay) is int completion
            && (_completedMelodies ??= []).Add(completion))
        {
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "all_melodies_collected", choiceContext, eventCard: cardPlay.Card);
        }
    }

    public override async Task AfterBlockGained(Creature creature, decimal amount, ValueProp props, CardModel? cardSource)
    {
        if (Owner is null || creature != Owner.Creature || amount <= 0m || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "block_gained", new ThrowingPlayerChoiceContext(), eventActor: creature, eventAmount: (int)amount);
    }

    public override async Task AfterDamageReceived(PlayerChoiceContext choiceContext, Creature target, DamageResult result, ValueProp props, Creature? dealer, CardModel? cardSource)
    {
        if (Owner is null || target != Owner.Creature || CurrentSsaCard.Passives.Operations.Count == 0) return;
        if (dealer is not null && dealer != Owner.Creature && props.HasFlag(ValueProp.Move))
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "attack_received", choiceContext, eventActor: dealer);
    }

    public override async Task AfterCurrentHpChanged(Creature creature, decimal delta)
    {
        if (Owner is null || delta >= 0m || CurrentSsaCard.Passives.Operations.Count == 0) return;
        var side = (CombatState ?? Owner.Creature.CombatState)?.CurrentSide;
        if (creature == Owner.Creature && side == Owner.Creature.Side)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "owner_hp_lost_during_turn", new ThrowingPlayerChoiceContext(), eventActor: creature, eventAmount: (int)(-delta));
        if (Owner.Osty is { } osty && creature == osty)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "osty_loses_hp", new ThrowingPlayerChoiceContext(), eventActor: creature, eventAmount: (int)(-delta));
    }

    public override async Task AfterDamageGiven(PlayerChoiceContext choiceContext, Creature? dealer, DamageResult result, ValueProp props, Creature target, CardModel? cardSource)
    {
        if (Owner is null || CurrentSsaCard.Passives.Operations.Count == 0) return;
        if (dealer is not null && (dealer == Owner.Creature || dealer.PetOwner == Owner) && props.IsPoweredAttack() && result.TotalDamage > 0)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "owner_or_pet_attack_damage", choiceContext, eventCard: cardSource, eventActor: target, eventAmount: result.TotalDamage);
        if (Owner.Osty is { } osty && dealer == osty && target != Owner.Creature && target != osty && result.TotalDamage > 0)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "osty_hits_enemy", choiceContext, eventCard: cardSource, eventActor: target, eventAmount: result.TotalDamage);
        if (dealer != Owner.Creature || target == Owner.Creature || !props.IsPoweredAttack()) return;
        if (result.UnblockedDamage > 0)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "attack_unblocked_damage", choiceContext, eventCard: cardSource, eventActor: target, eventAmount: result.UnblockedDamage);
        if (result.TotalDamage > 0)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "attack_damages_enemy", choiceContext, eventCard: cardSource, eventActor: target, eventAmount: result.TotalDamage);
    }

    public override async Task AfterCardGeneratedForCombat(CardModel card, Player? creator)
    {
        if (Owner is null || (creator ?? card.Owner) != Owner || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "card_generated", new ThrowingPlayerChoiceContext(), eventCard: card);
        if (card.Type == StsCardType.Status || card is Sadness)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "status_generated", new ThrowingPlayerChoiceContext(), eventCard: card);
        if (card is Sadness)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "sadness_generated", new ThrowingPlayerChoiceContext(), eventCard: card);
    }

    public override async Task AfterArrowShot(Player owner, ArrowSlot? arrow, PlayerChoiceContext context, CardModel? source)
    {
        if (Owner is null || owner != Owner || arrow is null || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "arrow_shot", context, eventCard: source);
    }

    public override async Task AfterArrowImpaled(ImpaledPower power, ArrowSlot arrow, PlayerChoiceContext context, CardModel? source)
    {
        if (Owner is null || CurrentSsaCard.Passives.Operations.Count == 0) return;
        var arrowOwner = arrow.owner?.Creature ?? power.Arrows.FirstOrDefault()?.owner.Creature;
        if (arrowOwner != Owner.Creature) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "enemy_impaled", context, eventCard: source, eventActor: power.Owner);
    }

    public override async Task AfterArrowDislodged(ImpaledPower power, ArrowSlot arrow, PlayerChoiceContext context, CardModel? source)
    {
        if (Owner is null) return;
        if (power.Applier == Owner.Creature && source == this)
        {
            var bonusEnergy = SsaSts2Executor.GetVanillaOpConstAmount(CurrentSsaCard.Body, "fool_if_dislodged_energy");
            if (bonusEnergy > 0)
                await PlayerCmd.GainEnergy(bonusEnergy, Owner);
        }
        if (arrow.owner?.Creature != Owner.Creature || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "arrow_dislodged", context, eventCard: source, eventActor: power.Owner);
        if (!_passiveFirstArrowDislodgedUsedThisTurn)
        {
            _passiveFirstArrowDislodgedUsedThisTurn = true;
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "first_arrow_dislodged", context, eventCard: source, eventActor: power.Owner);
        }
    }

    public override async Task AfterOrbEvoked(PlayerChoiceContext choiceContext, OrbModel orb, IEnumerable<Creature> targets)
    {
        if (Owner is null || CurrentSsaCard.Passives.Operations.Count == 0 || orb is not LightningOrb) return;
        var combat = CombatState ?? Owner.Creature.CombatState;
        var tgt = targets.FirstOrDefault(e => e.IsAlive) ?? combat?.HittableEnemies.FirstOrDefault(e => e.IsAlive);
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "lightning_evoked", choiceContext, eventActor: tgt);
    }

    public override async Task AfterEnergySpent(CardModel card, int amount)
    {
        if (Owner is null || card.Owner != Owner || amount <= 0 || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "energy_spent", new ThrowingPlayerChoiceContext(), eventCard: card, eventAmount: amount);
    }

    public override async Task AfterShuffle(PlayerChoiceContext choiceContext, Player player)
    {
        if (Owner is null || player != Owner || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "draw_pile_shuffled", choiceContext);
    }

    public override async Task AfterPowerAmountChanged(PlayerChoiceContext choiceContext, PowerModel power, decimal amount, Creature? applier, CardModel? cardSource)
    {
        if (Owner is null || applier != Owner.Creature || amount <= 0m || CurrentSsaCard.Passives.Operations.Count == 0) return;
        if (power is VulnerablePower)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "vulnerable_applied", choiceContext, eventActor: power.Owner);
        if (power is DoomPower)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "doom_applied", choiceContext, eventActor: power.Owner);
        if (power.Type == PowerType.Debuff && power.Owner.Side != Owner.Creature.Side)
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "debuff_applied", choiceContext, eventActor: power.Owner);
    }

    public override async Task AfterStarsGained(int amount, Player gainer)
    {
        if (Owner is null || amount <= 0 || gainer != Owner || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "star_gained", new ThrowingPlayerChoiceContext(), eventActor: Owner.Creature, eventAmount: amount);
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "star_gained_or_spent", new ThrowingPlayerChoiceContext(), eventActor: Owner.Creature, eventAmount: amount);
    }

    public override async Task AfterStarsSpent(int amount, Player spender)
    {
        if (Owner is null || amount <= 0 || spender != Owner || CurrentSsaCard.Passives.Operations.Count == 0) return;
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "star_spent", new ThrowingPlayerChoiceContext(), eventActor: Owner.Creature, eventAmount: amount);
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "star_gained_or_spent", new ThrowingPlayerChoiceContext(), eventActor: Owner.Creature, eventAmount: amount);
    }

    public override async Task AfterDeath(PlayerChoiceContext choiceContext, Creature creature, CardModel? source, bool wasRemovalPrevented, float deathAnimLength)
    {
        if (wasRemovalPrevented || Owner is null || creature == Owner.Creature || CurrentSsaCard.Passives.Operations.Count == 0) return;
        if (creature.Side != Owner.Creature.Side && creature.Powers.All(p => p.ShouldOwnerDeathTriggerFatal()))
            await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "fatal", choiceContext, eventCard: source, eventActor: creature);
        await SsaSts2Executor.ExecutePassivesForEventAsync(this, CurrentSsaCard, "creature_dies", choiceContext, eventActor: creature);
    }

    public override decimal ModifyDamageAdditive(Creature? target, decimal amount, ValueProp props, Creature? dealer, CardModel? cardSource, CardPlay? cardPlay)
    {
        if (cardSource == this && props.IsPoweredAttack() && props.HasFlag(ValueProp.FromArrow) && dealer is not null)
        {
            var aimMult = SsaSts2Executor.GetVanillaOpConstAmount(CurrentSsaCard.Body, "fool_aim_multiplier");
            if (aimMult > 1)
                return dealer.GetPowerAmount<AimPower>() * (aimMult - 1);
        }
        return 0m;
    }

    public override decimal ModifyDamageMultiplicative(Creature? target, decimal amount, ValueProp props, Creature? dealer, CardModel? cardSource, CardPlay? cardPlay)
    {
        if (cardSource == this
            && target is not null
            && props.IsPoweredAttack()
            && target.HasPower<ImpaledPower>()
            && SsaSts2Executor.ContainsVanillaOp(CurrentSsaCard.Body, "fool_double_if_impaled"))
        {
            return 2m;
        }
        return 1m;
    }

    public override bool TryModifyEnergyCostInCombat(CardModel card, decimal originalCost, out decimal modifiedCost)
    {
        if (card == this)
        {
            var changed = false;
            var currentCost = originalCost;
            if (CurrentSsaCard.Passives.Operations.OfType<ConditionalCostModOp>().Any()
                && SsaSts2Executor.TryEvaluateConditionalCostMod(this, CurrentSsaCard, currentCost, out var condCost))
            {
                currentCost = condCost;
                changed = true;
            }
            var pinpointPerSkill = SsaSts2Executor.GetApplyRuleConstAmount(CurrentSsaCard, "silent_pinpoint_cost_per_skill");
            if (pinpointPerSkill > 0 && Owner is not null && (CombatState ?? Owner.Creature?.CombatState) is { } combatState)
            {
                var skillsPlayed = CombatManager.Instance.History.CardPlaysFinished
                    .Count(e => e.HappenedThisTurn(combatState)
                        && e.CardPlay.Card.Owner == Owner
                        && e.CardPlay.Card.Type == StsCardType.Skill);
                if (skillsPlayed > 0)
                {
                    currentCost = Math.Max(0m, currentCost - skillsPlayed * pinpointPerSkill);
                    changed = true;
                }
            }
            if (changed)
            {
                modifiedCost = currentCost;
                return true;
            }
        }
        modifiedCost = originalCost;
        return false;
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
