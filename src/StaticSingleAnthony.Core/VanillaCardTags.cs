namespace StaticSingleAnthony.Core;

internal static class VanillaCardTags
{
    // v0.115.0 CanonicalTags. Tags such as Defend and Strike do not depend on the localized title.
    internal static IReadOnlyList<string> For(string cardId) => cardId switch
    {
        "ChoBarbs" or "ChoChorus" or "ChoFirm" or "ChoLimbs"
            or "ChoReady" => ["Cho"],
        "ChoKi" => ["Cho", "Ki"],
        "WahChoKi" => ["Cho", "Ki", "Wah"],
        "WahCho" => ["Cho", "Wah"],
        "DefendDefect" or "DefendFool" or "DefendIronclad" or "DefendNecrobinder"
            or "DefendRegent" or "DefendSilent" or "UltimateDefend" => ["Defend"],
        "KiChant" or "KiHop" or "KiRest" or "KiVerse"
            or "KiWhip" => ["Ki"],
        "WahKi" => ["Ki", "Wah"],
        "BoneShards" or "Fetch" or "Flatten" or "HighFive"
            or "Poke" or "Protector" or "Rattle" or "RightHandHand"
            or "SicEm" or "Snap" or "Squeeze"
            or "Unleash" => ["OstyAttack"],
        "BlossomShot" or "DivineShot" or "FoolishShot" or "HeavyShot"
            or "HobblingShot" or "MelodicShot" or "QuickShot" or "RainShot"
            or "RepeatShot" or "SkyShot" or "TrickShot"
            or "TwinShot" => ["Shoot"],
        "AdaptiveStrike" or "AshenStrike" or "BlightStrike" or "FocusedStrike"
            or "LeadingStrike" or "MeteorStrike" or "MomentumStrike" or "PerfectedStrike"
            or "PommelStrike" or "RhythmStrike" or "SculptingStrike" or "SeekerStrike"
            or "SetupStrike" or "ShiningStrike" or "SolarStrike" or "SorrowfulStrike"
            or "StrikeDefect" or "StrikeFool" or "StrikeIronclad" or "StrikeNecrobinder"
            or "StrikeRegent" or "StrikeSilent" or "TwinStrike" or "UltimateStrike" => ["Strike"],
        "WahBlast" or "WahHammer" or "WahSweep" or "WahSymphony"
            or "WahTouch" => ["Wah"],
        _ => []
    };
}
