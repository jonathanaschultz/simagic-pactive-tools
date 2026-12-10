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
foreach ($a in 'Newtonsoft.Json', 'log4net', 'HidSharp', 'BA63Driver', 'SimHub.Logging', 'WoteverCommon', 'SimHub.Plugins') { [void][Reflection.Assembly]::LoadFrom("$sh\$a.dll") }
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
$ctl = $throttle.HardwareSettingsControl
$panel = $ctl.Content
$box = $panel.Children[0]
$combo = $panel.Children[1].Children[1]
Test-That 'control holds a CheckBox and an output ComboBox' ($box -is [System.Windows.Controls.CheckBox] -and $combo -is [System.Windows.Controls.ComboBox])
Test-That 'same control on every call' ([object]::ReferenceEquals($ctl, $throttle.HardwareSettingsControl))
Test-That 'checkbox shows unticked throttle' ($box.IsChecked -eq $false)
$box.IsChecked = $true
Test-That 'ticking the checkbox enables throttle' ($s.IsPedalEnabled(2))
$throttle.Enabled = $false
Test-That 'checkbox follows the setting' ($box.IsChecked -eq $false)
$throttle.Enabled = $true

# Output channel: default Tone (RunEffects); the ComboBox switches it and the choice is saved.
Test-That 'default output: Tone on every pedal' (-not $s.IsPulseOutput(0) -and -not $s.IsPulseOutput(1) -and -not $s.IsPulseOutput(2))
Test-That 'combo shows Tone' ($combo.SelectedIndex -eq 0)
$combo.SelectedIndex = 1
Test-That 'combo selects Pulse for throttle' ($s.IsPulseOutput(2))
$throttle.PulseOutput = $false
Test-That 'combo follows the setting' ($combo.SelectedIndex -eq 0)
$throttle.PulseOutput = $true

$json = [Newtonsoft.Json.JsonConvert]::SerializeObject($s)
Test-That 'TypeName is PActiveHapticSettings' ($json -match '"TypeName":"PActiveHapticSettings"')
Test-That 'no WPF control in JSON' ($json -notmatch 'HardwareSettingsControl')
Test-That 'untouched clutch saves null (= slot default)' (([regex]::Matches($json, '"PActiveEnabled":\w+') | ForEach-Object Value) -join ',' -eq '"PActiveEnabled":null,"PActiveEnabled":false,"PActiveEnabled":true')

Test-That 'output saved: only throttle set (Pulse)' (([regex]::Matches($json, '"PActiveOutput":("\w+"|null)') | ForEach-Object Value) -join ',' -eq '"PActiveOutput":null,"PActiveOutput":null,"PActiveOutput":"Pulse"')

$r = New-Object PActiveSimHub.PActiveHapticSettings
[Newtonsoft.Json.JsonConvert]::PopulateObject($json, $r)
Test-That 'round trip: clutch off, brake off, throttle on' (-not $r.IsPedalEnabled(0) -and -not $r.IsPedalEnabled(1) -and $r.IsPedalEnabled(2))
Test-That 'round trip: brake Tone, throttle Pulse' (-not $r.IsPulseOutput(1) -and $r.IsPulseOutput(2))
$old = New-Object PActiveSimHub.PActiveHapticSettings
[Newtonsoft.Json.JsonConvert]::PopulateObject(($json -replace ',"PActiveOutput":("\w+"|null)', ''), $old)
Test-That 'settings saved before this option load as Tone (v0.1.0 behaviour)' (-not $old.IsPulseOutput(1) -and -not $old.IsPulseOutput(2))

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


