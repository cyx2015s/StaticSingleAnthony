# Run in a fresh PowerShell 7 process after building the host in Release.
param([string]$GameDir = $env:STS2_GAME_DIR)
$ErrorActionPreference = 'Stop'
if (!$GameDir) { $GameDir = 'D:\Steam\steamapps\common\Slay the Spire 2' }
$lib = Join-Path $GameDir 'data_sts2_windows_x86_64'
foreach ($name in 'GodotSharp', '0Harmony', 'sts2') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $lib "$name.dll"))
}
$mod = [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot '../src/StaticSingleAnthony.Mod/bin/Release/net9.0/StaticSingleAnthony.dll'))
$prefix = $mod.GetType('StaticSingleAnthony.Mod.SsaPoolPatches+RunStateFromSerializablePatch', $true).GetMethod('Prefix')
$normalize = $mod.GetType('StaticSingleAnthony.Mod.SsaPoolPatches+RunManagerCanonicalizeSavePatch', $true).GetMethod('Postfix')
$manager = [MegaCrit.Sts2.Core.Runs.RunManager]::Instance
$state = $manager.GetType().GetProperty('State', [Reflection.BindingFlags]'NonPublic,Instance')
$live = [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject([MegaCrit.Sts2.Core.Runs.RunState])
$carrierType = [StaticSingleAnthony.Mod.SsaPoolSnapshotModifier]
[MegaCrit.Sts2.Core.Models.ModelDb]::Inject($carrierType)
[StaticSingleAnthony.Mod.SsaRunManager]::EnsureBuiltInsRegistered()
$hostsById = [StaticSingleAnthony.Mod.SsaRunManager].GetField('Hosts', 'NonPublic,Static').GetValue($null)
$ironclad = $hostsById['ironclad']
$ironclad.IsActiveInRun = $true
$ironclad.SlotCards = @([StaticSingleAnthony.Core.VanillaCatalogRegistry]::Ironclad[0])
$slots = $ironclad.SlotCards
$plain = [MegaCrit.Sts2.Core.Saves.SerializableRun]::new()
$plain.Players = [System.Collections.Generic.List[MegaCrit.Sts2.Core.Saves.Runs.SerializablePlayer]]::new()
$withDeck = [MegaCrit.Sts2.Core.Saves.SerializableRun]::new()
$player = [MegaCrit.Sts2.Core.Saves.Runs.SerializablePlayer]::new()
$generated = [MegaCrit.Sts2.Core.Saves.Runs.SerializableCard]::new()
$generated.Id = [MegaCrit.Sts2.Core.Models.ModelDb]::GetId([StaticSingleAnthony.Mod.SsaIroncladCard000])
$player.Deck.Add($generated)
$withDeck.Players = @($player)
$other = [MegaCrit.Sts2.Core.Saves.SerializableRun]::new()
$carrier = [MegaCrit.Sts2.Core.Saves.Runs.SerializableModifier]::new()
$carrier.Id = [MegaCrit.Sts2.Core.Models.ModelDb]::GetId($carrierType)
$other.Modifiers.Add($carrier)

$state.SetValue($manager, $live)
try {
    foreach ($copy in $plain, $withDeck, $other, $plain) {
        [void]$prefix.Invoke($null, @($copy))
        if (!$ironclad.IsActiveInRun -or ![object]::ReferenceEquals($slots, $ironclad.SlotCards)) {
            throw 'A detached read disabled or replaced the live card pool.'
        }
        $result = [MegaCrit.Sts2.Core.Saves.SerializableRun]::new()
        [void]$normalize.Invoke($null, @($copy, $result))
        if ($result.Modifiers.Count -ne $copy.Modifiers.Count -or
            ($result.Modifiers.Count -and ![object]::ReferenceEquals($result.Modifiers[0], $carrier))) {
            throw 'Canonicalizing a detached save changed its snapshot carrier.'
        }
    }
} finally {
    $state.SetValue($manager, $null)
}
[void]$prefix.Invoke($null, @($plain))
if ($ironclad.IsActiveInRun) { throw 'A real vanilla load retained the previous SSA pool.' }
'Preview copies preserve the live pool and their own snapshot. A vanilla resume clears SSA.'
