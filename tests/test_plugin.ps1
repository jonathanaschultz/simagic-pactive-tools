# Offline checks of the built plugin (no pedal, no running SimHub). Needs SimHub installed (its DLLs are loaded) and
# Windows PowerShell 5.1 (.NET Framework), not pwsh. Build first, then from the repo root:
#   powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File tests\test_plugin.ps1 [-SimHubDir <folder>] [-Dll <path>]
param(
    [string]$SimHubDir = 'C:\Program Files (x86)\SimHub',
    [string]$Dll = "$PSScriptRoot\..\src\PActiveSimHub\bin\Release\net48\PActiveSimHub.dll"
)
$ErrorActionPreference = 'Stop'
$sh = $SimHubDir
# Resolve SimHub's own DLLs by name; a C# handler, because a PowerShell scriptblock handler re-enters itself and overflows.
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection;
public static class SimHubResolve {
    [ThreadStatic] static bool busy;
    public static void Install(string dir) {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
            if (busy) return null;
            var n = new AssemblyName(e.Name).Name;
            if (n.EndsWith(".resources") || n.StartsWith("vJoy")) return null;
            var p = Path.Combine(dir, n + ".dll");
            if (!File.Exists(p)) return null;
            busy = true;
            try { return Assembly.LoadFrom(p); } catch { return null; } finally { busy = false; }
        };
    }
}
"@
[SimHubResolve]::Install($sh)
Add-Type -AssemblyName PresentationFramework
foreach ($a in 'Newtonsoft.Json', 'log4net', 'HidSharp', 'BA63Driver', 'SimHub.Logging', 'WoteverCommon', 'GameReaderCommon', 'SimHub.Plugins') { [void][Reflection.Assembly]::LoadFrom("$sh\$a.dll") }
[void][Reflection.Assembly]::LoadFrom((Resolve-Path $Dll).Path)
$fail = 0
function Test-That($name, $ok) { if ($ok) { Write-Host "PASS $name" } else { Write-Host "FAIL $name"; $script:fail++ } }

$s = New-Object PActiveSimHub.PActiveHapticSettings
Test-That 'defaults: brake only' (-not $s.IsPedalEnabled(0) -and $s.IsPedalEnabled(1) -and -not $s.IsPedalEnabled(2))

$brake = $s.GetPedalsSettings(1)
$events = New-Object System.Collections.ArrayList
$brake.add_PropertyChanged({ param($o, $e) [void]$events.Add($e.PropertyName) })
$brake.Enabled = $false
Test-That 'brake untick changes flag' (-not $s.IsPedalEnabled(1))
Test-That 'PropertyChanged raised (SimHub save trigger)' ($events -contains 'Enabled' -and $events -contains 'EnabledSetting')

$throttle = $s.GetPedalsSettings(2)
$box = $throttle.HardwareSettingsControl
Test-That 'control is a CheckBox' ($box -is [System.Windows.Controls.CheckBox])
Test-That 'same control on every call' ([object]::ReferenceEquals($box, $throttle.HardwareSettingsControl))
Test-That 'checkbox shows unticked throttle' ($box.IsChecked -eq $false)
$box.IsChecked = $true
Test-That 'ticking the checkbox enables throttle' ($s.IsPedalEnabled(2))
$throttle.Enabled = $false
Test-That 'checkbox follows the setting' ($box.IsChecked -eq $false)
$throttle.Enabled = $true

$json = [Newtonsoft.Json.JsonConvert]::SerializeObject($s)
Test-That 'TypeName is PActiveHapticSettings' ($json -match '"TypeName":"PActiveHapticSettings"')
Test-That 'no WPF control in JSON' ($json -notmatch 'HardwareSettingsControl')
Test-That 'untouched clutch saves null (= slot default)' (([regex]::Matches($json, '"PActiveEnabled":\w+') | ForEach-Object Value) -join ',' -eq '"PActiveEnabled":null,"PActiveEnabled":false,"PActiveEnabled":true')


$r = New-Object PActiveSimHub.PActiveHapticSettings
[Newtonsoft.Json.JsonConvert]::PopulateObject($json, $r)
Test-That 'round trip: clutch off, brake off, throttle on' (-not $r.IsPedalEnabled(0) -and -not $r.IsPedalEnabled(1) -and $r.IsPedalEnabled(2))

# Six channels: 0-2 Tone, 3-5 Pulse; Pulse channels follow their pedal's Enabled flag (held on the Tone channel).
$p6 = New-Object PActiveSimHub.PActiveHapticSettings
$bp = $p6.GetPedalsSettings(4)
Test-That 'brake Pulse channel follows brake Enabled (default on)' ($bp.Enabled -and -not $p6.GetPedalsSettings(3).Enabled -and -not $p6.GetPedalsSettings(5).Enabled)
$bp.Enabled = $false
Test-That 'unticking via the Pulse channel unticks the pedal' (-not $p6.GetPedalsSettings(1).Enabled -and -not $p6.IsPedalEnabled(1) -and -not $p6.IsPedalEnabled(4))
$p6.GetPedalsSettings(1).Enabled = $true
Test-That 'Pulse channel follows the Tone tick' ($bp.Enabled)
Test-That 'Pulse channel page shows a note, not a checkbox' ($bp.HardwareSettingsControl -is [System.Windows.Controls.Label])
$j6 = [Newtonsoft.Json.JsonConvert]::SerializeObject($p6)
$r6 = New-Object PActiveSimHub.PActiveHapticSettings
[Newtonsoft.Json.JsonConvert]::PopulateObject($j6, $r6)
Test-That 'round trip with Pulse channels saved' ($r6.IsPedalEnabled(1) -and $r6.GetPedalsSettings(4).Enabled -and -not $r6.GetPedalsSettings(5).Enabled)

$prov = New-Object PActiveSimHub.PActiveChannelsProvider
$names = ($prov.GetChannels($null) | ForEach-Object Name) -join ','
Test-That 'six channels: Tone 0-2, Pulse 3-5' ($names -eq 'Clutch (Tone),Brake (Tone),Throttle (Tone),Clutch (Pulse),Brake (Pulse),Throttle (Pulse)')
$iface = [SimHub.Plugins.DataPlugins.ShakeItV3.Device.IShakeItChannelsInfoProvider]
$map = $prov.GetType().GetInterfaceMap($iface)
$ours = @(for ($k = 0; $k -lt $map.InterfaceMethods.Length; $k++) {
    if ($map.TargetMethods[$k].DeclaringType -eq [PActiveSimHub.PActiveChannelsProvider]) { $map.InterfaceMethods[$k].Name }
})
Test-That 'SimHub calls our GetChannels and default routing (interface re-mapped)' ($ours -contains 'GetChannels' -and $ours -contains 'CreateDefaultActivationFor')

# Default routes, through SimHub's own PlacementChannelsActivation.Get, looping like SimHub's output manager and effect page.
$flags = [Reflection.BindingFlags]'Instance,Public,NonPublic'
$mwf = 'SimHub.Plugins.DataPlugins.ShakeItV3.Device.MotorsWithFrequency'
$mgr = [Activator]::CreateInstance($iface.Assembly.GetType("$mwf.MotorsWithFrequencyOutputManager"), $true)   # internal class
$mgr.GetType().GetProperty('ShakeItChannelsInfoProvider', $flags).SetValue($mgr, $prov)
$getRoute = $iface.Assembly.GetType("$mwf.PlacementChannelsActivation").GetMethod('Get', $flags)
$all = [GameReaderCommon.Enums.FFBPlacement]::All
$getChannels = $iface.GetMethod('GetChannels')
function Get-Routes([hashtable]$saved) {
    $p = New-Object "$mwf.PlacementChannelsActivation"
    foreach ($c in $saved.Keys) {
        $a = New-Object "$mwf.ChannelActivation"; $a.IsEnabled = $saved[$c]; $p.Channels.Add([int]$c, $a)
    }
    $n = $getChannels.Invoke($prov, @($mgr)).Count
    for ($c = 0; $c -lt $n; $c++) { [void]$getRoute.Invoke($p, @($c, $all, $mgr)) }
    (0..($n - 1) | ForEach-Object { [int]$p.Channels[$_].IsEnabled }) -join ''
}
Test-That 'new or never-played effect: Tone on, Pulse off' ((Get-Routes @{}) -eq '111000')
Test-That 'every new effect, not just the first' ((Get-Routes @{}) -eq '111000')
Test-That 'saved three-channel routes kept, Pulse off' ((Get-Routes @{ 0 = $false; 1 = $true; 2 = $false }) -eq '010000')
Test-That 'saved all-off routes stay off' ((Get-Routes @{ 0 = $false; 1 = $false; 2 = $false }) -eq '000000')
Test-That 'two upgraded effects in a row do not add up' (((Get-Routes @{ 0 = $false; 1 = $true; 2 = $false }) + (Get-Routes @{ 0 = $true; 1 = $false; 2 = $false })) -eq '010000100000')
Test-That 'partly saved Pulse route kept' ((Get-Routes @{ 0 = $false; 1 = $false; 2 = $false; 4 = $true }) -eq '000010')
Test-That 'saved six-channel routes untouched' ((Get-Routes @{ 0 = $false; 1 = $true; 2 = $false; 3 = $false; 4 = $true; 5 = $false }) -eq '010010')
Test-That 'Inverted disabled (it assumes 3 channels)' (-not $prov.CanReverse)

# RunEffects framing: byte-exact against frames that drove a real pedal (session 6, brake, 20 %, wire 30, elapse 500; and a stop).
function Get-Hex($b) { ($b[0..($b[7] + 9)] | ForEach-Object { $_.ToString('x2') }) -join ' ' }
Test-That 'RunEffects frame bytes' ((Get-Hex ([PActiveSimHub.Protocol]::RunEffects(6, 2, 20, 30, 500, 0))) -eq '80 1e 89 06 02 03 00 0f 01 01 08 01 1a 0b 08 02 10 14 18 1e 20 f4 03 30 06')
# Report 0x03: byte-exact against SimPro's ABS report on the wire (brake 40 Hz, 35 % -> samples A8 E4), docs/protocol.md 7.
function Get-Hex64($b) { ($b | ForEach-Object { $_.ToString('x2') }) -join '' }
$abs = '03002800' + ('00' * 20) + ('a8e4' * 10) + ('00' * 20)
Test-That 'report 0x03 bytes (SimPro ABS)' ((Get-Hex64 ([PActiveSimHub.Protocol]::Report03(@(0, 40, 0), @(0, 35, 0)))) -eq $abs)
$full = [PActiveSimHub.Protocol]::Report03(@(300, 18, 0), @(100, 100, 50))
Test-That 'report 0x03 clamps Hz to 255 and 100 % = E0 B1' ($full[1] -eq 255 -and $full[2] -eq 18 -and $full[3] -eq 0 -and $full[24] -eq 0xE0 -and $full[25] -eq 0xB1 -and $full[44] -eq 0)
Test-That 'report 0x03 all-zero stop' ((Get-Hex64 ([PActiveSimHub.Protocol]::Report03(@(0, 0, 0), @(0, 0, 0)))) -eq ('03' + '00' * 63))
Test-That 'stop frame bytes' ((Get-Hex ([PActiveSimHub.Protocol]::RunEffects(6, 2, 0, 0, 0, 0))) -eq '80 1e 89 06 02 03 00 08 01 01 08 01 1a 04 08 02 30 06')

"saved JSON (PActive part): " + (([regex]::Matches($json, '"PActiveEnabled":\w+') | ForEach-Object Value) -join ', ')
if ($fail) { "$fail FAILED"; exit 1 } else { 'all passed' }


