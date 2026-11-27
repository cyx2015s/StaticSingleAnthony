using System.Globalization;
using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

internal sealed record VanillaAtomicSpec(
    string ChineseTemplate,
    string EnglishTemplate,
    double BaseValue,
    double ValuePerAmount = 0.0,
    bool IsDamage = false,
    bool AllowInSynthesis = false,
    IReadOnlyList<string>? AllowedCharacters = null,
    CardType PreferredType = CardType.Skill,
    CardRarity MinRarity = CardRarity.Common);

/// <summary>
/// First-class SSA custom-op handler for vanilla STS2 card mechanics
/// (Osty commands, Orb evocation, poison/doom burst, special zone transforms/replays) so all 481 vanilla cards
/// and synthesized character/FreeChaos cards validate, price, upgrade, and render cleanly in SSA IR.
/// </summary>
public sealed class VanillaAtomicCustomOpHandler(bool producesDamage) : ICustomOpHandler
{
    public bool ProducesImmediateDamage => producesDamage;

    public bool TargetsSingleEnemy(CustomOp op) =>
        op.TargetArgs is not null
        && op.TargetArgs.TryGetValue("target", out var tgt)
        && tgt is TargetExpr.SelectedEnemy or TargetExpr.BoundActor;

    public double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt)
    {
        var id = op.SymbolArgs.GetValueOrDefault("id", "");
        var amt = op.IntArgs.TryGetValue("amount", out var aExpr) ? evalInt(aExpr) : 0.0;
        var spec = VanillaExtensionDefinitions.GetAtomicSpec(id);
        return spec.BaseValue + amt * spec.ValuePerAmount;
    }

    public string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion)
    {
        var id = op.SymbolArgs.GetValueOrDefault("id", "");
        var amt = op.IntArgs.TryGetValue("amount", out var aExpr) ? fmtInt(aExpr) : "";
        var spec = VanillaExtensionDefinitions.GetAtomicSpec(id);
        return string.Format(CultureInfo.InvariantCulture, spec.ChineseTemplate, amt);
    }

    public string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion)
    {
        var id = op.SymbolArgs.GetValueOrDefault("id", "");
        var amt = op.IntArgs.TryGetValue("amount", out var aExpr) ? fmtInt(aExpr) : "";
        var spec = VanillaExtensionDefinitions.GetAtomicSpec(id);
        return string.Format(CultureInfo.InvariantCulture, spec.EnglishTemplate, amt);
    }

    public CustomOp? TryScaleForBudget(CustomOp op, double factor, Func<SsaRegion, double, SsaRegion> scaleRegion)
    {
        if (!op.IntArgs.TryGetValue("amount", out var aExpr) || aExpr is not IntExpr.Const { Upgradable: true } ac)
            return null;
        var nextAmt = Math.Clamp((int)Math.Round(ac.Value * factor, MidpointRounding.AwayFromZero), 1, 45);
        if (nextAmt == ac.Value) return null;
        var nextInt = new Dictionary<string, IntExpr>(op.IntArgs, StringComparer.Ordinal) { ["amount"] = ac with { Value = nextAmt } };
        return op with { IntArgs = nextInt };
    }

    public IEnumerable<(string RewriteKind, string Description, CustomOp Rewritten)> GenerateUpgrades(
        CustomOp op,
        Func<SsaRegion, IEnumerable<(string RewriteKind, string Description, SsaRegion Rewritten)>> upgradeRegion)
    {
        if (op.IntArgs.TryGetValue("amount", out var aExpr) && aExpr is IntExpr.Const { Upgradable: true, Value: > 0 } ac)
        {
            var id = op.SymbolArgs.GetValueOrDefault("id", "");
            var spec = VanillaExtensionDefinitions.GetAtomicSpec(id);
            if (spec.ValuePerAmount > 0)
            {
                var delta = ac.Value >= 6 ? Math.Max(2, (int)Math.Ceiling(ac.Value * 0.3)) : 1;
                var nextInt = new Dictionary<string, IntExpr>(op.IntArgs, StringComparer.Ordinal) { ["amount"] = ac with { Value = ac.Value + delta } };
                yield return ("BoostVanillaOp", $"{id} {ac.Value} -> {ac.Value + delta}", op with { IntArgs = nextInt });
            }
        }
    }
}

internal static class VanillaExtensionDefinitions
{
    private static readonly Dictionary<string, VanillaAtomicSpec> AtomicSpecs = new(StringComparer.Ordinal)
    {
        // Generic / Multi-character
        ["lose_dexterity"] = new("失去{0}点敏捷。", "Lose {0} Dexterity.", 0, -450),
        ["lose_strength"] = new("失去{0}点力量。", "Lose {0} Strength.", 0, -450),
        ["target_lose_strength"] = new("敌人失去{0}点力量。", "The enemy loses {0} Strength.", 0, 480, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"]),
        ["enemies_lose_strength"] = new("所有敌人失去{0}点力量。", "ALL enemies lose {0} Strength.", 0, 720, AllowInSynthesis: true, AllowedCharacters: ["regent"]),
        ["target_lose_hp"] = new("该敌人失去{0}点生命。", "The enemy loses {0} HP.", 0, 120, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"]),
        ["random_enemy_lose_hp"] = new("随机一名敌人失去{0}点生命。", "A random enemy loses {0} HP.", 0, 110, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"]),
        ["all_enemies_lose_event_hp"] = new("所有敌人失去等量生命。", "ALL enemies lose that much HP.", 650),
        ["enemy_lose_strength_x"] = new("敌人失去X点力量。", "The enemy loses X Strength.", 1400),
        ["retain_cards_this_turn"] = new("抽{0}张牌。这些牌在本回合获得保留。", "Draw {0} cards. Retain them this turn.", 200, 500, AllowInSynthesis: true, AllowedCharacters: ["silent"]),
        ["put_selected_on_draw_top"] = new("将所选牌放到抽牌堆顶。", "Put the selected card on top of your draw pile.", 220),
        ["put_this_on_draw_top"] = new("将此牌放到抽牌堆顶。", "Put this card on top of your draw pile.", 180),
        ["play_this_card"] = new("打出此牌。", "Play this card.", 700),
        ["play_first_card_of_exhaust"] = new("将此牌与所选牌打出。", "Play the selected cards.", 550),
        ["return_this_to_hand"] = new("将此牌放回手牌。", "Return this card to your Hand.", 450),
        ["replay_event_card"] = new("将该牌额外打出{0}次。", "Play that card {0} additional time(s).", 0, 1100),

        // Silent
        ["repeat_area_on_kill"] = new("每有一名敌人被击杀，就重复此效果。", "Repeat this effect for each enemy killed.", 350),
        ["remove_block_and_artifact"] = new("去除该敌人的所有格挡和人工制品。", "Remove all Block and Artifact from the enemy.", 380, AllowInSynthesis: true, AllowedCharacters: ["silent"]),
        ["play_exhausted_shivs_at_target"] = new("将消耗牌堆中的所有小刀对该敌人打出。", "Play all Shivs in your Exhaust Pile against that enemy.", 1200, 0, IsDamage: true, AllowInSynthesis: true, AllowedCharacters: ["silent"]),
        ["copy_selected_next_turn"] = new("选择一张手牌，下个回合将其{0}张复制品加入手牌。", "Choose a card in your hand. Next turn, add {0} copies of it to your hand.", 1400, AllowInSynthesis: true, AllowedCharacters: ["silent"], MinRarity: CardRarity.Rare),
        ["trigger_poison_now"] = new("立即触发所有敌人的中毒。", "Trigger Poison on ALL enemies immediately.", 1100, AllowInSynthesis: true, AllowedCharacters: ["silent"], MinRarity: CardRarity.Uncommon),
        ["damage_minus_per_other_hand_card"] = new("手牌中每有一张其他牌，这张牌的伤害降低{0}点。", "Deal {0} less damage for each other card in your hand.", -250),
        ["strangle_lose_hp_per_play"] = new("本回合每打出一张牌时，该敌人失去{0}点生命。", "After you play this card, whenever you play a card this turn, that enemy loses {0} HP.", 0, 320),

        // Defect
        ["channel_random_orb"] = new("生成{0}个随机充能球。", "Channel {0} random Orb(s).", 0, 520, AllowInSynthesis: true, AllowedCharacters: ["defect"]),
        ["evoke_rightmost_orb"] = new("激发最右侧的充能球{0}次。", "Evoke your rightmost Orb {0} time(s).", 0, 620, AllowInSynthesis: true, AllowedCharacters: ["defect"]),
        ["evoke_rightmost_orb_x"] = new("激发你最右侧的充能球X次。", "Evoke your rightmost Orb X times.", 2100),
        ["evoke_leftmost_orb"] = new("激发最左侧的充能球。", "Evoke your leftmost Orb.", 620, AllowInSynthesis: true, AllowedCharacters: ["defect"]),
        ["evoke_all_orbs"] = new("激发所有充能球{0}次。", "Evoke all Orbs {0} time(s).", 0, 1100, AllowInSynthesis: true, AllowedCharacters: ["defect"], MinRarity: CardRarity.Rare),
        ["trigger_dark_passives"] = new("触发所有黑暗充能球的被动。", "Trigger the Passive of all Dark Orbs.", 780, AllowInSynthesis: true, AllowedCharacters: ["defect"]),
        ["trigger_rightmost_orb_passive"] = new("触发最右侧充能球的被动能力{0}次。", "Trigger the passive ability of your rightmost Orb {0} time(s).", 0, 580, AllowInSynthesis: true, AllowedCharacters: ["defect"]),
        ["trigger_lightning_passives_at_target"] = new("对该敌人触发所有闪电充能球的被动。", "Trigger the Passive of all Lightning Orbs on that enemy.", 820, 0, IsDamage: true, AllowInSynthesis: true, AllowedCharacters: ["defect"], PreferredType: CardType.Attack),
        ["channel_lightning_x"] = new("生成X个闪电充能球。", "Channel X Lightning.", 2000),
        ["double_energy"] = new("将你的能量翻倍。", "Double your Energy.", 1350, AllowInSynthesis: true, AllowedCharacters: ["defect"], MinRarity: CardRarity.Uncommon),
        ["lose_orb_slots"] = new("失去{0}个充能球栏位。", "Lose {0} Orb slot(s).", 0, -580),
        ["increase_same_card_damage"] = new("本场战斗中，所有同名牌的基础伤害增加{0}点。", "Increase the base damage of all copies of this card by {0} this combat.", 0, 220, AllowInSynthesis: true, AllowedCharacters: ["defect"], PreferredType: CardType.Attack),
        ["increase_this_card_block_run"] = new("本局游戏中，此牌的基础格挡增加{0}点。", "Increase this card's base Block by {0} for this run.", 0, 300),
        ["increase_this_card_damage_run"] = new("本局游戏中，此牌的基础伤害增加{0}点。", "Increase this card's base damage by {0} for this run.", 0, 320),
        ["shuffle_unexhausted_into_draw"] = new("将所有未消耗的牌洗回抽牌堆。", "Shuffle all unexhausted cards into your draw pile.", 400, AllowInSynthesis: true, AllowedCharacters: ["defect"], MinRarity: CardRarity.Rare),
        ["add_random_power_free_this_turn"] = new("将一张随机能力牌加入手牌，该牌在本回合免费打出。", "Add a random Power into your Hand. It costs 0 this turn.", 1150, AllowInSynthesis: true, AllowedCharacters: ["defect"]),

        // Necrobinder
        ["osty_damage"] = new("奥斯提造成{0}点伤害。", "Osty deals {0} damage.", 0, 110, IsDamage: true, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"], PreferredType: CardType.Attack),
        ["osty_damage_bonus_hp"] = new("奥斯提造成{0}点伤害（额外附加奥斯提当前生命值）。", "Osty deals {0} damage plus Osty's current HP.", 550, 110, IsDamage: true, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"], PreferredType: CardType.Attack),
        ["osty_damage_bonus_max_hp"] = new("奥斯提造成{0}点伤害（额外附加奥斯提最大生命值）。", "Osty deals {0} damage plus Osty's Max HP.", 650, 110, IsDamage: true, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"], PreferredType: CardType.Attack, MinRarity: CardRarity.Rare),
        ["osty_all_damage"] = new("奥斯提对所有敌人造成{0}点伤害。", "Osty deals {0} damage to ALL enemies.", 0, 160, IsDamage: true, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"], PreferredType: CardType.Attack),
        ["kill_osty"] = new("奥斯提死去。", "Osty dies.", -420),
        ["heal_osty"] = new("奥斯提回复{0}点生命。", "Osty heals {0} HP.", 0, 120, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"]),
        ["summon_x"] = new("召唤{0}X。", "Summon {0} X times.", 0, 620),
        ["create_soul_in_draw_x"] = new("将X张灵魂加入抽牌堆。", "Add X Souls to your draw pile.", 1100),
        ["apply_doom_self"] = new("给予自身{0}层末日。", "Apply {0} Doom to yourself.", 0, -240),
        ["double_vuln_weak"] = new("在接下来的{0}回合内，该敌人的易伤与虚弱效果翻倍。", "For the next {0} turns, Vulnerable and Weak on that enemy are doubled.", 0, 480, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"], MinRarity: CardRarity.Uncommon),
        ["double_same_card_damage"] = new("使所有同名牌对这名敌人造成的伤害翻倍。", "Double the damage all copies of this card deal to this enemy.", 750, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"], PreferredType: CardType.Attack, MinRarity: CardRarity.Uncommon),
        ["copy_target_debuffs"] = new("给予其他敌人该敌人身上的所有负面效果。", "Apply all debuffs on that enemy to all other enemies.", 950, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"], MinRarity: CardRarity.Rare),
        ["kill_enemies_at_doom_threshold"] = new("杀死末日不低于当前生命值的敌人。", "Kill enemies whose Doom is at least their current HP.", 1100, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"], MinRarity: CardRarity.Rare),
        ["block_triple_osty_max_hp"] = new("获得等同于奥斯提最大生命值{0}倍的格挡。", "Gain Block equal to {0} times Osty's Max HP.", 1200, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"], MinRarity: CardRarity.Rare),
        ["doom_scaled_damage"] = new("造成等同于目标末日层数的伤害。", "Deal damage equal to the target's Doom.", 1350, 0, IsDamage: true, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"], PreferredType: CardType.Attack, MinRarity: CardRarity.Uncommon),
        ["give_replay_add_cost"] = new("选择一张手牌，使其获得重放，耗能+1。", "Choose a card in your Hand, give it Replay, and increase its cost by 1.", 1250, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"], MinRarity: CardRarity.Rare),
        ["oblivion_doom_per_play"] = new("打出此牌后，在本回合内每打出一张牌，给予该敌人{0}层末日。", "After you play this card, whenever you play a card this turn, apply {0} Doom to that enemy.", 0, 320),
        ["sic_em_osty_summon"] = new("本回合中，奥斯提每次命中这名敌人时召唤{0}。", "Whenever Osty hits this enemy this turn, Summon {0}.", 0, 260),
        ["play_all_exhausted_ethereal"] = new("打出消耗牌堆中的所有虚无牌。", "Play ALL Ethereal cards in your Exhaust Pile.", 1650, AllowInSynthesis: true, AllowedCharacters: ["necrobinder"], MinRarity: CardRarity.Rare),
        ["increase_all_costs_turn"] = new("所有牌在本回合耗能+{0}。", "Cards cost {0} more this turn.", 0, -900),
        ["return_after_skills_played"] = new("每打出{0}张技能牌，将此牌从弃牌堆放入手牌。", "Whenever you play {0} Skills, return this from your discard pile to your hand.", 750),

        // Regent
        ["double_x_at_threshold"] = new("如果X至少为{0}，则X翻倍。", "If X is at least {0}, double X.", 450),
        ["double_sovereign_blade_target"] = new("本回合君王之剑对该敌人造成双倍伤害。", "King's Sword deals double damage to this enemy this turn.", 850, AllowInSynthesis: true, AllowedCharacters: ["regent"]),
        ["reflect_blocked_damage_turn"] = new("本回合将被格挡的攻击伤害反弹给攻击者。", "This turn, reflect blocked Attack damage to the attacker.", 650, AllowInSynthesis: true, AllowedCharacters: ["regent"]),
        ["end_turn"] = new("结束你的回合。", "End your turn.", -500),

        // Colorless
        ["procure_random_potion"] = new("获得一瓶随机药水。", "Procure a random potion.", 950, AllowInSynthesis: true, AllowedCharacters: ["colorless"], MinRarity: CardRarity.Rare),
        ["no_block_from_cards"] = new("你在接下来的{0}回合内无法再从卡牌中获得格挡。", "You cannot gain Block from cards for the next {0} turns.", -950),
        ["next_turn_block_equal_current"] = new("下个回合，获得等量于你当前格挡值的格挡。", "Next turn, gain Block equal to your current Block.", 850),
        ["retain_hand_this_turn"] = new("在本回合保留你的手牌。", "Retain your Hand this turn.", 350, AllowInSynthesis: true, AllowedCharacters: ["regent", "colorless"]),
        ["transform_selected_hand_card"] = new("变化手牌中的1张牌。", "Transform 1 card in your Hand.", 300, AllowInSynthesis: true, AllowedCharacters: ["colorless"]),
        ["damage_other_enemies_equal"] = new("对所有其他敌人造成等量伤害。", "Deal that much damage to ALL other enemies.", 520),
        ["gain_block_equal_damage"] = new("获得等量于所造成伤害的格挡。", "Gain Block equal to damage dealt.", 650),
        ["play_top_draw_card"] = new("打出抽牌堆顶部的牌。", "Play the top card of your Draw Pile.", 850, AllowInSynthesis: true, AllowedCharacters: ["colorless"]),
        ["give_random_draw_replay"] = new("抽牌堆中一张没有重放的随机牌获得{0}层重放。", "A random card without Replay in your Draw Pile gains {0} Replay.", 0, 620, AllowInSynthesis: true, AllowedCharacters: ["colorless"], MinRarity: CardRarity.Rare),
        ["add_random_zero_cost_hand"] = new("将{0}张随机0费牌加入手牌。", "Add {0} random 0-cost cards into your Hand.", 0, 380, AllowInSynthesis: true, AllowedCharacters: ["colorless"], MinRarity: CardRarity.Rare),

        // Fool
        ["fool_blossom_stretch"] = new("获得等同于所造成伤害量的拉伸。", "Gain Stretch equal to the damage dealt.", 680),
        ["fool_reclaim_spent_stretch"] = new("重新获得消耗的拉伸。", "Regain spent Stretch.", 450),
        ["fool_melody_cost_reduction_2"] = new("本回合每演奏一种旋律，此牌的耗能减少2。", "Costs 2 less Energy for each Melody you have.", 900),
        ["fool_enemy_shoot_dmg_up"] = new("目标本回合从射击中受到的伤害增加{0}%。", "This enemy takes {0}% additional damage from Shots this turn.", 0, 12),
        ["fool_if_dislodged_energy"] = new("如果让一支箭矢松脱，则获得{0}点能量。", "If this Dislodges an Arrow, gain {0} Energy.", 0, 380),
        ["fool_transform_sadness_to_self"] = new("将手牌中随机1张悲伤转化为此牌的复制品。", "Transform a random Sadness in your Hand into a copy of this card.", 420),
        ["fool_aim_multiplier"] = new("瞄准对此牌有{0}倍效果。", "Aim has {0}x effect on this card.", 450),
        ["fool_arrows_double_damage"] = new("箭矢造成双倍伤害。", "Arrows deal double damage.", 2100),
        ["fool_scry_choose_discard"] = new("查看抽牌堆顶部的{0}张牌，选择1张放入手牌，丢弃其余牌。", "Look at the top {0} cards of your Draw Pile, put 1 into your Hand, and discard the rest.", 0, 260),
        ["fool_replay_wah_cho"] = new("本回合打出的下{0}张“哇”或“啾”牌额外打出1次。", "The next {0} Wah or Cho card(s) you play this turn are played twice.", 0, 750),
        ["fool_all_melodies_block"] = new("集齐所有旋律时，获得{0}点格挡。", "Whenever you have all Melodies, gain {0} Block.", 0, 220),
        ["fool_self_to_sadness_hand"] = new("此牌变化为悲伤并放回手牌。", "Transform this card into Sadness and return it to your Hand.", -220),
        ["fool_next_shot_bonus_mult"] = new("本回合你的下一次射击造成{0}倍伤害。", "Your next Shot this turn deals {0}x damage.", 0, 580),
        ["fool_rain_shot_aoe"] = new("发射1支箭矢造成{0}点伤害，并对所有其他敌人造成等量伤害。", "Shoot 1 Arrow dealing {0} damage, and deal that damage to ALL other enemies.", 0, 130, IsDamage: true),
        ["fool_impaled_bonus_pct"] = new("扎穿状态的敌人从你的攻击中受到的伤害增加{0}%。", "Impaled enemies take {0}% more damage from your Attacks.", 0, 22),
        ["fool_show_off_scaling"] = new("如果本回合有非爪牙敌人死亡，此牌瞄准永久+{0}。", "If a non-Minion enemy dies this turn, permanently increase this card's Aim by {0}.", 0, 180),
        ["fool_autoplay_lowest_hand"] = new("自动打出手牌中耗能最低的{0}张牌。", "Play the {0} lowest-cost card(s) in your Hand.", 0, 750),
        ["fool_double_if_impaled"] = new("对处于扎穿状态的敌人造成双倍伤害。", "Deal double damage if the enemy is Impaled.", 620)
    };

    internal static IReadOnlyList<string> GetSynthesizableAtomicIds(
        string? characterId,
        SynthesisFreedomMode mode,
        CardType cardType,
        CardRarity rarity)
    {
        return AtomicSpecs
            .Where(kv => kv.Value.AllowInSynthesis
                && rarity >= kv.Value.MinRarity
                && (kv.Value.IsDamage ? cardType == CardType.Attack : cardType != CardType.Power)
                && (mode == SynthesisFreedomMode.FreeChaos
                    || string.IsNullOrEmpty(characterId)
                    || (kv.Value.AllowedCharacters is not null
                        && kv.Value.AllowedCharacters.Contains(characterId, StringComparer.OrdinalIgnoreCase))))
            .Select(kv => kv.Key)
            .ToArray();
    }

    internal static bool AtomicRequiresSelectedEnemy(string id) => id is
        "target_lose_strength" or "target_lose_hp" or "remove_block_and_artifact"
        or "play_exhausted_shivs_at_target" or "trigger_lightning_passives_at_target"
        or "osty_damage" or "osty_damage_bonus_hp" or "osty_damage_bonus_max_hp"
        or "double_vuln_weak" or "double_same_card_damage" or "copy_target_debuffs"
        or "doom_scaled_damage" or "oblivion_doom_per_play" or "double_sovereign_blade_target"
        or "fool_enemy_shoot_dmg_up" or "fool_rain_shot_aoe";

    internal static bool AtomicTakesAmount(string id)
    {
        var spec = GetAtomicSpec(id);
        return spec.ChineseTemplate.Contains("{0}", StringComparison.Ordinal)
            || spec.EnglishTemplate.Contains("{0}", StringComparison.Ordinal);
    }

    internal static CustomOp BuildSynthesizableAtomicOp(string id, Random rng, TargetExpr? enemyTarget = null)
    {
        var spec = GetAtomicSpec(id);
        var sym = new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = id };
        var ints = new Dictionary<string, IntExpr>(StringComparer.Ordinal);
        if (AtomicTakesAmount(id))
        {
            var amt = id switch
            {
                "osty_damage" => rng.Next(6, 12),
                "osty_all_damage" => rng.Next(7, 13),
                "osty_damage_bonus_hp" or "osty_damage_bonus_max_hp" => rng.Next(3, 7),
                "increase_same_card_damage" => rng.Next(2, 5),
                "target_lose_hp" or "random_enemy_lose_hp" => rng.Next(4, 9),
                "target_lose_strength" or "enemies_lose_strength" => rng.Next(2, 4),
                "heal_osty" => rng.Next(4, 8),
                "block_triple_osty_max_hp" => rng.Next(2, 4),
                "add_random_zero_cost_hand" => rng.Next(2, 4),
                "copy_selected_next_turn" => rng.Next(1, 3),
                "evoke_rightmost_orb" or "trigger_rightmost_orb_passive" or "evoke_all_orbs" or "channel_random_orb" => rng.Next(1, 3),
                "retain_cards_this_turn" => rng.Next(2, 4),
                _ => rng.Next(1, 3)
            };
            ints["amount"] = new IntExpr.Const(amt, Upgradable: true);
        }
        var tgts = AtomicRequiresSelectedEnemy(id) && enemyTarget is not null
            ? new Dictionary<string, TargetExpr>(StringComparer.Ordinal) { ["target"] = enemyTarget }
            : null;
        return new CustomOp("sts2", spec.IsDamage ? "vanilla_dmg_op" : "vanilla_op",
            ints, new Dictionary<string, SsaValue>(StringComparer.Ordinal), sym, TargetArgs: tgts);
    }

    internal static VanillaAtomicSpec GetAtomicSpec(string id) =>
        AtomicSpecs.TryGetValue(id, out var spec)
            ? spec
            : new VanillaAtomicSpec($"{id}({{0}}).", $"{id}({{0}}).", 300);

    /// <summary>
    /// Filters out one-shot/next-turn/this-turn buffs so Power cards only sample truly persistent combat buffs.
    /// </summary>
    internal static bool IsOngoingPowerBuff(PowerDescriptor p) =>
        !p.IsDebuff
        && p.Id is not ("strength_this_turn" or "strength_gain" or "dexterity_this_turn"
            or "focus_this_turn" or "vigor" or "energy_next_turn"
            or "draw_next_turn" or "block_next_turn" or "star_next_turn");

    internal static void Register(SsaExtensionRegistry reg)
    {
        reg.RegisterCustomOp("sts2", "vanilla_op", new VanillaAtomicCustomOpHandler(producesDamage: false));
        reg.RegisterCustomOp("sts2", "vanilla_dmg_op", new VanillaAtomicCustomOpHandler(producesDamage: true));

        // Additional stats promoted into synthesis (all executable in SsaSts2Executor & SsaInterpreter)
        reg.RegisterStat(new("all_poison_sum", "所有敌人中毒层数总和", "total Poison on ALL enemies", 8.0, ["silent"]));
        reg.RegisterStat(new("other_cards_in_hand", "手牌中其他牌数", "other cards in your hand", 4.0, ["silent"], AllowInSynthesis: false));
        reg.RegisterStat(new("osty_alive", "奥斯提是否存活", "Osty is alive", 1.0, ["necrobinder"]));
        reg.RegisterStat(new("osty_hp", "奥斯提当前生命值", "Osty's current HP", 5.0, ["necrobinder"]));
        reg.RegisterStat(new("osty_max_hp", "奥斯提最大生命值", "Osty's Max HP", 5.0, ["necrobinder"]));
        reg.RegisterStat(new("target_intends_attack", "目标意图为攻击", "enemy intends to attack", 1.0, ["defect"], AllowInSynthesis: false));
        reg.RegisterStat(new("first_play_this_turn", "本回合首次打出此牌", "first time played this turn", 1.0, ["necrobinder"], AllowInSynthesis: false));
        reg.RegisterStat(new("osty_attacked_this_turn", "奥斯提本回合攻击过", "Osty attacked this turn", 1.0, ["necrobinder"], AllowInSynthesis: false));
        reg.RegisterStat(new("doom_applied_this_turn", "本回合曾给予末日", "applied Doom this turn", 1.0, ["necrobinder"]));
        reg.RegisterStat(new("top_of_draw", "位于抽牌堆顶", "on top of Draw Pile", 1.0, ["regent"], AllowInSynthesis: false));
        reg.RegisterStat(new("target_unique_debuffs", "目标负面效果种类数", "unique debuffs on target", 2.0, ["colorless", "silent", "necrobinder"]));
        reg.RegisterStat(new("has_any_arrow", "拥有箭矢", "you have an Arrow", 1.0, ["fool"], AllowInSynthesis: false));
        reg.RegisterStat(new("has_wah_or_ki", "拥有“哇”或“叽”旋律", "you have Wah or Ki Melody", 1.0, ["fool"], AllowInSynthesis: false));
        reg.RegisterStat(new("has_cho_or_ki", "拥有“啾”或“叽”旋律", "you have Cho or Ki Melody", 1.0, ["fool"], AllowInSynthesis: false));
        reg.RegisterStat(new("has_wah_or_cho", "拥有“哇”或“啾”旋律", "you have Wah or Cho Melody", 1.0, ["fool"], AllowInSynthesis: false));
        reg.RegisterStat(new("event_amount", "本次事件数量", "event amount", 1.0, AllowInSynthesis: false));

        // Additional counters promoted into synthesis
        reg.RegisterCounter(new("cards_drawn_this_combat", "本场战斗抽牌数", "cards drawn this combat", 10.0, ["silent"]));
        reg.RegisterCounter(new("cards_drawn_this_turn", "本回合抽牌数", "cards drawn this turn", 2.0, ["necrobinder"]));
        reg.RegisterCounter(new("cards_played_combat", "本场战斗已打出牌数", "cards played this combat", 10.0, ["colorless"]));
        reg.RegisterCounter(new("cards_generated_combat", "本场战斗生成牌数", "cards created this combat", 3.0, ["regent"]));
        reg.RegisterCounter(new("star_cost_cards_owned", "有蓝星耗费的牌数", "cards with a Star cost", 4.0, ["regent"]));
        reg.RegisterCounter(new("lightning_channeled_combat", "本场战斗生成的闪电充能球数", "Lightning Channeled this combat", 4.0, ["defect"]));
        reg.RegisterCounter(new("prior_attack_hits_target", "本回合此前对该目标造成攻击伤害次数", "prior Attack hits on enemy this turn", 1.5, ["regent"], AllowInSynthesis: false));
        reg.RegisterCounter(new("osty_attacks_this_turn", "本回合打出的奥斯提攻击牌数", "Osty Attacks played this turn", 1.5, ["necrobinder"], AllowInSynthesis: false));
        reg.RegisterCounter(new("osty_attack_cards_owned", "牌组中奥斯提攻击牌数", "Osty Attack cards you have", 4.0, ["necrobinder"], AllowInSynthesis: false));
        reg.RegisterCounter(new("other_osty_attack_cards_owned", "别的奥斯提攻击牌数", "other Osty Attack cards you have", 3.0, ["necrobinder"], AllowInSynthesis: false));
        reg.RegisterCounter(new("enemies_count", "当前敌人数", "enemy currently in combat", 2.0, ["defect"]));
        reg.RegisterCounter(new("sadness_generated_combat", "本场战斗生成悲伤数", "Sadnesses created this combat", 2.5, ["fool"], AllowInSynthesis: false));
        reg.RegisterCounter(new("deck_cho_or_ki_count", "牌组中有“啾”或“叽”的牌数", "Cho or Ki cards in deck", 4.0, ["fool"], AllowInSynthesis: false));

        // Derived tokens & pools
        reg.RegisterToken(new("ink_shiv", "墨影小刀", "Ink Shiv", "Ink Shivs", BaseValue: 750, UpgradedValue: 980,
            IsAttack: true, CanTargetEnemy: true, AllowInRandomTokenSlot: false, Category: DerivedCardCategory.CombatToken, AllowedCharacters: ["silent"]));
        reg.RegisterPool(new("any_power_pool", "能力", "Power"));
        reg.RegisterPool(new("other_character_pool", "其他角色的", "another character's"));
        reg.RegisterPool(new("tarot_pool", "塔罗", "Tarot", ["fool"]));

        // Temporary Dexterity & Thorns powers
        reg.RegisterPower(new("dexterity_this_turn", "本回合敏捷", "Dexterity this turn", ValuePerStack: 210, ChineseUnit: "点", AllowedCharacters: ["silent"]));
        reg.RegisterPower(new("thorns_this_turn", "本回合荆棘", "Thorns this turn", ValuePerStack: 220, ChineseUnit: "点", AllowedCharacters: ["fool"]));

        // Promoted predicates
        reg.RegisterPredicate(new("soul", "灵魂", "Soul", 0.25, ["necrobinder"]));
        reg.RegisterPredicate(new("sadness", "悲伤", "Sadness", 0.20, ["fool"], CardMatcher: c => string.Equals(c.Shell.Id, "tok_sadness", StringComparison.Ordinal), AllowInSynthesis: false));
        reg.RegisterPredicate(new("wah_or_ki", "“哇”或“叽”", "Wah or Ki", 0.35, ["fool"], CardMatcher: c => c.Shell.CustomKeywords.Contains("wah") || c.Shell.CustomKeywords.Contains("ki"), AllowInSynthesis: false));
        reg.RegisterPredicate(new("zero_cost", "0费", "0-cost", 0.30, ["defect"], CardMatcher: c => c.Shell.Cost == 0 && !c.Shell.HasEnergyCostX));
        reg.RegisterPredicate(new("zero_cost_attack", "0费攻击", "0-cost Attack", 0.18, ["defect"], CardMatcher: c => c.Shell.Type == CardType.Attack && c.Shell.Cost == 0 && !c.Shell.HasEnergyCostX));
        reg.RegisterPredicate(new("non_zero_cost", "耗能不为0的", "non-0-cost", 0.70, ["defect"], CardMatcher: c => c.Shell.Cost != 0 || c.Shell.HasEnergyCostX, AllowInSynthesis: false));
        reg.RegisterPredicate(new("rare", "稀有", "Rare", 0.15, CardMatcher: c => c.Shell.Rarity == CardRarity.Rare));
        reg.RegisterPredicate(new("colorless", "无色", "Colorless", 0.20, ["regent"], AllowInSynthesis: false));
        reg.RegisterPredicate(new("attack_or_skill", "攻击或技能", "Attack or Skill", 0.85, CardMatcher: c => c.Shell.Type is CardType.Attack or CardType.Skill));
        reg.RegisterPredicate(new("cost_at_least_2", "耗能不小于2的", "that costs 2 or more", 0.25, ["necrobinder"], CardMatcher: c => c.Shell.Cost >= 2));

        // Promoted vanilla combat events (executable in SsaEventPower & SsaInterpreter)
        reg.RegisterEvent(new("attack_unblocked_damage", "每当你的攻击造成未被格挡的伤害时", "Whenever your Attack deals unblocked damage",
            [new("%ev_actor", SsaType.Actor)], ExpectedTriggersPerCombat: 5.0, ExpectedTriggersThisTurn: 1.5, ImplicitTargetIsEventActor: true, AllowInRandomEventSlot: true, AllowedCharacters: ["silent", "necrobinder"]));
        reg.RegisterEvent(new("attack_damages_enemy", "每当你的攻击对一名敌人造成伤害时", "Whenever your Attack deals damage to an enemy",
            [new("%ev_actor", SsaType.Actor)], ExpectedTriggersPerCombat: 6.0, ExpectedTriggersThisTurn: 2.0, ImplicitTargetIsEventActor: true, AllowInRandomEventSlot: true, AllowedCharacters: ["regent"]));
        reg.RegisterEvent(new("card_drawn_during_turn", "每当你在回合进行中抽到一张牌时", "Whenever you draw a card during your turn",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 6.0, ExpectedTriggersThisTurn: 2.0, AllowInRandomEventSlot: true, AllowedCharacters: ["silent"]));
        reg.RegisterEvent(new("lightning_evoked", "每当你激发闪电充能球时", "Whenever you Evoke Lightning",
            [new("%ev_actor", SsaType.Actor)], ExpectedTriggersPerCombat: 4.0, ExpectedTriggersThisTurn: 1.3, ImplicitTargetIsEventActor: true, AllowInRandomEventSlot: true, AllowedCharacters: ["defect"]));
        reg.RegisterEvent(new("status_generated", "每当你生成一张状态牌时", "Whenever you create a Status",
            [new("%ev_card", SsaType.CardRef)], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0, AllowInRandomEventSlot: true, AllowedCharacters: ["defect"]));
        reg.RegisterEvent(new("status_drawn_first", "每回合第一次抽到状态牌时", "The first time you draw a Status each turn",
            [], ExpectedTriggersPerCombat: 2.5, ExpectedTriggersThisTurn: 0.8, AllowInRandomEventSlot: true, AllowedCharacters: ["defect"]));
        reg.RegisterEvent(new("soul_played", "每当你打出一张灵魂时", "Whenever you play a Soul",
            [], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0, AllowInRandomEventSlot: true, AllowedCharacters: ["necrobinder"]));
        reg.RegisterEvent(new("osty_loses_hp", "每当奥斯提失去生命时", "Whenever Osty loses HP",
            [], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0, AllowInRandomEventSlot: true, AllowedCharacters: ["necrobinder"]));
        reg.RegisterEvent(new("doom_applied", "每当你给予末日时", "Whenever you apply Doom",
            [], ExpectedTriggersPerCombat: 4.0, ExpectedTriggersThisTurn: 1.3, AllowInRandomEventSlot: true, AllowedCharacters: ["necrobinder"]));
        reg.RegisterEvent(new("debuff_applied", "每当你给予一个敌人负面状态时", "Whenever you apply a debuff to an enemy",
            [new("%ev_actor", SsaType.Actor)], ExpectedTriggersPerCombat: 4.0, ExpectedTriggersThisTurn: 1.3, ImplicitTargetIsEventActor: true, AllowInRandomEventSlot: true, AllowedCharacters: ["necrobinder"]));
        reg.RegisterEvent(new("ethereal_drawn", "每当你抽到一张虚无牌时", "Whenever you draw an Ethereal card",
            [], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0, AllowInRandomEventSlot: true, AllowedCharacters: ["necrobinder"]));
        reg.RegisterEvent(new("ethereal_played", "每当你打出一张虚无牌时", "Whenever you play an Ethereal card",
            [], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0, AllowInRandomEventSlot: true, AllowedCharacters: ["necrobinder"]));
        reg.RegisterEvent(new("creature_dies", "每当有生物死亡时", "Whenever a creature dies",
            [], ExpectedTriggersPerCombat: 1.5, ExpectedTriggersThisTurn: 0.5, AllowInRandomEventSlot: true, AllowedCharacters: ["necrobinder"]));
        reg.RegisterEvent(new("energy_spent", "你每花费能量时", "Whenever you spend Energy",
            [], ExpectedTriggersPerCombat: 6.0, ExpectedTriggersThisTurn: 2.0, AllowInRandomEventSlot: true, AllowedCharacters: ["regent"]));
        reg.RegisterEvent(new("star_gained_or_spent", "每当你花费或获得蓝星时", "Whenever you spend or gain Stars",
            [], ExpectedTriggersPerCombat: 5.0, ExpectedTriggersThisTurn: 1.7, AllowInRandomEventSlot: false, AllowedCharacters: ["regent"]));
        reg.RegisterEvent(new("draw_pile_shuffled", "每当你的抽牌堆洗牌时", "Whenever you shuffle your Draw Pile",
            [], ExpectedTriggersPerCombat: 1.5, ExpectedTriggersThisTurn: 0.5, AllowInRandomEventSlot: true, AllowedCharacters: ["colorless", "silent"]));
        reg.RegisterEvent(new("melody_gained", "每当你演奏旋律时", "Whenever you gain a Melody",
            [], ExpectedTriggersPerCombat: 4.5, ExpectedTriggersThisTurn: 1.5, AllowInRandomEventSlot: true, AllowedCharacters: ["fool"]));
        reg.RegisterEvent(new("melody_wah_gained", "每当你获得“哇”旋律时", "Whenever you gain Wah Melody",
            [], ExpectedTriggersPerCombat: 2.0, ExpectedTriggersThisTurn: 0.7, AllowInRandomEventSlot: false, AllowedCharacters: ["fool"]));
        reg.RegisterEvent(new("melody_cho_gained", "每当你获得“啾”旋律时", "Whenever you gain Cho Melody",
            [], ExpectedTriggersPerCombat: 2.0, ExpectedTriggersThisTurn: 0.7, AllowInRandomEventSlot: false, AllowedCharacters: ["fool"]));
        reg.RegisterEvent(new("melody_ki_gained", "每当你获得“叽”旋律时", "Whenever you gain Ki Melody",
            [], ExpectedTriggersPerCombat: 2.0, ExpectedTriggersThisTurn: 0.7, AllowInRandomEventSlot: false, AllowedCharacters: ["fool"]));
        reg.RegisterEvent(new("sadness_generated", "每当你生成一张悲伤时", "Whenever you create a Sadness",
            [], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0, AllowInRandomEventSlot: true, AllowedCharacters: ["fool"]));
        reg.RegisterEvent(new("enemy_impaled", "每当你扎穿一名敌人时", "Whenever you Impale an enemy",
            [], ExpectedTriggersPerCombat: 3.0, ExpectedTriggersThisTurn: 1.0, AllowInRandomEventSlot: true, AllowedCharacters: ["fool"]));
        reg.RegisterEvent(new("arrow_shot", "每当你发射一支箭矢时", "Whenever you Shoot an Arrow",
            [], ExpectedTriggersPerCombat: 4.0, ExpectedTriggersThisTurn: 1.3, AllowInRandomEventSlot: false, AllowedCharacters: ["fool"]));
        reg.RegisterEvent(new("first_arrow_dislodged", "每回合第一次让箭矢松脱时", "The first time you Dislodge an Arrow each turn",
            [], ExpectedTriggersPerCombat: 2.0, ExpectedTriggersThisTurn: 0.7, AllowInRandomEventSlot: false, AllowedCharacters: ["fool"]));

        // Promoted rules (executable via STS2 native Powers or SsaEventPower)
        reg.RegisterRule(new("silent_poison_extra_triggers", "中毒会额外触发{0}次。", "Poison triggers {0} additional time(s).", BaseValue: 1300, ValuePerStack: 400, ["silent"]));
        reg.RegisterRule(new("silent_shiv_bonus_damage", "小刀额外造成{0}点伤害。", "Shivs deal {0} additional damage.", BaseValue: 900, ValuePerStack: 250, ["silent"]));
        reg.RegisterRule(new("silent_shivs_hit_all", "小刀会攻击所有敌人。", "Shivs hit ALL enemies.", BaseValue: 1100, AllowedCharacters: ["silent"]));
        reg.RegisterRule(new("silent_shivs_retain", "小刀获得保留。", "Shivs have Retain.", BaseValue: 450, AllowedCharacters: ["silent"], AllowInSynthesis: false));
        reg.RegisterRule(new("silent_first_shiv_bonus", "每回合打出的第一张小刀额外造成{0}点伤害。", "The first Shiv played each turn deals {0} additional damage.", BaseValue: 750, AllowedCharacters: ["silent"], AllowInSynthesis: false));
        reg.RegisterRule(new("silent_played_skills_gain_sly", "当你打出技能牌时，该牌获得奇巧。", "Whenever you play a Skill, it gains Sly.", BaseValue: 1850, AllowedCharacters: ["silent"]));
        reg.RegisterRule(new("silent_well_laid_plans", "在你的回合结束时，不再丢弃你的手牌。", "At the end of your turn, do not discard your hand.", BaseValue: 1950, AllowedCharacters: ["silent"]));
        reg.RegisterRule(new("silent_replay_next_skills", "在本回合，你打出的下{0}张技能牌会被额外打出一次。", "The next {0} Skill(s) you play this turn are played twice.", BaseValue: 1350, AllowedCharacters: ["silent"]));
        reg.RegisterRule(new("silent_double_block_this_turn", "本回合你获得的格挡值翻倍。", "Double the Block you gain this turn.", BaseValue: 1450, AllowedCharacters: ["silent"]));
        reg.RegisterRule(new("silent_double_attack_next_turn", "在下个回合，你所有的攻击伤害翻倍。", "Next turn, your Attacks deal double damage.", BaseValue: 1650, AllowedCharacters: ["silent"]));
        reg.RegisterRule(new("silent_add_card_reward", "额外获得一次卡牌奖励。", "Gain an additional card reward.", BaseValue: 1100, AllowedCharacters: ["silent"], AllowInSynthesis: false));
        reg.RegisterRule(new("silent_pinpoint_cost_per_skill", "本回合每打出过一张技能牌，该牌的耗能减少{0}。", "Costs {0} less for each Skill played this turn.", BaseValue: 550, AllowedCharacters: ["silent"], AllowInSynthesis: false));

        reg.RegisterRule(new("defect_buffer", "阻止下{0}次你受到的生命值损伤。", "Prevent the next {0} time(s) you would lose HP.", BaseValue: 1650, ValuePerStack: 600, ["defect"]));
        reg.RegisterRule(new("defect_signal_boost", "你的下一张能力牌会额外打出一次。", "The next Power you play is played an additional time.", BaseValue: 1350, AllowedCharacters: ["defect"]));

        reg.RegisterRule(new("necro_calcify", "奥斯提的攻击额外造成{0}点伤害。", "Osty's attacks deal {0} additional damage.", BaseValue: 1100, AllowedCharacters: ["necrobinder"]));
        reg.RegisterRule(new("necro_forbidden_grimoire", "在战斗结束时，你可以从你的牌组中选一张牌移除。", "At the end of combat, you may remove a card from your Deck.", BaseValue: 1850, AllowedCharacters: ["necrobinder"], AllowInSynthesis: false));

        reg.RegisterRule(new("regent_sovereign_blade_all", "君王之剑现在会对所有敌人造成伤害。", "King's Sword now deals damage to all enemies.", BaseValue: 1350, AllowedCharacters: ["regent"]));
        reg.RegisterRule(new("regent_sovereign_blade_block", "君王之剑现在能让你获得{0}点格挡。", "Sovereign Blade now gains {0} Block.", BaseValue: 1150, AllowedCharacters: ["regent"]));
        reg.RegisterRule(new("regent_sovereign_blade_replay", "君王之剑获得重放{0}。", "Sovereign Blade gains Replay {0}.", BaseValue: 1750, AllowedCharacters: ["regent"]));
        reg.RegisterRule(new("regent_royalties_gold", "在战斗结束时，获得{0}金币。", "At the end of combat, gain {0} Gold.", BaseValue: 1200, AllowedCharacters: ["regent"], AllowInSynthesis: false));
        reg.RegisterRule(new("regent_void_form", "你可以免费打出每回合的前{0}张牌。", "The first {0} cards you play each turn are free to play.", BaseValue: 2600, AllowedCharacters: ["regent"], AllowInSynthesis: false));

        reg.RegisterRule(new("colorless_die_on_unblocked_attack", "如果你在本场战斗中受到未被格挡的攻击伤害，则立刻死亡。", "If you take unblocked attack damage this combat, die.", BaseValue: -1800, AllowInSynthesis: false));
    }
}
