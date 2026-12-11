using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

internal static partial class SupplementalVanillaCatalog
{
    // v0.115.0 multiplayer-only card rewards, grouped by their native pool.
    private static Frame[] Frames() =>
    [
        new("Colorless", "BeaconOfHope", "希望灯塔", "Beacon of Hope", 2, CardType.Power, CardRarity.Rare, TargetMode.Self, [], UpgradeKeywords: [CardKeyword.Innate]),
        new("Colorless", "BelieveInYou", "相信着你", "Believe in You", 0, CardType.Skill, CardRarity.Uncommon, TargetMode.AnyAlly, []),
        new("Colorless", "Coordinate", "协同配合", "Coordinate", 1, CardType.Skill, CardRarity.Uncommon, TargetMode.AnyAlly, []),
        new("Colorless", "GangUp", "群起攻之", "Gang Up", 1, CardType.Attack, CardRarity.Uncommon, TargetMode.SingleEnemy, []),
        new("Colorless", "HuddleUp", "抱团", "Huddle Up", 1, CardType.Skill, CardRarity.Uncommon, TargetMode.AllAllies, [CardKeyword.Exhaust]),
        new("Colorless", "Intercept", "拦截", "Intercept", 1, CardType.Skill, CardRarity.Uncommon, TargetMode.AnyAlly, []),
        new("Colorless", "Knockdown", "击倒", "Knockdown", 3, CardType.Attack, CardRarity.Rare, TargetMode.SingleEnemy, []),
        new("Colorless", "Lift", "托举", "Lift", 1, CardType.Skill, CardRarity.Uncommon, TargetMode.AnyAlly, []),
        new("Colorless", "Mimic", "拟态", "Mimic", 1, CardType.Skill, CardRarity.Rare, TargetMode.AnyAlly, [CardKeyword.Exhaust], UpgradeKeywords: []),
        new("Colorless", "Rally", "集结", "Rally", 2, CardType.Skill, CardRarity.Rare, TargetMode.AllAllies, []),
        new("Colorless", "TagTeam", "双打组合", "Tag Team", 2, CardType.Attack, CardRarity.Uncommon, TargetMode.SingleEnemy, []),
        new("Colorless", "TheBall", "魔球", "The Ball", 1, CardType.Attack, CardRarity.Uncommon, TargetMode.SingleEnemy, []),
        new("Defect", "EnergySurge", "能量涌动", "Energy Surge", 1, CardType.Skill, CardRarity.Uncommon, TargetMode.AllAllies, [CardKeyword.Exhaust]),
        new("Defect", "Hibernate", "休眠", "Hibernate", 2, CardType.Skill, CardRarity.Uncommon, TargetMode.Self, []),
        new("Defect", "Ignition", "引火", "Ignition", 1, CardType.Skill, CardRarity.Uncommon, TargetMode.AnyAlly, [CardKeyword.Exhaust], UpgradeKeywords: []),
        new("Defect", "ImitationLearning", "模仿学习", "Imitation Learning", 1, CardType.Skill, CardRarity.Rare, TargetMode.AnyAlly, [CardKeyword.Exhaust]),
        new("Defect", "OneForAll", "一心化万", "One for All", 1, CardType.Power, CardRarity.Rare, TargetMode.AllAllies, []),
        new("Fool", "Compost", "堆肥", "Compost", 0, CardType.Power, CardRarity.Uncommon, TargetMode.Self, []),
        new("Fool", "CoveringFire", "火力掩护", "Covering Fire", 1, CardType.Power, CardRarity.Rare, TargetMode.Self, []),
        new("Fool", "Enrapture", "欣喜若狂", "Enrapture", 1, CardType.Skill, CardRarity.Uncommon, TargetMode.AnyAlly, []),
        new("Fool", "Ensemble", "大合唱", "Ensemble", 3, CardType.Skill, CardRarity.Rare, TargetMode.Self, [CardKeyword.Exhaust]),
        new("Fool", "SelfDeprecate", "自贬", "Self Deprecate", 1, CardType.Skill, CardRarity.Rare, TargetMode.AllAllies, []),
        new("Fool", "Yoga", "瑜伽", "Yoga", 1, CardType.Skill, CardRarity.Uncommon, TargetMode.AllAllies, []),
        new("Ironclad", "Blaze", "炽焰", "Blaze", 2, CardType.Skill, CardRarity.Uncommon, TargetMode.AnyAlly, []),
        new("Ironclad", "DemonicShield", "恶魔护盾", "Demonic Shield", 0, CardType.Skill, CardRarity.Uncommon, TargetMode.AnyAlly, [CardKeyword.Exhaust], UpgradeKeywords: []),
        new("Ironclad", "Midnight", "午夜", "Midnight", 12, CardType.Attack, CardRarity.Rare, TargetMode.SingleEnemy, []),
        new("Ironclad", "Outrage", "群情激愤", "Outrage", 0, CardType.Attack, CardRarity.Uncommon, TargetMode.SingleEnemy, []),
        new("Ironclad", "Tank", "肉盾", "Tank", 1, CardType.Power, CardRarity.Rare, TargetMode.Self, [], UpgradeCost: 0),
        new("Necrobinder", "Cacophony", "不谐合曲", "Cacophony", 2, CardType.Power, CardRarity.Rare, TargetMode.Self, []),
        new("Necrobinder", "GlimpseBeyond", "彼岸一瞥", "Glimpse Beyond", 1, CardType.Skill, CardRarity.Rare, TargetMode.AllAllies, [CardKeyword.Exhaust]),
        new("Necrobinder", "LegionOfBone", "骸骨军团", "Legion of Bone", 2, CardType.Skill, CardRarity.Uncommon, TargetMode.AllAllies, []),
        new("Necrobinder", "Soulbound", "灵魂绑定", "Soulbound", 1, CardType.Power, CardRarity.Uncommon, TargetMode.AnyAlly, [], UpgradeKeywords: [CardKeyword.Innate]),
        new("Necrobinder", "Underworld", "幽冥之界", "Underworld", 2, CardType.Skill, CardRarity.Uncommon, TargetMode.Self, [CardKeyword.Exhaust], UpgradeKeywords: []),
        new("Regent", "Constellation", "群星荟萃", "Constellation", 0, CardType.Skill, CardRarity.Uncommon, TargetMode.AnyAlly, [], StarCost: 2),
        new("Regent", "HammerTime", "锤子时间", "Hammer Time", 2, CardType.Power, CardRarity.Rare, TargetMode.Self, [], UpgradeCost: 1),
        new("Regent", "Largesse", "慷慨捐助", "Largesse", 0, CardType.Skill, CardRarity.Uncommon, TargetMode.AnyAlly, []),
        new("Regent", "Plot", "筹划", "Plot", 1, CardType.Skill, CardRarity.Uncommon, TargetMode.AllAllies, []),
        new("Regent", "Tutor", "指导", "Tutor", 1, CardType.Skill, CardRarity.Rare, TargetMode.AnyAlly, [], UpgradeCost: 0),
        new("Silent", "BladeSymphony", "刀刃交响曲", "Blade Symphony", 2, CardType.Skill, CardRarity.Uncommon, TargetMode.AllAllies, [], UpgradeCost: 1),
        new("Silent", "Concoct", "调制", "Concoct", 0, CardType.Skill, CardRarity.Uncommon, TargetMode.AnyAlly, []),
        new("Silent", "Fade", "消影", "Fade", 0, CardType.Skill, CardRarity.Uncommon, TargetMode.AnyAlly, [CardKeyword.Retain]),
        new("Silent", "Flanking", "夹击", "Flanking", 2, CardType.Skill, CardRarity.Rare, TargetMode.SingleEnemy, [], UpgradeCost: 1),
        new("Silent", "Sneaky", "鬼祟", "Sneaky", 2, CardType.Power, CardRarity.Rare, TargetMode.Self, [CardKeyword.Sly]),
    ];
}
